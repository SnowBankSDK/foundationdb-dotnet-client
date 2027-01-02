#region Copyright (c) 2023-2027 SnowBank SAS
// All rights reserved.
//
// Redistribution and use in source and binary forms, with or without
// modification, are permitted provided that the following conditions are met:
// 	* Redistributions of source code must retain the above copyright
// 	  notice, this list of conditions and the following disclaimer.
// 	* Redistributions in binary form must reproduce the above copyright
// 	  notice, this list of conditions and the following disclaimer in the
// 	  documentation and/or other materials provided with the distribution.
// 	* Neither the name of SnowBank nor the
// 	  names of its contributors may be used to endorse or promote products
// 	  derived from this software without specific prior written permission.
//
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
// ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
// WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
// DISCLAIMED. IN NO EVENT SHALL SNOWBANK SAS BE LIABLE FOR ANY
// DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
// (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
// LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
// ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
// (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
// SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
#endregion

#pragma warning disable FDB1002 // the tests return the prefix of a subspace from the retry loop

namespace FoundationDB.Client.Tests
{
	using FoundationDB.Filters.Logging;

	/// <summary>Checks that the cache of a directory layer never returns a directory that the database does not hold.</summary>
	/// <remarks>Each <see cref="FdbDirectoryLayer"/> instance has its own cache. Two instances over one location behave like two processes.</remarks>
	public abstract class DirectoryCacheFacts : FdbTest
	{

		private sealed class HandlerFailedException : Exception;

		private async Task<ISubspaceLocation> CleanDirectoryLocation(IFdbDatabase db)
		{
			var location = db.Root.WithPrefix(TuPack.EncodeKey("DLC"));
			await CleanLocation(db, location);
			return location;
		}

		private static FdbPath Dir(params string[] names) => FdbPath.Absolute(names);

		private static FdbPath Partition(string name) => FdbPath.Absolute(FdbPathSegment.Partition(name));

		private Task Create(IFdbDatabase db, FdbDirectoryLayer dl, FdbPath path)
			=> db.WriteAsync(async tr => { await dl.CreateAsync(tr, path); }, this.Cancellation);

		private Task Remove(IFdbDatabase db, FdbDirectoryLayer dl, FdbPath path)
			=> db.WriteAsync(tr => dl.RemoveAsync(tr, path), this.Cancellation);

		private static async Task<string> DescribeAsync(Task<FdbDirectorySubspace?> task)
			=> await task switch { null => "missing", FdbDirectoryPartition => "partition", var subspace => subspace.GetPrefix().ToString("K") };

		/// <summary>Returns the prefix of a directory as the cache of this instance gives it</summary>
		private Task<string> Cached(IFdbDatabase db, FdbDirectoryLayer dl, FdbPath path)
			=> db.ReadAsync(async tr => await DescribeAsync(dl.TryOpenCachedAsync(tr, path).AsTask()), this.Cancellation);

		/// <summary>Returns the prefix of a directory as the database holds it</summary>
		private Task<string> Stored(IFdbDatabase db, FdbDirectoryLayer dl, FdbPath path)
			=> db.ReadAsync(async tr => await DescribeAsync(dl.TryOpenAsync(tr, path)), this.Cancellation);

		/// <summary>Runs a handler that fails after its changes, so that nothing is committed</summary>
		private async Task Fail(IFdbDatabase db, Func<IFdbTransaction, Task> handler)
		{
			try
			{
				await db.WriteAsync(async tr =>
				{
					await handler(tr);
					throw new HandlerFailedException();
				}, this.Cancellation);
			}
			catch (HandlerFailedException)
			{
				return;
			}
			Assert.Fail("The handler should have failed");
		}

		[Test]
		public async Task Test_Directory_Created_By_A_Failed_Transaction_Is_Not_Cached()
		{
			using var db = await OpenTestDatabaseAsync();
			var dl = FdbDirectoryLayer.Create(await CleanDirectoryLocation(db));
			await Create(db, dl, Dir("Warm"));

			await Fail(db, async tr =>
			{
				await dl.CreateAsync(tr, Dir("Foo"));
				Assert.That(await dl.TryOpenCachedAsync(tr, Dir("Foo")), Is.Not.Null, "The transaction sees its own directory");
			});
			Assert.That(await Cached(db, dl, Dir("Foo")), Is.EqualTo("missing"));

			// the next creation gives the prefix that everyone uses
			await Create(db, dl, Dir("Foo"));
			Assert.That(await Cached(db, dl, Dir("Foo")), Is.EqualTo(await Stored(db, dl, Dir("Foo"))));
		}

