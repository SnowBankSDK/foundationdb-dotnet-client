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

namespace FoundationDB.Testing.Tests
{
	using System.Collections.Generic;
	using System.Linq;
	using FoundationDB.Client;
	using FoundationDB.FakeDb;
	using Microsoft.Extensions.Time.Testing;

	/// <summary>Data-correctness guard for the bulk operations after their timers moved from <see cref="System.Diagnostics.Stopwatch"/>
	/// to the database <see cref="System.TimeProvider"/>. The repository's own <c>DatabaseBulkFacts</c> is currently disabled, so
	/// these FakeDb-backed roundtrips are the active guard for the write cadence and the batched-read context.</summary>
	[TestFixture]
	[Category("FakeDb-Client")]
	public class FakeDbBulkFacts : FakeDbTest
	{

		[Test]
		public async Task Test_Bulk_WriteAsync_Roundtrips_All_Items()
		{
			var store = new FakeDbStore();
			using var db = store.OpenDatabase(null, readOnly: false);

			var data = new List<KeyValuePair<Slice, Slice>>();
			for (int i = 0; i < 500; i++)
			{
				data.Add(new(Key("w" + i.ToString("D4")), Value(i.ToString())));
			}

			long written = await Fdb.Bulk.WriteAsync(db, data, this.Cancellation);
			Assert.That(written, Is.EqualTo(500), "the bulk write must report every item");

			for (int i = 0; i < 500; i++)
			{
				var v = await db.ReadAsync(tr => tr.GetAsync(Key("w" + i.ToString("D4"))), this.Cancellation);
				Assert.That(v.ToStringUtf8(), Is.EqualTo(i.ToString()), $"item {i} must round-trip through the bulk write");
			}
		}

		[Test]
		public async Task Test_Bulk_InsertAsync_Roundtrips_All_Items()
		{
			var store = new FakeDbStore();
			using var db = store.OpenDatabase(null, readOnly: false);

			var source = Enumerable.Range(0, 500).ToList();
			long inserted = await Fdb.Bulk.InsertAsync(db, source, (i, tr) => tr.Set(Key("i" + i.ToString("D4")), Value(i.ToString())), this.Cancellation);
			Assert.That(inserted, Is.EqualTo(500), "the bulk insert must report every item");

			var check = await db.ReadAsync(tr => tr.GetAsync(Key("i0042")), this.Cancellation);
			Assert.That(check.ToStringUtf8(), Is.EqualTo("42"), "a sampled item must round-trip through the bulk insert");
		}

		[Test]
		public async Task Test_Bulk_ForEachAsync_Visits_Every_Item()
		{
			// exercises the batched-read path and BatchOperationContext (whose generation/total timers moved to db.Time)
			var store = new FakeDbStore();
			using var db = store.OpenDatabase(null, readOnly: false);

			var data = Enumerable.Range(0, 300).Select(i => new KeyValuePair<Slice, Slice>(Key("r" + i.ToString("D4")), Value(i.ToString()))).ToList();
			await Fdb.Bulk.WriteAsync(db, data, this.Cancellation);

			int seen = 0;
#pragma warning disable CS0618 // Fdb.Bulk.ForEachAsync is marked experimental
			await Fdb.Bulk.ForEachAsync(
				db,
				Enumerable.Range(0, 300).ToList(),
				async (batch, ctx) =>
				{
					foreach (var i in batch)
					{
						var v = await ctx.Transaction.GetAsync(Key("r" + i.ToString("D4")));
						if (v.HasValue) seen++;
					}
				},
				this.Cancellation);
#pragma warning restore CS0618

			Assert.That(seen, Is.EqualTo(300), "the batched read must visit every item across its generations");
		}

