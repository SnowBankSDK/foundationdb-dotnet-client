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
	using System.Buffers.Binary;
	using System.Collections;
	using System.Linq;
	using System.Reflection;
	using FoundationDB.Client;
	using FoundationDB.FakeDb;
	using FoundationDB.FdbLite;
	using FoundationDB.Storage;
	using FoundationDB.Testing;
	using Microsoft.Extensions.Time.Testing;

	/// <summary>Transaction rules of the two emulated stores that a test on a real cluster cannot check, because they depend on the clock, the version or the end of the store.</summary>
	[TestFixture]
	[Category("FdbLite")]
	public class EmulatedTransactionFacts : SimpleTest
	{

		public enum Kind { FakeDb, FdbLite }

		private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

		private static FdbEmulatedDatabase Create(Kind kind, TimeProvider? time = null, int apiVersion = 710)
			=> kind == Kind.FakeDb
				? new FakeDbStore(apiVersion, time: time)
				: FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14), apiVersion, time: time);

		private static Slice Key(string key) => Slice.FromByteString(key);

		private static Slice Val(int value) => Slice.FromFixed32BE(value);

		private static async Task Write(IFdbDatabase db, string key, int value, CancellationToken ct)
		{
			using var tr = db.BeginTransaction(ct);
			tr.Set(Key(key), Val(value));
			await tr.CommitAsync();
		}

		private static T GetPrivate<T>(object target, string name)
		{
			for (var type = target.GetType(); type != null; type = type.BaseType)
			{
				const BindingFlags FLAGS = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
				if (type.GetProperty(name, FLAGS) is { } p) return (T) p.GetValue(target)!;
				if (type.GetField(name, FLAGS) is { } f) return (T) f.GetValue(target)!;
			}
			throw new InvalidOperationException($"No member {name}");
		}

		private static int PinCount(FdbEmulatedDatabase store) => store is FdbLiteStore lite ? lite.Engine.GetStats().PinCount : 0;

		private static int StartedCount(FdbEmulatedDatabase store)
		{
			var list = GetPrivate<ICollection>(store, "StartedTransactions");
			lock (list) { return list.Count; }
		}

		/// <summary>Key with a versionstamp placeholder after the prefix, in the format of API version 520 and above</summary>
		private static Slice StampedKey(string prefix, ushort user = 0)
		{
			var p = Key(prefix);
			var buf = new byte[p.Count + 10 + 2 + 4];
			p.Span.CopyTo(buf);
			buf.AsSpan(p.Count, 10).Fill(0xFF);
			BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p.Count + 10), user);
			BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(p.Count + 12), p.Count);
			return buf.AsSlice();
		}

		[Test]
		public async Task Test_Young_Transaction_Commits_After_An_Idle_Period([Values] Kind kind)
		{
			var clock = new FakeTimeProvider();
			using var store = Create(kind, clock);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			// nothing commits for 10 seconds
			clock.Advance(TimeSpan.FromSeconds(10));

			using var t1 = db.BeginTransaction(this.Cancellation);
			_ = await t1.GetAsync(Key("a"));

			// another transaction commits a key that t1 did not read
			await Write(db, "b", 2, this.Cancellation);

			// t1 is 0 seconds old, and nothing that it read has changed
			t1.Set(Key("c"), Val(3));
			await t1.CommitAsync();
		}

		[Test]
		public async Task Test_Watch_Fires_When_A_Stamped_Key_Creates_The_Watched_Key([Values] Kind kind)
		{
			using var store = Create(kind);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			long rv;
			using (var tr = db.BeginTransaction(this.Cancellation)) { rv = await tr.GetReadVersionAsync(); }
			// the watch commits first (read-only, no new version), then the stamped write commits at rv + 1
			var expected = Key("q/") + VersionStamp.Complete((ulong) (rv + 1), 0).ToSlice() + Slice.FromFixedU16BE(0);

			FdbWatch watch;
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				watch = tr.Watch(expected, CancellationToken.None);
				await tr.CommitAsync();
			}
			using (var t2 = db.BeginTransaction(this.Cancellation))
			{
				t2.Atomic(StampedKey("q/"), Val(7), FdbMutationType.VersionStampedKey);
				await t2.CommitAsync();
			}
			using (var check = db.BeginTransaction(this.Cancellation))
			{
				Assert.That(await check.GetAsync(expected), Is.EqualTo(Val(7)), "the test knows the final key");
			}
			var done = await Task.WhenAny(watch.Task, Task.Delay(2000));
			Assert.That(done, Is.SameAs(watch.Task), "the watched key was created, the watch must fire");
		}

		[Test]
		public async Task Test_Watch_Ends_When_The_Store_Is_Disposed([Values] Kind kind, [Values("store", "database")] string what)
		{
			var store = Create(kind);
			var owner = store.OpenDatabase(FdbPath.Root, readOnly: false, ownsStore: false);
			await Write(owner, "a", 1, this.Cancellation);

			FdbWatch watch;
			using (var tr = owner.BeginTransaction(this.Cancellation))
			{
				watch = tr.Watch(Key("a"), CancellationToken.None);
				await tr.CommitAsync();
			}
			Assert.That(watch.IsAlive, Is.True);

			if (what == "database") owner.Dispose();
			store.Dispose();

			var done = await Task.WhenAny(watch.Task, Task.Delay(2000));
			Assert.That(done, Is.SameAs(watch.Task), "a watch must end when its store is disposed");
		}

		[Test]
		public async Task Test_Watch_Of_An_Open_Transaction_Ends_When_The_Store_Is_Disposed([Values] Kind kind, [Values] bool ownWrite)
		{
			var store = Create(kind);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false, ownsStore: false);
			await Write(db, "a", 1, this.Cancellation);

			using var tr = db.BeginTransaction(this.Cancellation);
			if (ownWrite) tr.Set(Key("a"), Val(2));
			var watch = tr.Watch(Key("a"), CancellationToken.None);
			store.Dispose();

			var done = await Task.WhenAny(watch.Task, Task.Delay(2000));
			Assert.That(done, Is.SameAs(watch.Task), "a watch must end when its store is disposed, even if its transaction never commits");
		}

		[Test]
		public void Test_Two_Threads_Can_Dispose_The_Store([Values] Kind kind)
		{
			var errors = new List<Exception>();
			for (int i = 0; i < 3_000 && errors.Count == 0; i++)
			{
				var store = Create(kind);
				using var barrier = new Barrier(2);
				void Run()
				{
					barrier.SignalAndWait();
					try { store.Dispose(); } catch (Exception e) { lock (errors) { errors.Add(e); } }
				}
				var other = Task.Run(Run);
				Run();
				Assert.That(other.Wait(Limit), Is.True, $"iteration {i}: the second Dispose did not end");
			}
			Assert.That(errors, Is.Empty);
		}

		[Test]
		public async Task Test_Retries_Wait_While_A_Failed_Commit_Cannot_Be_Erased()
		{
			var pager = new FdbLiteStorageFaultFacts.DiskPager(FdbLiteGeometry.Uniform(14), 1 << 16);
			using var store = new FdbLiteStore(FdbLiteEngine.Create(pager));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			pager.EveryFlushAfterSlotFails = true;
			foreach (string key in new[] { "b", "c" })
			{ // the first one makes the commit that fails, and the second one never reaches the disk
				int attempts = 0;
				using var cts = CancellationTokenSource.CreateLinkedTokenSource(this.Cancellation);
				cts.CancelAfter(1_000);
				Assert.That(async () => await db.WriteAsync(tr => { attempts++; tr.Set(Key(key), Val(2)); }, cts.Token), Throws.InstanceOf<OperationCanceledException>());
				Log($"{key}: {attempts:N0} attempts in one second");
				Assert.That(attempts, Is.InRange(2, 100), "the retry loop must wait between two attempts");
			}
			Assert.That(await db.ReadAsync(tr => tr.GetAsync(Key("a")), this.Cancellation), Is.EqualTo(Val(1)), "reads still work");

			pager.EveryFlushAfterSlotFails = false;
			await Write(db, "d", 4, this.Cancellation);
			Assert.That(await db.ReadAsync(tr => tr.GetAsync(Key("b")), this.Cancellation), Is.EqualTo(Slice.Nil));
			Assert.That(await db.ReadAsync(tr => tr.GetAsync(Key("d")), this.Cancellation), Is.EqualTo(Val(4)));
			Assert.That(store.Engine.CheckIntegrity(), Is.Empty);
		}

		[Test]
		public async Task Test_Watches_Of_A_Commit_With_An_Unknown_Result_Fail([Values] Kind kind)
		{
			using var store = Create(kind);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			store.Buggify.LoseNextCommitAck();
			using var tr = db.BeginTransaction(this.Cancellation);
			var watch = tr.Watch(Key("a"), CancellationToken.None);
			tr.Set(Key("b"), Val(1));
			Assert.That(async () => await tr.CommitAsync(), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.CommitUnknownResult));
			Assert.That(async () => await watch.Task.WaitAsync(Limit), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.CommitUnknownResult));
		}

		[Test]
		public async Task Test_Store_Disposed_By_A_Decoder([Values] Kind kind)
		{
			var store = Create(kind);
			var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			using var tr = db.BeginTransaction(this.Cancellation);
			_ = await tr.GetAsync(Key("a"));
			Exception? seen = null;
			try
			{
				_ = await tr.GetAsync(Key("a"), (value, found) =>
				{
					store.Dispose();
					return found;
				});
			}
			catch (Exception e)
			{
				seen = e;
			}
			Log($"error seen by the read: {seen?.GetType().Name}: {seen?.Message}");
			Log($"IsClosed={store.IsClosed}, IsClosing={GetPrivate<bool>(store, "IsClosing")}");

			// whatever the read reports, the store must end in one of two states: open and usable, or closed
			if (!store.IsClosed)
			{
				using var other = db.BeginTransaction(this.Cancellation);
				Assert.That(async () => await other.GetAsync(Key("a")), Throws.Nothing, "the store is not closed, it must still work");
			}
			store.Dispose();
		}

		[Test]
		public void Test_Database_Option_That_The_Api_Version_Does_Not_Have([Values] Kind kind)
		{
			using var store = Create(kind, apiVersion: 710);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);

			// either the option is refused here...
			try
			{
				db.SetOption(FdbDatabaseOption.TransactionAutomaticIdempotency);
			}
			catch (Exception e)
			{
				Log($"refused: {e.GetType().Name}");
				return;
			}
			// ... or the database keeps working
			Assert.That(() => { using var tr = db.BeginTransaction(this.Cancellation); }, Throws.Nothing, "the database accepted the option, and cannot begin a transaction anymore");
		}

		[Test]
		public async Task Test_Provider_Applies_The_Default_Retry_Limit([Values] Kind kind)
		{
			IFdbDatabaseProvider provider;
			if (kind == Kind.FakeDb)
			{
				var options = new FakeDbProviderOptions { ApiVersion = 710 };
				options.ConnectionOptions.DefaultRetryLimit = 2;
				options.ConnectionOptions.DefaultTimeout = TimeSpan.FromSeconds(30);
				provider = FakeDbProvider.Create(options);
			}
			else
			{
				var options = new FdbLiteProviderOptions { ApiVersion = 710 };
				options.ConnectionOptions.DefaultRetryLimit = 2;
				options.ConnectionOptions.DefaultTimeout = TimeSpan.FromSeconds(30);
				provider = FdbLiteProvider.Create(options);
			}
			using (provider)
			{
				provider.Start();
				var db = await provider.GetDatabase(this.Cancellation);
				using var tr = db.BeginTransaction(this.Cancellation);
				await tr.OnErrorAsync(FdbError.NotCommitted);
				await tr.OnErrorAsync(FdbError.NotCommitted);
				Assert.That(async () => await tr.OnErrorAsync(FdbError.NotCommitted), Throws.InstanceOf<FdbException>(), "the third retry is above the default retry limit of the connection options");
			}
		}

		[Test]
		public async Task Test_Memory_Of_Overwrites([Values] Kind kind)
		{
			var clock = new FakeTimeProvider();
			using var store = Create(kind, clock);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);

			long after1000 = 0;
			for (int i = 0; i < 20_000; i++)
			{
				using (var tr = db.BeginTransaction(this.Cancellation))
				{
					tr.Set(Key("k" + (i % 10)), Slice.FromFixed32BE(i) + Slice.Repeat((byte) 'x', 996));
					await tr.CommitAsync();
				}
				clock.Advance(TimeSpan.FromSeconds(1));
				if (i == 999) after1000 = store.CurrentSnapshotUnsafe.Arena.Allocated;
			}
			long atEnd = store.CurrentSnapshotUnsafe.Arena.Allocated;
			Log($"{kind}: arena after 1,000 commits: {after1000:N0} bytes, after 20,000 commits: {atEnd:N0} bytes, for 10 keys of 1,000 bytes");
			Assert.That(atEnd, Is.LessThan(Math.Max(after1000 * 4, 4_000_000)), "10 keys are overwritten: the memory of the store must stay bounded");
		}

		[Test]
		public async Task Test_Value_Read_Before_The_Dispose_Of_The_Store([Values] Kind kind)
		{
			var store = Create(kind);
			var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			var expected = Slice.Repeat((byte) 'v', 3000);
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				tr.Set(Key("a"), expected);
				await tr.CommitAsync();
			}
			Slice value;
			Slice key;
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				value = await tr.GetAsync(Key("a"));
				key = await tr.GetKeyAsync(KeySelector.FirstGreaterOrEqual(Key("a")));
			}
			Assert.That(value, Is.EqualTo(expected));
			db.Dispose();
			store.Dispose();

			// other code of the process uses the shared pool of buffers
			var rented = new List<byte[]>();
			foreach (int size in (int[]) [ 128 * 1024, 512 * 1024, 128 * 1024, 512 * 1024 ])
			{
				var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
				buffer.AsSpan().Fill((byte) '#');
				rented.Add(buffer);
			}
			try
			{
				Assert.That(key, Is.EqualTo(Key("a")), "a key returned by a read must stay valid after the Dispose of the store");
				Assert.That(value, Is.EqualTo(expected), "a value returned by a read must stay valid after the Dispose of the store");
			}
			finally
			{
				foreach (var buffer in rented) System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
			}
		}

		[Test]
		public async Task Test_Results_Read_Before_The_Dispose_Of_The_Transaction([Values] Kind kind)
		{
			using var store = Create(kind);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			var expected = Slice.Repeat((byte) 'v', 3000);
			Slice value, key;
			List<KeyValuePair<Slice, Slice>> range;
			Slice[] values;
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				for (int i = 0; i < 5; i++) tr.Set(Key("own" + i), expected);
				value = await tr.GetAsync(Key("own1"));
				key = await tr.GetKeyAsync(KeySelector.FirstGreaterOrEqual(Key("own")));
				range = await tr.GetRange(Key("own"), Key("owo")).ToListAsync();
				values = await tr.GetValuesAsync([ Key("own0"), Key("own4") ]);
			}
			// the next transactions take the buffers of the first one
			for (int n = 0; n < 4; n++)
			{
				using var tr = db.BeginTransaction(this.Cancellation);
				for (int i = 0; i < 40; i++) tr.Set(Slice.Repeat((byte) '#', 100), Slice.Repeat((byte) '#', 5000));
			}
			Assert.That(value, Is.EqualTo(expected), "get");
			Assert.That(key, Is.EqualTo(Key("own0")), "get key");
			Assert.That(values[0], Is.EqualTo(expected), "get values");
			Assert.That(range, Has.Count.EqualTo(5));
			foreach (var kv in range)
			{
				Assert.That(kv.Key.StartsWith(Key("own")), Is.True, "key of a range");
				Assert.That(kv.Value, Is.EqualTo(expected), "value of a range");
			}
		}

		[Test]
		public async Task Test_Errors_In_Decoders_And_Visitors([Values] Kind kind)
		{
			using var store = Create(kind);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);
			await Write(db, "b", 2, this.Cancellation);

			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				Assert.That(async () => await tr.GetAsync<int>(Key("a"), (_, _) => throw new FormatException("decoder")), Throws.InstanceOf<FormatException>());
				Assert.That(async () => await tr.VisitRangeAsync(Key("a"), Key("z"), 0, (_, _, _) => throw new FormatException("visitor")), Throws.InstanceOf<FormatException>());
				int visited = 0;
				try { await tr.VisitRangeAsync(Key("a"), Key("z"), 0, (_, _, _) => { visited++; tr.Cancel(); }); }
				catch (Exception e) when (e is OperationCanceledException or FdbException) { }
				Assert.That(visited, Is.GreaterThan(0));
				tr.Reset();
				Assert.That(async () => await tr.GetAsync(Key("a"), (_, _) => { tr.Reset(); return 0; }), Throws.InstanceOf<InvalidOperationException>());
				// another thread can use the transaction: no lock stays
				var other = Task.Run(() => tr.GetAsync(Key("b")));
				Assert.That(await other.WaitAsync(Limit), Is.EqualTo(Val(2)));
				tr.Set(Key("c"), Val(3));
				await tr.CommitAsync();
			}
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				int seen = await tr.GetAsync(Key("a"), (value, _) =>
				{
					tr.Dispose();
					// the value must stay readable until the decoder returns
					return BinaryPrimitives.ReadInt32BigEndian(value);
				});
				Assert.That(seen, Is.EqualTo(1));
			}
			await Task.Delay(100); // the release of a transaction disposed by its decoder runs on the thread pool
			Assert.That(PinCount(store), Is.Zero);
			Assert.That(StartedCount(store), Is.Zero);
		}

		[Test]
		public async Task Test_Watch_Limit_Of_Each_Database([Values] Kind kind)
		{
			using var store = Create(kind);
			using var db1 = store.OpenDatabase(FdbPath.Root, readOnly: false, ownsStore: false);
			using var db2 = store.OpenDatabase(FdbPath.Root, readOnly: false, ownsStore: false);
			db1.Options.WithMaxWatches(2);
			await Write(db1, "a", 1, this.Cancellation);

			using var cts = new CancellationTokenSource();
			var watches = new List<FdbWatch>();
			using (var tr = db1.BeginTransaction(this.Cancellation))
			{
				for (int i = 0; i < 3; i++) watches.Add(tr.Watch(Key("a"), cts.Token));
				await tr.CommitAsync();
			}
			Assert.That(watches[0].IsAlive && watches[1].IsAlive, Is.True);
			Assert.That(async () => await watches[2].Task.WaitAsync(Limit), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.TooManyWatches));

			// the other database has its own limit
			using (var tr = db2.BeginTransaction(this.Cancellation))
			{
				for (int i = 0; i < 5; i++) watches.Add(tr.Watch(Key("a"), cts.Token));
				await tr.CommitAsync();
			}
			Assert.That(watches.Count(w => w.IsAlive), Is.EqualTo(7));

			// a watch of a transaction that is reset, or that fails, leaves the count
			watches[0].Dispose();
			using (var tr = db1.BeginTransaction(this.Cancellation))
			{
				var w = tr.Watch(Key("a"), cts.Token);
				tr.Reset();
				Assert.That(w.Task.IsCompleted, Is.True, "reset");
				w = tr.Watch(Key("a"), cts.Token);
				_ = await tr.GetAsync(Key("a"));
				await Write(db2, "a", 2, this.Cancellation);
				tr.Set(Key("b"), Val(1));
				Assert.That(async () => await tr.CommitAsync(), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.NotCommitted));
				Assert.That(async () => await w.Task.WaitAsync(Limit), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.NotCommitted), "the watch of a failed commit fails with the error of the commit");
			}
			await Task.Delay(200);
			// the write of "a" fired every armed watch
			Assert.That(watches.Count(w => w.IsAlive), Is.Zero);
			Assert.That(GetPrivate<int>(store, "m_watchCount"), Is.Zero);
			using (var tr = db1.BeginTransaction(this.Cancellation))
			{
				var w1 = tr.Watch(Key("a"), cts.Token);
				var w2 = tr.Watch(Key("a"), cts.Token);
				Assert.That(w1.IsAlive && w2.IsAlive, Is.True, "the count of the database is back to zero");
			}
			cts.Cancel();
			Assert.That(GetPrivate<int>(store, "m_watchCount"), Is.Zero);
		}

		[Test]
		public async Task Test_Watch_Value_That_Changes_And_Changes_Back([Values] Kind kind)
		{
			using var store = Create(kind);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			FdbWatch w1, w2;
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				w1 = tr.Watch(Key("a"), CancellationToken.None);
				await tr.CommitAsync();
			}
			// one transaction changes the value and puts it back: nothing changed
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				tr.Set(Key("a"), Val(2));
				tr.Set(Key("a"), Val(1));
				await tr.CommitAsync();
			}
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				tr.ClearRange(Key("a"), Key("b"));
				tr.Set(Key("a"), Val(1));
				await tr.CommitAsync();
			}
			await Task.Delay(100);
			Assert.That(w1.IsAlive, Is.True, "same value after the commit");
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				w2 = tr.Watch(Key("a"), CancellationToken.None);
				await tr.CommitAsync();
			}
			// two commits: the watch fires at the first one
			await Write(db, "a", 2, this.Cancellation);
			await Write(db, "a", 1, this.Cancellation);
			Assert.That(await w1.Task.WaitAsync(Limit), Is.EqualTo(Key("a")));
			Assert.That(await w2.Task.WaitAsync(Limit), Is.EqualTo(Key("a")));
			Assert.That(store.ActiveWatches, Is.Empty);
		}

		[Test]
		public async Task Test_VersionStamp_After_Failure_And_Reset([Values] Kind kind)
		{
			using var store = Create(kind);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			using var tr = db.BeginTransaction(this.Cancellation);
			// failed commit
			_ = await tr.GetAsync(Key("a"));
			tr.Atomic(StampedKey("q/", 1), Val(1), FdbMutationType.VersionStampedKey);
			var failed = tr.GetVersionStampAsync();
			await Write(db, "a", 2, this.Cancellation);
			Assert.That(async () => await tr.CommitAsync(), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.NotCommitted));
			Assert.That(async () => await failed.WaitAsync(Limit), Throws.InstanceOf<FdbException>());

			// retry: two stamped keys and one stamped value in one commit
			await tr.OnErrorAsync(FdbError.NotCommitted);
			tr.Atomic(StampedKey("q/", 1), Val(1), FdbMutationType.VersionStampedKey);
			tr.Atomic(StampedKey("q/", 2), Val(2), FdbMutationType.VersionStampedKey);
			tr.Atomic(Key("v"), Slice.Repeat(0xFF, 10) + Slice.FromFixed32(0), FdbMutationType.VersionStampedValue);
			var stampTask = tr.GetVersionStampAsync();
			Assert.That(stampTask, Is.Not.SameAs(failed));
			await tr.CommitAsync();
			var stamp = await stampTask.WaitAsync(Limit);
			Assert.That(stamp.TransactionVersion, Is.EqualTo((ulong) tr.GetCommittedVersion()));

			using (var check = db.BeginTransaction(this.Cancellation))
			{
				var items = await check.GetRange(Key("q/"), Key("q0")).ToListAsync();
				Assert.That(items, Has.Count.EqualTo(2));
				Assert.That(items[0].Key, Is.EqualTo(Key("q/") + stamp.ToSlice() + Slice.FromFixedU16BE(1)));
				Assert.That(items[1].Key, Is.EqualTo(Key("q/") + stamp.ToSlice() + Slice.FromFixedU16BE(2)));
				Assert.That(await check.GetAsync(Key("v")), Is.EqualTo(stamp.ToSlice()));
			}

			// reset: the task of the old attempt ends, and a read-only commit has no stamp
			tr.Reset();
			var canceled = tr.GetVersionStampAsync();
			tr.Reset();
			Assert.That(async () => await canceled.WaitAsync(Limit), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.BrokenPromise));
			_ = await tr.GetAsync(Key("a"));
			var none = tr.GetVersionStampAsync();
			await tr.CommitAsync();
			Assert.That(async () => await none.WaitAsync(Limit), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.NoCommitVersion));
		}

		[Test]
		public async Task Test_Timeout_Retry_Limit_And_Size_Limit([Values] Kind kind)
		{
			var clock = new FakeTimeProvider();
			using var store = Create(kind, clock);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await Write(db, "a", 1, this.Cancellation);

			using var tr = db.BeginTransaction(this.Cancellation);
			tr.Options.SetOption(FdbTransactionOption.RetryLimit, 1);
			tr.Options.SetOption(FdbTransactionOption.RetryLimit, 2); // set twice: the last value counts
			tr.Options.SetOption(FdbTransactionOption.SizeLimit, 500);
			tr.Set(Key("big"), Slice.Repeat((byte) 'x', 1000));
			Assert.That(async () => await tr.CommitAsync(), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.TransactionTooLarge));

			// the size limit does not stay after OnError, the retry limit stays
			await tr.OnErrorAsync(FdbError.NotCommitted);
			tr.Set(Key("big"), Slice.Repeat((byte) 'x', 1000));
			await tr.CommitAsync();
			await tr.OnErrorAsync(FdbError.NotCommitted);
			Assert.That(async () => await tr.OnErrorAsync(FdbError.NotCommitted), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.NotCommitted), "retry limit of the transaction");

			// reset: the limits of the database come back
			db.Options.WithDefaultTimeout(TimeSpan.FromSeconds(2));
			db.Options.WithDefaultRetryLimit(5);
			tr.Reset();
			for (int i = 0; i < 5; i++) await tr.OnErrorAsync(FdbError.NotCommitted);
			Assert.That(async () => await tr.OnErrorAsync(FdbError.NotCommitted), Throws.InstanceOf<FdbException>(), "retry limit of the database");

			// the timeout starts at the reset, and a retry does not start it again
			tr.Reset();
			clock.Advance(TimeSpan.FromSeconds(1.5));
			_ = await tr.GetAsync(Key("a"));
			await tr.OnErrorAsync(FdbError.NotCommitted);
			clock.Advance(TimeSpan.FromSeconds(1));
			Assert.That(async () => await tr.GetAsync(Key("a")), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.TransactionTimedOut));
			Assert.That(async () => await tr.OnErrorAsync(FdbError.NotCommitted), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.TransactionTimedOut));
			tr.Reset();
			Assert.That(await tr.GetAsync(Key("a")), Is.EqualTo(Val(1)));
		}

		private static bool IsExpected(Exception e) => e is FdbException or OperationCanceledException or ObjectDisposedException or InvalidOperationException { Message: "A transaction cannot be reset by the decoder of one of its reads" };

		/// <summary>Runs one body per thread, and fails if a thread does not end in time or throws</summary>
		private void RunThreads(int count, TimeSpan duration, Action<int, Random, Func<bool>> body, Action? meanwhile = null, int seed = 1)
		{
			var errors = new List<string>();
			var threads = new List<Thread>();
			var sw = System.Diagnostics.Stopwatch.StartNew();
			bool Running() => sw.Elapsed < duration;
			for (int i = 0; i < count; i++)
			{
				int id = i;
				var t = new Thread(() =>
				{
					try { body(id, new Random(seed * 1000 + id), Running); }
					catch (Exception e) { lock (errors) { errors.Add($"thread {id}: {e}"); } }
				}) { IsBackground = true, Name = "rev-" + id };
				threads.Add(t);
				t.Start();
			}
			meanwhile?.Invoke();
			foreach (var t in threads)
			{
				if (!t.Join(duration + Limit))
				{
					lock (errors) { errors.Add($"{t.Name} did not end {Limit.TotalSeconds:N0} s after the end of the run: deadlock or a wait without end"); }
				}
			}
			lock (errors)
			{
				foreach (var e in errors.Take(3)) Log(e);
				Assert.That(errors, Is.Empty);
			}
		}

		private static T Wait<T>(Task<T> task)
		{
			if (!task.IsCompleted && !((IAsyncResult) task).AsyncWaitHandle.WaitOne(Limit)) throw new TimeoutException("a task of the emulator did not end");
			return task.GetAwaiter().GetResult();
		}

		private static void Wait(Task task)
		{
			if (!task.IsCompleted && !((IAsyncResult) task).AsyncWaitHandle.WaitOne(Limit)) throw new TimeoutException("a task of the emulator did not end");
			task.GetAwaiter().GetResult();
		}

		/// <summary>Value of a key in the stress tests: the key name, then a counter. A read that returns other bytes saw memory of another owner.</summary>
		private static Slice Payload(string key, int n) => Key(key) + Slice.FromByte((byte) ':') + Slice.FromFixed32BE(n) + Slice.Repeat((byte) 'p', 200);

		private static bool IsPayloadOf(ReadOnlySpan<byte> value, string key)
		{
			var k = Key(key);
			if (value.Length != k.Count + 5 + 200 || !value.StartsWith(k.Span) || value[k.Count] != ':') return false;
			return value[(k.Count + 5)..].IndexOfAnyExcept((byte) 'p') < 0;
		}

		[Test]
		public void Test_Expiry_Of_Old_Transactions([Values] Kind kind, [Values(1, 2, 3)] int seed)
		{
			using var store = Create(kind);
			store.MaximumTransactionAge = TimeSpan.FromMilliseconds(15);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			const int KEYS = 40;
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				for (int i = 0; i < KEYS; i++) tr.Set(Key("k" + i), Payload("k" + i, 0));
				Wait(tr.CommitAsync());
			}

			var leaked = new List<IFdbTransaction>();
			long commits = 0, tooOld = 0, conflicts = 0, badValues = 0;
			RunThreads(8, TimeSpan.FromSeconds(1), (id, rnd, running) =>
			{
				while (running())
				{
					var tr = db.BeginTransaction(this.Cancellation);
					bool keep = false;
					try
					{
						int n = rnd.Next(1, 5);
						for (int i = 0; i < n; i++)
						{
							string key = "k" + rnd.Next(KEYS);
							switch (rnd.Next(5))
							{
								case 0:
								{ // a slow decoder: commits of other threads expire this transaction while it reads the page
									bool ok = Wait(tr.GetAsync(Key(key), (value, found) =>
									{
										Thread.Sleep(rnd.Next(0, 25));
										return !found || IsPayloadOf(value, key);
									}));
									if (!ok) Interlocked.Increment(ref badValues);
									break;
								}
								case 1:
								{
									var items = Wait(tr.GetRange(Key("k"), Key("l")).ToListAsync());
									foreach (var kv in items)
									{
										if (!IsPayloadOf(kv.Value.Span, kv.Key.ToStringAscii()!)) Interlocked.Increment(ref badValues);
									}
									break;
								}
								case 2:
								{
									Thread.Sleep(rnd.Next(0, 30));
									break;
								}
								default:
								{
									tr.Set(Key(key), Payload(key, rnd.Next()));
									break;
								}
							}
						}
						if (rnd.Next(20) == 0)
						{ // forgotten: never committed, never disposed
							keep = true;
							lock (leaked) { leaked.Add(tr); }
							continue;
						}
						Wait(tr.CommitAsync());
						Interlocked.Increment(ref commits);
					}
					catch (FdbException e) when (e.Code == FdbError.TransactionTooOld) { Interlocked.Increment(ref tooOld); }
					catch (FdbException e) when (e.Code == FdbError.NotCommitted) { Interlocked.Increment(ref conflicts); }
					finally
					{
						if (!keep) tr.Dispose();
					}
				}
			}, seed: seed);

			Log($"{kind}: {commits:N0} commits, {tooOld:N0} too old, {conflicts:N0} conflicts, {leaked.Count:N0} forgotten transactions");
			Assert.That(badValues, Is.Zero, "a read returned bytes that are not the value of its key");
			Assert.That(tooOld, Is.GreaterThan(0), "the test must see expired transactions");

			// the forgotten transactions are all too old now: one commit takes back their pages
			Thread.Sleep(50);
			Wait(Write(db, "k0", 1, this.Cancellation));
			Assert.That(StartedCount(store), Is.Zero, "transactions that are too old must leave the list of started transactions");
			Assert.That(PinCount(store), Is.Zero, "no pin must stay");
			if (store is FdbLiteStore lite) Assert.That(lite.Engine.CheckIntegrity(), Is.Empty);
			lock (leaked) { foreach (var tr in leaked) tr.Dispose(); }
			Assert.That(PinCount(store), Is.Zero);
		}

		[Test]
		public void Test_Parallel_Operations_On_One_Transaction([Values] Kind kind, [Values(1, 2, 3)] int seed)
		{
			using var store = Create(kind);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			const int KEYS = 30;
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				for (int i = 0; i < KEYS; i++) tr.Set(Key("k" + i), Payload("k" + i, 0));
				Wait(tr.CommitAsync());
			}

			// the handler is the unit under test: the client wrapper adds its own state checks
			IFdbTransaction current = db.BeginTransaction(this.Cancellation);
			var gate = new object();
			long ops = 0, ends = 0, badValues = 0;
			using var watchCancel = new CancellationTokenSource();
			RunThreads(6, TimeSpan.FromSeconds(1), (id, rnd, running) =>
			{
				while (running())
				{
					IFdbTransaction tr;
					lock (gate) { tr = current; }
					string key = "k" + rnd.Next(KEYS);
					try
					{
						if (id == 0)
						{ // this thread ends the transaction in every possible way, while the other threads use it
							Thread.Sleep(rnd.Next(0, 3));
							switch (rnd.Next(5))
							{
								case 0: tr.Cancel(); break;
								case 1: tr.Reset(); break;
								case 2: Wait(tr.CommitAsync()); break;
								case 3: tr.Dispose(); break;
								default: Wait(tr.OnErrorAsync(FdbError.NotCommitted)); break;
							}
							Interlocked.Increment(ref ends);
							if (rnd.Next(3) == 0)
							{
								var next = db.BeginTransaction(this.Cancellation);
								lock (gate) { current = next; }
								tr.Dispose();
							}
							continue;
						}
						switch (rnd.Next(8))
						{
							case 0:
							{
								var v = Wait(tr.GetAsync(Key(key)));
								if (!v.IsNull && !IsPayloadOf(v.Span, key)) Interlocked.Increment(ref badValues);
								break;
							}
							case 1:
							{
								bool ok = Wait(tr.GetAsync(Key(key), (value, found) =>
								{
									Thread.SpinWait(rnd.Next(2000));
									return !found || IsPayloadOf(value, key);
								}));
								if (!ok) Interlocked.Increment(ref badValues);
								break;
							}
							case 2:
							{
								var items = Wait(tr.GetRange(Key("k"), Key("l")).ToListAsync());
								foreach (var kv in items)
								{
									if (!IsPayloadOf(kv.Value.Span, kv.Key.ToStringAscii()!)) Interlocked.Increment(ref badValues);
								}
								break;
							}
							case 3: tr.Set(Key(key), Payload(key, rnd.Next())); break;
							case 4: tr.Clear(Key(key)); break;
							case 5: tr.ClearRange(Key("k1"), Key("k2")); tr.Set(Key(key), Payload(key, 1)); break;
							case 6: _ = tr.Watch(Key(key), watchCancel.Token); break;
							default: _ = Wait(tr.GetKeyAsync(KeySelector.FirstGreaterThan(Key(key)))); break;
						}
						Interlocked.Increment(ref ops);
					}
					catch (Exception e) when (IsExpected(e) || e is InvalidOperationException)
					{
					}
				}
			}, seed: seed);
			lock (gate) { current.Dispose(); }
			watchCancel.Cancel();

			Log($"{kind}: {ops:N0} operations, {ends:N0} ends of transaction");
			Assert.That(badValues, Is.Zero, "a read returned bytes that are not the value of its key");
			Assert.That(PinCount(store), Is.Zero, "no pin must stay");
			Assert.That(StartedCount(store), Is.Zero);
			Assert.That(GetPrivate<int>(store, "m_watchCount"), Is.Zero, "every watch ended, the count of the store must be zero");
			if (store is FdbLiteStore lite) Assert.That(lite.Engine.CheckIntegrity(), Is.Empty);
			// the store still works
			Wait(Write(db, "k0", 1, this.Cancellation));
		}

		[Test]
		public void Test_Watches([Values] Kind kind, [Values(1, 2, 3)] int seed)
		{
			using var store = Create(kind);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			db.Options.WithMaxWatches(1_000_000);
			const int KEYS = 64;
			var counters = new int[KEYS];
			var all = new List<(FdbWatch Watch, int Key, Slice Seen, CancellationTokenSource? Cts)>();
			long fired = 0, canceled = 0, writes = 0;

			RunThreads(8, TimeSpan.FromSeconds(1), (id, rnd, running) =>
			{
				while (running())
				{
					int k = rnd.Next(KEYS);
					try
					{
						if (id < 3)
						{ // writer: each value of a key is new, a key never goes back to an old value
							using var tr = db.BeginTransaction(this.Cancellation);
							int n = Interlocked.Increment(ref counters[k]);
							if (rnd.Next(4) == 0) tr.ClearRange(Key("w"), Key("x"));
							tr.Set(Key("w" + k), Val(n * 16 + id));
							Wait(tr.CommitAsync());
							Interlocked.Increment(ref writes);
							// slow writers: a key often stays as it is until the end of the run
							Thread.Sleep(rnd.Next(0, 3));
						}
						else
						{
							using var tr = db.BeginTransaction(this.Cancellation);
							var seen = Wait(tr.GetAsync(Key("w" + k)));
							// other transactions commit between the read version and the commit of the watch
							if (rnd.Next(2) == 0) Thread.Sleep(rnd.Next(0, 3));
							var cts = rnd.Next(3) == 0 ? new CancellationTokenSource() : null;
							var watch = tr.Watch(Key("w" + k), cts?.Token ?? CancellationToken.None);
							if (rnd.Next(5) == 0) tr.Set(Key("other" + id), Val(1));
							Wait(tr.CommitAsync());
							lock (all) { all.Add((watch, k, seen, cts)); }
							if (cts != null && rnd.Next(2) == 0) { cts.Cancel(); }
							if (rnd.Next(4) == 0) Thread.Sleep(1);
						}
					}
					catch (FdbException e) when (e.Code is FdbError.NotCommitted or FdbError.TransactionTooOld) { }
				}
			}, seed: seed);

			// final state of each key
			var final = new Slice[KEYS];
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				for (int k = 0; k < KEYS; k++) final[k] = Wait(tr.GetAsync(Key("w" + k)));
			}
			Thread.Sleep(200); // the continuations of the watches run on the thread pool

			int missed = 0, pending = 0;
			foreach (var (watch, k, seen, cts) in all)
			{
				if (watch.Task.IsCompletedSuccessfully) { fired++; continue; }
				if (watch.Task.IsCanceled) { canceled++; continue; }
				Assert.That(watch.Task.IsFaulted, Is.False, "no watch of a committed transaction must fail");
				pending++;
				if (!seen.Equals(final[k])) missed++;
			}
			Log($"{kind}: {writes:N0} writes, {all.Count:N0} watches, {fired:N0} fired, {canceled:N0} canceled, {pending:N0} pending, {missed:N0} missed");
			Assert.That(missed, Is.Zero, "a pending watch saw a value that is not the value of its key anymore");
			Assert.That(GetPrivate<int>(store, "m_watchCount"), Is.EqualTo(pending), "the store counts the pending watches");

			// the canceled watches leave the store after some commits
			for (int i = 0; i < 200; i++) Wait(Write(db, "z", i, this.Cancellation));
			int nodes = 0;
			foreach (var list in store.ActiveWatches.Values) nodes += list.Count;
			Log($"nodes in the store: {nodes:N0} for {pending:N0} pending watches");
			Assert.That(nodes, Is.LessThanOrEqualTo(pending + 64 + pending), "the canceled watches must leave the store");

			foreach (var (watch, _, _, cts) in all) { watch.Dispose(); cts?.Dispose(); }
			Assert.That(GetPrivate<int>(store, "m_watchCount"), Is.Zero);
		}

		[Test]
		public void Test_Dispose_Of_The_Store_In_Use([Values] Kind kind, [Values(1, 2, 3, 4, 5, 6)] int seed)
		{
			var store = Create(kind);
			var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			const int KEYS = 30;
			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				for (int i = 0; i < KEYS; i++) tr.Set(Key("k" + i), Payload("k" + i, 0));
				Wait(tr.CommitAsync());
			}
			long badValues = 0, ops = 0;
			var unexpected = new List<string>();
			using var watchCancel = new CancellationTokenSource();
			var watches = new List<FdbWatch>();

			RunThreads(8, TimeSpan.FromMilliseconds(600), (id, rnd, running) =>
			{
				while (running())
				{
					string key = "k" + rnd.Next(KEYS);
					IFdbTransaction? tr = null;
					try
					{
						tr = db.BeginTransaction(CancellationToken.None);
						for (int i = 0; i < 4; i++)
						{
							switch (rnd.Next(5))
							{
								case 0:
								{
									bool ok = Wait(tr.GetAsync(Key(key), (value, found) =>
									{
										Thread.SpinWait(rnd.Next(5000));
										return !found || IsPayloadOf(value, key);
									}));
									if (!ok) Interlocked.Increment(ref badValues);
									break;
								}
								case 1:
								{
									var items = Wait(tr.GetRange(Key("k"), Key("l")).ToListAsync());
									foreach (var kv in items)
									{
										if (!IsPayloadOf(kv.Value.Span, kv.Key.ToStringAscii()!)) Interlocked.Increment(ref badValues);
									}
									break;
								}
								case 2:
								{
									var w = tr.Watch(Key(key), watchCancel.Token);
									lock (watches) { watches.Add(w); }
									break;
								}
								default: tr.Set(Key(key), Payload(key, rnd.Next())); break;
							}
							Interlocked.Increment(ref ops);
						}
						Wait(tr.CommitAsync());
					}
					catch (Exception e) when (IsExpected(e)) { }
					catch (Exception e) when (e is not TimeoutException)
					{
						lock (unexpected) { unexpected.Add($"{e.GetType().Name}: {e.Message}"); }
					}
					finally
					{
						try { tr?.Dispose(); } catch (Exception e) { lock (unexpected) { unexpected.Add($"in Dispose: {e.GetType().Name}: {e.Message}"); } }
					}
				}
			},
			meanwhile: () =>
			{
				Thread.Sleep(100 + seed * 20);
				var t = Task.Run(() => store.Dispose());
				Assert.That(t.Wait(Limit), Is.True, "the Dispose of the store did not end");
				t.GetAwaiter().GetResult();
			}, seed: seed);

			Log($"{kind}: {ops:N0} operations; unexpected errors: {unexpected.Count}");
			foreach (var g in unexpected.GroupBy(x => x).Take(5)) Log($"  {g.Count()} x {g.Key}");
			Assert.That(badValues, Is.Zero, "a read returned bytes that are not the value of its key");
			Assert.That(unexpected, Is.Empty, "errors that are not FdbException, ObjectDisposedException or a cancellation");
			int alive;
			lock (watches) { alive = watches.Count(w => w.IsAlive); }
			Log($"watches still pending after the Dispose of the store: {alive} of {watches.Count}");
			watchCancel.Cancel();
			db.Dispose();
		}

	}

}