		[Test]
		public async Task Test_Directory_Created_Before_A_Reset_Is_Not_Cached()
		{
			using var db = await OpenTestDatabaseAsync();
			var dl = FdbDirectoryLayer.Create(await CleanDirectoryLocation(db));
			await Create(db, dl, Dir("Warm"));
			await Cached(db, dl, Dir("Warm"));

			await db.WriteAsync(async tr =>
			{
				await dl.CreateAsync(tr, Dir("Foo"));
				Assert.That(await dl.TryOpenCachedAsync(tr, Dir("Foo")), Is.Not.Null, "The transaction sees its own directory");
				tr.Reset(); // discards the creation, and the same transaction then commits something else
				var warm = await dl.TryOpenCachedAsync(tr, Dir("Warm"));
				tr.Set(warm!.Key("hello"), FdbValue.ToTextUtf8("world"));
			}, this.Cancellation);

			Assert.That(await Cached(db, dl, Dir("Foo")), Is.EqualTo("missing"));
			Assert.That(await Cached(db, dl, Dir("Warm")), Is.EqualTo(await Stored(db, dl, Dir("Warm"))));
		}

		[Test]
		public async Task Test_Directory_Created_By_A_Conflicting_Attempt_Is_Not_Cached()
		{
			using var db = await OpenTestDatabaseAsync();
			var location = await CleanDirectoryLocation(db);
			var dl = FdbDirectoryLayer.Create(location);
			var other = FdbDirectoryLayer.Create(location);
			await Create(db, dl, Dir("Warm"));

			int attempts = 0;
			string? used = null;
			await db.WriteAsync(async tr =>
			{
				await dl.CreateOrOpenAsync(tr, Dir("Foo"));
				var subspace = (await dl.TryOpenCachedAsync(tr, Dir("Foo")))!;
				used = subspace.GetPrefix().ToString("K");
				if (attempts++ == 0)
				{ // the other process creates the same directory first
					await Create(db, other, Dir("Foo"));
				}
				tr.Set(subspace.Key("hello"), FdbValue.ToTextUtf8("world"));
			}, this.Cancellation);

			var stored = await Stored(db, other, Dir("Foo"));
			Assert.That(attempts, Is.EqualTo(2), "The first attempt conflicts");
			Assert.That(used, Is.EqualTo(stored));
			Assert.That(await Cached(db, dl, Dir("Foo")), Is.EqualTo(stored));
		}

		[Test]
		public async Task Test_Failed_Move_Or_Removal_Leaves_The_Cache_Correct()
		{
			using var db = await OpenTestDatabaseAsync();
			var dl = FdbDirectoryLayer.Create(await CleanDirectoryLocation(db));

			await Create(db, dl, Dir("Old"));
			var old = await Cached(db, dl, Dir("Old"));
			await Fail(db, async tr =>
			{
				await dl.MoveAsync(tr, Dir("Old"), Dir("New"));
				Assert.That(await DescribeAsync(dl.TryOpenCachedAsync(tr, Dir("New")).AsTask()), Is.EqualTo(old));
				Assert.That(await dl.TryOpenCachedAsync(tr, Dir("Old")), Is.Null);
			});
			Assert.That(await Cached(db, dl, Dir("New")), Is.EqualTo("missing"));
			Assert.That(await Cached(db, dl, Dir("Old")), Is.EqualTo(old));

			await Fail(db, async tr =>
			{
				await dl.RemoveAsync(tr, Dir("Old"));
				await dl.CreateAsync(tr, Dir("Old"));
				Assert.That(await DescribeAsync(dl.TryOpenCachedAsync(tr, Dir("Old")).AsTask()), Is.Not.EqualTo(old));
			});
			Assert.That(await Cached(db, dl, Dir("Old")), Is.EqualTo(old));
		}

		[Test]
		public async Task Test_Several_Directories_Opened_In_A_Failed_Transaction_Are_Not_Cached()
		{
			using var db = await OpenTestDatabaseAsync();
			var dl = FdbDirectoryLayer.Create(await CleanDirectoryLocation(db));
			await Create(db, dl, Dir("Warm"));

			FdbPath[] paths = [ Dir("Foo"), Dir("Bar") ];
			await Fail(db, async tr =>
			{
				foreach (var path in paths) await dl.CreateAsync(tr, path);
				for (int i = 0; i < 2; i++)
				{
					Assert.That(await dl.TryOpenCachedAsync(tr, paths), Has.None.Null);
				}
			});
			foreach (var path in paths)
			{
				Assert.That(await Cached(db, dl, path), Is.EqualTo("missing"), $"{path}");
			}
		}

