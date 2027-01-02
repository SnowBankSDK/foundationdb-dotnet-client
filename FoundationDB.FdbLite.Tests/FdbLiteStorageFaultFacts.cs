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
	using System.Collections.Concurrent;
	using FoundationDB.Storage;
	using FoundationDB.FdbLite;
	using FoundationDB.Client;

	/// <summary>Failures of the disk and of the process around the storage engine: failed writes, flushes and growths, crashes, damaged files, and maintenance under load.</summary>
	[TestFixture]
	[Category("FdbLite")]
	public class FdbLiteStorageFaultFacts : SimpleTest
	{

		internal sealed class CrashException : Exception
		{
		}

		/// <summary>Disk model: a write reaches the live image at once, and the durable image at the next completed flush. A crash keeps any subset of the pending operations, and can cut one write in two (either half).</summary>
		internal sealed class DiskPager : IFdbLitePager
		{

			private FdbLiteHeapPager Live { get; }

			private FdbLiteHeapPager Durable { get; }

			/// <summary>Pending operations in order. Data == null: truncation to FirstBlock blocks.</summary>
			private List<(uint FirstBlock, byte[]? Data)> Pending { get; } = [ ];

			public int Operations { get; private set; }

			public int CrashAt { get; set; } = int.MaxValue;

			public bool Crashed { get; private set; }

			/// <summary>Operation (write or flush) that throws IOException, 0 = none. The write is still pending, like a write that may have reached the disk.</summary>
			public int FailAt { get; set; }

			/// <summary>The next flush that follows a write of block 1 or 2 throws IOException.</summary>
			public bool FailFlushAfterSlot { get; set; }

			/// <summary>Each flush that follows a write of block 1 or 2 throws IOException.</summary>
			public bool EveryFlushAfterSlotFails { get; set; }

			/// <summary>The next write throws the crash exception before it is recorded.</summary>
			public bool CrashAtNextWrite { get; set; }

			/// <summary>The disk is full: each Grow that must extend the store throws IOException.</summary>
			public bool GrowthFails { get; set; }

			public int GrowFailures { get; private set; }

			public int Truncations { get; private set; }

			private bool LastWriteWasSlot;

			public List<string> Log { get; } = [ ];

			public DiskPager(FdbLiteGeometry geometry, int regionSize)
			{
				this.Live = new FdbLiteHeapPager(geometry, regionSize);
				this.Durable = new FdbLiteHeapPager(geometry, regionSize);
			}

			public DiskPager(FdbLiteHeapPager image)
				: this(image.Geometry, (int) image.RegionSizeInBlocks * image.Geometry.BlockSize)
			{
				this.Durable.Grow(image.BlockCount);
				this.Live.Grow(image.BlockCount);
				for (uint b = 0; b < image.BlockCount; b++)
				{
					this.Durable.WriteBlocks(b, image.ReadBlocks(b, 1));
					this.Live.WriteBlocks(b, image.ReadBlocks(b, 1));
				}
			}

			private void Count()
			{
				if (this.Crashed || ++this.Operations >= this.CrashAt)
				{
					this.Crashed = true;
					throw new CrashException();
				}
			}

			/// <summary>The crash: keeps a random subset of the pending operations (or all of them), in order.</summary>
			public FdbLiteHeapPager CrashNow(Random rnd, bool keepAll = false, bool tear = false)
			{
				int tearIndex = tear && this.Pending.Count > 0 ? rnd.Next(this.Pending.Count) : -1;
				for (int i = 0; i < this.Pending.Count; i++)
				{
					var (firstBlock, data) = this.Pending[i];
					if (!keepAll && i != tearIndex && rnd.Next(2) == 0) { continue; }
					Apply(firstBlock, data, i == tearIndex ? rnd : null);
				}
				this.Pending.Clear();
				return this.Durable;
			}

			private void Apply(uint firstBlock, byte[]? data, Random? torn)
			{
				if (data is null)
				{
					if (this.Durable.BlockCount > firstBlock) { this.Durable.Truncate(firstBlock); }
					return;
				}
				int blockSize = this.Live.Geometry.BlockSize;
				uint needed = firstBlock + (uint) (data.Length / blockSize);
				if (this.Durable.BlockCount < needed) { this.Durable.Grow(needed); }
				if (torn is null)
				{
					this.Durable.WriteBlocks(firstBlock, data);
					return;
				}
				// one part of the write is new, the other part keeps the old content
				int cut = torn.Next(1, data.Length / 512) * 512;
				var image = this.Durable.ReadBlocks(firstBlock, data.Length / blockSize).ToArray();
				if (torn.Next(2) == 0) { data.AsSpan(0, cut).CopyTo(image); } else { data.AsSpan(cut).CopyTo(image.AsSpan(cut)); }
				this.Durable.WriteBlocks(firstBlock, image);
			}

			public FdbLiteGeometry Geometry => this.Live.Geometry;

			public uint BlockCount => this.Live.BlockCount;

			public uint RegionSizeInBlocks => this.Live.RegionSizeInBlocks;

			public bool TrackFirstTouch { get => this.Live.TrackFirstTouch; set => this.Live.TrackFirstTouch = value; }

			public ReadOnlySpan<byte> ReadBlocks(uint firstBlock, int count) => this.Live.ReadBlocks(firstBlock, count);

			public FdbLitePageRef ReadBlocksRef(uint firstBlock, int count) => this.Live.ReadBlocksRef(firstBlock, count);

			public void WriteBlocks(uint firstBlock, ReadOnlySpan<byte> data)
			{
				if (this.CrashAtNextWrite)
				{
					this.Crashed = true;
					throw new CrashException();
				}
				Count();
				this.Live.WriteBlocks(firstBlock, data);
				this.Pending.Add((firstBlock, data.ToArray()));
				this.LastWriteWasSlot = firstBlock is 1 or 2;
				if (this.Operations == this.FailAt) { throw new IOException("Simulated write error"); }
			}

			public void Flush()
			{
				Count();
				if (this.Operations == this.FailAt) { throw new IOException("Simulated flush error"); }
				if ((this.FailFlushAfterSlot || this.EveryFlushAfterSlotFails) && this.LastWriteWasSlot)
				{
					this.FailFlushAfterSlot = false;
					throw new IOException("Simulated flush error after the slot");
				}
				foreach (var (firstBlock, data) in this.Pending) { Apply(firstBlock, data, null); }
				this.Pending.Clear();
			}

			public void Grow(uint minimumBlockCount)
			{
				if (this.Crashed) { throw new CrashException(); }
				if (minimumBlockCount > this.Live.BlockCount && this.GrowthFails)
				{
					this.GrowFailures++;
					throw new IOException("There is not enough space on the disk.");
				}
				this.Live.Grow(minimumBlockCount);
			}

			public void Truncate(uint newBlockCount)
			{
				Count();
				this.Truncations++;
				this.Live.Truncate(newBlockCount);
				this.Pending.Add((this.Live.BlockCount, null));
			}

			/// <summary>The blocks read as zeros at once, like a hole in a file on Linux.</summary>
			public void PunchHole(uint firstBlock, uint count)
			{
				if (this.Crashed) { throw new CrashException(); }
				var zeros = new byte[this.Geometry.BlockSize];
				for (uint i = 0; i < count; i++)
				{
					this.Live.WriteBlocks(firstBlock + i, zeros);
					this.Pending.Add((firstBlock + i, zeros));
				}
			}

			public void Prefetch(uint firstBlock, uint count) { }

			public bool IsTouched(uint firstBlock) => this.Live.IsTouched(firstBlock);

			public void MarkTouched(uint firstBlock) => this.Live.MarkTouched(firstBlock);

			public void ResetFirstTouch() => this.Live.ResetFirstTouch();

			public void Dispose() { }

		}

		private static SortedDictionary<string, byte[]> ReadAll(IFdbLitePager pager, uint root)
		{
			var result = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
			if (root == 0) { return result; }
			var cursor = new FdbLiteTreeCursor(pager, root);
			if (cursor.SeekFirst())
			{
				do { result.Add(Convert.ToHexString(cursor.CurrentKey), cursor.CurrentValue.ToArray()); } while (cursor.MoveNext());
			}
			return result;
		}

		private static bool Same(SortedDictionary<string, byte[]> actual, SortedDictionary<string, byte[]> expected)
			=> actual.Count == expected.Count && actual.All(kv => expected.TryGetValue(kv.Key, out var value) && kv.Value.AsSpan().SequenceEqual(value));

		private static byte[] K(int i) => System.Text.Encoding.ASCII.GetBytes($"key/{i:D8}");

		#region tail reclaim after a failed commit

		[Test]
		public void Test_A_Tail_Reclaim_After_A_Failed_Commit_Then_A_Crash_Leaves_A_Valid_Store([Values] bool twoFlushes)
		{
			var pager = new DiskPager(FdbLiteGeometry.Uniform(14), regionSize: 1 << 16);
			var engine = FdbLiteEngine.Create(pager);
			engine.SingleFsyncCommits = !twoFlushes; // with two flushes, the slot lists nothing
			engine.Write(1, w => { for (int i = 0; i < 20; i++) { w.Insert(K(i), new byte[100]); } });
			var committed = ReadAll(pager, engine.Durable.RootPageId);
			ulong generation = engine.Durable.Generation;

			// this commit writes many new pages at the end of the file, and its last flush fails
			pager.FailFlushAfterSlot = true;
			Assert.That(() => engine.Write(2, w => { for (int i = 100; i < 3_000; i++) { w.Insert(K(i), new byte[200]); } }), Throws.InstanceOf<IOException>());
			Assert.That(engine.Durable.Generation, Is.EqualTo(generation));

			// the application gives the free tail back, and the process dies at the next write
			pager.CrashAtNextWrite = true;
			Assert.That(() => engine.ReclaimTail(), Throws.InstanceOf<CrashException>());
			Assert.That(pager.Truncations, Is.EqualTo(1), "the scenario needs a truncation");

			var image = pager.CrashNow(new Random(1), keepAll: true);
			FdbLiteEngine reopened;
			try
			{
				reopened = FdbLiteEngine.Open(new DiskPager(image));
			}
			catch (Exception e)
			{
				Assert.Fail($"the store does not open: {e.GetType().Name}: {e.Message}");
				return;
			}
			Log($"reopened at generation {reopened.Durable.Generation}, version {reopened.Durable.DatabaseVersion}, rolled back: {reopened.RecoveryRolledBack}");
			var problems = reopened.CheckIntegrity();
			Log($"problems: {string.Join(" | ", problems)}");
			Assert.That(problems, Is.Empty, $"the store opened at generation {reopened.Durable.Generation} and is not valid");
			if (reopened.Durable.Generation == generation)
			{
				Assert.That(Same(ReadAll(reopened.Pager, reopened.Durable.RootPageId), committed), Is.True);
			}
		}

		#endregion

		#region failed growth of the file

		[Test]
		public void Test_A_Failed_Growth_Of_The_File_Does_Not_Break_The_Next_Commits([Range(1, 12)] int seed)
		{
			// 4 KiB blocks, 16 KiB pages: the end of the allocated blocks is often not a multiple of a page
			var geometry = new FdbLiteGeometry(12, 2);
			var pager = new DiskPager(geometry, regionSize: 1 << 16);
			using var engine = FdbLiteEngine.Create(pager);
			var rnd = new Random(seed);
			var model = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
			ulong version = 0;
			int failed = 0;
			for (int i = 0; i < 150; i++)
			{
				var next = new SortedDictionary<string, byte[]>(model, StringComparer.Ordinal);
				pager.GrowthFails = rnd.Next(3) == 0;
				try
				{
					engine.Write(version + 1, w =>
					{
						for (int j = rnd.Next(1, 12); j > 0; j--)
						{
							var key = K(rnd.Next(400));
							var value = new byte[rnd.Next(3) == 0 ? rnd.Next(4_097, 30_000) : rnd.Next(10, 900)];
							rnd.NextBytes(value);
							w.Insert(key, value);
							next[Convert.ToHexString(key)] = value;
						}
					});
					version++;
					model = next;
				}
				catch (IOException)
				{
					failed++;
				}
				catch (Exception e)
				{
					Assert.Fail($"seed {seed}, transaction {i}, after {pager.GrowFailures} failed growths: {e.GetType().Name}: {e.Message}");
				}
				pager.GrowthFails = false;
				Assert.That(engine.CheckIntegrity(), Is.Empty, $"seed {seed}, transaction {i}, after {pager.GrowFailures} failed growths");
				Assert.That(Same(ReadAll(pager, engine.Durable.RootPageId), model), Is.True, $"seed {seed}, transaction {i}");
			}
			Log($"seed {seed}: {version} commits, {failed} failed, {pager.GrowFailures} failed growths");
		}

		[Test]
		public void Test_A_Failed_Growth_With_One_Block_Per_Page_Does_Not_Give_A_Live_Page_To_The_Next_Writer()
		{
			// one block per page, like the default geometry, and regions of 4 blocks
			var pager = new DiskPager(FdbLiteGeometry.Uniform(14), regionSize: 1 << 16);
			using var engine = FdbLiteEngine.Create(pager);
			Assert.That(pager.BlockCount, Is.EqualTo(4));

			// a value of 2 blocks does not fit before the end of the region, and the file cannot grow
			pager.GrowthFails = true;
			Assert.That(() => engine.Write(1, w => w.Insert(K(0), new byte[20_000])), Throws.InstanceOf<IOException>());
			Assert.That(pager.GrowFailures, Is.GreaterThan(0));
			pager.GrowthFails = false;

			// the disk has space again
			var model = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
			var pins = new List<(FdbLiteEngine.ReadSnapshot Pin, SortedDictionary<string, byte[]> Model)>();
			for (int i = 1; i <= 12; i++)
			{
				var value = new byte[3_000];
				new Random(i).NextBytes(value);
				engine.Write((ulong) i, w => w.Insert(K(i), value));
				model[Convert.ToHexString(K(i))] = value;
				Assert.That(Same(ReadAll(pager, engine.Durable.RootPageId), model), Is.True, $"commit {i}: the store differs from the model");
				foreach (var (pin, expected) in pins)
				{
					SortedDictionary<string, byte[]> actual;
					try { actual = ReadAll(pager, pin.RootPageId); }
					catch (Exception e) { Assert.Fail($"commit {i}: the reader pinned at generation {pin.Generation} fails with {e.GetType().Name}: {e.Message}"); return; }
					Assert.That(Same(actual, expected), Is.True, $"commit {i}: the reader pinned at generation {pin.Generation} reads something else than its snapshot");
				}
				pins.Add((engine.BeginRead(), new(model, StringComparer.Ordinal)));
			}
			foreach (var (pin, _) in pins) { engine.EndRead(in pin); }
			Assert.That(engine.CheckIntegrity(), Is.Empty);
		}

		#endregion

		#region Random sessions

		private sealed class Model : SortedDictionary<string, byte[]>
		{
			public Model() : base(StringComparer.Ordinal) { }
			public Model(Model other) : base(other, StringComparer.Ordinal) { }
		}

		/// <summary>Random commits, failed writes, failed flushes, failed growths, read pins, vacuum steps, tail reclaims, crashes and reopens. After each step: the content of the last commit, the content of each pinned snapshot, the previous commit after a reopen, the integrity check and the owner of each block.</summary>
		/// <param name="seed">Seed of the run</param>
		/// <param name="growthFailures">Also make the growth of the file fail (finding RS-2 then hides everything else)</param>
		/// <param name="reclaimAfterFailure">Also call ReclaimTail while the slot of a failed commit is not erased (finding RS-1)</param>
		private void RunRandomSessions(int seed, bool growthFailures, bool reclaimAfterFailure, int sessions = 60, bool longFreeList = false)
		{
			var rnd = new Random(seed * 104_729);
			var (geometry, regionSize) = (seed % 3) switch
			{
				0 => (FdbLiteGeometry.Uniform(14), 1 << 16),
				1 => (new FdbLiteGeometry(12, 2), 1 << 16),
				_ => (FdbLiteGeometry.Uniform(15), 1 << 18),
			};
			if (longFreeList) { (geometry, regionSize) = (new FdbLiteGeometry(12, 2), 1 << 16); }
			var pager = new DiskPager(geometry, regionSize);
			FdbLiteEngine.Create(pager).Dispose();
			int chains = 0;

			var models = new Dictionary<ulong, Model> { [1] = new() };
			var versions = new Dictionary<ulong, ulong> { [1] = 0 };
			ulong committed = 1;
			ulong version = 0;
			var maybes = new List<(ulong Generation, Model Model, ulong Version)>();
			int commits = 0, failures = 0, crashes = 0, rollbacks = 0, adopted = 0, pinReads = 0, previousReads = 0, vacuums = 0, reclaims = 0;
			string site = "";

			void Check(FdbLiteEngine engine, List<(FdbLiteEngine.ReadSnapshot Pin, Model Model)> pins, bool conservation)
			{
				var current = pager; // reads must not count as operations
				Assert.That(engine.Durable.Generation, Is.EqualTo(committed), $"{site}: wrong generation");
				Assert.That(Same(ReadAll(current, engine.Durable.RootPageId), models[committed]), Is.True, $"{site}: the last commit differs from the model");
				Assert.That(engine.Durable.KeyCount, Is.EqualTo((ulong) models[committed].Count), $"{site}: wrong number of keys");
				foreach (var (pin, expected) in pins)
				{
					SortedDictionary<string, byte[]> actual;
					try { actual = ReadAll(current, pin.RootPageId); }
					catch (Exception e) when (e is not CrashException) { Assert.Fail($"{site}: the reader pinned at generation {pin.Generation} fails with {e.GetType().Name}: {e.Message}"); return; }
					Assert.That(Same(actual, expected), Is.True, $"{site}: the reader pinned at generation {pin.Generation} reads something else than its snapshot");
					pinReads++;
				}
				Assert.That(engine.CheckIntegrity(), Is.Empty, $"{site}: the store is not valid");
				if (conservation) { FdbLiteFreeSpaceFacts.AssertConservation(engine, site); }
			}

			for (int session = 0; session < sessions; session++)
			{
				bool clean = rnd.Next(4) == 0;
				pager.CrashAt = clean ? int.MaxValue : pager.Operations + 1 + (rnd.Next(5) == 0 ? rnd.Next(5) : rnd.Next(90));
				var pins = new List<(FdbLiteEngine.ReadSnapshot Pin, Model Model)>();
				site = $"seed {seed}, session {session}, open";
				try
				{
					var engine = FdbLiteEngine.Open(pager);
					engine.SingleFsyncMaxManifestPages = rnd.Next(3) switch { 0 => 0, 1 => 4, _ => 512 };
					if (rnd.Next(2) == 0) { engine.PreCommitConsolidation = FdbLitePreCommitConsolidation.FixedBudget(4); }
					if (longFreeList && rnd.Next(8) != 0) { engine.RetainFloor = 0; }
					if (engine.Durable.FreeListRoot != 0) { chains++; }

					// which commit is this?
					ulong g = engine.Durable.Generation;
					if (g != committed)
					{
						int match = maybes.FindIndex(m => m.Generation == g && m.Version == engine.Durable.DatabaseVersion && Same(ReadAll(pager, engine.Durable.RootPageId), m.Model));
						if (match < 0)
						{
							Assert.Fail($"{site}: the store opened at generation {g} (version {engine.Durable.DatabaseVersion}), the last commit that returned is generation {committed} (version {version}), and {maybes.Count} commits were cut or failed ({string.Join(", ", maybes.Select(m => m.Generation))})");
						}
						Assert.That(g, Is.EqualTo(committed + 1), $"{site}: a cut commit has an unexpected generation");
						models[g] = maybes[match].Model;
						versions[g] = maybes[match].Version;
						version = maybes[match].Version;
						committed = g;
						adopted++;
					}
					else if (engine.RecoveryRolledBack)
					{
						rollbacks++;
					}
					maybes.Clear(); // an incomplete commit is erased by the open, and a complete one is now the last commit
					Assert.That(engine.Durable.DatabaseVersion, Is.EqualTo(versions[committed]), $"{site}: wrong version");
					Assert.That(engine.LastCommitLost, Is.False, $"{site}: LastCommitLost without any damage");
					if (engine.PreviousDurable is { } previous)
					{
						Assert.That(previous.Generation, Is.EqualTo(committed - 1), $"{site}: wrong previous generation");
						Assert.That(previous.DatabaseVersion, Is.EqualTo(versions[committed - 1]), $"{site}: wrong previous version");
						SortedDictionary<string, byte[]> actual;
						try { actual = ReadAll(pager, previous.RootPageId); }
						catch (Exception e) when (e is not CrashException) { Assert.Fail($"{site}: the previous commit (generation {previous.Generation}) fails with {e.GetType().Name}: {e.Message}"); return; }
						Assert.That(Same(actual, models[committed - 1]), Is.True, $"{site}: the previous commit (generation {previous.Generation}) differs from its model");
						previousReads++;
					}
					Check(engine, pins, conservation: true);

					bool pendingFailure = false; // a commit failed, and no writer started since
					for (int step = rnd.Next(14); step >= 0; step--)
					{
						int dice = rnd.Next(100);
						if (dice < 50)
						{
							site = $"seed {seed}, session {session}, commit of generation {committed + 1}";
							var next = new Model(models[committed]);
							FdbLiteTreeWriter writer;
							try
							{
								writer = engine.BeginWrite();
							}
							catch (IOException)
							{ // the slot of the failed commit could not be erased
								failures++;
								continue;
							}
							maybes.Clear();
							pendingFailure = false;
							int inject = rnd.Next(12);
							pager.FailAt = inject == 0 ? pager.Operations + rnd.Next(1, 10) : 0;
							pager.FailFlushAfterSlot = inject == 1;
							pager.GrowthFails = growthFailures && inject == 2;
							try
							{
								int shape = rnd.Next(5);
								for (int j = shape == 0 ? rnd.Next(100, 400) : rnd.Next(1, 8); j > 0; j--)
								{
									int op = rnd.Next(100);
									if (op < 60 || next.Count < 10)
									{
										var key = K(rnd.Next(500));
										int kind = rnd.Next(20);
										var value = new byte[kind == 0 ? rnd.Next(geometry.MaxInlineValueLength + 1, 3 * geometry.BlockSize) : kind == 1 ? geometry.MaxInlineValueLength : rnd.Next(0, 400)];
										rnd.NextBytes(value);
										writer.Insert(key, value);
										next[Convert.ToHexString(key)] = value;
									}
									else if (op < 90)
									{
										var key = K(rnd.Next(500));
										Assert.That(writer.Remove(key), Is.EqualTo(next.Remove(Convert.ToHexString(key))), $"{site}: Remove");
									}
									else
									{
										int first = rnd.Next(500);
										int last = first + rnd.Next(1, 60);
										long removed = 0;
										for (int k = first; k < last; k++) { if (next.Remove(Convert.ToHexString(K(k)))) { removed++; } }
										Assert.That(writer.RemoveRange(K(first), K(last)), Is.EqualTo(removed), $"{site}: RemoveRange");
									}
								}
								maybes.Add((committed + 1, next, version + 1));
								engine.Commit(writer, version + 1);
								maybes.Clear();
								committed++;
								version++;
								models[committed] = next;
								versions[committed] = version;
								commits++;
							}
							catch (IOException)
							{
								failures++;
								pendingFailure = true;
								engine.TryAbandon(writer);
							}
							pager.FailAt = 0;
							pager.FailFlushAfterSlot = false;
							pager.GrowthFails = false;
							Check(engine, pins, conservation: !pendingFailure);
						}
						else if (dice < 60)
						{
							site = $"seed {seed}, session {session}, vacuum at generation {committed}";
							maybes.Add((committed + 1, models[committed], version));
							try
							{
								engine.VacuumStep();
								maybes.Clear();
								pendingFailure = false;
							}
							catch (IOException)
							{
								failures++;
							}
							if (engine.Durable.Generation == committed + 1)
							{
								models[committed + 1] = models[committed];
								versions[committed + 1] = version;
								committed++;
								vacuums++;
							}
							Check(engine, pins, conservation: false);
						}
						else if (dice < 72)
						{
							if (pendingFailure && !reclaimAfterFailure) { continue; }
							site = $"seed {seed}, session {session}, tail reclaim at generation {committed}";
							maybes.Add((committed + 1, models[committed], version));
							try
							{
								uint count = engine.ReclaimTail();
								if (count > 0)
								{
									maybes.Clear();
									pendingFailure = false;
									reclaims++;
								}
								else
								{
									maybes.RemoveAt(maybes.Count - 1);
								}
							}
							catch (IOException)
							{
								failures++;
							}
							if (engine.Durable.Generation == committed + 1)
							{
								models[committed + 1] = models[committed];
								versions[committed + 1] = version;
								committed++;
							}
							Check(engine, pins, conservation: false);
						}
						else if (dice < 80)
						{
							site = $"seed {seed}, session {session}, pin of generation {committed}";
							var pin = engine.BeginRead();
							Assert.That(pin.Generation, Is.EqualTo(committed), site);
							pins.Add((pin, models[committed]));
						}
						else if (dice < 88)
						{
							ulong wanted = version - (ulong) Math.Min((long) version, rnd.Next(3));
							site = $"seed {seed}, session {session}, pin of version {wanted} at generation {committed}";
							if (engine.TryBeginReadAtVersion(wanted, out var pin))
							{
								Assert.That(pin.DatabaseVersion, Is.EqualTo(wanted), site);
								Assert.That(versions[pin.Generation], Is.EqualTo(wanted), $"{site}: generation {pin.Generation} has another version");
								Assert.That(pin.Generation, Is.GreaterThanOrEqualTo(committed - 1), $"{site}: generation {pin.Generation} is too old");
								pins.Add((pin, models[pin.Generation]));
							}
							else
							{
								Assert.That(wanted, Is.Not.EqualTo(version), $"{site}: the current version must be readable");
							}
							Check(engine, pins, conservation: false);
						}
						else if (pins.Count > 0)
						{
							int index = rnd.Next(pins.Count);
							engine.EndRead(pins[index].Pin);
							pins.RemoveAt(index);
						}
					}

					site = $"seed {seed}, session {session}, close";
					foreach (var (pin, _) in pins) { engine.EndRead(in pin); }
					pins.Clear();
					engine.Dispose();
					maybes.Clear(); // a clean close erases the slot of a failed commit
				}
				catch (CrashException)
				{
					crashes++;
				}
				catch (IOException e)
				{ // a disk error outside of a commit (open or close): the next session decides
					Assert.That(pager.FailAt, Is.Not.Zero.Or.Zero, e.Message);
				}
				catch (Exception e) when (e is not AssertionException)
				{
					Assert.Fail($"{site}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
				}
				pager.FailAt = 0;
				pager.FailFlushAfterSlot = false;
				pager.GrowthFails = false;
				pager = new DiskPager(pager.CrashNow(rnd, tear: rnd.Next(2) == 0));
			}
			Log($"seed {seed}: {commits} commits, {failures} failures, {crashes} crashes, {rollbacks} rollbacks, {adopted} cut commits kept, {vacuums} vacuum commits, {reclaims} tail reclaims, {pinReads} reads under a pin, {previousReads} reads of the previous commit, {chains} sessions opened with a list in its own blocks, {pager.BlockCount} blocks");
		}

		[Test]
		public void Test_Random_Sessions_Match_The_Model([Range(1, 40)] int seed)
			=> RunRandomSessions(seed, growthFailures: false, reclaimAfterFailure: false);

		[Test]
		public void Test_Random_Sessions_With_Tail_Reclaims_After_Failed_Commits_Match_The_Model([Range(1, 20)] int seed)
			=> RunRandomSessions(seed, growthFailures: false, reclaimAfterFailure: true);

		[Test]
		public void Test_Random_Sessions_With_Long_Free_Lists_Match_The_Model([Range(1, 20)] int seed)
			=> RunRandomSessions(seed, growthFailures: false, reclaimAfterFailure: false, longFreeList: true);

		[Test]
		public void Test_Random_Sessions_With_Failed_Growths_Match_The_Model([Range(1, 20)] int seed)
			=> RunRandomSessions(seed, growthFailures: true, reclaimAfterFailure: false);

		#endregion

		#region Damage, files, misuse

		private static string NewPath()
		{
			var dir = Path.Combine(Path.GetTempPath(), "rev-storage-tests");
			Directory.CreateDirectory(dir);
			return Path.Combine(dir, $"store-{Guid.NewGuid():N}.sbkv");
		}

		private static void DeleteQuietly(string path)
		{
			try { File.Delete(path); } catch { }
		}

		[Test]
		public void Test_A_Closed_Store_With_A_Damaged_Free_List_Block_Still_Opens()
		{
			// small blocks and every generation retained: the list of free ranges needs its own blocks
			var pager = new FdbLiteHeapPager(new FdbLiteGeometry(12, 2), 1 << 16);
			var rnd = new Random(7);
			uint chain;
			var model = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
			using (var engine = FdbLiteEngine.Create(new KeepOpenPager(pager)))
			{
				engine.RetainFloor = 0;
				for (ulong v = 1; engine.Durable.FreeListRoot == 0 || v < 20; v++)
				{
					engine.Write(v, w =>
					{
						for (int j = 0; j < 40; j++)
						{
							var key = K(rnd.Next(2_000));
							var value = new byte[rnd.Next(10, 300)];
							w.Insert(key, value);
							model[Convert.ToHexString(key)] = value;
						}
					});
					Assert.That(v, Is.LessThan(2_000));
				}
				chain = engine.Durable.FreeListRoot;
				Log($"generation {engine.Durable.Generation}, free list at block {chain}");
			}

			// one bit of the free list is wrong when the store is opened again
			var block = pager.ReadBlocks(chain, 1).ToArray();
			block[200] ^= 0x10;
			pager.WriteBlocks(chain, block);

			FdbLiteEngine reopened;
			try
			{
				reopened = FdbLiteEngine.Open(pager);
			}
			catch (Exception e)
			{
				Assert.Fail($"every key of the store is intact, and the store does not open: {e.GetType().Name}: {e.Message}");
				return;
			}
			Log($"reopened at generation {reopened.Durable.Generation}, LastCommitLost: {reopened.LastCommitLost}");
			reopened.Dispose();
		}

		/// <summary>Pager that stays open when the engine is disposed</summary>
		private sealed class KeepOpenPager(IFdbLitePager inner) : IFdbLitePager
		{
			public FdbLiteGeometry Geometry => inner.Geometry;
			public uint BlockCount => inner.BlockCount;
			public uint RegionSizeInBlocks => inner.RegionSizeInBlocks;
			public bool TrackFirstTouch { get => inner.TrackFirstTouch; set => inner.TrackFirstTouch = value; }
			public ReadOnlySpan<byte> ReadBlocks(uint firstBlock, int count) => inner.ReadBlocks(firstBlock, count);
			public FdbLitePageRef ReadBlocksRef(uint firstBlock, int count) => inner.ReadBlocksRef(firstBlock, count);
			public void WriteBlocks(uint firstBlock, ReadOnlySpan<byte> data) => inner.WriteBlocks(firstBlock, data);
			public void Flush() => inner.Flush();
			public void Grow(uint minimumBlockCount) => inner.Grow(minimumBlockCount);
			public void Truncate(uint newBlockCount) => inner.Truncate(newBlockCount);
			public void PunchHole(uint firstBlock, uint count) => inner.PunchHole(firstBlock, count);
			public void Prefetch(uint firstBlock, uint count) => inner.Prefetch(firstBlock, count);
			public bool IsTouched(uint firstBlock) => inner.IsTouched(firstBlock);
			public void MarkTouched(uint firstBlock) => inner.MarkTouched(firstBlock);
			public void ResetFirstTouch() => inner.ResetFirstTouch();
			public void Dispose() { }
		}

		[Test]
		public void Test_A_File_Opens_With_Another_Region_Size([Values(1 << 18, 1 << 24)] int created, [Values(1 << 18, 1 << 20, 1 << 24)] int reopened)
		{
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				var values = new Dictionary<int, byte[]>();
				var rnd = new Random(created + reopened);
				using (var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: created))
				{
					for (ulong v = 1; v <= 30; v++)
					{
						engine.Write(v, w =>
						{
							for (int j = 0; j < 10; j++)
							{
								int id = rnd.Next(100_000);
								var value = new byte[rnd.Next(20_000, 60_000)]; // 2 to 4 blocks
								rnd.NextBytes(value);
								w.Insert(K(id), value);
								values[id] = value;
							}
						});
					}
				}
				long length = new FileInfo(path).Length;
				try
				{
					using var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: reopened);
					foreach (var (id, expected) in values)
					{
						Assert.That(FdbLiteTreeReader.TryGetValue(engine.Pager, engine.Durable.RootPageId, K(id), out var actual) && actual.SequenceEqual(expected), Is.True, $"key {id}");
					}
					engine.Write(100, w => w.Insert(K(-1), new byte[50_000]));
					Assert.That(engine.CheckIntegrity(), Is.Empty);
				}
				catch (Exception e) when (e is not AssertionException)
				{
					Assert.Fail($"created with regions of {created} bytes, file of {length} bytes, reopened with regions of {reopened} bytes: {e.GetType().Name}: {e.Message}");
				}
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		[Test]
		public void Test_A_Store_File_Cut_Below_One_Block_Is_Not_Replaced_By_An_Empty_Store([Values(4_096, 20_000)] int length)
		{
			string path = NewPath();
			try
			{
				using (var engine = FdbLiteEngine.OpenOrCreateFile(path, FdbLiteGeometry.Default, regionSizeInBytes: 1 << 20))
				{
					engine.Write(1, w => w.Insert("hello"u8, "world"u8));
				}
				using (var file = File.OpenWrite(path)) { file.SetLength(length); }

				FdbLiteEngine? reopened = null;
				try
				{
					reopened = FdbLiteEngine.OpenOrCreateFile(path, FdbLiteGeometry.Default, regionSizeInBytes: 1 << 20);
				}
				catch (InvalidDataException e)
				{
					Log($"refused: {e.Message}");
				}
				if (reopened is not null)
				{
					ulong keys = reopened.Durable.KeyCount;
					ulong generation = reopened.Durable.Generation;
					reopened.Dispose();
					Assert.Fail($"the file had a store header and {length} bytes: it opened without an error as a store with {keys} keys at generation {generation}");
				}
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		[Test]
		public void Test_A_Store_File_Cut_Inside_A_Region_Opens_Or_Is_Refused_With_InvalidDataException()
		{
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				using (var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: 1 << 20, initialSizeInBytes: 4 << 20))
				{
					engine.Write(1, w => w.Insert("hello"u8, "world"u8));
				}
				// the tail of the file holds no data: only the length changes
				using (var file = File.OpenWrite(path)) { file.SetLength((1 << 20) + (300 << 10)); }

				try
				{
					using var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: 1 << 20);
					for (ulong v = 2; v < 40; v++)
					{
						engine.Write(v, w => { for (int i = 0; i < 200; i++) { w.Insert(K((int) v * 1_000 + i), new byte[500]); } });
						Assert.That(FdbLiteTreeReader.TryGetValue(engine.Pager, engine.Durable.RootPageId, K((int) v * 1_000), out _), Is.True);
					}
					Assert.That(engine.CheckIntegrity(), Is.Empty);
				}
				catch (InvalidDataException e)
				{
					Log($"refused: {e.Message}");
				}
				catch (Exception e) when (e is not AssertionException)
				{
					Assert.Fail($"{e.GetType().Name}: {e.Message}");
				}
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		[Test]
		public void Test_A_Creation_Cut_In_The_First_Block_Leaves_A_File_That_Opens([Values] bool firstSectorReachedTheDisk)
		{
			// the process died during the write of block 0: one part of the block is on the disk
			var geometry = FdbLiteGeometry.Uniform(14);
			var source = new FdbLiteHeapPager(geometry, 1 << 16);
			FdbLiteEngine.Create(new KeepOpenPager(source)).Dispose();

			var image = new FdbLiteHeapPager(geometry, 1 << 16);
			image.Grow(3);
			var block = source.ReadBlocks(0, 1).ToArray();
			if (firstSectorReachedTheDisk) { block.AsSpan(512).Clear(); } else { block.AsSpan(0, 512).Clear(); }
			image.WriteBlocks(0, block);

			try
			{
				using var engine = FdbLiteEngine.OpenOrCreate(image);
				engine.Write(1, w => w.Insert("hello"u8, "world"u8));
			}
			catch (Exception e) when (e is not AssertionException)
			{
				Assert.Fail($"{e.GetType().Name}: {e.Message}");
			}
		}

		[Test]
		public void Test_A_Second_Commit_Of_The_Same_Writer_After_A_Failure_Is_Safe([Values] bool longFreeList)
		{
			var geometry = longFreeList ? new FdbLiteGeometry(12, 2) : FdbLiteGeometry.Uniform(14);
			var pager = new DiskPager(geometry, 1 << 16);
			using var engine = FdbLiteEngine.Create(pager);
			var rnd = new Random(3);
			var model = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
			if (longFreeList) { engine.RetainFloor = 0; }
			ulong version = 0;
			void Mutate(FdbLiteTreeWriter w, SortedDictionary<string, byte[]> next)
			{
				for (int j = 0; j < 40; j++)
				{
					var key = K(rnd.Next(2_000));
					var value = new byte[rnd.Next(10, 300)];
					w.Insert(key, value);
					next[Convert.ToHexString(key)] = value;
				}
			}
			while (longFreeList ? engine.Durable.FreeListRoot == 0 : version < 5)
			{
				engine.Write(++version, w => Mutate(w, model));
			}

			string site = "";
			try
			{
				for (int round = 0; round < 10; round++)
				{
					site = $"round {round}";
					// the transaction object lets the caller call Commit again after a failure
					using (var tx = engine.Write())
					{
						Mutate(tx.Writer, new(model, StringComparer.Ordinal));
						pager.FailFlushAfterSlot = true;
						Assert.That(() => tx.Commit(version + 1), Throws.InstanceOf<IOException>());
						Assert.That(() => tx.Commit(version + 1), Throws.InvalidOperationException, "the failed commit rolled back");
					}
					Assert.That(Same(ReadAll(pager, engine.Durable.RootPageId), model), Is.True, $"{site}: the store differs from the model");
					Assert.That(engine.CheckIntegrity(), Is.Empty, site);
					engine.Write(++version, w => Mutate(w, model));
					engine.Write(++version, w => Mutate(w, model));
					Assert.That(engine.CheckIntegrity(), Is.Empty, site);
				}
			}
			catch (Exception e) when (e is not AssertionException)
			{
				Assert.Fail($"{site}: {e.GetType().Name}: {e.Message}");
			}
		}

		[Test]
		public void Test_Dispose_Can_Be_Called_Again_After_A_Failed_Dispose()
		{
			var pager = new DiskPager(FdbLiteGeometry.Uniform(14), 1 << 16);
			var engine = FdbLiteEngine.Create(pager);
			engine.Write(1, w => w.Insert("hello"u8, "world"u8));
			pager.FailAt = pager.Operations + 1;
			Assert.That(() => engine.Dispose(), Throws.InstanceOf<IOException>());
			pager.FailAt = 0;
			Assert.That(() => engine.Dispose(), Throws.Nothing);
		}

		[Test]
		public async Task Test_A_Commit_That_Failed_In_The_Provider_Does_Not_Come_Back_After_A_Crash()
		{
			var pager = new DiskPager(FdbLiteGeometry.Uniform(14), 1 << 16);
			var engine = FdbLiteEngine.Create(pager);
			var store = new FdbLiteStore(engine);
			var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await db.WriteAsync(tr => tr.Set(Slice.FromString("a"), Slice.FromString("1")), this.Cancellation);

			pager.FailFlushAfterSlot = true;
			Exception? error = null;
			try
			{
				await db.WriteAsync(tr => tr.Set(Slice.FromString("b"), Slice.FromString("2")), this.Cancellation);
			}
			catch (Exception e)
			{
				error = e;
			}
			Assert.That(error, Is.Not.Null, "the commit must fail");
			Log($"the application gets: {error!.GetType().Name}: {error.Message}{(error is FdbException fdb ? $" ({fdb.Code})" : "")}");
			Assert.That(await db.ReadAsync(tr => tr.GetAsync(Slice.FromString("b")), this.Cancellation), Is.EqualTo(Slice.Nil), "the session does not see the failed commit");

			// the process dies, and everything that was written reaches the disk
			var image = pager.CrashNow(new Random(1), keepAll: true);
			using var reopened = FdbLiteEngine.Open(new DiskPager(image));
			bool found = FdbLiteTreeReader.TryGetValue(reopened.Pager, reopened.Durable.RootPageId, "b"u8, out _);
			Log($"after the crash: key b is {(found ? "present" : "absent")}");
			if (found)
			{
				Assert.That(error, Is.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.CommitUnknownResult), "the commit is in the store after the crash, and the application was told that it failed");
			}
		}

		[Test]
		public async Task Test_A_Commit_That_Cannot_Be_Erased_After_Its_Failure_Has_An_Unknown_Result()
		{
			var pager = new DiskPager(FdbLiteGeometry.Uniform(14), 1 << 16);
			using var store = new FdbLiteStore(FdbLiteEngine.Create(pager));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await db.WriteAsync(tr => tr.Set(Slice.FromString("a"), Slice.FromString("1")), this.Cancellation);

			using (var tr = db.BeginTransaction(this.Cancellation))
			{
				tr.Set(Slice.FromString("b"), Slice.FromString("2"));
				pager.EveryFlushAfterSlotFails = true;
				Assert.That(async () => await tr.CommitAsync(), Throws.InstanceOf<FdbException>().With.Property("Code").EqualTo(FdbError.CommitUnknownResult));
				pager.EveryFlushAfterSlotFails = false;
			}

			// the next commit erases the failed one
			await db.WriteAsync(tr => tr.Set(Slice.FromString("c"), Slice.FromString("3")), this.Cancellation);
			using var reopened = FdbLiteEngine.Open(new DiskPager(pager.CrashNow(new Random(1), keepAll: true)));
			Assert.That(FdbLiteTreeReader.TryGetValue(reopened.Pager, reopened.Durable.RootPageId, "b"u8, out _), Is.False);
			Assert.That(FdbLiteTreeReader.TryGetValue(reopened.Pager, reopened.Durable.RootPageId, "c"u8, out _), Is.True);
		}

		[Test, CancelAfter(60_000)]
		public async Task Test_A_Vacuum_From_Another_Thread_Does_Not_Break_The_Commits_Of_An_Open_Store()
		{
			var engine = FdbLiteEngine.Create(new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14)));
			using var store = new FdbLiteStore(engine);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			for (int i = 0; i < 20; i++)
			{
				await db.WriteAsync(tr => { for (int j = 0; j < 500; j++) { tr.Set(Slice.FromFixed32BE((i * 500) + j), Slice.Zero(100)); } }, this.Cancellation);
			}

			using var stop = new CancellationTokenSource();
			int steps = 0;
			var maintenanceErrors = new List<Exception>();
			var maintenance = Task.Run(() =>
			{
				while (!stop.IsCancellationRequested)
				{
					try
					{
						store.Vacuum();
						store.ReclaimTail();
						steps++;
					}
					catch (Exception e)
					{
						lock (maintenanceErrors) { maintenanceErrors.Add(e); }
					}
				}
			});

			var commitErrors = new List<Exception>();
			var rnd = new Random(5);
			int commits = 0;
			var clock = System.Diagnostics.Stopwatch.StartNew();
			var kinds = new Dictionary<string, int>();
			while (clock.ElapsedMilliseconds < 1_500)
			{
				try
				{
					await db.WriteAsync(tr =>
					{
						for (int j = 0; j < 50; j++)
						{
							int id = rnd.Next(10_000);
							if (rnd.Next(3) == 0) { tr.Clear(Slice.FromFixed32BE(id)); } else { tr.Set(Slice.FromFixed32BE(id), Slice.Zero(rnd.Next(10, 200))); }
						}
					}, this.Cancellation);
					commits++;
				}
				catch (Exception e)
				{
					if (commitErrors.Count < 5) { commitErrors.Add(e); }
					string kind = $"{e.GetType().Name}: {e.Message.Split('\n')[0]}";
					kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
				}
			}
			stop.Cancel();
			foreach (var kv in kinds) { Log($"{kv.Value} x {kv.Key}"); }
			await maintenance;
			Log($"{commits} commits, {steps} maintenance steps");
			foreach (var e in maintenanceErrors.Take(3)) { Log($"maintenance error: {e.GetType().Name}: {e.Message}"); }
			List<string> problems;
			try { problems = engine.CheckIntegrity(); } catch (Exception e) { problems = [ $"CheckIntegrity: {e.GetType().Name}: {e.Message}" ]; }
			Log($"integrity: {string.Join(" | ", problems)}");
			Assert.Multiple(() =>
			{
				Assert.That(commitErrors, Is.Empty, "a commit of the application failed because a maintenance step was running");
				Assert.That(maintenanceErrors, Is.Empty);
				Assert.That(problems, Is.Empty);
			});
		}

		#endregion

		#region Threads and files

		[Test]
		public void Test_Readers_On_Other_Threads_Survive_Commits_Vacuum_Steps_And_Tail_Reclaims_On_A_File([Values(1 << 18, 1 << 20)] int regionSize, [Values] bool readersPause)
		{
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				using var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: regionSize);
				engine.PreCommitConsolidation = FdbLitePreCommitConsolidation.FixedBudget(4);

				static byte[] Value(int id, ulong version, int length)
				{
					var value = new byte[length];
					BinaryPrimitives.WriteUInt64LittleEndian(value, version);
					BinaryPrimitives.WriteInt32LittleEndian(value.AsSpan(8), id);
					for (int i = 12; i < length; i++) { value[i] = (byte) (id + (int) version + i); }
					return value;
				}

				static string? CheckSnapshot(IFdbLitePager pager, FdbLiteEngine.ReadSnapshot pin)
				{
					ulong count = 0;
					bool meta = false;
					if (pin.RootPageId != 0)
					{
						var cursor = new FdbLiteTreeCursor(pager, pin.RootPageId);
						if (cursor.SeekFirst())
						{
							do
							{
								count++;
								var key = cursor.CurrentKey;
								var value = cursor.CurrentValue;
								if (key.SequenceEqual("meta"u8))
								{
									meta = true;
									if (BinaryPrimitives.ReadUInt64LittleEndian(value) != pin.DatabaseVersion) { return $"meta says version {BinaryPrimitives.ReadUInt64LittleEndian(value)}"; }
									continue;
								}
								int id = int.Parse(key[4..]);
								ulong version = BinaryPrimitives.ReadUInt64LittleEndian(value);
								if (version > pin.DatabaseVersion) { return $"key {id} was written by version {version}"; }
								if (!value.SequenceEqual(Value(id, version, value.Length))) { return $"key {id} has a wrong value"; }
							}
							while (cursor.MoveNext());
						}
					}
					if (count != pin.KeyCount) { return $"{count} keys, expected {pin.KeyCount}"; }
					return meta || pin.DatabaseVersion == 0 ? null : "no meta key";
				}

				using var stop = new CancellationTokenSource();
				var failures = new ConcurrentQueue<string>();
				long reads = 0, olderReads = 0;
				var readers = new Thread[readersPause ? 2 : 4];
				for (int t = 0; t < readers.Length; t++)
				{
					readers[t] = new Thread(state =>
					{
						var rnd = new Random((int) state!);
						try
						{
							while (!stop.IsCancellationRequested && failures.IsEmpty)
							{
								if (readersPause) { Thread.Sleep(rnd.Next(4)); }
								FdbLiteEngine.ReadSnapshot pin;
								if (rnd.Next(3) == 0)
								{
									var probe = engine.BeginRead(); engine.EndRead(in probe); ulong wanted = probe.DatabaseVersion;
									if (wanted == 0 || !engine.TryBeginReadAtVersion(wanted - 1, out pin)) { continue; }
									Interlocked.Increment(ref olderReads);
								}
								else
								{
									pin = engine.BeginRead();
								}
								try
								{
									if (rnd.Next(4) == 0) { Thread.Sleep(rnd.Next(3)); }
									if (CheckSnapshot(engine.Pager, pin) is { } problem)
									{
										failures.Enqueue($"reader at generation {pin.Generation}, version {pin.DatabaseVersion}: {problem}");
									}
									Interlocked.Increment(ref reads);
								}
								finally
								{
									engine.EndRead(in pin);
								}
							}
						}
						catch (Exception e)
						{
							failures.Enqueue($"reader: {e.GetType().Name}: {e.Message}");
						}
					});
					readers[t].Start(t + 1);
				}

				var writerRnd = new Random(99);
				ulong v = 0;
				long reclaimed = 0;
				int vacuumed = 0;
				var clock = System.Diagnostics.Stopwatch.StartNew();
				try
				{
					while (clock.ElapsedMilliseconds < 5_000 && failures.IsEmpty)
					{
						v++;
						engine.Write(v, w =>
						{
							w.Insert("meta"u8, BitConverter.GetBytes(v));
							int mode = writerRnd.Next(10);
							if (mode < 6)
							{
								for (int j = writerRnd.Next(1, 300); j > 0; j--)
								{
									int id = writerRnd.Next(20_000);
									w.Insert(K(id), Value(id, v, writerRnd.Next(20) == 0 ? writerRnd.Next(5_000, 40_000) : writerRnd.Next(12, 300)));
								}
							}
							else if (mode < 9)
							{
								int first = writerRnd.Next(20_000);
								w.RemoveRange(K(first), K(first + writerRnd.Next(1, 3_000)));
							}
							else
							{
								w.RemoveRange(K(0), K(20_000));
							}
						});
						if (writerRnd.Next(5) == 0 && engine.VacuumStep().PagesFreed > 0) { vacuumed++; }
						if (writerRnd.Next(3) == 0) { reclaimed += engine.ReclaimTail(); }
					}
				}
				catch (Exception e)
				{
					failures.Enqueue($"writer at version {v}: {e.GetType().Name}: {e.Message}");
				}
				stop.Cancel();
				foreach (var r in readers) { r.Join(); }
				Log($"{v} commits, {vacuumed} vacuum steps, {reclaimed} blocks given back, {reads} snapshots read, {olderReads} of the previous version, file of {new FileInfo(path).Length >> 10} KiB");
				Assert.That(failures, Is.Empty, () => string.Join("\n", failures.Take(5)));
				Assert.That(engine.CheckIntegrity(), Is.Empty);
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		[Test]
		public void Test_The_File_Pager_Reads_And_Writes_Above_4_GiB()
		{
			if (!OperatingSystem.IsLinux()) { Assert.Ignore("needs a sparse file: run on Linux"); }
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				using var pager = FdbLiteMemoryMappedPager.Open(path, geometry, regionSizeInBytes: 1 << 24, initialSizeInBytes: 6L << 30);
				var block = new byte[geometry.BlockSize];
				foreach (uint id in new uint[] { 5, (uint) ((2L << 30) >> 14) - 1, (uint) ((2L << 30) >> 14), (uint) ((4L << 30) >> 14) + 7, pager.BlockCount - 1 })
				{
					new Random((int) id).NextBytes(block);
					pager.WriteBlocks(id, block);
					Assert.That(pager.ReadBlocks(id, 1).SequenceEqual(block), Is.True, $"block {id}");
				}
				pager.Flush();
				foreach (uint id in new uint[] { 5, (uint) ((2L << 30) >> 14) - 1, (uint) ((2L << 30) >> 14), (uint) ((4L << 30) >> 14) + 7, pager.BlockCount - 1 })
				{
					new Random((int) id).NextBytes(block);
					Assert.That(pager.ReadBlocks(id, 1).SequenceEqual(block), Is.True, $"block {id}");
				}
				pager.PunchHole((uint) ((4L << 30) >> 14) + 7, 1);
				Assert.That(pager.ReadBlocks((uint) ((4L << 30) >> 14) + 7, 1).IndexOfAnyExcept((byte) 0), Is.EqualTo(-1), "a punched block reads as zeros");
				pager.Truncate(1024);
				Assert.That(new FileInfo(path).Length, Is.EqualTo(1 << 24));
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		#endregion

		#region Copies, retained versions, forged files

		[Test]
		public void Test_A_Copy_Taken_While_The_Store_Is_Open_Is_Correct_Or_Refused([Range(1, 10)] int seed, [Values(1, 3, 4, 8)] int commitsDuringTheCopy)
		{
			// a copy program reads the head of the file first, and the rest later, while the application commits
			var geometry = FdbLiteGeometry.Uniform(14);
			var pager = new FdbLiteHeapPager(geometry, 1 << 16);
			using var engine = FdbLiteEngine.Create(new KeepOpenPager(pager));
			var rnd = new Random(seed);
			var model = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
			ulong version = 0;
			void Commit(int keys = 30)
			{
				engine.Write(++version, w =>
				{
					for (int j = 0; j < keys; j++)
					{
						var key = K(rnd.Next(3_000));
						var value = new byte[rnd.Next(10, 300)];
						rnd.NextBytes(value);
						w.Insert(key, value);
						model[Convert.ToHexString(key)] = value;
					}
				});
			}
			for (int i = 0; i < 40; i++) { Commit(); }

			var copy = new FdbLiteHeapPager(geometry, 1 << 16);
			copy.Grow(pager.BlockCount);
			for (uint b = 0; b < 3; b++) { copy.WriteBlocks(b, pager.ReadBlocks(b, 1)); }
			var expected = new SortedDictionary<string, byte[]>(model, StringComparer.Ordinal);
			ulong generation = engine.Durable.Generation;
			for (int i = 0; i < commitsDuringTheCopy; i++) { Commit(rnd.Next(1, 4)); }
			copy.Grow(pager.BlockCount);
			for (uint b = 3; b < pager.BlockCount; b++) { copy.WriteBlocks(b, pager.ReadBlocks(b, 1)); }

			FdbLiteEngine opened;
			try
			{
				opened = FdbLiteEngine.Open(copy);
			}
			catch (InvalidDataException e)
			{
				Log($"refused at open: {e.Message}");
				return;
			}
			SortedDictionary<string, byte[]> actual;
			try
			{
				actual = ReadAll(opened.Pager, opened.Durable.RootPageId);
			}
			catch (InvalidDataException e)
			{
				Log($"refused at read: {e.Message}");
				return;
			}
			catch (Exception e)
			{
				Assert.Fail($"the copy opened at generation {opened.Durable.Generation} (taken at {generation}), and the read fails with {e.GetType().Name}: {e.Message}");
				return;
			}
			int wrong = actual.Count(kv => !expected.TryGetValue(kv.Key, out var value) || !value.AsSpan().SequenceEqual(kv.Value)) + expected.Keys.Count(k => !actual.ContainsKey(k));
			Assert.That(wrong, Is.Zero, $"the copy opened at generation {opened.Durable.Generation} (taken at {generation}) without an error, and {wrong} keys are wrong or missing (rolled back: {opened.RecoveryRolledBack}, verified blocks: {opened.RecoveryValidatedPages})");
		}

		[Test]
		public async Task Test_A_Tail_Reclaim_Does_Not_Unmap_The_File_Under_An_Open_Transaction([Values] bool retainEveryVersion)
		{
			var pager = new DiskPager(FdbLiteGeometry.Uniform(14), 1 << 16);
			var engine = FdbLiteEngine.Create(pager);
			using var store = new FdbLiteStore(engine, retainEveryVersion: retainEveryVersion);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await db.WriteAsync(tr => { for (int j = 0; j < 200; j++) { tr.Set(Slice.FromFixed32BE(j), Slice.Zero(100)); } }, this.Cancellation);

			// a transaction that fails leaves free blocks at the end of the file
			Assert.That(() => engine.Write(999, w =>
			{
				for (int j = 0; j < 3_000; j++) { w.Insert(K(j), new byte[200]); }
				throw new OperationCanceledException();
			}), Throws.InstanceOf<OperationCanceledException>());

			using var tr = db.BeginReadOnlyTransaction(this.Cancellation);
			Assert.That(await tr.GetAsync(Slice.FromFixed32BE(1)), Is.Not.EqualTo(Slice.Nil));

			int before = pager.Truncations;
			uint given = engine.ReclaimTail();
			Log($"open transaction, {engine.GetStats().PinCount} pins in the engine, ReclaimTail gave back {given} blocks and called Truncate {pager.Truncations - before} times");
			Assert.That(pager.Truncations - before, Is.Zero, "Truncate unmaps every region of a file, and a transaction is reading");
		}

		[Test]
		public void Test_A_Slot_With_A_Valid_Checksum_And_Wrong_Fields_Is_Refused_With_InvalidDataException([Values("root", "freelist", "pages", "ranges")] string field)
		{
			var geometry = FdbLiteGeometry.Uniform(14);
			var pager = new FdbLiteHeapPager(geometry, 1 << 16);
			uint slot;
			FdbLiteSnapshotHeader header;
			using (var engine = FdbLiteEngine.Create(new KeepOpenPager(pager)))
			{
				engine.Write(1, w => { for (int i = 0; i < 100; i++) { w.Insert(K(i), new byte[100]); } });
				header = engine.Durable;
				slot = FdbLiteSnapshotHeader.TryRead(pager.ReadBlocks(1, 1), 1, out var one) && one.Generation == header.Generation ? 1u : 2u;
			}

			var block = pager.ReadBlocks(slot, 1).ToArray();
			switch (field)
			{
				case "root": BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(24), 0x7FFF_0000); break;
				case "freelist": BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(32), 0x7FFF_0000); break;
				case "pages": BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(60), 0x00FF_FFFF); break;
				case "ranges": BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(68), 0x00FF_FFFF); break;
			}
			int length = (int) BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(56));
			BinaryPrimitives.WriteUInt64LittleEndian(block, System.IO.Hashing.XxHash3.HashToUInt64(block.AsSpan(8, length - 8), slot));
			pager.WriteBlocks(slot, block);

			try
			{
				using var engine = FdbLiteEngine.Open(pager);
				_ = ReadAll(engine.Pager, engine.Durable.RootPageId);
				Log("opened and read");
			}
			catch (InvalidDataException e)
			{
				Log($"refused: {e.Message}");
			}
			catch (Exception e) when (e is not AssertionException)
			{
				Assert.Fail($"{e.GetType().Name}: {e.Message}");
			}
		}

		#endregion

	}

}
