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
	using System.IO.Hashing;
	using FoundationDB.Storage;
	using FoundationDB.FdbLite;
	using FoundationDB.Client;
	using DiskPager = FdbLiteStorageFaultFacts.DiskPager;
	using CrashException = FdbLiteStorageFaultFacts.CrashException;

	/// <summary>Failures and crashes in every step of a session: open, repair of the free list, commit, vacuum, tail reclaim and close.</summary>
	[TestFixture]
	[Category("FdbLite")]
	public class FdbLiteMaintenanceFaultFacts : SimpleTest
	{

		#region helpers

		private sealed class Model : SortedDictionary<string, byte[]>
		{
			public Model() : base(StringComparer.Ordinal) { }
			public Model(Model other) : base(other, StringComparer.Ordinal) { }
		}

		private static byte[] K(int i) => System.Text.Encoding.ASCII.GetBytes($"key/{i:D8}");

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

		private static FdbLiteHeapPager CopyOf(IFdbLitePager source)
		{
			var copy = new FdbLiteHeapPager(source.Geometry, (int) source.RegionSizeInBlocks * source.Geometry.BlockSize);
			copy.Grow(source.BlockCount);
			for (uint b = 0; b < source.BlockCount; b++) { copy.WriteBlocks(b, source.ReadBlocks(b, 1)); }
			return copy;
		}

		/// <summary>Pager that forwards everything, with hooks. It stays open when the engine is disposed, unless asked.</summary>
		private sealed class HookPager(IFdbLitePager inner) : IFdbLitePager
		{
			public Action<uint>? BeforeWrite { get; set; }
			public Action? BeforeFlush { get; set; }
			public Action? OnDispose { get; set; }
			public bool TruncateFails { get; set; }
			public bool Disposed { get; private set; }
			public int ReadsAfterDispose;
			public int WritesAfterDispose;

			public FdbLiteGeometry Geometry => inner.Geometry;
			public uint BlockCount => inner.BlockCount;
			public uint RegionSizeInBlocks => inner.RegionSizeInBlocks;
			public bool TrackFirstTouch { get => inner.TrackFirstTouch; set => inner.TrackFirstTouch = value; }
			public ReadOnlySpan<byte> ReadBlocks(uint firstBlock, int count)
			{
				if (this.Disposed) { Interlocked.Increment(ref this.ReadsAfterDispose); }
				return inner.ReadBlocks(firstBlock, count);
			}
			public FdbLitePageRef ReadBlocksRef(uint firstBlock, int count)
			{
				if (this.Disposed) { Interlocked.Increment(ref this.ReadsAfterDispose); }
				return inner.ReadBlocksRef(firstBlock, count);
			}
			public void WriteBlocks(uint firstBlock, ReadOnlySpan<byte> data)
			{
				if (this.Disposed) { Interlocked.Increment(ref this.WritesAfterDispose); }
				this.BeforeWrite?.Invoke(firstBlock);
				inner.WriteBlocks(firstBlock, data);
			}
			public void Flush()
			{
				this.BeforeFlush?.Invoke();
				inner.Flush();
			}
			public void Grow(uint minimumBlockCount) => inner.Grow(minimumBlockCount);
			public void Truncate(uint newBlockCount)
			{
				if (this.TruncateFails) { throw new IOException("Simulated truncation error"); }
				inner.Truncate(newBlockCount);
			}
			public void PunchHole(uint firstBlock, uint count) => inner.PunchHole(firstBlock, count);
			public void Prefetch(uint firstBlock, uint count) => inner.Prefetch(firstBlock, count);
			public bool IsTouched(uint firstBlock) => inner.IsTouched(firstBlock);
			public void MarkTouched(uint firstBlock) => inner.MarkTouched(firstBlock);
			public void ResetFirstTouch() => inner.ResetFirstTouch();
			public void Dispose()
			{
				this.OnDispose?.Invoke();
				this.Disposed = true;
			}
		}

		private static string NewPath()
		{
			string dir = Path.Combine(Path.GetTempPath(), "fdblite-maintenance");
			Directory.CreateDirectory(dir);
			return Path.Combine(dir, $"m-{Guid.NewGuid():N}.sbkv");
		}

		private static void DeleteQuietly(string path)
		{
			try { File.Delete(path); } catch { }
		}

		/// <summary>Newest valid slot of an image</summary>
		private static (uint Slot, FdbLiteSnapshotHeader Header) NewestSlot(IFdbLitePager image)
		{
			(uint, FdbLiteSnapshotHeader) best = default;
			for (uint slot = 1; slot <= 2; slot++)
			{
				if (FdbLiteSnapshotHeader.TryRead(image.ReadBlocks(slot, 1), slot, out var header) && header.Generation > best.Item2.Generation) { best = (slot, header); }
			}
			return best;
		}

		#endregion

		#region a crash during the repair of a damaged free list

		/// <summary>Closed store whose last commit took one flush and has its free list in its own blocks.</summary>
		private FdbLiteHeapPager BuildClosedStoreWithAChain(out Model model, out ulong generation, out uint chain)
		{
			var pager = new FdbLiteHeapPager(new FdbLiteGeometry(12, 2), 1 << 16);
			var rnd = new Random(7);
			model = new Model();
			using (var engine = FdbLiteEngine.Create(new HookPager(pager)))
			{
				engine.RetainFloor = 0;
				for (ulong v = 1; engine.Durable.FreeListRoot == 0 || v < 20; v++)
				{
					var m = model;
					engine.Write(v, w =>
					{
						for (int j = 0; j < 40; j++)
						{
							var key = K(rnd.Next(2_000));
							var value = new byte[rnd.Next(10, 300)];
							w.Insert(key, value);
							m[Convert.ToHexString(key)] = value;
						}
					});
					Assert.That(v, Is.LessThan(2_000));
				}
				chain = engine.Durable.FreeListRoot;
				generation = engine.Durable.Generation;
			}
			var (slot, header) = NewestSlot(pager);
			Assert.That(header.Generation, Is.EqualTo(generation));
			Assert.That(FdbLiteSnapshotHeader.ReadLists(pager.ReadBlocks(slot, 1)).Manifest.ExpectedHash, Is.Not.Zero, "the last commit must be a single-flush commit for this test");
			return pager;
		}

		[Test]
		public void Test_A_Crash_During_The_Repair_Of_A_Damaged_Free_List_Does_Not_Lose_The_Last_Commit()
		{
			var source = BuildClosedStoreWithAChain(out var model, out ulong generation, out uint chain);
			Log($"closed at generation {generation}, free list at block {chain}, {model.Count} keys");

			var outcomes = new Dictionary<string, int>();
			string? firstBad = null;
			int points = 0;
			for (int crashAt = 1; crashAt < 200; crashAt++)
			{
				var image = CopyOf(source);
				var block = image.ReadBlocks(chain, 1).ToArray();
				block[200] ^= 0x10;
				image.WriteBlocks(chain, block);

				var disk = new DiskPager(image);
				disk.CrashAt = disk.Operations + crashAt;
				try
				{
					var engine = FdbLiteEngine.Open(disk);
					Assert.That(engine.FreeListRebuilt, Is.True);
					Assert.That(Same(ReadAll(disk, engine.Durable.RootPageId), model), Is.True);
					break; // the open ended before the crash point: every point was visited
				}
				catch (CrashException)
				{
				}
				points++;

				for (int variant = 0; variant < 6; variant++)
				{
					// the same crash point, with several subsets of the writes that were not flushed
					var d2 = new DiskPager(CopyOf(source));
					{
						var img = CopyOf(source);
						var b = img.ReadBlocks(chain, 1).ToArray();
						b[200] ^= 0x10;
						img.WriteBlocks(chain, b);
						d2 = new DiskPager(img);
					}
					d2.CrashAt = d2.Operations + crashAt;
					try { FdbLiteEngine.Open(d2); } catch (CrashException) { }
					var rnd = new Random(variant * 31 + crashAt);
					var after = d2.CrashNow(rnd, keepAll: variant == 0, tear: variant >= 4);

					string outcome;
					try
					{
						using var reopened = FdbLiteEngine.Open(new DiskPager(after));
						if (reopened.Durable.Generation < generation)
						{
							outcome = $"opened at generation {(long) reopened.Durable.Generation - (long) generation:+0;-0} (RolledBack={reopened.RecoveryRolledBack}, LastCommitLost={reopened.LastCommitLost})";
						}
						else
						{
							outcome = Same(ReadAll(reopened.Pager, reopened.Durable.RootPageId), model) ? "ok" : "opened with another content";
						}
					}
					catch (Exception e)
					{
						outcome = $"{e.GetType().Name}: {e.Message.Split('\n')[0]}";
						if (outcome.Length > 110) { outcome = outcome[..110]; }
					}
					outcomes[outcome] = outcomes.GetValueOrDefault(outcome) + 1;
					if (outcome != "ok") { firstBad ??= $"crash at operation {crashAt} of the open, variant {variant}: {outcome}"; }
				}
			}
			Log($"{points} crash points in the open of a closed store with one damaged free list block");
			foreach (var kv in outcomes) { Log($"  {kv.Value} x {kv.Key}"); }
			Assert.That(firstBad, Is.Null, "the store was closed at this commit, and every key is intact");
		}

		[Test]
		public void Test_A_Failed_Repair_Of_A_Damaged_Free_List_Does_Not_Lose_The_Last_Commit()
		{
			// same as the previous test without any crash: one write or one flush fails while the store repairs its free list,
			// Open throws IOException, and the process starts again. Everything that was written is on the disk.
			var source = BuildClosedStoreWithAChain(out var model, out ulong generation, out uint chain);
			var outcomes = new List<string>();
			string? firstBad = null;
			for (int failAt = 1; failAt < 50; failAt++)
			{
				var image = CopyOf(source);
				var block = image.ReadBlocks(chain, 1).ToArray();
				block[200] ^= 0x10;
				image.WriteBlocks(chain, block);

				var disk = new DiskPager(image);
				disk.FailAt = disk.Operations + failAt;
				string first;
				try
				{
					FdbLiteEngine.Open(disk);
					break; // the open ended before the failure point
				}
				catch (IOException e)
				{
					first = e.Message;
				}
				disk.FailAt = 0;

				var after = disk.CrashNow(new Random(1), keepAll: true);
				string outcome;
				try
				{
					using var reopened = FdbLiteEngine.Open(new DiskPager(after));
					outcome = reopened.Durable.Generation < generation ? $"opened at generation {(long) reopened.Durable.Generation - (long) generation:+0;-0} (RolledBack={reopened.RecoveryRolledBack}, LastCommitLost={reopened.LastCommitLost})"
						: Same(ReadAll(reopened.Pager, reopened.Durable.RootPageId), model) ? "ok" : "opened with another content";
				}
				catch (Exception e)
				{
					outcome = $"{e.GetType().Name}: {e.Message.Split('\n')[0]}";
				}
				outcomes.Add($"operation {failAt} of the open fails ({first}), next open: {outcome}");
				if (outcome != "ok") { firstBad ??= outcomes[^1]; }
			}
			foreach (var line in outcomes) { Log(line); }
			Assert.That(firstBad, Is.Null, "the store was closed at this commit, and every key is intact");
		}

		#endregion

		#region maintenance while the store closes

		[Test, CancelAfter(30_000)]
		public async Task Test_A_Vacuum_Does_Not_Run_In_The_Engine_While_The_Store_Closes()
		{
			var heap = new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14));
			var pager = new HookPager(heap);
			var engine = FdbLiteEngine.Create(pager);
			var store = new FdbLiteStore(engine);
			var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			for (int i = 0; i < 20; i++)
			{
				await db.WriteAsync(tr => { for (int j = 0; j < 500; j++) { tr.Set(Slice.FromFixed32BE((i * 500) + j), Slice.Zero(100)); } }, this.Cancellation);
			}
			await db.WriteAsync(tr => { for (int j = 0; j < 10_000; j += 2) { tr.Clear(Slice.FromFixed32BE(j)); } }, this.Cancellation);
			ulong before = engine.Durable.Generation;

			// the close stops in the write of the file header, as it does during a slow flush
			using var closing = new ManualResetEventSlim();
			using var resume = new ManualResetEventSlim();
			int disposeThread = 0;
			pager.BeforeWrite = block =>
			{
				if (block == 0 && Environment.CurrentManagedThreadId == Volatile.Read(ref disposeThread))
				{
					closing.Set();
					resume.Wait(10_000);
				}
			};
			var dispose = Task.Run(() =>
			{
				Volatile.Write(ref disposeThread, Environment.CurrentManagedThreadId);
				store.Dispose();
			});
			Assert.That(closing.Wait(10_000), Is.True, "Dispose did not reach the file header");

			// a maintenance timer fires now
			string outcome;
			var vacuum = Task.Run(() =>
			{
				try
				{
					var result = store.Vacuum();
					return $"returned ({result.InputPages} pages merged)";
				}
				catch (Exception e)
				{
					return $"{e.GetType().Name}: {e.Message.Split('\n')[0]}";
				}
			});
			bool ended = await Task.WhenAny(vacuum, Task.Delay(3_000)) == vacuum;
			outcome = ended ? await vacuum : "blocked until the close ended";
			ulong during = engine.Durable.Generation;
			resume.Set();
			await dispose;
			if (!ended) { outcome += ", then " + await vacuum; }
			Log($"Vacuum during Dispose: {outcome}; generation {before} -> {during} while Dispose was in the file header; {pager.ReadsAfterDispose} reads and {pager.WritesAfterDispose} writes after the pager was disposed");
			var file = FdbLiteFileHeader.Read(heap.ReadBlocks(0, 1));
			Log($"file header after the close: InUse={file.InUse}, LastGeneration={file.LastGeneration}, newest slot: generation {NewestSlot(heap).Header.Generation}");
			Assert.Multiple(() =>
			{
				Assert.That(during, Is.EqualTo(before), "a vacuum step committed a generation while Dispose was closing the engine");
				Assert.That(pager.ReadsAfterDispose + pager.WritesAfterDispose, Is.Zero, "the engine used the pager after Dispose (a file pager has unmapped its regions)");
				Assert.That(file.InUse, Is.False, "the store was closed, and the file says that a session died");
			});
		}

		[Test]
		public async Task Test_Maintenance_After_Dispose_Is_Refused_Before_It_Reaches_The_Engine()
		{
			var pager = new HookPager(new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14)));
			var store = new FdbLiteStore(FdbLiteEngine.Create(pager));
			var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await db.WriteAsync(tr => { for (int j = 0; j < 2_000; j++) { tr.Set(Slice.FromFixed32BE(j), Slice.Zero(100)); } }, this.Cancellation);
			await db.WriteAsync(tr => { for (int j = 0; j < 2_000; j += 2) { tr.Clear(Slice.FromFixed32BE(j)); } }, this.Cancellation);
			store.Dispose();

			string vacuum, reclaim;
			try { store.Vacuum(); vacuum = "returned"; } catch (Exception e) { vacuum = $"{e.GetType().Name}: {e.Message.Split('\n')[0]}"; }
			try { store.ReclaimTail(); reclaim = "returned"; } catch (Exception e) { reclaim = $"{e.GetType().Name}: {e.Message.Split('\n')[0]}"; }
			Log($"Vacuum after Dispose: {vacuum}");
			Log($"ReclaimTail after Dispose: {reclaim}");
			Log($"{pager.ReadsAfterDispose} reads and {pager.WritesAfterDispose} writes after the pager was disposed");
			Assert.That(pager.ReadsAfterDispose + pager.WritesAfterDispose, Is.Zero, "the engine used the pager after Dispose");
		}

		#endregion

		#region region size in the header

		[Test]
		public void Test_A_Store_Only_Opens_With_The_Regions_Of_Its_Header([Values(1 << 16, 1 << 18, 1 << 20)] int regionSize)
		{
			var source = new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14), 1 << 18);
			using (var engine = FdbLiteEngine.Create(new HookPager(source)))
			{
				engine.Write(1, w => w.Insert(K(0), new byte[100]));
			}
			var other = new FdbLiteHeapPager(source.Geometry, regionSize);
			other.Grow(source.BlockCount);
			for (uint b = 0; b < source.BlockCount; b++) { other.WriteBlocks(b, source.ReadBlocks(b, 1)); }

			// with larger regions, a new page could cross the end of a region of the header, and the next open could not read it
			Assert.That(() => FdbLiteEngine.Open(other).Dispose(), regionSize == 1 << 18 ? Throws.Nothing : Throws.InstanceOf<InvalidDataException>());
		}

		[Test]
		public void Test_A_Store_File_Cut_Below_Its_Last_Commit_Is_Refused_At_Open()
		{
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				uint frontier;
				using (var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: 1 << 20))
				{
					for (ulong v = 1; v <= 20; v++)
					{
						engine.Write(v, w => { for (int i = 0; i < 400; i++) { w.Insert(K((int) v * 1_000 + i), new byte[500]); } });
					}
					frontier = engine.Durable.AllocationFrontier;
				}
				long length = new FileInfo(path).Length;
				// another program cut the file at a multiple of the region size, below the blocks in use
				using (var file = File.OpenWrite(path)) { file.SetLength(1 << 20); }
				Log($"file of {length} bytes, {frontier} blocks in use ({(long) frontier << 14} bytes), cut to {1 << 20} bytes");

				FdbLiteEngine? reopened = null;
				try
				{
					reopened = FdbLiteEngine.OpenOrCreateFile(path, geometry);
				}
				catch (InvalidDataException e)
				{
					Log($"refused: {e.Message}");
					return;
				}
				using (reopened)
				{
					int readable = 0, lost = 0;
					string? error = null;
					for (ulong v = 1; v <= 20; v++)
					{
						for (int i = 0; i < 400; i++)
						{
							try
							{
								if (FdbLiteTreeReader.TryGetValue(reopened.Pager, reopened.Durable.RootPageId, K((int) v * 1_000 + i), out _)) { readable++; } else { lost++; }
							}
							catch (Exception e)
							{
								lost++;
								error ??= $"{e.GetType().Name}: {e.Message.Split('\n')[0]}";
							}
						}
					}
					string write;
					try
					{
						reopened.Write(100, w => w.Insert(K(1), new byte[10]));
						write = "a commit succeeded";
					}
					catch (Exception e)
					{
						write = $"a commit fails with {e.GetType().Name}";
					}
					Assert.Fail($"the file lost {length - (1 << 20)} bytes of committed data, and it opened without an error (file is {new FileInfo(path).Length} bytes again, KeyCount {reopened.Durable.KeyCount}, LastCommitLost={reopened.LastCommitLost}): {readable} keys readable, {lost} not ({error}); {write}");
				}
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		[Test]
		public void Test_A_Store_File_Cut_Inside_A_Region_Of_Its_Last_Commit_Never_Opens()
		{
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				using (var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: 1 << 20))
				{
					engine.Write(1, w => { for (int i = 0; i < 1_000; i++) { w.Insert(K(i), new byte[500]); } });
					Assert.That(engine.Durable.AllocationFrontier, Is.InRange(25, 64), "the store must end inside the first region");
				}
				const int Length = (1 << 18) + 100;
				using (var file = File.OpenWrite(path)) { file.SetLength(Length); }

				for (int i = 0; i < 2; i++)
				{
					Assert.That(() => FdbLiteEngine.OpenOrCreateFile(path, geometry).Dispose(), Throws.InstanceOf<InvalidDataException>(), $"open {i}");
					Assert.That(new FileInfo(path).Length, Is.EqualTo(Length), "a failed open must not hide the damage from the next one");
				}
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		[Test]
		public void Test_A_Cut_Store_File_Never_Opens_With_An_Initial_Size([Values(1, 2, 20)] int blocksLeft)
		{
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				using (var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: 1 << 20))
				{
					engine.Write(1, w => { for (int i = 0; i < 1_000; i++) { w.Insert(K(i), new byte[500]); } });
					Assert.That(engine.Durable.AllocationFrontier, Is.GreaterThan(20));
				}
				long length = (long) blocksLeft << 14;
				using (var file = File.OpenWrite(path)) { file.SetLength(length); }

				for (int i = 0; i < 2; i++)
				{
					Assert.That(() => FdbLiteEngine.OpenOrCreateFile(path, geometry, initialSizeInBytes: 4 << 20).Dispose(), Throws.InstanceOf<InvalidDataException>(), $"open {i}");
					Assert.That(new FileInfo(path).Length, Is.EqualTo(length), "a failed open must not hide the damage from the next one");
				}
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		[Test]
		public void Test_The_Previous_Generation_Of_A_Cut_Store_File_Is_Readable_Or_Forgotten()
		{
			string path = NewPath(), copy = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				uint frontier;
				using (var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: 1 << 16))
				{
					engine.PreCommitConsolidation = FdbLitePreCommitConsolidation.Off;
					engine.Write(1, w => w.Insert(K(0), new byte[100]));
					engine.Write(2, w => { for (int i = 1; i < 1_000; i++) { w.Insert(K(i), new byte[500]); } });
					// these two commits free blocks in the middle of the file, and the last commit goes there
					engine.Write(3, w => w.Insert(K(0), new byte[101]));
					engine.Write(4, w => w.Insert(K(0), new byte[102]));
					engine.Write(5, w => w.RemoveRange(K(1), K(1_000)));
					frontier = engine.Durable.AllocationFrontier;
				}

				int accepted = 0;
				for (uint cut = frontier - 1; cut >= 3; cut--)
				{ // the last commit does not use these blocks, and the commit before it does
					File.Copy(path, copy, overwrite: true);
					using (var file = File.OpenWrite(copy)) { file.SetLength((long) cut << 14); }
					try
					{
						FdbLiteEngine.OpenOrCreateFile(copy, geometry).Dispose();
					}
					catch (InvalidDataException)
					{
						break;
					}
					accepted++;
					using var engine = FdbLiteEngine.OpenOrCreateFile(copy, geometry);
					Assert.That(ReadAll(engine.Pager, engine.Durable.RootPageId), Has.Count.EqualTo(1), $"cut at block {cut}");
					if (engine.PreviousDurable is { } previous)
					{
						Assert.That(() => ReadAll(engine.Pager, previous.RootPageId), Throws.Nothing, $"cut at block {cut} of {frontier}");
					}
				}
				Assert.That(accepted, Is.GreaterThan(0), "no cut kept the last commit: this test checks nothing");
			}
			finally
			{
				DeleteQuietly(path);
				DeleteQuietly(copy);
			}
		}

		[Test]
		public void Test_A_Damaged_Free_List_After_A_Crash_Does_Not_Lose_The_Last_Commit()
		{
			var image = BuildClosedStoreWithAChain(out var model, out ulong generation, out uint chain);
			var header = image.ReadBlocks(0, 1).ToArray();
			FdbLiteFileHeader.WriteSession(header, inUse: true, generation);
			image.WriteBlocks(0, header);
			var block = image.ReadBlocks(chain, 1).ToArray();
			block[200] ^= 0x10;
			image.WriteBlocks(chain, block);

			using var engine = FdbLiteEngine.Open(image);
			Assert.That(engine.FreeListRebuilt, Is.True);
			Assert.That(engine.RecoveryRolledBack, Is.False);
			Assert.That(engine.Durable.Generation, Is.EqualTo(generation + 1), "the repair adds one commit");
			Assert.That(Same(ReadAll(engine.Pager, engine.Durable.RootPageId), model), Is.True);
			Assert.That(engine.CheckIntegrity(), Is.Empty);
		}

		#endregion

		#region integrity check after a failed tail reclaim

		[Test]
		public void Test_The_Integrity_Check_Passes_After_A_Failed_Tail_Reclaim([Values] bool truncationFails)
		{
			var disk = new DiskPager(FdbLiteGeometry.Uniform(14), 1 << 16);
			var pager = new HookPager(disk);
			var engine = FdbLiteEngine.Create(pager);
			// the end of the file is free, and the last commit says so
			engine.Write(1, w => { for (int j = 0; j < 3_000; j++) { w.Insert(K(j), new byte[200]); } });
			engine.Write(2, w => w.RemoveRange(K(100), K(3_000)));
			engine.Write(3, w => w.Insert(K(1), new byte[10]));
			engine.Write(4, w => w.Insert(K(2), new byte[10]));
			Assert.That(engine.CheckIntegrity(), Is.Empty, "before the tail reclaim");

			bool failed = false;
			for (ulong v = 10; v < 60 && !failed; v++)
			{ // until the end of the file is free
				if (truncationFails) { pager.TruncateFails = true; } else { disk.FailFlushAfterSlot = true; }
				try { Assert.That(engine.ReclaimTail(), Is.Zero); } catch (IOException) { failed = true; }
				pager.TruncateFails = false;
				disk.FailFlushAfterSlot = false;
				if (!failed) { engine.Write(v, w => w.Remove(K((int) v))); }
			}
			Assert.That(failed, Is.True, "the tail reclaim did not fail");

			var problems = engine.CheckIntegrity();
			Log($"after the failed tail reclaim: {problems.Count} problems: {string.Join(" | ", problems)}");
			engine.Write(100, w => w.Insert(K(1), new byte[10]));
			var later = engine.CheckIntegrity();
			Log($"after the next commit: {later.Count} problems");
			Assert.That(later, Is.Empty);
			Assert.That(problems, Is.Empty, "the store is valid: the next commit and a reopen both pass the check");
		}

		#endregion

		#region the error that the application gets when the failed commit cannot be erased

		[Test]
		public async Task Test_A_Commit_That_Can_Come_Back_After_A_Crash_Is_Never_Reported_As_A_Plain_Failure()
		{
			var outcomes = new Dictionary<string, int>();
			string? bad = null;
			for (int seed = 0; seed < 40; seed++)
			{
				var pager = new DiskPager(FdbLiteGeometry.Uniform(14), 1 << 16);
				var store = new FdbLiteStore(FdbLiteEngine.Create(pager));
				var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
				await db.WriteAsync(tr => tr.Set(Slice.FromString("a"), Slice.FromString("1")), this.Cancellation);

				// the disk fails for a while: the flush of the commit, then each flush of the erase
				pager.EveryFlushAfterSlotFails = true;
				db.Options.DefaultRetryLimit = 2;
				Exception? error = null;
				int attempts = 0;
				try
				{
					await db.WriteAsync(tr => { attempts++; tr.Set(Slice.FromString("b"), Slice.FromString("2")); }, this.Cancellation);
				}
				catch (Exception e)
				{
					error = e;
				}
				Assert.That(error, Is.Not.Null, "the commit must fail");
				string told = error is FdbException fdb ? $"FdbException({fdb.Code})" : error!.GetType().Name;

				// the process dies: some of the writes that were not flushed are on the disk
				var image = pager.CrashNow(new Random(seed), keepAll: false);
				using var reopened = FdbLiteEngine.Open(new DiskPager(image));
				bool found = FdbLiteTreeReader.TryGetValue(reopened.Pager, reopened.Durable.RootPageId, "b"u8, out _);
				string outcome = $"the application gets {told} after {attempts} attempts, and after the crash key b is {(found ? "present" : "absent")}";
				outcomes[outcome] = outcomes.GetValueOrDefault(outcome) + 1;
				if (found && error is not FdbException { Code: FdbError.CommitUnknownResult }) { bad ??= $"seed {seed}: {outcome}: {error!.Message}"; }
			}
			foreach (var kv in outcomes) { Log($"{kv.Value} x {kv.Key}"); }
			Assert.That(bad, Is.Null, "the commit is in the store after the crash, and the application was told that it failed");
		}

		#endregion

		#region a crash during the creation

		[Test]
		public void Test_A_Crash_During_The_Creation_Leaves_A_File_That_Opens()
		{
			var outcomes = new Dictionary<string, int>();
			string? bad = null;
			for (int crashAt = 1; crashAt < 10; crashAt++)
			{
				bool ended = false;
				for (int variant = 0; variant < 8; variant++)
				{
					var disk = new DiskPager(FdbLiteGeometry.Uniform(14), 1 << 16);
					disk.CrashAt = crashAt;
					try
					{
						FdbLiteEngine.Create(disk).Dispose();
						ended = true;
						break;
					}
					catch (CrashException)
					{
					}
					var image = disk.CrashNow(new Random(variant), keepAll: variant == 0, tear: variant >= 5);
					string outcome;
					try
					{
						using var engine = FdbLiteEngine.OpenOrCreate(new DiskPager(image));
						engine.Write(1, w => w.Insert("hello"u8, "world"u8));
						outcome = "ok";
					}
					catch (Exception e)
					{
						outcome = $"{e.GetType().Name}: {e.Message.Split('\n')[0]} (file of {image.BlockCount} blocks)";
					}
					outcomes[outcome] = outcomes.GetValueOrDefault(outcome) + 1;
					if (outcome != "ok") { bad ??= $"crash at operation {crashAt} of the creation, variant {variant}: {outcome}"; }
				}
				if (ended) { break; }
			}
			foreach (var kv in outcomes) { Log($"{kv.Value} x {kv.Key}"); }
			Assert.That(bad, Is.Null, "the store never held a key, and the file must be deleted by hand");
		}

		#endregion

		#region the previous version after a vacuum step

		[Test]
		public async Task Test_A_Vacuum_Step_Keeps_The_Versions_Of_Open_Transactions()
		{
			using var store = new FdbLiteStore(FdbLiteEngine.Create(new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14))));
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			await db.WriteAsync(tr => { for (int j = 0; j < 10_000; j++) { tr.Set(Slice.FromFixed32BE(j), Slice.Zero(100)); } }, this.Cancellation);
			await db.WriteAsync(tr => { for (int j = 0; j < 10_000; j++) { if (j % 8 != 0) { tr.Clear(Slice.FromFixed32BE(j)); } } }, this.Cancellation);
			long previous = await db.ReadAsync(tr => tr.GetReadVersionAsync(), this.Cancellation);
			await db.WriteAsync(tr => tr.Set(Slice.FromFixed32BE(0), Slice.FromString("new")), this.Cancellation);

			async Task<string> ReadPrevious()
			{
				try
				{
					using var tr = db.BeginReadOnlyTransaction(this.Cancellation);
					tr.SetReadVersion(previous);
					var value = await tr.GetAsync(Slice.FromFixed32BE(0));
					return value.Count == 100 ? "readable" : $"wrong value ({value.Count} bytes)";
				}
				catch (FdbException e)
				{
					return e.Code is FdbError.TransactionTooOld ? "too old" : e.Message;
				}
			}

			string before = await ReadPrevious();
			using var open = db.BeginReadOnlyTransaction(this.Cancellation);
			open.SetReadVersion(previous);
			_ = await open.GetAsync(Slice.FromFixed32BE(8));
			var outcome = store.Vacuum();
			Assert.That(await open.GetAsync(Slice.FromFixed32BE(0)), Is.EqualTo(Slice.Zero(100)), "the transaction started before the vacuum step");
			string after = await ReadPrevious();
			open.Dispose();
			store.Vacuum();
			string closed = await ReadPrevious();
			Log($"read at the previous version: {before} before the vacuum step, {after} after it ({outcome.InputPages} pages merged)");
			Assert.That(before, Is.EqualTo("readable"));
			Assert.That(outcome.InputPages, Is.GreaterThan(0), "the vacuum step had nothing to do");
			Assert.That(after, Is.EqualTo("readable"), "another transaction holds this version");
			Assert.That(closed, Is.AnyOf("readable", "too old"));
		}

		#endregion

		#region random sessions with more failure points

		/// <summary>The random sessions of FdbLiteStorageFaultFacts, with failures in every step (vacuum, tail reclaim, close, open), failed erases, failed truncations, and the rule that a failed commit whose slot was erased never comes back.</summary>
		private void RunSessions(int seed, bool growthFailures, bool longFreeList, bool damageChains, int sessions = 60)
		{
			var rnd = new Random(seed * 7_919 + 13);
			var (geometry, regionSize) = (seed % 3) switch
			{
				0 => (FdbLiteGeometry.Uniform(14), 1 << 16),
				1 => (new FdbLiteGeometry(12, 2), 1 << 16),
				_ => (FdbLiteGeometry.Uniform(15), 1 << 18),
			};
			if (longFreeList) { (geometry, regionSize) = (new FdbLiteGeometry(12, 2), 1 << 16); }
			var disk = new DiskPager(geometry, regionSize);
			FdbLiteEngine.Create(disk).Dispose();

			var models = new Dictionary<ulong, Model> { [1] = new() };
			var versions = new Dictionary<ulong, ulong> { [1] = 0 };
			ulong committed = 1;
			ulong version = 0;
			var maybes = new List<(ulong Generation, Model Model, ulong Version)>();
			int commits = 0, failures = 0, crashes = 0, rollbacks = 0, adopted = 0, vacuums = 0, reclaims = 0, rebuilds = 0, damaged = 0, eraseFailures = 0, openFailures = 0, closeFailures = 0;
			string site = "";
			bool chainDamaged = false, crashed = false, openInterrupted = false;
			var trace = new List<string>();

			for (int session = 0; session < sessions; session++)
			{
				var pager = new HookPager(disk);
				bool clean = rnd.Next(4) == 0;
				disk.CrashAt = clean ? int.MaxValue : disk.Operations + 1 + (rnd.Next(5) == 0 ? rnd.Next(5) : rnd.Next(90));
				var pins = new List<(FdbLiteEngine.ReadSnapshot Pin, Model Model)>();
				site = $"seed {seed}, session {session}, open";
				trace.Add($"session {session}: clean={clean}, ops={disk.Operations}, crashAt={disk.CrashAt}, committed={committed}");
				bool closedCleanly = false, opened = false;

				void Inject()
				{
					int inject = rnd.Next(10);
					disk.FailAt = inject == 0 ? disk.Operations + rnd.Next(1, 12) : 0;
					disk.FailFlushAfterSlot = inject == 1;
					disk.EveryFlushAfterSlotFails = inject == 2;
					disk.GrowthFails = growthFailures && inject == 3;
					pager.TruncateFails = inject == 4;
				}
				void Calm()
				{
					disk.FailAt = 0;
					disk.FailFlushAfterSlot = false;
					disk.EveryFlushAfterSlotFails = false;
					disk.GrowthFails = false;
					pager.TruncateFails = false;
				}

				try
				{
					int crashAt = disk.CrashAt;
					if (rnd.Next(6) == 0) { disk.FailAt = disk.Operations + rnd.Next(1, 6); }
					FdbLiteEngine engine;
					try
					{
						engine = FdbLiteEngine.Open(pager);
					}
					catch (IOException)
					{
						openFailures++;
						throw;
					}
					Calm();
					opened = true;
					disk.CrashAt = crashAt;
					engine.SingleFsyncMaxManifestPages = rnd.Next(3) switch { 0 => 0, 1 => 4, _ => 512 };
					if (rnd.Next(2) == 0) { engine.PreCommitConsolidation = FdbLitePreCommitConsolidation.FixedBudget(4); }
					if (longFreeList && rnd.Next(8) != 0) { engine.RetainFloor = 0; }

					void Check(bool conservation)
					{
						Assert.That(engine.Durable.Generation, Is.EqualTo(committed), $"{site}: wrong generation");
						Assert.That(Same(ReadAll(disk, engine.Durable.RootPageId), models[committed]), Is.True, $"{site}: the last commit differs from the model");
						Assert.That(engine.Durable.KeyCount, Is.EqualTo((ulong) models[committed].Count), $"{site}: wrong number of keys");
						foreach (var (pin, expected) in pins)
						{
							SortedDictionary<string, byte[]> actual;
							try { actual = ReadAll(disk, pin.RootPageId); }
							catch (Exception e) when (e is not CrashException) { Assert.Fail($"{site}: the reader pinned at generation {pin.Generation} fails with {e.GetType().Name}: {e.Message}"); return; }
							Assert.That(Same(actual, expected), Is.True, $"{site}: the reader pinned at generation {pin.Generation} reads something else than its snapshot");
						}
						var problems = engine.CheckIntegrity();
						Assert.That(problems, Is.Empty, $"{site}: the store is not valid");
						if (conservation) { FdbLiteFreeSpaceFacts.AssertConservation(engine, site); }
					}

					// which commit is this?
					ulong g = engine.Durable.Generation;
					if (engine.FreeListRebuilt)
					{ // the open added one commit with the same content
						rebuilds++;
						Assert.That(chainDamaged || crashed, Is.True, $"{site}: the free list was rebuilt, and nothing damaged it");
						g--;
					}
					if (openInterrupted && g > committed && engine.Durable.DatabaseVersion == versions[committed] && Same(ReadAll(disk, engine.Durable.RootPageId), models[committed]))
					{ // an open repaired the free list, and it was cut after the commit of the repair
						(models[g - 1], versions[g - 1]) = (models[committed], versions[committed]);
						(models[g], versions[g]) = (models[committed], versions[committed]);
						committed = g;
					}
					if (g != committed)
					{
						int match = maybes.FindIndex(m => m.Generation == g && m.Version == engine.Durable.DatabaseVersion && Same(ReadAll(disk, engine.Durable.RootPageId), m.Model));
						if (match < 0)
						{
							foreach (var line in trace.TakeLast(40)) { Log(line); }
							Assert.Fail($"{site}: the store opened at generation {g} (version {engine.Durable.DatabaseVersion}, RolledBack={engine.RecoveryRolledBack}, Rebuilt={engine.FreeListRebuilt}), the last commit that returned is generation {committed} (version {version}), and {maybes.Count} commits were cut or failed without an erase ({string.Join(", ", maybes.Select(m => m.Generation))})");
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
					if (engine.FreeListRebuilt)
					{
						models[committed + 1] = models[committed];
						versions[committed + 1] = version;
						committed++;
					}
					chainDamaged = false;
					openInterrupted = false;
					maybes.Clear();
					Assert.That(engine.Durable.DatabaseVersion, Is.EqualTo(versions[committed]), $"{site}: wrong version");
					Assert.That(engine.LastCommitLost, Is.False, $"{site}: LastCommitLost without any damage of a slot");
					if (engine.PreviousDurable is { } previous)
					{
						Assert.That(previous.Generation, Is.EqualTo(committed - 1), $"{site}: wrong previous generation");
						SortedDictionary<string, byte[]> actual;
						try { actual = ReadAll(disk, previous.RootPageId); }
						catch (Exception e) when (e is not CrashException) { Assert.Fail($"{site}: the previous commit (generation {previous.Generation}) fails with {e.GetType().Name}: {e.Message}"); return; }
						Assert.That(Same(actual, models[committed - 1]), Is.True, $"{site}: the previous commit (generation {previous.Generation}) differs from its model");
					}
					Check(conservation: true);

					// a failed step: the commit can come back only when its slot could not be erased
					void AfterFailure(string what)
					{
						trace.Add($"  {site}: FAILED, HasFailedSlot={engine.HasFailedSlot}, ops={disk.Operations}, FailAt={disk.FailAt}, flushAfterSlot={disk.FailFlushAfterSlot}/{disk.EveryFlushAfterSlotFails}, truncate={pager.TruncateFails}, growth={disk.GrowthFails}, durable={engine.Durable.Generation}");
						failures++;
						if (engine.HasFailedSlot) { eraseFailures++; } else { maybes.Clear(); }
						Assert.That(engine.Durable.Generation, Is.EqualTo(committed), $"{site}: {what} failed, and the generation changed");
					}

					for (int step = rnd.Next(14); step >= 0; step--)
					{
						int dice = rnd.Next(100);
						trace.Add($"  step dice={dice}, ops={disk.Operations}, committed={committed}, maybes={maybes.Count}, failedSlot={engine.HasFailedSlot}");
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
								Assert.That(maybes, Is.Not.Empty.Or.Empty);
								continue;
							}
							maybes.Clear();
							Inject();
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
										int first = rnd.Next(3) == 0 ? 0 : rnd.Next(500);
										int last = first + rnd.Next(1, 120);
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
								Assert.That(engine.TryAbandon(writer), Is.EqualTo(maybes.Count == 0), $"{site}: a failed Commit must abandon its writer, and a failed Insert must not");
								AfterFailure("the commit");
							}
							Calm();
							Check(conservation: false);
						}
						else if (dice < 60)
						{
							site = $"seed {seed}, session {session}, vacuum at generation {committed}";
							maybes.Add((committed + 1, models[committed], version));
							Inject();
							try
							{
								engine.VacuumStep();
								if (engine.HasFailedSlot) { maybes.RemoveAt(maybes.Count - 1); } else { maybes.Clear(); }
							}
							catch (IOException)
							{
								if (engine.Durable.Generation == committed) { AfterFailure("the vacuum step"); } else { failures++; }
							}
							Calm();
							if (engine.Durable.Generation == committed + 1)
							{
								models[committed + 1] = models[committed];
								versions[committed + 1] = version;
								committed++;
								vacuums++;
								maybes.Clear();
							}
							Check(conservation: false);
						}
						else if (dice < 72)
						{
							site = $"seed {seed}, session {session}, tail reclaim at generation {committed}";
							maybes.Add((committed + 1, models[committed], version));
							Inject();
							try
							{
								uint count = engine.ReclaimTail();
								if (engine.HasFailedSlot) { maybes.RemoveAt(maybes.Count - 1); } else { maybes.Clear(); }
								if (count > 0) { reclaims++; }
							}
							catch (IOException)
							{
								if (engine.Durable.Generation == committed) { AfterFailure("the tail reclaim"); } else { failures++; }
							}
							Calm();
							if (engine.Durable.Generation == committed + 1)
							{
								models[committed + 1] = models[committed];
								versions[committed + 1] = version;
								committed++;
								maybes.Clear();
							}
							Check(conservation: false);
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
								Assert.That(versions[pin.Generation], Is.EqualTo(wanted), $"{site}: generation {pin.Generation} has another version");
								pins.Add((pin, models[pin.Generation]));
							}
							else
							{
								Assert.That(wanted, Is.Not.EqualTo(version), $"{site}: the current version must be readable");
							}
							Check(conservation: false);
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
					if (rnd.Next(6) == 0) { disk.FailAt = disk.Operations + rnd.Next(1, 4); }
					try
					{
						engine.Dispose();
						maybes.Clear(); // a clean close erases the slot of a failed commit
						closedCleanly = true;
					}
					catch (IOException)
					{
						trace.Add($"  close FAILED, failedSlot={engine.HasFailedSlot}, maybes={maybes.Count}");
						closeFailures++;
						try { engine.Dispose(); } catch (Exception e) when (e is not CrashException) { Assert.Fail($"{site}: second Dispose: {e.GetType().Name}: {e.Message}"); }
					}
				}
				catch (CrashException)
				{
					trace.Add($"  CRASH at ops={disk.Operations} in {site}, maybes={maybes.Count}");
					crashes++;
				}
				catch (IOException e)
				{ // a disk error in the open: the next session decides
					trace.Add($"  IOException in {site}: {e.Message}");
				}
				catch (Exception e) when (e is not AssertionException and not SuccessException)
				{
					Assert.Fail($"{site}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
				}
				Calm();
				var image = disk.CrashNow(rnd, tear: rnd.Next(2) == 0);
				crashed = !closedCleanly;
				openInterrupted |= !opened;
				if (damageChains && !chainDamaged && rnd.Next(2) == 0)
				{ // one bit of the free list changes on the disk
					var (_, header) = NewestSlot(image);
					if (header.FreeListRoot != 0)
					{
						var block = image.ReadBlocks(header.FreeListRoot, 1).ToArray();
						block[rnd.Next(block.Length)] ^= (byte) (1 << rnd.Next(8));
						image.WriteBlocks(header.FreeListRoot, block);
						chainDamaged = true;
						damaged++;
					}
				}
				disk = new DiskPager(image);
			}
			Log($"seed {seed}: {commits} commits, {failures} failures ({eraseFailures} with a slot that could not be erased), {openFailures} failed opens, {closeFailures} failed closes, {crashes} crashes, {rollbacks} rollbacks, {adopted} cut commits kept, {vacuums} vacuum commits, {reclaims} tail reclaims, {damaged} damaged free lists, {rebuilds} rebuilds, {disk.BlockCount} blocks");
		}

		[Test]
		public void Test_Sessions_With_Failures_In_Every_Step([Range(1, 20)] int seed)
			=> RunSessions(seed, growthFailures: false, longFreeList: false, damageChains: false);

		[Test]
		public void Test_Sessions_With_Failures_And_Failed_Growths([Range(1, 20)] int seed)
			=> RunSessions(seed, growthFailures: true, longFreeList: false, damageChains: false);

		[Test]
		public void Test_Sessions_With_Failures_And_Long_Free_Lists([Range(1, 20)] int seed)
			=> RunSessions(seed, growthFailures: true, longFreeList: true, damageChains: false);

		[Test]
		public void Test_Sessions_With_Damaged_Free_Lists([Range(1, 20)] int seed)
			=> RunSessions(seed, growthFailures: false, longFreeList: true, damageChains: true);

		[Test, Category("LongRunning")]
		public void Test_Many_Random_Seeds([Values] bool growthFailures, [Values] bool longFreeList, [Values] bool damageChains)
		{
			for (int seed = 1_000; seed < 1_150; seed++) { RunSessions(seed, growthFailures, longFreeList, damageChains); }
		}

		#endregion

		#region the file lock

		[Test]
		public void Test_Lock_A_Second_Store_Cannot_Open_The_File_And_A_Failed_Open_Releases_It()
		{
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				using (var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: 1 << 20))
				{
					engine.Write(1, w => w.Insert("hello"u8, "world"u8));
					Assert.That(() => FdbLiteEngine.OpenOrCreateFile(path, geometry).Dispose(), Throws.InstanceOf<IOException>(), "second OpenOrCreateFile");
					Assert.That(() => FdbLiteMemoryMappedPager.Open(path, geometry, 1 << 20).Dispose(), Throws.InstanceOf<IOException>(), "second pager");
					string read;
					try { read = $"geometry {FdbLiteMemoryMappedPager.ReadGeometry(path)}"; } catch (Exception e) { read = $"{e.GetType().Name}: {e.Message}"; }
					Log($"ReadGeometry while the store is open: {read}");
					engine.Write(2, w => w.Insert("hello2"u8, "world"u8));
				}
				using (var engine = FdbLiteEngine.OpenOrCreateFile(path, geometry))
				{
					Assert.That(engine.Durable.KeyCount, Is.EqualTo(2UL));
				}

				// an open that fails must release the file: the slots are damaged
				using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
				{
					file.Position = 1 << 14;
					file.Write(new byte[2 << 14]);
				}
				for (int i = 0; i < 3; i++)
				{
					Assert.That(() => FdbLiteEngine.OpenOrCreateFile(path, geometry).Dispose(), Throws.InstanceOf<InvalidDataException>(), $"attempt {i}: a failed open keeps the lock when the next one gets IOException");
				}
				Assert.That(() => FdbLiteMemoryMappedPager.Open(path, geometry, 1 << 20).Dispose(), Throws.Nothing);
				Log($"runtime file locking disabled: {Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING") ?? "(not set)"}, OS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		[Test]
		public void Test_Lock_Threads_That_Open_The_Same_File_At_The_Same_Time_Get_One_Store()
		{
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				FdbLiteEngine.OpenOrCreateFile(path, geometry, regionSizeInBytes: 1 << 20).Dispose();
				int rounds = 200, none = 0, several = 0;
				var other = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
				for (int round = 0; round < rounds; round++)
				{
					using var start = new Barrier(4);
					var engines = new System.Collections.Concurrent.ConcurrentBag<FdbLiteEngine>();
					var threads = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
					{
						start.SignalAndWait();
						try { engines.Add(FdbLiteEngine.OpenOrCreateFile(path, geometry)); }
						catch (IOException) { }
						catch (Exception e) { other.AddOrUpdate($"{e.GetType().Name}: {e.Message.Split('\n')[0]}", 1, (_, n) => n + 1); }
					})).ToList();
					threads.ForEach(t => t.Start());
					threads.ForEach(t => t.Join());
					if (engines.Count == 0) { none++; }
					if (engines.Count > 1) { several++; }
					foreach (var engine in engines) { engine.Dispose(); }
				}
				Log($"{rounds} rounds of 4 threads: {several} rounds with several stores open on the file, {none} rounds where every thread was refused");
				foreach (var kv in other) { Log($"  {kv.Value} x {kv.Key}"); }
				Assert.That(several, Is.Zero, "two engines had the same file open");
				Assert.That(other, Is.Empty);
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		#endregion

		#region the file stays open after a failed first growth

		[Test]
		public void Test_An_Open_That_Fails_To_Reserve_The_File_Releases_It()
		{
			string path = NewPath();
			try
			{
				var geometry = FdbLiteGeometry.Uniform(14);
				string first;
				try
				{
					// more than the volume can hold (and more than the largest file of ext4)
					FdbLiteEngine.OpenOrCreateFile(path, geometry, initialSizeInBytes: 1L << 45).Dispose();
					first = "succeeded";
				}
				catch (IOException e)
				{
					first = $"IOException: {e.Message}";
				}
				Log($"OpenOrCreateFile with 32 TiB reserved: {first}");
				if (first == "succeeded") { Assert.Ignore("this volume accepts a file of 32 TiB"); }

				string second;
				try
				{
					FdbLiteEngine.OpenOrCreateFile(path, geometry).Dispose();
					second = "ok";
				}
				catch (Exception e)
				{
					second = $"{e.GetType().Name}: {e.Message}";
				}
				Log($"next OpenOrCreateFile, without a reserve: {second}");
				GC.Collect();
				GC.WaitForPendingFinalizers();
				string third;
				try
				{
					FdbLiteEngine.OpenOrCreateFile(path, geometry).Dispose();
					third = "ok";
				}
				catch (Exception e)
				{
					third = $"{e.GetType().Name}: {e.Message}";
				}
				Log($"after a garbage collection: {third}");
				Assert.That(second, Is.EqualTo("ok"), "the first open failed, and it kept the file open");
			}
			finally
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
				DeleteQuietly(path);
			}
		}

		#endregion

		#region the write claim

		[Test, CancelAfter(60_000)]
		public void Test_Threads_That_Begin_Commit_And_Abandon_At_The_Same_Time_Leave_A_Valid_Store()
		{
			var engine = FdbLiteEngine.Create(new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14)));
			long versionCounter = 0;
			int commits = 0, abandons = 0, refused = 0;
			var errors = new List<string>();
			var keys = new System.Collections.Concurrent.ConcurrentDictionary<int, int>();
			var threads = new Thread[6];
			var clock = System.Diagnostics.Stopwatch.StartNew();
			for (int t = 0; t < threads.Length; t++)
			{
				int id = t;
				threads[t] = new Thread(() =>
				{
					var rnd = new Random(id + 1);
					while (clock.ElapsedMilliseconds < 2_500)
					{
						FdbLiteTreeWriter writer;
						try
						{
							writer = engine.BeginWrite();
						}
						catch (InvalidOperationException)
						{
							Interlocked.Increment(ref refused);
							continue;
						}
						catch (Exception e)
						{
							lock (errors) { errors.Add($"BeginWrite: {e.GetType().Name}: {e.Message}"); }
							continue;
						}
						try
						{
							int key = (id * 1_000_000) + rnd.Next(5_000);
							for (int j = 0; j < 5; j++) { writer.Insert(K(key + j), new byte[rnd.Next(10, 200)]); }
							switch (rnd.Next(4))
							{
								case 0:
								{
									engine.Abandon(writer);
									Interlocked.Increment(ref abandons);
									break;
								}
								case 1:
								{
									using (var unused = new FdbLiteWriteTransactionProbe(engine, writer)) { }
									Interlocked.Increment(ref abandons);
									break;
								}
								default:
								{
									engine.Commit(writer, (ulong) Interlocked.Increment(ref versionCounter));
									for (int j = 0; j < 5; j++) { keys[key + j] = 1; }
									Interlocked.Increment(ref commits);
									break;
								}
							}
						}
						catch (Exception e)
						{
							lock (errors) { errors.Add($"{e.GetType().Name}: {e.Message}"); }
							engine.TryAbandon(writer);
						}
					}
				});
			}
			foreach (var thread in threads) { thread.Start(); }
			foreach (var thread in threads) { thread.Join(); }
			Log($"{commits} commits, {abandons} abandons, {refused} BeginWrite refused, {errors.Count} errors");
			foreach (var e in errors.Distinct().Take(5)) { Log($"  {e}"); }
			Assert.That(errors, Is.Empty);
			Assert.That(engine.CheckIntegrity(), Is.Empty);
			Assert.That(engine.Durable.KeyCount, Is.EqualTo((ulong) keys.Count));
			Assert.That(engine.Durable.Generation, Is.EqualTo((ulong) commits + 1));
			engine.BeginWrite(); // the claim is free
		}

		/// <summary>Same as the disposal of a write transaction that was not committed</summary>
		private readonly struct FdbLiteWriteTransactionProbe(FdbLiteEngine engine, FdbLiteTreeWriter writer) : IDisposable
		{
			public void Dispose() => engine.TryAbandon(writer);
		}

		#endregion

		#region range clears

		[Test]
		public void Test_Range_Clears_Match_The_Model([Range(1, 40)] int seed)
		{
			var rnd = new Random(seed * 977);
			var geometry = (seed % 3) switch { 0 => new FdbLiteGeometry(12, 2), 1 => new FdbLiteGeometry(13, 1), _ => FdbLiteGeometry.Uniform(14) };
			var engine = FdbLiteEngine.Create(new FdbLiteHeapPager(geometry, 1 << 18));
			if (seed % 2 == 0) { engine.PreCommitConsolidation = FdbLitePreCommitConsolidation.FixedBudget(4); }
			var model = new Model();
			int keySpace = seed % 4 == 0 ? 400 : 6_000;
			int maxKey = Math.Min(geometry.MaxKeyLength, 300);
			byte[] Key(int i)
			{ // long keys give a deep tree with few keys
				var k = new byte[seed % 5 == 0 ? Math.Min(maxKey, 200) : 12];
				System.Text.Encoding.ASCII.GetBytes($"key/{i:D8}").CopyTo(k, 0);
				return k;
			}
			ulong version = 0;
			int clears = 0, fromFirst = 0, whole = 0;
			bool abandoned = false; // the blocks of an abandoned writer are above the frontier of the last commit
			for (int round = 0; round < 40; round++)
			{
				var writer = engine.BeginWrite();
				string site = $"seed {seed}, round {round}";
				int steps = rnd.Next(1, 6);
				for (int s = 0; s < steps; s++)
				{
					if (model.Count < keySpace / 3 || rnd.Next(3) == 0)
					{
						int start = rnd.Next(keySpace);
						for (int j = rnd.Next(50, keySpace / 2); j > 0; j--)
						{
							int id = rnd.Next(4) == 0 ? rnd.Next(keySpace) : (start + j) % keySpace;
							var key = Key(id);
							var value = new byte[rnd.Next(30) == 0 ? rnd.Next(geometry.MaxInlineValueLength + 1, 2 * geometry.BlockSize + geometry.MaxInlineValueLength) : rnd.Next(0, 120)];
							rnd.NextBytes(value);
							writer.Insert(key, value);
							model[Convert.ToHexString(key)] = value;
						}
					}
					else
					{
						int kind = rnd.Next(6);
						byte[] begin, end;
						int first, last;
						switch (kind)
						{
							case 0: { first = 0; last = rnd.Next(1, keySpace); begin = []; end = Key(last); fromFirst++; break; } // from before the first key
							case 1: { first = 0; last = rnd.Next(1, keySpace); begin = Key(0); end = Key(last); fromFirst++; break; }
							case 2: { first = rnd.Next(keySpace); last = keySpace; begin = Key(first); end = [ 0xFF ]; break; }
							case 3: { first = 0; last = keySpace; begin = []; end = [ 0xFF ]; whole++; break; }
							default: { first = rnd.Next(keySpace); last = Math.Min(keySpace, first + rnd.Next(1, keySpace / 2)); begin = Key(first); end = Key(last); break; }
						}
						long expected = 0;
						for (int k = first; k < last; k++) { if (model.Remove(Convert.ToHexString(Key(k)))) { expected++; } }
						Assert.That(writer.RemoveRange(begin, end), Is.EqualTo(expected), $"{site}: RemoveRange kind {kind} [{first}, {last})");
						clears++;
					}
				}
				if (rnd.Next(8) == 0)
				{
					abandoned = true;
					engine.Abandon(writer);
					model = new Model();
					foreach (var kv in ReadAll(engine.Pager, engine.Durable.RootPageId)) { model[kv.Key] = kv.Value; }
				}
				else
				{
					engine.Commit(writer, ++version);
					abandoned = false;
				}
				Assert.That(Same(ReadAll(engine.Pager, engine.Durable.RootPageId), model), Is.True, $"{site}: content");
				Assert.That(engine.Durable.KeyCount, Is.EqualTo((ulong) model.Count), $"{site}: key count");
				Assert.That(engine.CheckIntegrity(), Is.Empty, site);
				if (!abandoned) { FdbLiteFreeSpaceFacts.AssertConservation(engine, site); }
			}
			Log($"seed {seed}: {clears} clears, {fromFirst} from the first key, {whole} of everything, {model.Count} keys left, generation {engine.Durable.Generation}");
		}

		#endregion

		#region the store under transactions, vacuum and tail reclaim

		[Test, CancelAfter(120_000)]
		public async Task Test_Transactions_See_Their_Snapshot_While_The_Store_Vacuums_And_Reclaims([Values] bool file)
		{
			string path = NewPath();
			const int Accounts = 200;
			const long Total = Accounts * 1_000L;
			try
			{
				var engine = file ? FdbLiteEngine.OpenOrCreateFile(path, FdbLiteGeometry.Uniform(14), regionSizeInBytes: 1 << 20) : FdbLiteEngine.Create(new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14)));
				var store = new FdbLiteStore(engine);
				var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
				static Slice Account(int i) => Slice.FromString($"acct/{i:D5}");
				static Slice Filler(int i) => Slice.FromString($"fill/{i:D7}");
				await db.WriteAsync(tr => { for (int i = 0; i < Accounts; i++) { tr.Set(Account(i), Slice.FromFixed64(1_000)); } }, this.Cancellation);

				using var stop = new CancellationTokenSource();
				var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
				long transfers = 0, reads = 0, slowReads = 0, maintenance = 0, reclaimed = 0, merged = 0, truncations = 0, oldReads = 0, tooOld = 0;

				using var go = new ManualResetEventSlim(true); // reset now and then: no transaction is open, and the end of the file can go
				async Task Writer(int id)
				{
					var rnd = new Random(id);
					while (!stop.IsCancellationRequested)
					{
						go.Wait();
						try
						{
							await db.WriteAsync(async tr =>
							{
								int a = rnd.Next(Accounts), b = rnd.Next(Accounts);
								long amount = rnd.Next(1, 50);
								long va = (await tr.GetAsync(Account(a))).ToInt64();
								long vb = (await tr.GetAsync(Account(b))).ToInt64();
								if (a != b)
								{
									tr.Set(Account(a), Slice.FromFixed64(va - amount));
									tr.Set(Account(b), Slice.FromFixed64(vb + amount));
								}
								// work for the vacuum and for the end of the file
								int baseId = rnd.Next(40_000);
								if (rnd.Next(3) == 0) { tr.ClearRange(Filler(baseId), Filler(baseId + rnd.Next(1, 3_000))); }
								else { for (int j = rnd.Next(1, 200); j > 0; j--) { tr.Set(Filler(baseId + j), Slice.Zero(rnd.Next(20) == 0 ? 40_000 : rnd.Next(10, 300))); } }
							}, stop.Token);
							Interlocked.Increment(ref transfers);
						}
						catch (OperationCanceledException) { }
						catch (Exception e) { errors.Enqueue($"writer: {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
					}
				}

				async Task Reader(int id, bool slow)
				{
					var rnd = new Random(id);
					while (!stop.IsCancellationRequested)
					{
						go.Wait();
						try
						{
							using var tr = db.BeginReadOnlyTransaction(stop.Token);
							for (int pass = slow ? 4 : 1; pass > 0; pass--)
							{
								long sum = 0;
								int count = 0;
								await foreach (var kv in tr.GetRange(Slice.FromString("acct/"), Slice.FromString("acct0")))
								{
									sum += kv.Value.ToInt64();
									count++;
								}
								if (count != Accounts || sum != Total) { errors.Enqueue($"reader: {count} accounts, sum {sum} (expected {Accounts} and {Total}), pass {pass}"); }
								if (slow) { await Task.Delay(rnd.Next(1, 15)); Interlocked.Increment(ref slowReads); }
								Interlocked.Increment(ref reads);
							}
						}
						catch (OperationCanceledException) { }
						catch (FdbException e) when (e.Code is FdbError.TransactionTooOld or FdbError.TransactionCancelled or FdbError.OperationCancelled) { }
						catch (Exception e) { errors.Enqueue($"reader: {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
					}
				}

				async Task OldReader(int id)
				{ // reads at a version that it took a moment ago: the previous version, or a version that is too old
					var rnd = new Random(id);
					while (!stop.IsCancellationRequested)
					{
						go.Wait();
						try
						{
							long version;
							using (var first = db.BeginReadOnlyTransaction(stop.Token)) { version = await first.GetReadVersionAsync(); }
							if (rnd.Next(2) == 0) { await Task.Delay(rnd.Next(1, 5)); }
							using var tr = db.BeginReadOnlyTransaction(stop.Token);
							tr.SetReadVersion(version);
							long sum = 0;
							int count = 0;
							await foreach (var kv in tr.GetRange(Slice.FromString("acct/"), Slice.FromString("acct0")))
							{
								sum += kv.Value.ToInt64();
								count++;
							}
							if (count != Accounts || sum != Total) { errors.Enqueue($"reader at version {version}: {count} accounts, sum {sum} (expected {Accounts} and {Total})"); }
							Interlocked.Increment(ref oldReads);
						}
						catch (OperationCanceledException) { }
						catch (FdbException e) when (e.Code is FdbError.TransactionTooOld or FdbError.TransactionCancelled or FdbError.OperationCancelled) { Interlocked.Increment(ref tooOld); }
						catch (Exception e) { errors.Enqueue($"reader at an older version: {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
					}
				}

				var tasks = new List<Task>
				{
					Task.Run(() => Writer(1)), Task.Run(() => Writer(2)), Task.Run(() => OldReader(21)), Task.Run(() => OldReader(22)),
					Task.Run(() => Reader(11, false)), Task.Run(() => Reader(12, true)), Task.Run(() => Reader(13, true)),
					Task.Run(() =>
					{
						while (!stop.IsCancellationRequested)
						{
							try
							{
								var outcome = store.Vacuum();
								Interlocked.Add(ref merged, outcome.InputPages);
								Interlocked.Add(ref reclaimed, store.ReclaimTail());
								Interlocked.Increment(ref maintenance);
							}
							catch (Exception e) { errors.Enqueue($"maintenance: {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
						}
					}),
				};
				for (int i = 0; i < 25; i++)
				{
					await Task.Delay(130, this.Cancellation);
					go.Reset();
					await Task.Delay(40, this.Cancellation);
					// large values at the end of the file, then nothing: the end of the file is free after the next commit
					await db.WriteAsync(tr => { for (int j = 0; j < 40; j++) { tr.Set(Slice.FromString($"zbig/{j:D4}"), Slice.Zero(90_000)); } }, this.Cancellation);
					await db.WriteAsync(tr => tr.ClearRange(Slice.FromString("zbig/"), Slice.FromString("zbig0")), this.Cancellation);
					await db.WriteAsync(tr => tr.Set(Filler(0), Slice.Zero(1)), this.Cancellation);
					uint given = store.ReclaimTail();
					Interlocked.Add(ref reclaimed, given);
					if (given > 0) { Interlocked.Increment(ref truncations); }
					go.Set();
				}
				stop.Cancel();
				await Task.WhenAll(tasks);
				Log($"{transfers} transfers, {reads} reads ({slowReads} slow), {oldReads} reads at an older version ({tooOld} too old), {maintenance} maintenance steps, {merged} pages merged, {reclaimed} blocks given back in {truncations} tail reclaims of the test thread and some of the maintenance thread, {engine.Durable.Generation} generations, {errors.Count} errors");
				foreach (var e in errors.Distinct().Take(8)) { Log($"  {e}"); }
				var problems = engine.CheckIntegrity();
				long final = 0;
				await db.ReadAsync(async tr => { final = 0; await foreach (var kv in tr.GetRange(Slice.FromString("acct/"), Slice.FromString("acct0"))) { final += kv.Value.ToInt64(); } }, this.Cancellation);
				store.Dispose();
				Assert.Multiple(() =>
				{
					Assert.That(errors, Is.Empty);
					Assert.That(problems, Is.Empty);
					Assert.That(final, Is.EqualTo(Total));
				});
				if (file)
				{
					using var reopened = FdbLiteEngine.OpenOrCreateFile(path, FdbLiteGeometry.Uniform(14));
					Assert.That(reopened.CheckIntegrity(), Is.Empty);
					Assert.That(reopened.RecoveryValidatedPages, Is.Zero, "the store was closed");
				}
			}
			finally
			{
				DeleteQuietly(path);
			}
		}

		#endregion

	}

}
