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
	using Microsoft.Extensions.Time.Testing;

	/// <summary>A transaction that stays open must not hold the pages, the memory or the file of the store.</summary>
	[TestFixture]
	[Category("FdbLite")]
	public class FdbLiteTransactionLifetimeFacts : SimpleTest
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
		public async Task Test_A_Transaction_Older_Than_Five_Seconds_Cannot_Read_Or_Commit()
		{
			var clock = new FakeTimeProvider();
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14), time: clock);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			using var reader = db.BeginTransaction(this.Cancellation);
			using var writer = db.BeginTransaction(this.Cancellation);
			using var blind = db.BeginTransaction(this.Cancellation);
			Assert.That(await reader.GetAsync(Key("a")), Is.EqualTo(Slice.FromFixed32BE(1)));
			_ = await writer.GetAsync(Key("a"));
			writer.Set(Key("b"), Slice.FromFixed32BE(2));
			blind.Set(Key("c"), Slice.FromFixed32BE(3));

			clock.Advance(TimeSpan.FromSeconds(4));
			Assert.That(await reader.GetAsync(Key("a")), Is.EqualTo(Slice.FromFixed32BE(1)));

			clock.Advance(TimeSpan.FromSeconds(2));
			await AssertFails(() => reader.GetAsync(Key("a")), FdbError.TransactionTooOld, "get");
			await AssertFails(() => reader.GetKeyAsync(KeySelector.FirstGreaterThan(Key("a"))), FdbError.TransactionTooOld, "get key");
			await AssertFails(() => reader.GetRange(Key("a"), Key("z")).ToListAsync(), FdbError.TransactionTooOld, "get range");
			await AssertFails(() => writer.CommitAsync(), FdbError.TransactionTooOld, "commit");
			Assert.That(store.Engine.GetStats().PinCount, Is.Zero, "the pages of an expired transaction must be released");

			// there is nothing to commit in a transaction that only reads
			await reader.CommitAsync();
			reader.Reset();
			_ = await reader.GetAsync(Key("a"));
			clock.Advance(TimeSpan.FromSeconds(6));

			// a transaction that only writes takes its read version when it commits
			await blind.CommitAsync();

			// the transaction is usable again after the error
			await reader.OnErrorAsync(FdbError.TransactionTooOld);
			Assert.That(await reader.GetAsync(Key("c")), Is.EqualTo(Slice.FromFixed32BE(3)));
		}

		[Test]
		public async Task Test_A_Forgotten_Transaction_Does_Not_Stop_Page_Reclaiming()
		{
			var clock = new FakeTimeProvider();
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14), time: clock);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			using var forgotten = db.BeginTransaction(this.Cancellation);
			_ = await forgotten.GetAsync(Key("a"));
			for (int i = 0; i < 200; i++)
			{
				await Write(db, "a", i, this.Cancellation);
				clock.Advance(TimeSpan.FromMilliseconds(100));
			}

			var (pins, _, pending) = store.Engine.GetStats();
			Assert.That(pins, Is.Zero);
			Assert.That(pending, Is.LessThan(20), "the pages freed by old commits must be reusable");
			await AssertFails(() => forgotten.GetAsync(Key("a")), FdbError.TransactionTooOld, "get");
		}

		[Test]
		public async Task Test_A_Commit_Inside_A_Long_Read_Keeps_The_Pages_Of_That_Read()
		{
			var clock = new FakeTimeProvider();
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14), time: clock);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			using var reader = db.BeginTransaction(this.Cancellation);
			var copy = await reader.GetAsync(Key("a"), (value, _) =>
			{ // the value points to a page of the store
				clock.Advance(TimeSpan.FromSeconds(10));
				for (int i = 0; i < 20; i++)
				{
					Write(db, "a", 100 + i, this.Cancellation).GetAwaiter().GetResult();
				}
				Assert.That(store.Engine.GetStats().PinCount, Is.EqualTo(1), "the store must not take back the pages of this read");
				return value.ToArray();
			});
			Assert.That(copy, Is.EqualTo(Slice.FromFixed32BE(1).ToArray()));
		}

		[Test]
		public async Task Test_A_Transaction_At_An_Older_Version_Keeps_Its_Conflict_History()
		{
			var clock = new FakeTimeProvider();
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14), time: clock);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);
			long version = store.CurrentSnapshotUnsafe.Version;
			await Write(db, "a", 2, this.Cancellation);

			// the newer version starts first
			using var first = db.BeginTransaction(this.Cancellation);
			_ = await first.GetAsync(Key("b"));
			using var older = db.BeginTransaction(this.Cancellation);
			older.SetReadVersion(version);
			_ = await older.GetAsync(Key("a"));
			older.Set(Key("older"), Slice.FromFixed32BE(1));
			Assert.That(store.ConflictFloor, Is.LessThanOrEqualTo(version));
			for (int i = 0; i < 1_000; i++) await Write(db, $"k{i:D4}", i, this.Cancellation);
			Assert.That(store.ConflictFloor, Is.LessThanOrEqualTo(version));
			await AssertFails(() => older.CommitAsync(), FdbError.NotCommitted, "the key changed after this version");

			older.Reset();
			await Write(db, "x", 1, this.Cancellation);
			Assert.That(store.ConflictFloor, Is.GreaterThan(version).And.LessThan(store.CurrentSnapshotUnsafe.Version - 1), "the first transaction is still open");
			clock.Advance(TimeSpan.FromSeconds(10));
			await Write(db, "x", 2, this.Cancellation);
			Assert.That(store.Engine.GetStats().PinCount, Is.Zero, "the first transaction is too old");
		}

		[Test]
		public async Task Test_Databases_Of_The_Same_Store_Have_Their_Own_Options()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using var db1 = store.OpenDatabase(FdbPath.Root, readOnly: false, ownsStore: false);
			using var db2 = store.OpenDatabase(FdbPath.Root, readOnly: false, ownsStore: false);
			using var owner = store.OpenDatabase(FdbPath.Root, readOnly: false);
			db1.Options.SetOption(FdbDatabaseOption.TransactionSizeLimit, 1_000);
			db1.Options.SetOption(FdbDatabaseOption.MaxWatches, 1);
			owner.Options.SetOption(FdbDatabaseOption.TransactionSizeLimit, 500);

			foreach (var (db, size, fits) in new[] { (db1, 600, true), (db1, 5_000, false), (db2, 5_000, true), (owner, 600, false) })
			{
				using var tr = db.BeginTransaction(this.Cancellation);
				tr.Set(Key("a"), Slice.Zero(size));
				if (fits) await tr.CommitAsync(); else await AssertFails(() => tr.CommitAsync(), FdbError.TransactionTooLarge, $"{size} bytes");
			}

			using var tr1 = db1.BeginTransaction(this.Cancellation);
			using var tr2 = db2.BeginTransaction(this.Cancellation);
			var w1 = tr1.Watch(Key("w"), this.Cancellation);
			var w2 = tr1.Watch(Key("w"), this.Cancellation);
			var w3 = tr2.Watch(Key("w"), this.Cancellation);
			await AssertFails(() => w2.Task, FdbError.TooManyWatches, "second watch of the first database");
			Assert.That(w1.Task.IsCompleted, Is.False);
			Assert.That(w3.Task.IsCompleted, Is.False, "the other database has its own limit");
		}

		[TestCase(FdbDatabaseOption.TransactionTimeout, -5)]
		[TestCase(FdbDatabaseOption.TransactionRetryLimit, -5)]
		[TestCase(FdbDatabaseOption.TransactionMaxRetryDelay, -5)]
		[TestCase(FdbDatabaseOption.TransactionSizeLimit, 5)]
		[TestCase(FdbDatabaseOption.MaxWatches, -5)]
		public async Task Test_Invalid_Database_Option_Throws_And_Changes_Nothing(FdbDatabaseOption option, long value)
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			var error = Assert.Throws<FdbException>(() => db.Options.SetOption(option, value));
			Assert.That(error!.Code, Is.EqualTo(FdbError.InvalidOptionValue));
			await Write(db, "a", 1, this.Cancellation);
		}

		[Test]
		public async Task Test_Key_Longer_Than_The_Limit_Of_The_Store_Throws_At_The_Write()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			int limit = store.Engine.Pager.Geometry.MaxKeyLength;
			Assert.That(limit, Is.LessThan(10_000));

			using var tr = db.BeginTransaction(this.Cancellation);
			var tooLong = Slice.Repeat('k', limit + 1);
			Assert.That(Assert.Throws<FdbException>(() => tr.Set(tooLong, Slice.Empty))!.Code, Is.EqualTo(FdbError.KeyTooLarge));
			Assert.That(Assert.Throws<FdbException>(() => tr.AtomicAdd32(tooLong, 1))!.Code, Is.EqualTo(FdbError.KeyTooLarge));
			tr.Set(Slice.Repeat('k', limit), Key("value"));
			tr.SetVersionStampedKey(Slice.Repeat(0xFE, limit), 0, Key("stamped"));
			await tr.CommitAsync();

			using var check = db.BeginTransaction(this.Cancellation);
			Assert.That(await check.GetAsync(Slice.Repeat('k', limit)), Is.EqualTo(Key("value")));
		}

		[Test]
		public async Task Test_A_Decoder_Cannot_Reset_Its_Transaction()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			using var tr = db.BeginTransaction(this.Cancellation);
			foreach (var end in new Action[] { () => tr.Reset(), () => tr.OnErrorAsync(FdbError.NotCommitted).GetAwaiter().GetResult() })
			{
				var value = await tr.GetAsync(Key("a"), (bytes, _) =>
				{
					Assert.That(() => end(), Throws.InvalidOperationException);
					return bytes.ToArray();
				});
				Assert.That(value.AsSlice(), Is.EqualTo(Slice.FromFixed32BE(1)));
			}
			Assert.That(await tr.GetAsync(Key("a")), Is.EqualTo(Slice.FromFixed32BE(1)), "the transaction is still open");

			var result = await tr.GetAsync(Key("a"), (bytes, _) =>
			{
				tr.Dispose();
				Write(db, "a", 2, this.Cancellation).GetAwaiter().GetResult();
				Write(db, "a", 3, this.Cancellation).GetAwaiter().GetResult();
				Assert.That(store.Engine.GetStats().PinCount, Is.EqualTo(1), "the read still uses its pages");
				return bytes.ToArray();
			});
			Assert.That(result.AsSlice(), Is.EqualTo(Slice.FromFixed32BE(1)));
			Assert.That(() => store.Engine.GetStats().PinCount, Is.Zero.After(5_000, 10), "the pages are given back after the read");
		}

		[Test]
		public async Task Test_Every_Watch_Ends_When_Its_Transaction_Is_Disposed()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			for (int i = 0; i < 2_000; i++)
			{
				var tr = db.BeginTransaction(this.Cancellation);
				_ = await tr.GetAsync(Key("a"));
				var watches = new List<FdbWatch>();
				using var start = new Barrier(2);
				var watching = Task.Run(() =>
				{
					start.SignalAndWait();
					try
					{
						for (int j = 0; j < 20; j++) watches.Add(tr.Watch(Key("a"), CancellationToken.None));
					}
					catch (Exception e) when (e is FdbException or ObjectDisposedException or OperationCanceledException) { }
				});
				start.SignalAndWait();
				tr.Dispose();
				await watching;
				foreach (var w in watches)
				{
					await AssertFails(() => w.Task.WaitAsync(TimeSpan.FromSeconds(5)), FdbError.TransactionCancelled, $"run {i}");
				}
			}
		}

		[Test]
		public async Task Test_Commit_Cost_With_Many_Transactions_And_Watches()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			store.MaximumTransactionAge = TimeSpan.FromHours(1);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			async Task<double> Measure()
			{ // best of several runs, because other tests use the same processors
				double best = double.MaxValue;
				for (int run = 0; run < 10; run++)
				{
					var sw = System.Diagnostics.Stopwatch.StartNew();
					for (int i = 0; i < 50; i++)
					{
						using var tr = db.BeginTransaction(this.Cancellation);
						tr.ClearRange(Key("x1"), Key("x2"));
						await tr.CommitAsync();
					}
					best = Math.Min(best, sw.Elapsed.TotalMicroseconds / 50);
				}
				return best;
			}

			_ = await Measure();
			double alone = await Measure();

			var open = new List<IFdbTransaction>();
			for (int i = 0; i < 50_000; i++)
			{
				var tr = db.BeginTransaction(this.Cancellation);
				_ = await tr.GetAsync(Key("a"));
				open.Add(tr);
			}
			double transactions = await Measure();
			foreach (var tr in open) tr.Dispose();

			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				for (int i = 0; i < 9_000; i++) _ = tr.Watch(Key($"watched{i:D6}"), this.Cancellation);
				await tr.CommitAsync();
			}
			double watches = await Measure();
			Log($"{alone:N0} us per commit, {transactions:N0} us with 50,000 open transactions, {watches:N0} us with 9,000 watches");
			Assert.That(transactions, Is.LessThan(1_000), "a commit must not visit every open transaction");
		}

		[Test]
		public async Task Test_The_Conflict_History_Is_Pruned()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);

			using var slow = db.BeginTransaction(this.Cancellation);
			_ = await slow.GetAsync(Key("k0010"));
			slow.Set(Key("slow"), Slice.FromFixed32BE(1));
			for (int i = 0; i < 1_000; i++)
			{
				await Write(db, $"k{i:D4}", i, this.Cancellation);
			}
			await AssertFails(() => slow.CommitAsync(), FdbError.NotCommitted, "the history that an open transaction needs must stay");
			slow.Reset();

			for (int i = 1_000; i < 3_000; i++)
			{
				await Write(db, $"k{i:D4}", i, this.Cancellation);
			}
			Assert.That(store.CurrentSnapshotUnsafe.Conflicts.Count, Is.LessThan(300));
		}

		[Test]
		public async Task Test_The_Memory_Of_The_Conflict_History_Is_Released()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			var key = new string('k', 5_000);
			for (int i = 0; i < 1_000; i++)
			{ // 10 MB of keys in the history, always the same key
				await Write(db, key, i, this.Cancellation);
			}
			Assert.That(store.CurrentSnapshotUnsafe.Arena!.Allocated, Is.LessThan(4 << 20));
		}

		[Test]
		public async Task Test_Closing_The_Store_Ends_The_Open_Transactions()
		{
			var path = Path.Combine(Path.GetTempPath(), "fdblite-tests", $"store-{Guid.NewGuid():N}.sbkv");
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			try
			{
				var store = FdbLiteStore.OpenOrCreateFile(path, FdbLiteGeometry.Uniform(14));
				var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
				await Write(db, "a", 1, this.Cancellation);
				using var tr = db.BeginTransaction(this.Cancellation);
				_ = await tr.GetAsync(Key("a"));

				db.Dispose();
				Assert.That(async () => await tr.GetAsync(Key("a")), Throws.Exception);

				using var reopened = FdbLiteStore.OpenOrCreateFile(path, FdbLiteGeometry.Uniform(14));
				using var db2 = reopened.OpenDatabase(FdbPath.Root, readOnly: false);
				Assert.That(await db2.ReadAsync(t => t.GetAsync(Key("a")), this.Cancellation), Is.EqualTo(Slice.FromFixed32BE(1)));
			}
			finally
			{
				File.Delete(path);
			}
		}

		[Test]
		public async Task Test_The_Provider_Applies_The_Default_Transaction_Options()
		{
			var options = new FdbLiteProviderOptions();
			options.ConnectionOptions.DefaultTimeout = TimeSpan.FromSeconds(12);
			options.ConnectionOptions.DefaultRetryLimit = 7;
			options.ConnectionOptions.DefaultMaxRetryDelay = 345;
			using var provider = FdbLiteProvider.Create(options);
			var db = await provider.GetDatabase(this.Cancellation);
			Assert.That(db.Options.DefaultTimeout, Is.EqualTo(12_000));
			Assert.That(db.Options.DefaultRetryLimit, Is.EqualTo(7));
			Assert.That(db.Options.DefaultMaxRetryDelay, Is.EqualTo(345));
		}

	}

}
