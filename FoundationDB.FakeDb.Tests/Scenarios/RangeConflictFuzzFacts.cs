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

namespace FoundationDB.Client.Tests
{
	using FoundationDB.FakeDb;
	using FoundationDB.Testing;

	/// <summary>Compares the result and the read conflict of random range reads between a real cluster and FakeDb.</summary>
	/// <remarks>Each read uses two random selectors, a random limit and a random direction. The test writes one key at a time, at every position around the range, to see which writes make the commit of the reader fail.</remarks>
	[TestFixture, Explicit("Requires a local Docker daemon"), Category("RealCluster")]
	public class RangeConflictFuzzFacts : FdbTest
	{

		private static readonly string[] Present = [ "!0", "!1", "!2", "!3", "!4", "!5", "b", "d", "f", "h", "j", "l", "~0", "~1", "~2", "~3", "~4", "~5" ];

		private static readonly string[] Written = [ "!3", "!4", "!5", "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "~0", "~1", "~2" ];

		private static readonly string[] Pivots = [ "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l" ];

		/// <summary>Writes that the reader does before its read</summary>
		public enum OwnWrites { None, Outside, Inside, RywDisabled }

		private sealed record Read(KeySelector Begin, KeySelector End, int? Limit, bool Reversed, Action<IFdbTransaction, Slice> Prepare, string Description);

		private static Read CreateRead(Random rnd, OwnWrites mode)
		{
			KeySelector Selector() => new(Slice.FromStringAscii(Pivots[rnd.Next(Pivots.Length)]), rnd.Next(2) == 0, rnd.Next(-2, 5));
			var begin = Selector();
			var end = Selector();
			int? limit = rnd.Next(2) == 0 ? rnd.Next(1, 4) : null;
			bool reversed = rnd.Next(2) == 0;

			var ops = new List<(int Kind, Slice Key, Slice Other)>();
			if (mode == OwnWrites.Inside)
			{
				for (int i = rnd.Next(1, 5); i > 0; i--)
				{
					int a = rnd.Next(3, Written.Length - 3);
					ops.Add((rnd.Next(5), Slice.FromStringAscii(Written[a]), Slice.FromStringAscii(Written[rnd.Next(a, Written.Length - 2)])));
				}
			}

			return new(begin, end, limit, reversed, (tr, prefix) =>
			{
				if (mode == OwnWrites.RywDisabled) tr.Options.WithReadYourWritesDisable();
				if (mode == OwnWrites.Outside) tr.Set(prefix + Slice.FromStringAscii("~~"), Slice.FromStringAscii("x"));
				foreach (var (kind, key, other) in ops)
				{
					switch (kind)
					{
						case 0: case 1: tr.Set(prefix + key, Slice.FromStringAscii("own")); break;
						case 2: tr.Clear(prefix + key); break;
						case 3: tr.ClearRange(prefix + key, prefix + other); break;
						default: tr.Atomic(prefix + key, Slice.FromFixed32(1), FdbMutationType.Add); break;
					}
				}
			}, $"{begin} to {end}, limit {limit}, reversed {reversed}, own [{string.Join(", ", ops)}]");
		}

		private async Task<(string[] Items, bool HasMore, string[] Conflicts)> Run(IFdbDatabase db, Slice root, Read read)
		{
			// one copy of the keys per written key, so that one read can be tested against all the writes at once
			var outcomes = await Task.WhenAll(Written.Select(async (key, i) =>
			{
				var prefix = root + Slice.FromStringAscii($"{i:D2}/");
				using var tr = db.BeginTransaction(this.Cancellation);
				read.Prepare(tr, prefix);
				var chunk = await tr.GetRangeAsync(
					new KeySelector(prefix + read.Begin.Key, read.Begin.OrEqual, read.Begin.Offset),
					new KeySelector(prefix + read.End.Key, read.End.OrEqual, read.End.Offset),
					new FdbRangeOptions { Limit = read.Limit, IsReversed = read.Reversed, Streaming = FdbStreamingMode.WantAll },
					iteration: 1
				);
				var items = chunk.Items.ToArray().Select(kv => $"{kv.Key.Substring(prefix.Count)}={kv.Value}").ToArray();
				tr.Set(root + Slice.FromStringAscii($"~~{i}"), Slice.FromStringAscii("x"));

				await db.WriteAsync(t => t.Set(prefix + Slice.FromStringAscii(key), Slice.FromStringAscii("new")), this.Cancellation);
				bool conflict = false;
				try
				{
					await tr.CommitAsync();
				}
				catch (FdbException e) when (e.Code == FdbError.NotCommitted)
				{
					conflict = true;
				}
				await Seed(db, root, i);
				return (Key: key, Items: items, chunk.HasMore, Conflict: conflict);
			}));
			return (outcomes[0].Items, outcomes[0].HasMore, outcomes.Where(x => x.Conflict).Select(x => x.Key).ToArray());
		}

		private Task Seed(IFdbDatabase db, Slice root, int copy) => db.WriteAsync(tr =>
		{
			var prefix = root + Slice.FromStringAscii($"{copy:D2}/");
			tr.ClearRange(prefix, FdbKey.Increment(prefix));
			foreach (var key in Present) tr.Set(prefix + Slice.FromStringAscii(key), Slice.FromStringAscii("old!"));
		}, this.Cancellation);

		private async Task<Slice> SeedAll(IFdbDatabase db)
		{
			await CleanLocation(db);
			var root = await db.ReadAsync(async tr => (await db.Root.Resolve(tr)).GetPrefix(), this.Cancellation);
			for (int i = 0; i < Written.Length; i++) await Seed(db, root, i);
			return root;
		}

		/// <summary>Tests if the two reads have the same result and the same conflicts</summary>
		/// <remarks>
		/// <para>Two differences are allowed. Both need a transaction that wrote inside the range, and in both the conflicts of FakeDb include the ones of the real client.</para>
		/// <para>The real client can end a page before its limit, next to a range that the transaction cleared. FakeDb returns the whole range in one page, which starts with the page of the real client.</para>
		/// <para>The real client can resolve both selectors from the writes of the transaction alone, and find that the range is empty. It then records no conflict. FakeDb records the range between the two selectors.</para>
		/// </remarks>
		private static bool IsSame(int? limit, (string[] Items, bool HasMore, string[] Conflicts) real, (string[] Items, bool HasMore, string[] Conflicts) fake, ref int shorter, ref int wider)
		{
			if (real.HasMore && real.Items.Length != limit)
			{
				++shorter;
				return fake.Items.Take(real.Items.Length).SequenceEqual(real.Items) && !real.Conflicts.Except(fake.Conflicts).Any();
			}
			if (real.Items.Length == 0 && fake.Items.Length == 0 && real.Conflicts.Length == 0 && fake.Conflicts.Length != 0)
			{
				++wider;
				return real.HasMore == fake.HasMore;
			}
			return real.HasMore == fake.HasMore && real.Items.SequenceEqual(fake.Items) && real.Conflicts.SequenceEqual(fake.Conflicts);
		}

		[Test]
		public async Task Compare([Values] OwnWrites mode, [Values(1, 2)] int seed)
		{
			const int COUNT = 2_000;

			using var real = await OpenTestPartitionAsync($"ranges_{mode}_{seed}");
			var realRoot = await SeedAll(real);
			using IFdbDatabase fake = new FakeDbStore().OpenDatabase(GetTestPartitionPath($"ranges_{mode}_{seed}"), readOnly: false);
			var fakeRoot = await SeedAll(fake);

			var rnd = new Random(seed);
			int differences = 0, shorter = 0, wider = 0;
			for (int i = 0; i < COUNT; i++)
			{
				var read = CreateRead(rnd, mode);
				var expected = await Run(real, realRoot, read);
				var actual = await Run(fake, fakeRoot, read);
				if (!IsSame(read.Limit, expected, actual, ref shorter, ref wider))
				{
					++differences;
					if (differences <= 20) Log($"{read.Description}\n  real:   {Describe(expected)}\n  fakedb: {Describe(actual)}");
				}
			}
			Log($"{COUNT:N0} range reads, {shorter:N0} shorter pages and {wider:N0} empty reads without a conflict on the real cluster, {differences:N0} differences");
			Assert.That(differences, Is.Zero, $"out of {COUNT} range reads");
			if (mode != OwnWrites.Inside) Assert.That((shorter, wider), Is.EqualTo((0, 0)), "only allowed when the transaction wrote inside the range");

			static string Describe((string[] Items, bool HasMore, string[] Conflicts) x) => $"[{string.Join(",", x.Items)}{(x.HasMore ? "+" : "")}] conflicts [{string.Join(" ", x.Conflicts)}]";
		}

	}

}
