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
	using FoundationDB.Storage;
	using FoundationDB.FdbLite;

	/// <summary>Random transactions, checked after each commit against an ordered dictionary: same keys, same values, a valid tree, and an owner for every block.</summary>
	[TestFixture]
	[Category("FdbLite")]
	public class FdbLiteRandomModelFacts : SimpleTest
	{

		private sealed class ByteArrayComparer : IComparer<byte[]>
		{
			public static readonly ByteArrayComparer Instance = new();

			public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y.AsSpan());
		}

		/// <summary>Creates the key number <paramref name="id"/>: most are short with a shared prefix, some are medium, and a few have the maximum length</summary>
		private static byte[] MakeKey(int id, int seed, int maxKeyLength)
		{
			var rnd = new Random((id * 7919) + seed);
			int shape = rnd.Next(100);
			int length = shape < 60 ? rnd.Next(8, 40) : shape < 75 ? 204 : shape < 95 ? rnd.Next(300, 3_000) : maxKeyLength;
			var key = new byte[length];
			if (shape is < 60 or >= 75 and < 95)
			{
				rnd.NextBytes(key);
			}
			key[0] = (byte) (shape < 60 ? 0x42 : shape < 75 ? 0x50 : shape < 95 ? 0x60 : 0x70);
			key[1] = (byte) rnd.Next(4);
			BinaryPrimitives.WriteInt32BigEndian(key.AsSpan(shape is >= 75 and < 95 ? 2 : length - 4), id);
			return key;
		}

		private static byte[] MakeValue(Random rnd, FdbLiteGeometry geometry)
		{
			int kind = rnd.Next(100);
			var value = new byte[kind < 60 ? rnd.Next(0, 60) : kind < 90 ? rnd.Next(100, 700) : kind < 95 ? geometry.MaxInlineValueLength : rnd.Next(geometry.MaxInlineValueLength + 1, 3 * geometry.BlockSize)];
			rnd.NextBytes(value);
			return value;
		}

		private static void Verify(FdbLiteEngine engine, SortedDictionary<byte[], byte[]> model, string site)
		{
			uint root = engine.Durable.RootPageId;
			Assert.That(engine.CheckIntegrity(), Is.Empty, $"{site}: the store is not valid");
			Assert.That(engine.Durable.KeyCount, Is.EqualTo((ulong) model.Count), $"{site}: wrong number of keys");

			var cursor = new FdbLiteTreeCursor(engine.Pager, root);
			bool found = root != 0 && cursor.SeekFirst();
			foreach (var (key, value) in model)
			{
				if (!found || !cursor.CurrentKey.SequenceEqual(key) || !cursor.CurrentValue.SequenceEqual(value))
				{
					Assert.Fail($"{site}: the scan differs from the model at key {Convert.ToHexString(key.AsSpan(0, Math.Min(16, key.Length)))}, {key.Length} bytes");
				}
				found = cursor.MoveNext();
			}
			Assert.That(found, Is.False, $"{site}: the tree has keys that are not in the model");
		}

		[Test]
		public void Test_Random_Transactions_Match_The_Model([Range(1, 8)] int seed, [Values] bool withFailedWrites)
		{
			var geometry = TestGeometries.All.ElementAt(seed % 4);
			var pager = new FailingPager(new FdbLiteHeapPager(geometry));
			using var engine = FdbLiteEngine.Create(pager);

			var rnd = new Random(seed);
			var keys = Enumerable.Range(0, 1_500).Select(i => MakeKey(i, seed, geometry.MaxKeyLength)).ToArray();
			var sorted = keys.Order(ByteArrayComparer.Instance).ToArray();
			var model = new SortedDictionary<byte[], byte[]>(ByteArrayComparer.Instance);
			ulong version = 0;
			int failed = 0;

			for (int i = 0; i < 40; i++)
			{
				var next = new SortedDictionary<byte[], byte[]>(model, ByteArrayComparer.Instance);
				int mode = rnd.Next(4); // 0: mixed, 1: sequential inserts, 2: single removes, 3: range clears
				int start = rnd.Next(sorted.Length);
				int count = rnd.Next(1, 300);
				pager.WritesBeforeFailure = withFailedWrites && rnd.Next(3) == 0 ? rnd.Next(1, 60) : -1;
				try
				{
					engine.Write(version + 1, writer =>
					{
						for (int j = 0; j < count; j++)
						{
							int dice = rnd.Next(100);
							if (mode == 1 || (mode == 0 && dice < 65))
							{
								var key = mode == 1 ? sorted[(start + j) % sorted.Length] : keys[rnd.Next(keys.Length)];
								var value = MakeValue(rnd, geometry);
								writer.Insert(key, value);
								next[key] = value;
							}
							else if (mode == 2 || dice < 90)
							{
								var key = mode == 2 ? sorted[(start + j) % sorted.Length] : keys[rnd.Next(keys.Length)];
								Assert.That(writer.Remove(key), Is.EqualTo(next.Remove(key)));
							}
							else
							{
								int first = rnd.Next(sorted.Length - 1);
								int last = Math.Min(sorted.Length - 1, first + rnd.Next(1, rnd.Next(2) == 0 ? 8 : 300));
								int removed = 0;
								for (int k = first; k < last; k++)
								{
									if (next.Remove(sorted[k])) { removed++; }
								}
								Assert.That(writer.RemoveRange(sorted[first], sorted[last]), Is.EqualTo(removed));
							}
						}
					});
					version++;
					model = next;
				}
				catch (IOException)
				{ // the transaction has no effect
					failed++;
				}
				pager.WritesBeforeFailure = -1;

				string site = $"seed {seed}, transaction {i}";
				Verify(engine, model, site);
				if (engine.Durable.DatabaseVersion == version && ReferenceEquals(model, next))
				{ // the blocks of a failed transaction are free, but the durable frontier only includes them after the next commit
					FdbLiteFreeSpaceFacts.AssertConservation(engine, site);
				}
			}
			Log($"# {version} commits, {failed} failed, {model.Count} keys");
		}

		/// <summary>Pager with a disk that can be full after a given number of writes, where the blocks given back to the system are zeros (like a file on Linux)</summary>
		internal sealed class FailingPager(IFdbLitePager inner) : IFdbLitePager
		{

			/// <summary>Number of writes that succeed before the next one fails, or a negative number when all succeed</summary>
			public int WritesBeforeFailure { get; set; } = -1;

			/// <summary>Number of reads</summary>
			public int Reads { get; set; }

			public FdbLiteGeometry Geometry => inner.Geometry;

			public uint BlockCount => inner.BlockCount;

			public uint RegionSizeInBlocks => inner.RegionSizeInBlocks;

			public bool TrackFirstTouch { get => inner.TrackFirstTouch; set => inner.TrackFirstTouch = value; }

			public void WriteBlocks(uint firstBlock, ReadOnlySpan<byte> data)
			{
				if (this.WritesBeforeFailure == 0)
				{
					throw new IOException("There is not enough space on the disk.");
				}
				if (this.WritesBeforeFailure > 0)
				{
					this.WritesBeforeFailure--;
				}
				inner.WriteBlocks(firstBlock, data);
			}

			public ReadOnlySpan<byte> ReadBlocks(uint firstBlock, int count)
			{
				this.Reads++;
				return inner.ReadBlocks(firstBlock, count);
			}

			public FdbLitePageRef ReadBlocksRef(uint firstBlock, int count) => inner.ReadBlocksRef(firstBlock, count);

			public void Flush() => inner.Flush();

			public void Grow(uint minimumBlockCount) => inner.Grow(minimumBlockCount);

			public void Truncate(uint newBlockCount) => inner.Truncate(newBlockCount);

			public void PunchHole(uint firstBlock, uint count)
			{
				var zeros = new byte[inner.Geometry.BlockSize];
				for (uint i = 0; i < count; i++) inner.WriteBlocks(firstBlock + i, zeros);
			}

			public void Prefetch(uint firstBlock, uint count) => inner.Prefetch(firstBlock, count);

			public bool IsTouched(uint firstBlock) => inner.IsTouched(firstBlock);

			public void MarkTouched(uint firstBlock) => inner.MarkTouched(firstBlock);

			public void ResetFirstTouch() => inner.ResetFirstTouch();

			public void Dispose() => inner.Dispose();

		}

	}

}
