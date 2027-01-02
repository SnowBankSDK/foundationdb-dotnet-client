#region Copyright (c) 2023-2027 SnowBank SAS, (c) 2005-2023 Doxense SAS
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

namespace FoundationDB.FdbLite.Tests
{
	using FoundationDB.Client;
	using FoundationDB.FdbLite;
	using FoundationDB.Storage;

	/// <summary>Transaction rules that a test on a real cluster cannot check, because they depend on the state of the store.</summary>
	[TestFixture]
	[Category("FdbLite")]
	public class FdbLiteTransactionRulesFacts : SimpleTest
	{

		private static Slice Key(string key) => Slice.FromStringAscii(key);

		private static async Task Write(IFdbDatabase db, string key, int value, CancellationToken ct)
		{
			using var tr = db.BeginTransaction(ct);
			tr.Set(Key(key), Slice.FromFixed32BE(value));
			await tr.CommitAsync();
		}

		private static async Task AssertFails(Func<Task> action, FdbError expected, string message)
		{
			try
			{
				await action();
			}
			catch (FdbException e)
			{
				Assert.That(e.Code, Is.EqualTo(expected), message);
				return;
			}
			Assert.Fail($"{message}: no error, expected {expected}");
		}

		[Test]
		public async Task Test_A_Commit_At_A_Version_That_Is_Gone_Fails()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);
			long version;
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				version = await tr.GetReadVersionAsync();
			}
			await Write(db, "a", 2, this.Cancellation);
			await Write(db, "a", 3, this.Cancellation);

			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				tr.SetReadVersion(version);
				tr.AddReadConflictRange(Key("a"), Key("b"));
				tr.Set(Key("b"), Slice.FromFixed32BE(4));
				await AssertFails(() => tr.CommitAsync(), FdbError.TransactionTooOld, "the version of the transaction does not exist anymore");
			}
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				Assert.That(await tr.GetAsync(Key("b")), Is.EqualTo(Slice.Nil));
			}
		}

		[Test]
		public async Task Test_A_Read_Only_Database_With_A_Root_Cannot_Write()
		{
			var path = FdbPath.Absolute("Foo");
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using (var db = store.OpenDatabase(FdbPath.Root, readOnly: false, ownsStore: false))
			{
				await db.WriteAsync(tr => db.DirectoryLayer.CreateAsync(tr, path), this.Cancellation);
			}

			using (var db = store.OpenDatabase(path, readOnly: true, ownsStore: false))
			{
				Assert.That(db.IsReadOnly, Is.True);
				Assert.That(async () => await db.WriteAsync(tr => tr.Set(Key("a"), Slice.FromFixed32BE(1)), this.Cancellation), Throws.InstanceOf<InvalidOperationException>());
			}
		}

		[Test]
		public async Task Test_Canceled_Watches_Are_Removed()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);

			for (int i = 0; i < 20; i++)
			{
				using var cts = new CancellationTokenSource();
				var watches = new List<FdbWatch>();
				using (var tr = db.BeginTransaction(this.Cancellation))
				{
					for (int j = 0; j < 1_000; j++)
					{
						watches.Add(tr.Watch(Key($"w{i}_{j}"), cts.Token));
					}
					await tr.CommitAsync();
				}
				Assert.That(watches.TrueForAll(w => w.IsAlive), Is.True, $"the canceled watches do not count in the limit ({i})");
				cts.Cancel();
				Assert.That(async () => await Task.WhenAll(watches.ConvertAll(w => w.Task)), Throws.InstanceOf<OperationCanceledException>());
			}

			await Write(db, "a", 1, this.Cancellation);
			Assert.That(store.ActiveWatches, Is.Empty);

			// the watches that remain still work
			FdbWatch watch;
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				watch = tr.Watch(Key("a"), this.Cancellation);
				await tr.CommitAsync();
			}
			await Write(db, "b", 1, this.Cancellation);
			Assert.That(watch.IsAlive, Is.True);
			await Write(db, "a", 2, this.Cancellation);
			Assert.That(await watch.Task.WaitAsync(TimeSpan.FromSeconds(5), this.Cancellation), Is.EqualTo(Key("a")));
		}

	}

}