		[Test]
		public async Task Test_Bulk_Read_Stops_When_The_Body_Throws()
		{
			var store = new FakeDbStore();
			using var db = store.OpenDatabase(null, readOnly: false);

			var source = Enumerable.Range(0, 300).ToList();

			// the body fails on its first batch, with an error that does not come from the database
			int runs = 0;
			void Fail(Fdb.Bulk.BatchOperationContext ctx)
			{
				// stop a loop that would repeat the same batch, so that the test ends
				if (++runs >= 20) ctx.Stop();
				throw new FormatException("Simulated bad record");
			}

			async Task Verify(string label, Func<Task> operation)
			{
				runs = 0;
				Assert.That(async () => await operation(), Throws.InstanceOf<FormatException>(), label);
				Assert.That(runs, Is.EqualTo(1), $"{label}: the body must run once");
				await Task.CompletedTask;
			}

#pragma warning disable CS0618 // Fdb.Bulk.ForEachAsync is marked experimental
			await Verify("ForEachAsync(async body)", () => Fdb.Bulk.ForEachAsync(
				db,
				source,
				async (_, ctx) => { await Task.Yield(); Fail(ctx); },
				this.Cancellation));

			await Verify("ForEachAsync(body)", () => Fdb.Bulk.ForEachAsync(
				db,
				source,
				(_, ctx) => Fail(ctx),
				this.Cancellation));

			bool cleaned = false;
			await Verify("ForEachAsync(async body with state)", () => Fdb.Bulk.ForEachAsync(
				db,
				source,
				() => 0L,
				async (_, ctx, sum) => { await Task.Yield(); Fail(ctx); return sum; },
				(_) => cleaned = true,
				this.Cancellation));
			Assert.That(cleaned, Is.True, "the local state must be cleaned up when the body throws");

			cleaned = false;
			await Verify("ForEachAsync(body with state)", () => Fdb.Bulk.ForEachAsync(
				db,
				source,
				() => 0L,
				(_, ctx, sum) => { Fail(ctx); return sum; },
				(_) => cleaned = true,
				this.Cancellation));
			Assert.That(cleaned, Is.True, "the local state must be cleaned up when the body throws");
#pragma warning restore CS0618

			await Verify("AggregateAsync(body)", () => Fdb.Bulk.AggregateAsync(
				db,
				source,
				() => 0L,
				async (_, ctx, sum) => { await Task.Yield(); Fail(ctx); return sum; },
				this.Cancellation));

			await Verify("AggregateAsync(body, transform)", () => Fdb.Bulk.AggregateAsync(
				db,
				source,
				() => 0L,
				async (_, ctx, sum) => { await Task.Yield(); Fail(ctx); return sum; },
				(sum) => sum.ToString(),
				this.Cancellation));
		}

		[Test]
		public async Task Test_Bulk_Read_Retries_When_The_Body_Throws_A_Retryable_Fdb_Error()
		{
			var store = new FakeDbStore();
			using var db = store.OpenDatabase(null, readOnly: false);

			var source = Enumerable.Range(0, 300).ToList();

			// the first run of the body fails with an error of the database, directly and then inside an AggregateException
			foreach (bool wrapped in (bool[]) [ false, true ])
			{
				int runs = 0;
				long total = await Fdb.Bulk.AggregateAsync(
					db,
					source,
					() => 0L,
					async (batch, _, sum) =>
					{
						await Task.Yield();
						if (++runs == 1)
						{
							var error = new FdbException(FdbError.TransactionTooOld);
							throw wrapped ? new AggregateException(error) : error;
						}
						return sum + batch.Sum();
					},
					this.Cancellation);

				Assert.That(total, Is.EqualTo(source.Sum()), $"wrapped={wrapped}: every item must be counted once");
				Assert.That(runs, Is.GreaterThan(1), $"wrapped={wrapped}: the failed batch must run again");
			}
		}

		[Test]
		public async Task Test_Bulk_Insert_Commit_Cadence_Fires_For_Every_Slow_Batch()
		{
			// The four-second "it's getting late, commit now" trigger must restart after each commit, so it
			// fires for every slow batch, not only the first. A source that advances virtual time by 2.5s per
			// item crosses the trigger about every other item. The old behavior used Stopwatch.Reset (stop,
			// never restart), so the trigger fired once and then a single final commit flushed the rest.
			var fake = new FakeTimeProvider();
			var store = new FakeDbStore(time: fake);
			using var db = store.OpenDatabase(null, readOnly: false);

			IEnumerable<int> Slow()
			{
				for (int i = 0; i < 8; i++)
				{
					fake.Advance(TimeSpan.FromSeconds(2.5));
					yield return i;
				}
			}

			// Count commit boundaries: after a commit the bulk loop resets the shared transaction, so the next
			// item's body sees Size == 0. The values are tiny and BatchCount is high, so neither the size nor
			// the count trigger can fire; only the time cadence commits.
			long boundaries = 0;
			bool wroteSinceReset = false;
			await Fdb.Bulk.InsertAsync(
				db,
				Slow(),
				(i, tr) =>
				{
					if (tr.Size == 0 && wroteSinceReset) boundaries++;
					tr.Set(Key("c" + i.ToString("D2")), Value(i.ToString()));
					wroteSinceReset = true;
				},
				new Fdb.Bulk.WriteOptions { BatchCount = 1000 },
				this.Cancellation);

			Assert.That(boundaries, Is.GreaterThanOrEqualTo(2), "the commit cadence must restart after each commit and fire for every slow batch, not only the first");

			for (int i = 0; i < 8; i++)
			{
				var v = await db.ReadAsync(tr => tr.GetAsync(Key("c" + i.ToString("D2"))), this.Cancellation);
				Assert.That(v.ToStringUtf8(), Is.EqualTo(i.ToString()), $"item {i} must round-trip through the bulk insert");
			}
		}

	}

}
