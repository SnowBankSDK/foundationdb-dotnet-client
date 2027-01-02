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
	using System.Diagnostics;
	using FoundationDB.Storage;

	/// <summary>Compares the write map of a transaction with a model that stores one value per key</summary>
	[TestFixture]
	[Category("Fdb-Client-InProc")]
	[Parallelizable(ParallelScope.All)]
	public sealed class FdbWriteMapFacts : SimpleTest
	{

		private static Key K(int n) => new(Slice.FromFixed32BE(n));

		private static int N(Key key) => key.Slice.ToInt32BE();

		/// <summary>Last write of each key of the universe</summary>
		private sealed class Model(int size)
		{
			public readonly (Mutation? Value, bool NoConflict)[] Cells = new (Mutation?, bool)[size];

			public readonly bool[] Conflicts = new bool[size];

			public void Mark(int begin, int end, Mutation value, bool noConflict)
			{
				for (int i = begin; i < end; i++)
				{
					this.Cells[i] = (value, noConflict);
					if (!noConflict) this.Conflicts[i] = true;
				}
			}

			public Model Clone()
			{
				var copy = new Model(this.Cells.Length);
				this.Cells.CopyTo(copy.Cells, 0);
				return copy;
			}
		}

		private static void Verify(FdbWriteMap.OrderedView view, Model model, string label)
		{
			int next = 0, count = 0;
			foreach (var e in view)
			{
				int begin = N(e.Begin), end = N(e.End);
				if (begin < next || end <= begin) Assert.Fail($"{label}: [{begin}, {end}) after {next}");
				for (int i = next; i < begin; i++) if (model.Cells[i].Value is not null) Assert.Fail($"{label}: the write of {i} is missing");
				for (int i = begin; i < end; i++) if (!ReferenceEquals(model.Cells[i].Value, e.Value) || model.Cells[i].NoConflict != e.NoConflict) Assert.Fail($"{label}: wrong write at {i}");
				next = end;
				count++;
			}
			for (int i = next; i < model.Cells.Length; i++) if (model.Cells[i].Value is not null) Assert.Fail($"{label}: the write of {i} is missing");
			Assert.That(view.Count, Is.EqualTo(count), label);

			// both directions of the cursor give the same entries
			var cursor = new FdbWriteMap.Cursor(view);
			var forward = new List<FdbWriteMap.Entry>();
			while (cursor.Next()) forward.Add(cursor.Current!);
			Assert.That(cursor.Current, Is.Null, label);
			var backward = new List<FdbWriteMap.Entry>();
			while (cursor.Previous()) backward.Add(cursor.Current!);
			Assert.That(cursor.Current, Is.Null, label);
			backward.Reverse();
			Assert.That(forward, Has.Count.EqualTo(count), label);
			Assert.That(forward.SequenceEqual(backward), Is.True, label);
		}

		[Test]
		public void Test_Write_Map_Matches_The_Model([Range(0, 39)] int seed)
		{
			var rnd = new Random(seed);
			int size = seed % 4 == 0 ? 40 : 3_000;
			int widest = seed % 3 == 0 ? size : 1 + (size / 50);
			double ranges = seed % 5 == 0 ? 0 : seed % 5 == 1 ? 0.5 : 0.05;
			bool skips = seed % 2 == 0;

			var map = new FdbWriteMap();
			var model = new Model(size);
			var frozen = new List<(FdbWriteMap.OrderedView View, Model Model)>();
			int sequence = 0;
			for (int step = 0; step < 6_000; step++)
			{
				bool noConflict = skips && rnd.Next(4) == 0;
				if (rnd.NextDouble() < ranges)
				{
					int begin = rnd.Next(size), end = Math.Min(size, begin + 1 + rnd.Next(widest));
					var value = Mutation.ClearRange();
					map.SkipNextConflict = noConflict;
					map.MarkRange(K(begin), K(end), value);
					model.Mark(begin, end, value, noConflict);
				}
				else
				{
					int key = seed % 7 == 0 ? sequence++ % size : rnd.Next(size);
					var value = Mutation.Set(new Value(Slice.FromFixed32(step)));
					map.SkipNextConflict = noConflict;
					map.MarkPoint(K(key), K(key + 1), value);
					model.Mark(key, key + 1, value, noConflict);
				}

				if (rnd.Next(3) == 0)
				{
					int key = rnd.Next(size);
					if (!ReferenceEquals(map.FindCovering(K(key)), model.Cells[key].Value)) Assert.Fail($"step {step}: wrong write for {key}");
				}
				if (rnd.Next(300) == 0)
				{
					var view = map.GetView();
					Verify(view, model, $"step {step}");
					frozen.Add((view, model.Clone()));

					int key = rnd.Next(size);
					var from = new List<FdbWriteMap.Entry>();
					foreach (var e in view.From(K(key))) from.Add(e);
					var all = new List<FdbWriteMap.Entry>();
					foreach (var e in view) if (N(e.End) > key) all.Add(e);
					Assert.That(from.SequenceEqual(all), Is.True, $"step {step}: from {key}");

					foreach (var orEqual in new[] { false, true })
					{
						var cursor = map.GetCursor();
						FdbWriteMap.Entry? floor = null;
						foreach (var e in view) if (orEqual ? N(e.Begin) <= key : N(e.Begin) < key) floor = e;
						Assert.That(cursor.Seek(K(key), orEqual), Is.EqualTo(floor is not null));
						Assert.That(cursor.Current, Is.SameAs(floor));
					}
				}
			}

			Verify(map.GetView(), model, "end");
			foreach (var (view, expected) in frozen) Verify(view, expected, "a view does not change after later writes");

			var conflicts = new bool[size];
			foreach (var (begin, end) in map.GetConflictRanges()) for (int i = N(begin); i < N(end); i++) conflicts[i] = true;
			Assert.That(conflicts.SequenceEqual(model.Conflicts), Is.True, "conflict ranges");
		}

		[Test]
		public void Test_Write_Cost_Does_Not_Grow_With_The_Transaction()
		{
			foreach (var (name, run) in new (string, Action<FdbWriteMap, int>)[]
			{
				("read after each write", (map, i) => { map.MarkPoint(K(i * 7919 % 1_000_003), K((i * 7919 % 1_000_003) + 1), Mutation.Set(default)); _ = map.GetView(); }),
				("without conflict range", (map, i) => { map.SkipNextConflict = true; map.MarkPoint(K(i * 7919 % 1_000_003), K((i * 7919 % 1_000_003) + 1), Mutation.Set(default)); }),
				("clear range", (map, i) => map.MarkRange(K(i * 7919 % 1_000_003), K((i * 7919 % 1_000_003) + 3), Mutation.ClearRange())),
			})
			{
				var map = new FdbWriteMap();
				var sw = Stopwatch.StartNew();
				for (int i = 0; i < 50_000; i++) run(map, i);
				_ = map.GetConflictRanges();
				sw.Stop();
				Log($"{name}: {sw.Elapsed.TotalMilliseconds:N0} ms");
				// a cost that grows with the transaction takes more than a minute
				Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), name);
			}
		}

	}

}