		[Test]
		public async Task Test_Directory_Created_By_A_Committed_Transaction_Is_Cached()
		{
			using var db = await OpenTestDatabaseAsync();
			var dl = FdbDirectoryLayer.Create(await CleanDirectoryLocation(db));
			await Create(db, dl, Dir("Warm"));

			await db.WriteAsync(async tr =>
			{
				await dl.CreateAsync(tr, Dir("Foo"));
				await dl.TryOpenCachedAsync(tr, Dir("Foo"));
			}, this.Cancellation);

			// the first read after the commit only checks the stamp
			var logs = new List<FdbTransactionLog>();
			db.SetDefaultLogHandler(logs.Add);
			Assert.That(await Cached(db, dl, Dir("Foo")), Is.Not.EqualTo("missing"));
			db.SetDefaultLogHandler(null);

			Assert.That(logs, Has.Count.EqualTo(1));
			Assert.That(logs[0].Commands.Count(cmd => cmd.Op is FdbTransactionLog.Operation.Get or FdbTransactionLog.Operation.GetValues), Is.LessThanOrEqualTo(1), logs[0].GetTimingsReport(true));
		}

		[Test]
		public async Task Test_Creating_A_Partition_Does_Not_Hide_A_Removal()
		{
			using var db = await OpenTestDatabaseAsync();
			var location = await CleanDirectoryLocation(db);
			var dl = FdbDirectoryLayer.Create(location);
			var other = FdbDirectoryLayer.Create(location);

			await Create(db, dl, Dir("Foo"));
			Assert.That(await Cached(db, other, Dir("Foo")), Is.EqualTo(await Stored(db, dl, Dir("Foo"))));

			await Remove(db, dl, Dir("Foo"));
			await Create(db, dl, Partition("Part"));
			await Create(db, dl, Dir("Foo"));

			Assert.That(await Cached(db, other, Dir("Foo")), Is.EqualTo(await Stored(db, dl, Dir("Foo"))));
		}

		[Test]
		public async Task Test_Removed_Partition_Leaves_Every_Cache([Values(0, 1, 2, 3)] int removals)
		{
			using var db = await OpenTestDatabaseAsync();
			var location = await CleanDirectoryLocation(db);
			var dl = FdbDirectoryLayer.Create(location);
			var other = FdbDirectoryLayer.Create(location);

			var part = Partition("Part");
			await Create(db, dl, part);
			await Create(db, dl, part["Foo"]);
			for (int i = 0; i < removals; i++)
			{
				await Create(db, dl, part["Bar"]);
				await Remove(db, dl, part["Bar"]);
			}
			foreach (var process in new[] { dl, other })
			{
				Assert.That(await Cached(db, process, part), Is.EqualTo("partition"));
				Assert.That(await Cached(db, process, part["Foo"]), Is.Not.EqualTo("missing"));
			}

			await Remove(db, dl, part);
			foreach (var process in new[] { dl, other })
			{
				Assert.That(await Cached(db, process, part), Is.EqualTo("missing"));
				Assert.That(await Cached(db, process, part["Foo"]), Is.EqualTo("missing"));
			}

			await Create(db, dl, part);
			await Create(db, dl, part["Foo"]);
			var stored = await Stored(db, dl, part["Foo"]);
			foreach (var process in new[] { dl, other })
			{
				Assert.That(await Cached(db, process, part["Foo"]), Is.EqualTo(stored));
			}
		}

