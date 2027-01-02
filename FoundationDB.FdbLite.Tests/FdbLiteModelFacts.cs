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
	using FoundationDB.FdbLite;
	using FoundationDB.Client;

	/// <summary>Random operations on a tree, on one transaction at a time, and on interleaved transactions, each checked against a sorted dictionary.</summary>
	/// <remarks>After a successful commit, the operations of an interleaved transaction run again on the state at the commit: each read must give the same result, or a conflict was missed.</remarks>
	[TestFixture]
	[Category("FdbLite")]
	public class FdbLiteModelFacts : SimpleTest
	{

		internal sealed class Cmp : IComparer<byte[]>
		{
			public static readonly Cmp Instance = new();
			public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y.AsSpan());
		}

		internal static string Hex(ReadOnlySpan<byte> key) => key.Length <= 24 ? Convert.ToHexString(key) + $"({key.Length}B)" : Convert.ToHexString(key[..12]) + ".." + Convert.ToHexString(key[^8..]) + $"({key.Length}B)";

		/// <summary>Key population made to give deep trees: long keys with long shared prefixes, chains of keys that are prefixes of each other, runs of 0xFF, the empty key, keys of the maximum length.</summary>
		internal static byte[][] MakeKeys(int count, int seed, int maxKeyLength, int longShare)
		{
			var rnd = new Random(seed * 31 + 7);
			var set = new SortedSet<byte[]>(Cmp.Instance);
			if (longShare < 0)
			{ // medium keys: wide internal pages, three levels with tens of thousands of keys
				var heads = new byte[8][];
				for (int i = 0; i < heads.Length; i++) { heads[i] = new byte[rnd.Next(3, 40)]; rnd.NextBytes(heads[i]); heads[i][0] = (byte) (i * 30 + 5); }
				var list = new List<byte[]>(count);
				while (set.Count < count)
				{
					byte[] k;
					if (list.Count > 10 && rnd.Next(20) == 0)
					{
						var basis = list[rnd.Next(list.Count)];
						k = [ ..basis, (byte) (rnd.Next(2) * 255) ];
					}
					else
					{
						var head = heads[rnd.Next(heads.Length)];
						k = new byte[head.Length + rnd.Next(-longShare / 4, -longShare)];
						rnd.NextBytes(k);
						head.CopyTo(k, 0);
					}
					if (k.Length <= maxKeyLength && set.Add(k)) { list.Add(k); }
				}
				return set.ToArray();
			}
			set.Add([ ]);
			var ff = new byte[maxKeyLength]; ff.AsSpan().Fill(0xFF); set.Add(ff);
			set.Add([ 0xFF ]); set.Add([ 0xFF, 0xFF ]); set.Add([ 0x00 ]); set.Add([ 0x00, 0x00 ]);
			// cluster roots
			var roots = new byte[12][];
			for (int i = 0; i < roots.Length; i++)
			{
				roots[i] = new byte[rnd.Next(1, Math.Min(maxKeyLength - 64, 3000))];
				rnd.NextBytes(roots[i]);
				roots[i][0] = (byte) (i * 20 + 3);
				if (i % 3 == 0) { roots[i].AsSpan(roots[i].Length / 2).Fill(0xFF); }
				if (i % 3 == 1) { roots[i].AsSpan(roots[i].Length / 2).Fill(0x00); }
			}
			while (set.Count < count)
			{
				int shape = rnd.Next(100);
				byte[] key;
				if (shape < longShare)
				{ // long key in a cluster
					var root = roots[rnd.Next(roots.Length)];
					int extra = rnd.Next(1, Math.Max(2, Math.Min(maxKeyLength - root.Length, 2500)));
					key = new byte[root.Length + extra];
					root.CopyTo(key, 0);
					rnd.NextBytes(key.AsSpan(root.Length));
					if (rnd.Next(4) == 0) { key.AsSpan(root.Length + extra / 2).Fill(0xFF); }
				}
				else if (shape < longShare + 10)
				{ // chain: an existing key plus a short tail (prefix of each other)
					var basis = set.ElementAt(rnd.Next(set.Count));
					int extra = rnd.Next(1, 4);
					if (basis.Length + extra > maxKeyLength) { continue; }
					key = new byte[basis.Length + extra];
					basis.CopyTo(key, 0);
					for (int i = 0; i < extra; i++) { key[basis.Length + i] = rnd.Next(3) switch { 0 => (byte) 0x00, 1 => (byte) 0xFF, _ => (byte) rnd.Next(256) }; }
				}
				else if (shape < longShare + 13)
				{ // maximum length
					key = new byte[maxKeyLength];
					rnd.NextBytes(key);
					key[0] = (byte) rnd.Next(256);
				}
				else
				{ // short
					key = new byte[rnd.Next(1, 24)];
					rnd.NextBytes(key);
					key[0] = (byte) (rnd.Next(8) * 32);
				}
				set.Add(key);
			}
			return set.ToArray();
		}

		internal static byte[] MakeValue(Random rnd, FdbLiteGeometry geometry, bool allowExtent = true)
		{
			int kind = rnd.Next(100);
			int inline = geometry.MaxInlineValueLength;
			int length = kind < 15 ? 0
				: kind < 55 ? rnd.Next(1, 40)
				: kind < 80 ? rnd.Next(100, 900)
				: kind < 86 ? inline
				: kind < 90 ? inline - 1
				: !allowExtent ? rnd.Next(0, inline)
				: kind < 93 ? inline + 1
				: rnd.Next(inline + 1, 3 * Math.Max(geometry.BlockSize, inline));
			var value = new byte[length];
			rnd.NextBytes(value);
			return value;
		}

		/// <summary>A bound for a range: an existing key, just after one, a prefix of one, one with its last byte changed, or an extreme.</summary>
		internal static byte[] MakeBound(Random rnd, byte[][] sorted, int maxKeyLength)
		{
			var basis = sorted[rnd.Next(sorted.Length)];
			switch (rnd.Next(10))
			{
				case 0: case 1: case 2: case 3: return basis;
				case 4: return basis.Length < maxKeyLength ? [ ..basis, 0 ] : basis;
				case 5: return basis.Length > 0 ? basis[..rnd.Next(basis.Length)] : basis;
				case 6:
				{
					if (basis.Length == 0) { return basis; }
					var copy = (byte[]) basis.Clone();
					copy[^1] = (byte) (copy[^1] + (rnd.Next(2) == 0 ? 1 : -1));
					return copy;
				}
				case 7: return [ ];
				case 8: { var k = new byte[rnd.Next(1, 4)]; k.AsSpan().Fill(0xFF); return k; }
				default: { var k = new byte[rnd.Next(1, 6)]; rnd.NextBytes(k); return k; }
			}
		}

		internal static int LowerBound(IReadOnlyList<byte[]> keys, ReadOnlySpan<byte> key)
		{
			int lo = 0, hi = keys.Count;
			while (lo < hi)
			{
				int mid = (lo + hi) >> 1;
				if (keys[mid].AsSpan().SequenceCompareTo(key) < 0) { lo = mid + 1; } else { hi = mid; }
			}
			return lo;
		}

		private static void VerifyTree(IFdbLitePager pager, uint root, SortedDictionary<byte[], byte[]> model, Random rnd, byte[][] sorted, int maxKeyLength, string site, bool full)
		{
			var keys = model.Keys.ToList();
			var cursor = new FdbLiteTreeCursor(pager, root);
			if (full)
			{
				bool found = root != 0 && cursor.SeekFirst();
				foreach (var (key, value) in model)
				{
					if (!found) { Assert.Fail($"{site}: forward scan ends before {Hex(key)}"); }
					if (!cursor.CurrentKey.SequenceEqual(key)) { Assert.Fail($"{site}: forward scan has {Hex(cursor.CurrentKey)} where the model has {Hex(key)}"); }
					if (!cursor.CurrentValue.SequenceEqual(value)) { Assert.Fail($"{site}: wrong value at {Hex(key)}: {cursor.CurrentValue.Length} bytes, expected {value.Length}"); }
					found = cursor.MoveNext();
				}
				if (found) { Assert.Fail($"{site}: forward scan has the extra key {Hex(cursor.CurrentKey)}"); }

				// backward
				cursor = new FdbLiteTreeCursor(pager, root);
				found = root != 0 && cursor.SeekLast();
				for (int i = keys.Count - 1; i >= 0; i--)
				{
					if (!found) { Assert.Fail($"{site}: backward scan ends before {Hex(keys[i])}"); }
					if (!cursor.CurrentKey.SequenceEqual(keys[i])) { Assert.Fail($"{site}: backward scan has {Hex(cursor.CurrentKey)} where the model has {Hex(keys[i])}"); }
					found = cursor.MovePrevious();
				}
				if (found) { Assert.Fail($"{site}: backward scan has the extra key {Hex(cursor.CurrentKey)}"); }
			}

			// seeks
			for (int p = 0; p < (full ? 60 : 12); p++)
			{
				var probe = MakeBound(rnd, sorted, maxKeyLength);
				int at = LowerBound(keys, probe);
				bool exact = at < keys.Count && keys[at].AsSpan().SequenceEqual(probe);

				cursor = new FdbLiteTreeCursor(pager, root);
				bool ok = cursor.SeekCeiling(probe);
				if (ok != (at < keys.Count) || (ok && !cursor.CurrentKey.SequenceEqual(keys[at]))) { Assert.Fail($"{site}: SeekCeiling({Hex(probe)}) gives {(ok ? Hex(cursor.CurrentKey) : "nothing")}, expected {(at < keys.Count ? Hex(keys[at]) : "nothing")}"); }
				if (ok && at + 1 < keys.Count && rnd.Next(2) == 0)
				{
					Assert.That(cursor.MoveNext(), Is.True, $"{site}: MoveNext after SeekCeiling");
					if (!cursor.CurrentKey.SequenceEqual(keys[at + 1])) { Assert.Fail($"{site}: MoveNext after SeekCeiling({Hex(probe)})"); }
				}

				foreach (bool orEqual in new[] { true, false })
				{
					int want = exact && orEqual ? at : at - 1;
					cursor = new FdbLiteTreeCursor(pager, root);
					ok = cursor.SeekFloor(probe, orEqual);
					if (ok != (want >= 0) || (ok && !cursor.CurrentKey.SequenceEqual(keys[want]))) { Assert.Fail($"{site}: SeekFloor({Hex(probe)}, {orEqual}) gives {(ok ? Hex(cursor.CurrentKey) : "nothing")}, expected {(want >= 0 ? Hex(keys[want]) : "nothing")}"); }
					if (ok && want > 0 && rnd.Next(2) == 0)
					{
						Assert.That(cursor.MovePrevious(), Is.True, $"{site}: MovePrevious after SeekFloor");
						if (!cursor.CurrentKey.SequenceEqual(keys[want - 1])) { Assert.Fail($"{site}: MovePrevious after SeekFloor({Hex(probe)})"); }
					}
				}

				bool has = FdbLiteTreeReader.TryGetValue(pager, root, probe, out var got);
				if (has != exact || (has && !got.SequenceEqual(model[keys[at]]))) { Assert.Fail($"{site}: TryGetValue({Hex(probe)}) gives {has}, expected {exact}"); }
			}
		}

		private static void VerifyCommitted(FdbLiteEngine engine, SortedDictionary<byte[], byte[]> model, Random rnd, byte[][] sorted, string site, bool conservation = true)
		{
			var problems = engine.CheckIntegrity();
			if (problems.Count > 0) { Assert.Fail($"{site}: the store is not valid:\n" + string.Join("\n", problems.Select(p => p.Length > 400 ? p[..400] : p))); }
			Assert.That(engine.Durable.KeyCount, Is.EqualTo((ulong) model.Count), $"{site}: wrong number of keys");
			var agg = engine.GetTreeAggregates();
			Assert.That(agg.EntryCount, Is.EqualTo((ulong) model.Count), $"{site}: total of entries");
			Assert.That(agg.LogicalKeyBytes, Is.EqualTo((ulong) model.Keys.Sum(k => (long) k.Length)), $"{site}: total of key bytes");
			Assert.That(agg.LogicalValueBytes, Is.EqualTo((ulong) model.Values.Sum(v => (long) v.Length)), $"{site}: total of value bytes");
			VerifyTree(engine.Pager, engine.Durable.RootPageId, model, rnd, sorted, engine.Pager.Geometry.MaxKeyLength, site, full: true);
			if (conservation) { FdbLiteFreeSpaceFacts.AssertConservation(engine, site); } // after an abandoned writer the frontier of the slot is behind, as the existing model test says
		}

		private static int Depth(FdbLiteEngine engine)
		{
			int depth = 0;
			uint id = engine.Durable.RootPageId;
			if (id == 0) { return 0; }
			while (true)
			{
				depth++;
				var page = engine.Pager.ReadBlocks(id, engine.Pager.Geometry.BlocksPerPage);
				if (FdbLitePageHeader.GetPageType(page) == FdbLitePageType.Leaf) { return depth; }
				id = FdbLiteTreePage.GetChild(page, 0);
			}
		}

		private sealed class Abort : Exception;

		/// <summary>One run of the engine-level model test. Returns (commits, operations, maximum depth).</summary>
		private static (int Commits, long Ops, int MaxDepth) RunDeepModel(int seed, FdbLiteGeometry geometry, int keyCount, int transactions, int longShare, Action<string>? log = null)
		{
			using var engine = FdbLiteEngine.Create(new FdbLiteHeapPager(geometry));
			var rnd = new Random(seed);
			int maxKey = geometry.MaxKeyLength;
			var sorted = MakeKeys(keyCount, seed, maxKey, longShare);
			var model = new SortedDictionary<byte[], byte[]>(Cmp.Instance);
			ulong version = 0;
			long ops = 0;
			int maxDepth = 0, commits = 0;

			engine.PreCommitConsolidation = (seed % 3) switch { 0 => FdbLitePreCommitConsolidation.Off, 1 => FdbLitePreCommitConsolidation.FixedBudget(4), _ => FdbLitePreCommitConsolidation.FixedBudget(64) };

			if (longShare < 0)
			{ // start full
				engine.Write(++version, writer =>
				{
					foreach (var key in sorted.OrderBy(_ => rnd.Next()).Take(sorted.Length * 3 / 4))
					{
						var value = MakeValue(rnd, geometry);
						writer.Insert(key, value);
						model[key] = value;
					}
				});
				VerifyCommitted(engine, model, rnd, sorted, $"seed {seed}, first load");
			}

			for (int t = 0; t < transactions; t++)
			{
				string site = $"seed {seed}, geometry {geometry}, transaction {t}";
				int kind = rnd.Next(100);

				if (kind < 8 && model.Count > 0)
				{ // vacuum
					int steps = rnd.Next(1, 12);
					for (int s = 0; s < steps; s++)
					{
						var outcome = engine.VacuumStep(rnd.Next(2, 20));
						if (outcome.InputPages == 0) { break; }
						VerifyCommitted(engine, model, rnd, sorted, $"{site}, vacuum step {s}");
					}
					continue;
				}

				if (kind < 18)
				{ // import
					var a = MakeBound(rnd, sorted, maxKey);
					var b = MakeBound(rnd, sorted, maxKey);
					if (longShare < 0 && rnd.Next(10) != 0) { b = sorted[Math.Min(sorted.Length - 1, LowerBound(sorted, a) + rnd.Next(1, sorted.Length / 6))]; }
					if (Cmp.Instance.Compare(a, b) > 0) { (a, b) = (b, a); }
					if (Cmp.Instance.Compare(a, b) == 0) { continue; }
					int lo = LowerBound(sorted, a), hi = LowerBound(sorted, b);
					var run = new List<KeyValuePair<Slice, Slice>>();
					var next = new SortedDictionary<byte[], byte[]>(model, Cmp.Instance);
					int mode = rnd.Next(3); // 0: every key of the population in range (graft), 1: sparse, 2: exactly the keys that exist plus some
					for (int i = lo; i < hi; i++)
					{
						bool take = mode == 0 || (mode == 1 ? rnd.Next(4) == 0 : (model.ContainsKey(sorted[i]) || rnd.Next(3) == 0));
						if (!take) { continue; }
						var value = MakeValue(rnd, geometry, allowExtent: false);
						run.Add(new(sorted[i].AsSlice(), value.AsSlice()));
						next[sorted[i]] = value;
					}
					int n = engine.Import(run, a.AsSlice(), b.AsSlice(), new FdbLiteImportOptions { Volatility = (FdbLiteVolatilityClass) rnd.Next(3) }, version + 1);
					Assert.That(n, Is.EqualTo(run.Count), site);
					if (run.Count > 0) { version++; commits++; }
					model = next;
					ops += run.Count;
					VerifyCommitted(engine, model, rnd, sorted, site + $" (import mode {mode}, {run.Count} keys)");
					maxDepth = Math.Max(maxDepth, Depth(engine));
					continue;
				}

				{ // write transaction
					var next = new SortedDictionary<byte[], byte[]>(model, Cmp.Instance);
					int mode = rnd.Next(6); // 0: mixed, 1: sequential inserts, 2: single removes in order, 3: range clears, 4: mixed with large clears, 5: random inserts
					int start = rnd.Next(sorted.Length);
					int scale = Math.Max(1, keyCount / 3000);
					int count = rnd.Next(1, (mode == 1 || mode == 5 ? 500 : 250) * (longShare < 0 ? scale : 1));
					bool wide = longShare < 0;
					if (wide && mode == 4 && rnd.Next(8) != 0) { mode = 0; }
					bool abort = rnd.Next(12) == 0;
					try
					{
						engine.Write(version + 1, writer =>
						{
							for (int j = 0; j < count; j++)
							{
								ops++;
								int dice = rnd.Next(100);
								if (mode == 1 || mode == 5 || (mode is 0 or 4 && dice < 55))
								{
									var key = mode == 1 ? sorted[(start + j) % sorted.Length] : sorted[rnd.Next(sorted.Length)];
									var value = MakeValue(rnd, geometry);
									writer.Insert(key, value);
									next[key] = value;
								}
								else if (mode == 2 || (mode is 0 or 4 && dice < 85))
								{
									var key = mode == 2 ? sorted[(start + j) % sorted.Length] : MakeBound(rnd, sorted, maxKey);
									bool removed = writer.Remove(key);
									if (removed != next.Remove(key)) { Assert.Fail($"{site}, op {j}: Remove({Hex(key)}) gives {removed}"); }
								}
								else
								{
									var a = MakeBound(rnd, sorted, maxKey);
									byte[] b;
									if (wide && mode != 4 && rnd.Next(400) != 0)
									{ // up to some hundreds of leaves, and the tree stays large
										int at = LowerBound(sorted, a);
										b = sorted[Math.Min(sorted.Length - 1, at + rnd.Next(1, rnd.Next(3) == 0 ? sorted.Length / 8 : 200))];
									}
									else if (mode == 4 || rnd.Next(4) == 0)
									{
										b = MakeBound(rnd, sorted, maxKey);
									}
									else
									{ // a short range
										int at = LowerBound(sorted, a);
										b = sorted[Math.Min(sorted.Length - 1, at + rnd.Next(1, 30))];
										if (rnd.Next(3) == 0 && b.Length < maxKey) { b = [ ..b, 0 ]; }
									}
									if (rnd.Next(6) != 0 && Cmp.Instance.Compare(a, b) > 0) { (a, b) = (b, a); }
									long expected = 0;
									if (Cmp.Instance.Compare(a, b) < 0)
									{
										foreach (var k in next.Keys.Where(k => Cmp.Instance.Compare(k, a) >= 0 && Cmp.Instance.Compare(k, b) < 0).ToList())
										{
											next.Remove(k);
											expected++;
										}
									}
									long removed = writer.RemoveRange(a, b);
									if (removed != expected) { Assert.Fail($"{site}, op {j}: RemoveRange({Hex(a)}, {Hex(b)}) gives {removed}, expected {expected}"); }
								}

								int check = rnd.Next(100);
								if (check < 3)
								{ // the writer shows its work to a raw pager read
									writer.FlushDirtyPages();
								}
								else if (check < 6)
								{
									VerifyTree(writer.PagerView, writer.Root, next, rnd, sorted, maxKey, $"{site}, inside, after op {j}", full: check == 3);
								}
								else if (check < 7)
								{
									writer.ConsolidateUnderflow(rnd.Next(1, 8));
								}
							}
							if (rnd.Next(3) == 0)
							{
								VerifyTree(writer.PagerView, writer.Root, next, rnd, sorted, maxKey, $"{site}, inside, at the end", full: true);
							}
							if (abort) { throw new Abort(); }
						});
						version++;
						commits++;
						model = next;
					}
					catch (Abort)
					{
					}
					VerifyCommitted(engine, model, rnd, sorted, site + $" (mode {mode}, {count} ops{(abort ? ", aborted" : "")})", conservation: !abort);
					maxDepth = Math.Max(maxDepth, Depth(engine));
				}
			}
			log?.Invoke($"# seed {seed} {geometry}: {commits} commits, {ops} operations, {model.Count} keys at the end, maximum depth {maxDepth}");
			return (commits, ops, maxDepth);
		}

		private static FdbLiteGeometry GeometryOf(int index) => (index % 6) switch
		{
			0 => FdbLiteGeometry.Uniform(14),
			1 => FdbLiteGeometry.Uniform(15),
			2 => FdbLiteGeometry.Uniform(16),
			3 => FdbLiteGeometry.Hypothesis,
			4 => new FdbLiteGeometry(12, 2),
			_ => new FdbLiteGeometry(12, 4),
		};

		#region Transaction level: FdbLite against FakeDb against a naive model...

		private static byte[]? ApplyAtomic(FdbMutationType type, byte[]? existing, byte[] param)
		{
			static byte[] Fit(byte[]? value, int length)
			{
				var r = new byte[length];
				if (value != null) { value.AsSpan(0, Math.Min(value.Length, length)).CopyTo(r); }
				return r;
			}
			static int CompareLittleEndian(byte[] a, byte[] b)
			{
				for (int i = a.Length - 1; i >= 0; i--) { if (a[i] != b[i]) { return a[i] < b[i] ? -1 : 1; } }
				return 0;
			}
			switch (type)
			{
				case FdbMutationType.Add:
				{
					var a = Fit(existing, param.Length);
					int carry = 0;
					for (int i = 0; i < param.Length; i++) { int sum = a[i] + param[i] + carry; a[i] = (byte) sum; carry = sum >> 8; }
					return a;
				}
				case FdbMutationType.BitAnd:
				{
					if (existing == null) { return param; }
					var a = Fit(existing, param.Length);
					for (int i = 0; i < param.Length; i++) { a[i] &= param[i]; }
					return a;
				}
				case FdbMutationType.BitOr:
				{
					var a = Fit(existing, param.Length);
					for (int i = 0; i < param.Length; i++) { a[i] |= param[i]; }
					return a;
				}
				case FdbMutationType.BitXor:
				{
					var a = Fit(existing, param.Length);
					for (int i = 0; i < param.Length; i++) { a[i] ^= param[i]; }
					return a;
				}
				case FdbMutationType.Max:
				{
					var a = Fit(existing, param.Length);
					return CompareLittleEndian(a, param) > 0 ? a : param;
				}
				case FdbMutationType.Min:
				{
					if (existing == null) { return param; }
					var a = Fit(existing, param.Length);
					return CompareLittleEndian(a, param) < 0 ? a : param;
				}
				case FdbMutationType.ByteMin: return existing == null ? param : existing.AsSpan().SequenceCompareTo(param) <= 0 ? existing : param;
				case FdbMutationType.ByteMax: return existing == null ? param : existing.AsSpan().SequenceCompareTo(param) >= 0 ? existing : param;
				case FdbMutationType.AppendIfFits: return existing == null ? param : existing.Length + param.Length > 100_000 ? existing : [ ..existing, ..param ];
				case FdbMutationType.CompareAndClear: return existing != null && existing.AsSpan().SequenceEqual(param) ? null : existing;
				default: throw new NotSupportedException();
			}
		}

		private static readonly FdbMutationType[] AtomicTypes = [ FdbMutationType.Add, FdbMutationType.BitAnd, FdbMutationType.BitOr, FdbMutationType.BitXor, FdbMutationType.Max, FdbMutationType.Min, FdbMutationType.ByteMin, FdbMutationType.ByteMax, FdbMutationType.AppendIfFits, FdbMutationType.CompareAndClear ];

		private static byte[] ModelResolve(List<byte[]> keys, KeySelector selector)
		{
			var pivot = selector.Key.Span;
			int idx = LowerBound(keys, pivot); // number of keys below the pivot
			if (selector.OrEqual && idx < keys.Count && keys[idx].AsSpan().SequenceEqual(pivot)) { idx++; }
			long r = (long) idx - 1 + selector.Offset;
			if (r < 0) { return [ ]; }
			if (r >= keys.Count) { return [ 0xFF ]; }
			return keys[(int) r];
		}

		private static List<KeyValuePair<byte[], byte[]>> ModelRange(SortedDictionary<byte[], byte[]> view, List<byte[]> keys, KeySelector begin, KeySelector end, int? limit, bool reverse)
		{
			var b = ModelResolve(keys, begin);
			var e = ModelResolve(keys, end);
			var result = new List<KeyValuePair<byte[], byte[]>>();
			if (Cmp.Instance.Compare(b, e) >= 0) { return result; }
			int lo = LowerBound(keys, b), hi = LowerBound(keys, e);
			if (!reverse)
			{
				for (int i = lo; i < hi && (limit == null || result.Count < limit); i++) { result.Add(new(keys[i], view[keys[i]])); }
			}
			else
			{
				for (int i = hi - 1; i >= lo && (limit == null || result.Count < limit); i--) { result.Add(new(keys[i], view[keys[i]])); }
			}
			return result;
		}

		private static readonly List<string> TxTrace = [ ];

		private static string Sel(KeySelector s) => $"({Hex(s.Key.Span)}, {(s.OrEqual ? "orEqual" : "less")}, {s.Offset:+0;-0})";

		private sealed class TxSide(string name, IFdbDatabase db)
		{
			public string Name { get; } = name;
			public IFdbDatabase Db { get; } = db;
			public IFdbTransaction? Tr { get; set; }
		}

		private static async Task CompareReads(TxSide[] sides, SortedDictionary<byte[], byte[]> view, Random rnd, byte[][] universe, int maxKey, string site, int count)
		{
			var keys = view.Keys.ToList();
			for (int n = 0; n < count; n++)
			{
				bool snapshot = rnd.Next(4) == 0;
				int what = rnd.Next(10);
				if (what < 2)
				{ // point read
					var key = TxBound(rnd, universe, maxKey);
					view.TryGetValue(key, out var expected);
					TxTrace.Add($"  read Get {Hex(key)} snapshot {snapshot}");
					foreach (var side in sides)
					{
						var got = await (snapshot ? side.Tr!.Snapshot : side.Tr!).GetAsync(key.AsSlice());
						if (got.IsNull != (expected == null) || (expected != null && !got.Span.SequenceEqual(expected))) { Assert.Fail($"{site}: {side.Name}: Get({Hex(key)}) gives {(got.IsNull ? "nothing" : Hex(got.Span))}, the model has {(expected == null ? "nothing" : Hex(expected))}"); }
					}
				}
				else if (what < 5)
				{ // key selector
					var selector = new KeySelector(TxBound(rnd, universe, maxKey).AsSlice(), rnd.Next(2) == 0, rnd.Next(5) == 0 ? rnd.Next(-40, 41) : rnd.Next(-3, 5));
					var expected = ModelResolve(keys, selector);
					TxTrace.Add($"  read GetKey{Sel(selector)} snapshot {snapshot}");
					foreach (var side in sides)
					{
						var got = await (snapshot ? side.Tr!.Snapshot : side.Tr!).GetKeyAsync(selector);
						if (!got.Span.SequenceEqual(expected)) { Assert.Fail($"{site}: {side.Name}: GetKey{Sel(selector)} gives {Hex(got.Span)}, the model has {Hex(expected)}"); }
					}
				}
				else
				{ // range
					var begin = new KeySelector(TxBound(rnd, universe, maxKey).AsSlice(), rnd.Next(2) == 0, rnd.Next(3) == 0 ? rnd.Next(-5, 7) : 1);
					var end = new KeySelector(TxBound(rnd, universe, maxKey).AsSlice(), rnd.Next(2) == 0, rnd.Next(3) == 0 ? rnd.Next(-5, 7) : 1);
					if (rnd.Next(4) != 0 && begin.Key.CompareTo(end.Key) > 0) { (begin, end) = (end, begin); }
					int? limit = rnd.Next(2) == 0 ? rnd.Next(1, rnd.Next(2) == 0 ? 4 : 60) : null;
					bool reverse = rnd.Next(2) == 0;
					var mode = rnd.Next(5) switch { 0 => FdbStreamingMode.WantAll, 1 => FdbStreamingMode.Small, 2 => FdbStreamingMode.Iterator, 3 => FdbStreamingMode.Medium, _ => limit != null ? FdbStreamingMode.Exact : FdbStreamingMode.Serial };
					var options = new FdbRangeOptions { Limit = limit, IsReversed = reverse, Streaming = mode };
					var expected = ModelRange(view, keys, begin, end, limit, reverse);
					TxTrace.Add($"  read GetRange({Sel(begin)}, {Sel(end)}, limit {limit}, reverse {reverse}, {mode}, snapshot {snapshot}) -> {expected.Count}");
					foreach (var side in sides)
					{
						var got = await (snapshot ? side.Tr!.Snapshot : side.Tr!).GetRange(begin, end, options).ToListAsync();
						string? problem = null;
						if (got.Count != expected.Count) { problem = $"{got.Count} results, the model has {expected.Count}"; }
						else
						{
							for (int i = 0; i < got.Count; i++)
							{
								if (!got[i].Key.Span.SequenceEqual(expected[i].Key)) { problem = $"result {i} is {Hex(got[i].Key.Span)}, the model has {Hex(expected[i].Key)}"; break; }
								if (!got[i].Value.Span.SequenceEqual(expected[i].Value)) { problem = $"result {i} ({Hex(got[i].Key.Span)}) has the value {Hex(got[i].Value.Span)}, the model has {Hex(expected[i].Value)}"; break; }
							}
						}
						if (problem != null) { Assert.Fail($"{site}: {side.Name}: GetRange({Sel(begin)}, {Sel(end)}, limit {limit}, reverse {reverse}, {mode}, snapshot {snapshot}): {problem}"); }
					}
				}
			}
		}

		private static byte[] TxBound(Random rnd, byte[][] universe, int maxKey)
		{
			var k = MakeBound(rnd, universe, maxKey);
			if (k.Length == 0) { return rnd.Next(2) == 0 ? universe[0] : [ 0x42 ]; }
			if (k[0] != 0x42) { k = [ 0x42, ..k ]; }
			return k;
		}

		private static async Task<(int Commits, long Ops)> RunTxModel(int seed, FdbLiteGeometry geometry, int universeSize, int transactions, int maxKey)
		{
			var ct = CancellationToken.None;
			using var lite = FdbLiteStore.CreateInMemory(geometry);
			using var fake = new FoundationDB.FakeDb.FakeDbStore();
			using var liteDb = lite.OpenDatabase(FdbPath.Root, readOnly: false);
			using var fakeDb = fake.OpenDatabase(FdbPath.Root, readOnly: false);
			var sides = new TxSide[] { new("FdbLite", liteDb), new("FakeDb", fakeDb) };

			var rnd = new Random(seed);
			var universe = MakeKeys(universeSize, seed, maxKey, longShare: seed % 2 == 0 ? 60 : 5).Where(k => k.Length > 0 && k.Length < maxKey).Select(k => (byte[]) [ 0x42, ..k ]).ToArray();
			Array.Sort(universe, Cmp.Instance);
			var committed = new SortedDictionary<byte[], byte[]>(Cmp.Instance);
			long ops = 0;
			int commits = 0;

			for (int t = 0; t < transactions; t++)
			{
				string site = $"seed {seed}, transaction {t}";
				var view = new SortedDictionary<byte[], byte[]>(committed, Cmp.Instance);
				foreach (var side in sides) { side.Tr = side.Db.BeginTransaction(ct); }
				TxTrace.Clear();
				try
				{
					int count = rnd.Next(0, rnd.Next(3) == 0 ? 120 : 25);
					int profile = rnd.Next(4); // 0: mixed, 1: mostly sets, 2: many clears, 3: atomics
					int tailWrites = count == 0 ? 0 : rnd.Next(0, Math.Min(count, 6)); // writes after the last read, where a compare-and-clear is allowed
					bool cacAllowed = false;
					for (int j = 0; j < count; j++)
					{
						ops++;
						int dice = rnd.Next(100);
						int setShare = profile == 1 ? 80 : profile == 2 ? 25 : profile == 3 ? 20 : 45;
						int clearShare = profile == 2 ? 30 : 12;
						int rangeShare = profile == 2 ? 25 : 10;
						if (dice < setShare)
						{
							var key = rnd.Next(8) == 0 ? TxBound(rnd, universe, maxKey) : universe[rnd.Next(universe.Length)];
							var value = new byte[rnd.Next(5) == 0 ? 0 : rnd.Next(1, 12)];
							rnd.NextBytes(value);
							TxTrace.Add($"Set {Hex(key)} = {Hex(value)}");
							foreach (var side in sides) { side.Tr!.Set(key.AsSlice(), value.AsSlice()); }
							view[key] = value;
						}
						else if (dice < setShare + clearShare)
						{
							var key = TxBound(rnd, universe, maxKey);
							TxTrace.Add($"Clear {Hex(key)}");
							foreach (var side in sides) { side.Tr!.Clear(key.AsSlice()); }
							view.Remove(key);
						}
						else if (dice < setShare + clearShare + rangeShare)
						{
							var a = TxBound(rnd, universe, maxKey);
							var b = rnd.Next(3) == 0 ? TxBound(rnd, universe, maxKey) : universe[Math.Min(universe.Length - 1, LowerBound(universe, a) + rnd.Next(1, 12))];
							if (Cmp.Instance.Compare(a, b) > 0) { (a, b) = (b, a); }
							TxTrace.Add($"ClearRange {Hex(a)} {Hex(b)}");
							foreach (var side in sides) { side.Tr!.ClearRange(a.AsSlice(), b.AsSlice()); }
							foreach (var k in view.Keys.Where(k => Cmp.Instance.Compare(k, a) >= 0 && Cmp.Instance.Compare(k, b) < 0).ToList()) { view.Remove(k); }
						}
						else
						{
							var key = universe[rnd.Next(universe.Length)];
							// a compare-and-clear leaves a key that counts for the bounds of a range and not for its content (the rule of the
							// C++ client that the emulator follows): the naive model does not have this rule, so such a write comes only after the last read
							var type = AtomicTypes[rnd.Next(cacAllowed ? AtomicTypes.Length : AtomicTypes.Length - 1)];
							byte[] param;
							view.TryGetValue(key, out var existing);
							if (type == FdbMutationType.CompareAndClear && existing != null && rnd.Next(2) == 0) { param = existing; }
							else
							{
								param = new byte[rnd.Next(6) == 0 ? 0 : rnd.Next(1, 10)];
								rnd.NextBytes(param);
								if (rnd.Next(3) == 0) { param.AsSpan().Fill(0xFF); }
							}
							TxTrace.Add($"Atomic {type} {Hex(key)} param {Hex(param)} (the model had {(existing == null ? "nothing" : Hex(existing))})");
							foreach (var side in sides) { side.Tr!.Atomic(key.AsSlice(), param.AsSlice(), type); }
							var result = ApplyAtomic(type, existing, param);
							if (result == null) { view.Remove(key); } else { view[key] = result; }
						}

						if (!cacAllowed && rnd.Next(3) == 0)
						{
							await CompareReads(sides, view, rnd, universe, maxKey, $"{site}, after write {j}", rnd.Next(1, 4));
						}
						if (j == count - tailWrites - 1)
						{
							await CompareReads(sides, view, rnd, universe, maxKey, $"{site}, at the end", rnd.Next(1, 8));
							cacAllowed = true;
						}
					}
					if (count == 0) { await CompareReads(sides, view, rnd, universe, maxKey, $"{site}, without write", rnd.Next(1, 8)); }

					int ending = rnd.Next(10);
					if (ending < 7)
					{
						foreach (var side in sides) { await side.Tr!.CommitAsync(); }
						committed = view;
						commits++;
					}
					else if (ending == 7)
					{
						foreach (var side in sides) { side.Tr!.Reset(); }
						view = new SortedDictionary<byte[], byte[]>(committed, Cmp.Instance);
						cacAllowed = false;
						await CompareReads(sides, view, rnd, universe, maxKey, $"{site}, after reset", 3);
					}
					else if (ending == 8)
					{
						foreach (var side in sides) { side.Tr!.Cancel(); }
					}
				}
				finally
				{
					foreach (var side in sides) { side.Tr!.Dispose(); side.Tr = null; }
				}

				// what a new transaction sees
				foreach (var side in sides) { side.Tr = side.Db.BeginTransaction(ct); }
				try
				{
					var keys = committed.Keys.ToList();
					foreach (var side in sides)
					{
						var all = await side.Tr!.GetRange(KeySelector.FirstGreaterOrEqual(Slice.FromBytes([ 0x00 ])), KeySelector.FirstGreaterOrEqual(Slice.FromBytes([ 0xFF ]))).ToListAsync();
						if (all.Count != keys.Count) { Assert.Fail($"{site}: {side.Name}: {all.Count} keys after the transaction, the model has {keys.Count}"); }
						for (int i = 0; i < all.Count; i++)
						{
							if (!all[i].Key.Span.SequenceEqual(keys[i]) || !all[i].Value.Span.SequenceEqual(committed[keys[i]])) { Assert.Fail($"{site}: {side.Name}: committed key {i} is {Hex(all[i].Key.Span)} = {Hex(all[i].Value.Span)}, the model has {Hex(keys[i])} = {Hex(committed[keys[i]])}"); }
						}
					}
					await CompareReads(sides, committed, rnd, universe, maxKey, $"{site}, new transaction", 6);
				}
				finally
				{
					foreach (var side in sides) { side.Tr!.Dispose(); side.Tr = null; }
				}
				if (t % 8 == 7)
				{
					var problems = lite.Engine.CheckIntegrity();
					if (problems.Count > 0) { Assert.Fail($"{site}: the FdbLite store is not valid:\n" + string.Join("\n", problems)); }
				}
			}
			Assert.That(lite.Engine.GetStats().PinCount, Is.Zero, $"seed {seed}: a pin is left");
			return (commits, ops);
		}

		#endregion

		#region Interleaved transactions: snapshot isolation and serializability against the naive model...

		private abstract record TxOp;
		private sealed record WriteOp(Action<IFdbTransaction> Apply, Action<SortedDictionary<byte[], byte[]>> Model, string Text) : TxOp;
		private sealed record ReadOp(bool Snapshot, Func<SortedDictionary<byte[], byte[]>, string> Model, string Recorded, string Text) : TxOp;

		private sealed class LogicalTx
		{
			public required IFdbTransaction[] Handles { get; init; }
			public required SortedDictionary<byte[], byte[]> Start { get; init; }
			public SortedDictionary<byte[], byte[]>? View { get; set; }
			public List<TxOp> Ops { get; } = [ ];
			public int Remaining { get; set; }
			public bool CacDone { get; set; }
			public int Id { get; init; }
		}

		private static string Render(IEnumerable<KeyValuePair<byte[], byte[]>> items) => string.Join(";", items.Select(kv => Convert.ToHexString(kv.Key) + "=" + Convert.ToHexString(kv.Value)));

		private static async Task<(int Commits, int Conflicts, long Ops)> RunInterleaved(int seed, FdbLiteGeometry geometry, int universeSize, int steps, int maxKey)
		{
			var ct = CancellationToken.None;
			using var lite = FdbLiteStore.CreateInMemory(geometry);
			using var fake = new FoundationDB.FakeDb.FakeDbStore();
			using var liteDb = lite.OpenDatabase(FdbPath.Root, readOnly: false);
			using var fakeDb = fake.OpenDatabase(FdbPath.Root, readOnly: false);
			IFdbDatabase[] dbs = [ liteDb, fakeDb ];
			string[] names = [ "FdbLite", "FakeDb" ];

			var rnd = new Random(seed);
			var universe = MakeKeys(universeSize, seed, maxKey, longShare: seed % 2 == 0 ? 50 : 5).Where(k => k.Length > 0 && k.Length < maxKey).Select(k => (byte[]) [ 0x42, ..k ]).ToArray();
			Array.Sort(universe, Cmp.Instance);
			var committed = new SortedDictionary<byte[], byte[]>(Cmp.Instance);
			var live = new List<LogicalTx>();
			int commits = 0, conflicts = 0, nextId = 0;
			long ops = 0;

			for (int step = 0; step < steps; step++)
			{
				if (live.Count < 2 || (live.Count < 5 && rnd.Next(4) == 0))
				{
					var handles = new IFdbTransaction[dbs.Length];
					for (int i = 0; i < dbs.Length; i++)
					{
						handles[i] = dbs[i].BeginTransaction(ct);
						await handles[i].GetReadVersionAsync();
					}
					live.Add(new LogicalTx { Handles = handles, Start = committed, Remaining = rnd.Next(1, 14), Id = nextId++ });
					continue;
				}

				var tx = live[rnd.Next(live.Count)];
				string site = $"seed {seed}, step {step}, transaction {tx.Id}";
				tx.View ??= new SortedDictionary<byte[], byte[]>(tx.Start, Cmp.Instance);
				var view = tx.View;

				if (tx.Remaining-- > 0)
				{
					ops++;
					int dice = rnd.Next(100);
					if (dice < 45 && !tx.CacDone)
					{ // a read
						bool snapshot = rnd.Next(6) == 0;
						int what = rnd.Next(10);
						Func<SortedDictionary<byte[], byte[]>, string> model;
						Func<IFdbReadOnlyTransaction, Task<string>> run;
						string text;
						if (what < 3)
						{
							var key = rnd.Next(4) == 0 ? TxBound(rnd, universe, maxKey) : universe[rnd.Next(universe.Length)];
							model = v => v.TryGetValue(key, out var x) ? Convert.ToHexString(x) : "<nothing>";
							run = async tr => { var r = await tr.GetAsync(key.AsSlice()); return r.IsNull ? "<nothing>" : Convert.ToHexString(r.Span); };
							text = $"Get {Hex(key)}";
						}
						else if (what < 5)
						{
							var selector = new KeySelector(TxBound(rnd, universe, maxKey).AsSlice(), rnd.Next(2) == 0, rnd.Next(-3, 5));
							model = v => Convert.ToHexString(ModelResolve(v.Keys.ToList(), selector));
							run = async tr => Convert.ToHexString((await tr.GetKeyAsync(selector)).Span);
							text = $"GetKey{Sel(selector)}";
						}
						else
						{
							var begin = new KeySelector(TxBound(rnd, universe, maxKey).AsSlice(), rnd.Next(2) == 0, rnd.Next(4) == 0 ? rnd.Next(-3, 5) : 1);
							var end = new KeySelector(TxBound(rnd, universe, maxKey).AsSlice(), rnd.Next(2) == 0, rnd.Next(4) == 0 ? rnd.Next(-3, 5) : 1);
							if (rnd.Next(5) != 0 && begin.Key.CompareTo(end.Key) > 0) { (begin, end) = (end, begin); }
							if (rnd.Next(2) == 0)
							{ // a short range
								int at = LowerBound(universe, begin.Key.Span);
								end = new KeySelector(universe[Math.Min(universe.Length - 1, at + rnd.Next(1, 8))].AsSlice(), end.OrEqual, end.Offset);
							}
							int? limit = rnd.Next(2) == 0 ? rnd.Next(1, 5) : null;
							bool reverse = rnd.Next(2) == 0;
							var options = new FdbRangeOptions { Limit = limit, IsReversed = reverse, Streaming = rnd.Next(2) == 0 ? FdbStreamingMode.WantAll : FdbStreamingMode.Iterator };
							model = v => Render(ModelRange(v, v.Keys.ToList(), begin, end, limit, reverse));
							run = async tr => Render((await tr.GetRange(begin, end, options).ToListAsync()).Select(kv => new KeyValuePair<byte[], byte[]>(kv.Key.ToArray(), kv.Value.ToArray())));
							text = $"GetRange({Sel(begin)}, {Sel(end)}, limit {limit}, reverse {reverse})";
						}

						string expected = model(view);
						string? recorded = null;
						for (int i = 0; i < tx.Handles.Length; i++)
						{
							string got = await run(snapshot ? tx.Handles[i].Snapshot : tx.Handles[i]);
							if (got != expected) { Assert.Fail($"{site}: {names[i]}: {text} (snapshot {snapshot}) differs from its read version plus its own writes.\n got:      {(got.Length > 600 ? got[..600] : got)}\n expected: {(expected.Length > 600 ? expected[..600] : expected)}"); }
							recorded = got;
						}
						tx.Ops.Add(new ReadOp(snapshot, model, recorded!, text));
					}
					else
					{ // a write
						WriteOp op;
						int w = rnd.Next(100);
						if (w < 45)
						{
							var key = universe[rnd.Next(universe.Length)];
							var value = new byte[rnd.Next(0, 6)]; rnd.NextBytes(value);
							op = new(tr => tr.Set(key.AsSlice(), value.AsSlice()), v => v[key] = value, $"Set {Hex(key)}");
						}
						else if (w < 60)
						{
							var key = TxBound(rnd, universe, maxKey);
							op = new(tr => tr.Clear(key.AsSlice()), v => v.Remove(key), $"Clear {Hex(key)}");
						}
						else if (w < 75)
						{
							var a = TxBound(rnd, universe, maxKey);
							var b = universe[Math.Min(universe.Length - 1, LowerBound(universe, a) + rnd.Next(0, 6))];
							if (Cmp.Instance.Compare(a, b) > 0) { (a, b) = (b, a); }
							if (Cmp.Instance.Compare(a, b) == 0) { b = [ ..a, 0 ]; } // an empty range is not a write: the transaction would stay read-only
							op = new(tr => tr.ClearRange(a.AsSlice(), b.AsSlice()), v => { foreach (var k in v.Keys.Where(k => Cmp.Instance.Compare(k, a) >= 0 && Cmp.Instance.Compare(k, b) < 0).ToList()) { v.Remove(k); } }, $"ClearRange {Hex(a)} {Hex(b)}");
						}
						else
						{
							var key = universe[rnd.Next(universe.Length)];
							bool last = tx.Remaining <= 1 && rnd.Next(2) == 0;
							var type = last ? FdbMutationType.CompareAndClear : AtomicTypes[rnd.Next(AtomicTypes.Length - 1)];
							var param = new byte[rnd.Next(1, 5)]; rnd.NextBytes(param);
							if (type == FdbMutationType.CompareAndClear) { tx.CacDone = true; if (view.TryGetValue(key, out var cur) && rnd.Next(2) == 0) { param = cur; } }
							op = new(tr => tr.Atomic(key.AsSlice(), param.AsSlice(), type), v =>
							{
								v.TryGetValue(key, out var existing);
								var r = ApplyAtomic(type, existing, param);
								if (r == null) { v.Remove(key); } else { v[key] = r; }
							}, $"Atomic {type} {Hex(key)}");
						}
						foreach (var h in tx.Handles) { op.Apply(h); }
						op.Model(view);
						tx.Ops.Add(op);
					}
					continue;
				}

				// end of the transaction
				live.Remove(tx);
				bool hasWrites = tx.Ops.Any(o => o is WriteOp);
				bool?[] outcome = new bool?[tx.Handles.Length];
				for (int i = 0; i < tx.Handles.Length; i++)
				{
					try
					{
						await tx.Handles[i].CommitAsync();
						outcome[i] = true;
					}
					catch (FdbException e) when (e.Code == FdbError.NotCommitted)
					{
						outcome[i] = false;
					}
					tx.Handles[i].Dispose();
				}
				if (outcome[0] != outcome[1]) { Assert.Fail($"{site}: the commit gives {outcome[0]} on FdbLite and {outcome[1]} on FakeDb"); }
				if (outcome[0] == false) { conflicts++; continue; }
				commits++;
				if (!hasWrites) { continue; }

				// serial order: the same operations on the state at the commit give the same reads
				var serial = new SortedDictionary<byte[], byte[]>(committed, Cmp.Instance);
				foreach (var op in tx.Ops)
				{
					if (op is WriteOp w) { w.Model(serial); }
					else if (op is ReadOp { Snapshot: false } r)
					{
						string now = r.Model(serial);
						if (now != r.Recorded)
						{
							throw new InvalidOperationException($"{site}: the commit succeeded, but the read {r.Text} returned a result that another commit has changed (a missed conflict).\n read:      {(r.Recorded.Length > 600 ? r.Recorded[..600] : r.Recorded)}\n at commit: {(now.Length > 600 ? now[..600] : now)}\n operations: {string.Join(" | ", tx.Ops.Select(o => o is WriteOp x ? x.Text : ((ReadOp) o).Text))}");
						}
					}
				}
				committed = serial;

				// what both stores hold
				for (int i = 0; i < dbs.Length; i++)
				{
					using var tr = dbs[i].BeginTransaction(ct);
					var all = await tr.GetRange(KeySelector.FirstGreaterOrEqual(Slice.FromBytes([ 0x00 ])), KeySelector.FirstGreaterOrEqual(Slice.FromBytes([ 0xFF ]))).ToListAsync();
					string got = Render(all.Select(kv => new KeyValuePair<byte[], byte[]>(kv.Key.ToArray(), kv.Value.ToArray())));
					string expected = Render(committed);
					if (got != expected) { Assert.Fail($"{site}: {names[i]}: the committed content differs from the model"); }
				}
			}
			foreach (var tx in live) { foreach (var h in tx.Handles) { h.Dispose(); } }
			var problems = lite.Engine.CheckIntegrity();
			if (problems.Count > 0) { Assert.Fail($"seed {seed}: the FdbLite store is not valid:\n" + string.Join("\n", problems)); }
			Assert.That(lite.Engine.GetStats().PinCount, Is.Zero, $"seed {seed}: a pin is left");
			return (commits, conflicts, ops);
		}

		#endregion

		[Test]
		public void Test_Deep_Trees_Match_The_Model([Range(1, 24)] int seed)
			=> RunDeepModel(seed, GeometryOf(seed), 1_500, 50, longShare: 40 + (seed % 5) * 12, Log);

		[Test]
		public void Test_Wide_Trees_Match_The_Model([Range(1, 3)] int seed)
			=> RunDeepModel(seed, GeometryOf(seed * 2), 40_000, 25, longShare: -300, Log);

		[Test]
		public async Task Test_Transactions_Match_The_Model([Range(1, 20)] int seed)
			=> await RunTxModel(seed, GeometryOf(seed), 250, 60, 1_200);

		[Test]
		public async Task Test_Interleaved_Transactions_Are_Serializable([Range(1, 30)] int seed)
			=> await RunInterleaved(seed, GeometryOf(seed), 60, 1_500, 600);

		[Test, Explicit("runs for 4 minutes"), Category("LongRunning")]
		public async Task Test_Many_Random_Seeds([Values("deep", "wide", "transactions", "interleaved")] string kind, [Values(10_000)] int first)
		{
			var clock = System.Diagnostics.Stopwatch.StartNew();
			int seed = first;
			for (; clock.Elapsed.TotalSeconds < 240; seed++)
			{
				switch (kind)
				{
					case "deep": RunDeepModel(seed, GeometryOf(seed), 1_500 + (seed % 4) * 1_500, 50, longShare: 40 + (seed % 5) * 12); break;
					case "wide": RunDeepModel(seed, GeometryOf(seed * 2), 40_000, 25, longShare: -300); break;
					case "transactions": await RunTxModel(seed, GeometryOf(seed), 600, 40, 3_000); break;
					default: await RunInterleaved(seed, GeometryOf(seed), 20 + (seed % 3) * 20, 1_500, 100); break;
				}
			}
			Log($"{kind}: {seed - first} seeds");
		}

	}

}