		[Test]
		public async Task Test_Removed_Partition_Leaves_No_Layer_Key()
		{
			using var db = await OpenTestDatabaseAsync();
			var location = await CleanDirectoryLocation(db);
			var dl = FdbDirectoryLayer.Create(location);
			await Create(db, dl, Dir("Warm"));

			async Task<HashSet<Slice>> Keys() => new(await db.ReadAsync(async tr => await tr.GetRangeKeys((await location.Resolve(tr))!.ToRange()).ToListAsync(), this.Cancellation));

			var before = await Keys();
			await Create(db, dl, Partition("Part"));
			await Create(db, dl, Partition("Part")["Foo"]);
			await Remove(db, dl, Partition("Part"));

			// the stamp of the partition stays, so that it never goes back to a value that a cache holds
			var added = (await Keys()).Except(before).Where(key => !key.ToString("K").Contains("hca")).ToList();
			Log($"Added: {string.Join(", ", added)}");
			Assert.That(added.Where(key => HasName(key, "layer")).ToList(), Is.Empty);
			Assert.That(added.Where(key => HasName(key, "stamp")).ToList(), Has.Count.EqualTo(1));

			static bool HasName(Slice key, string name) => key.IndexOf(TuPack.EncodeKey(Slice.FromByteString(name))) >= 0;
		}

		[Test]
		public async Task Test_Relative_Paths_Are_Under_The_Opened_Directory()
		{
			using var db = await OpenTestDatabaseAsync();
			var dl = FdbDirectoryLayer.Create(await CleanDirectoryLocation(db));
			await Create(db, dl, Dir("App", "Sub"));
			await Create(db, dl, Dir("App", "X"));
			await Create(db, dl, Dir("App", "App", "X"));

			await db.WriteAsync(async tr =>
			{
				var app = await dl.OpenAsync(tr, Dir("App"));
				Assert.That(await app.ExistsAsync(tr, FdbPath.Relative("Sub")), Is.True);
				Assert.That(await app.ExistsAsync(tr, Dir("App", "Sub")), Is.True);
				Assert.That(await app.ExistsAsync(tr, FdbPath.Relative("Missing")), Is.False);

				await app.RemoveAsync(tr, FdbPath.Relative("Sub"));
				Assert.That(await app.TryRemoveAsync(tr, FdbPath.Relative("Sub")), Is.False);
				Assert.That(await app.TryRemoveAsync(tr, FdbPath.Relative("App", "X")), Is.True);
			}, this.Cancellation);

			Assert.That(await Stored(db, dl, Dir("App", "Sub")), Is.EqualTo("missing"));
			Assert.That(await Stored(db, dl, Dir("App", "App", "X")), Is.EqualTo("missing"));
			Assert.That(await Stored(db, dl, Dir("App", "X")), Is.Not.EqualTo("missing"));
		}

		[Test]
		public async Task Test_Two_Processes_That_Start_Together_Agree()
		{
			using var db = await OpenTestDatabaseAsync();
			var location = await CleanDirectoryLocation(db);
			var one = FdbDirectoryLayer.Create(location);
			var two = FdbDirectoryLayer.Create(location);
			await Create(db, one, Dir("Warm"));

			Task<string> Start(FdbDirectoryLayer dl, FdbPath path) => db.ReadWriteAsync(async tr =>
			{
				await dl.CreateOrOpenAsync(tr, path);
				var subspace = (await dl.TryOpenCachedAsync(tr, path))!;
				tr.Set(subspace.Key("hello"), FdbValue.ToTextUtf8("world"));
				return subspace.GetPrefix().ToString("K");
			}, this.Cancellation);

			for (int i = 0; i < 20; i++)
			{
				var path = Dir("Race", $"{i}");
				var used = await Task.WhenAll(Task.Run(() => Start(one, path)), Task.Run(() => Start(two, path)));
				var stored = await Stored(db, one, path);
				Assert.That(used, Is.All.EqualTo(stored), $"{path}");
			}
		}

	}

	/// <summary>Runs the suite against the in-memory FakeDb emulator.</summary>
	[TestFixture]
	public sealed class DirectoryCacheFakeDbFacts : DirectoryCacheFacts
	{

		private FakeDbTestBackend Backend { get; } = new();

		protected override bool UseRealServer => false;

		[TearDown]
		public void ResetBackend() => this.Backend.Reset();

		protected override Task<IFdbDatabase> OpenTestDatabaseAsync(bool readOnly = false) => this.Backend.OpenAsync(FdbPath.Root, readOnly);

		protected override Task<IFdbDatabase> OpenTestPartitionAsync(string? testMethod = null) => this.Backend.OpenAsync(GetTestPartitionPath(testMethod));

	}

	/// <summary>Runs the suite against a real cluster.</summary>
	[TestFixture]
	[Explicit("Requires a local Docker daemon")]
	[Category("RealCluster")]
	public sealed class DirectoryCacheRealClusterFacts : DirectoryCacheFacts
	{
	}

}
