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

namespace FoundationDB.FdbLite
{
	using System.Runtime.InteropServices;

	/// <summary>Policy for merging under-full dirty leaves at commit, before the flush (the pre-commit consolidation arm).</summary>
	/// <remarks>
	/// <para><see cref="Off"/> is the deterministic default and the emulator posture: wall-clock heuristics are nondeterministic, and a determinism-sensitive configuration must never inherit one silently. <see cref="FixedBudget"/> merges up to K runs per commit, deterministically, which is also what lets a test exercise the merge machinery byte-for-byte reproducibly. <see cref="Adaptive"/> spends a fraction of the recent commit cost (an EMA the engine maintains) and is the file store's shipped default; whatever it skips falls to the background vacuum by construction.</para>
	/// </remarks>
	public readonly struct FdbLitePreCommitConsolidation
	{

		private FdbLitePreCommitConsolidation(int maxRuns, bool adaptive)
		{
			this.MaxRuns = maxRuns;
			this.IsAdaptive = adaptive;
		}

		/// <summary>No consolidation: every commit flushes exactly what the transaction dirtied.</summary>
		public static FdbLitePreCommitConsolidation Off => default;

		/// <summary>Merge up to <paramref name="maxRuns"/> candidate runs per commit, best run first, deterministically.</summary>
		public static FdbLitePreCommitConsolidation FixedBudget(int maxRuns)
		{
			Contract.Positive(maxRuns);
			return new(maxRuns, adaptive: false);
		}

		/// <summary>Spend up to a fraction of the recent commit wall time per commit (see <see cref="FdbLiteEngine.ConsolidationBudgetFraction"/>), under a hard page cap; candidate order stays deterministic, the clock decides only where the loop stops.</summary>
		public static FdbLitePreCommitConsolidation Adaptive => new(0, adaptive: true);

		internal int MaxRuns { get; }

		internal bool IsAdaptive { get; }

		internal bool IsOff => !this.IsAdaptive && this.MaxRuns == 0;

		/// <inheritdoc />
		public override string ToString() => this.IsAdaptive ? "Adaptive" : this.MaxRuns > 0 ? $"FixedBudget({this.MaxRuns})" : "Off";

	}

	/// <summary>The engine facade: opens or creates a store, commits the generations, and manages read-snapshot pins.</summary>
	/// <remarks>
	/// <para>Commit protocol: copy-on-write data blocks and the fresh free-list chain are written and flushed first; only then is the alternate snapshot-header slot written and flushed. A crash before the second flush leaves the previous header valid, and because the free-list chain is rewritten fresh each commit, reopening at the previous generation automatically forgets every allocation the torn generation made: crash recovery needs no sweep at all.</para>
	/// <para>One writer at a time (the emulator's commit path is serialized); read pins may be taken and released from any thread. A pin holds the reclamation horizon: pages of the pinned generation can never be reused, relocated, or truncated while it lives.</para>
	/// </remarks>
	public sealed class FdbLiteEngine : IDisposable
	{

		private FdbLiteEngine(IFdbLitePager pager, FdbLiteFreeSpaceMap freeSpace, FdbLiteSnapshotHeader durable, uint durableSlot)
		{
			this.Pager = pager;
			this.FreeSpace = freeSpace;
			this.Allocator = new FdbLiteBlockAllocator(pager, freeSpace, durable.AllocationFrontier);
			this.Durable = durable;
			this.DurableSlot = durableSlot;
		}

		/// <summary>Pager under this store (owned: disposed with the engine)</summary>
		public IFdbLitePager Pager { get; }

		private FdbLiteFreeSpaceMap FreeSpace { get; }

		private FdbLiteBlockAllocator Allocator { get; }

		/// <summary>The current durable snapshot header</summary>
		public FdbLiteSnapshotHeader Durable { get; private set; }

		/// <summary>The previous durable header, when still retained (the backup slot): its tree is intact by the crash-safety rule, so it stays readable through <see cref="TryBeginReadAtVersion"/></summary>
		public FdbLiteSnapshotHeader? PreviousDurable { get; private set; }

		private uint DurableSlot { get; set; }

		/// <summary>Retention policy: the reclaimer never promotes a freed-at generation above this floor.</summary>
		/// <remarks>The default (<see cref="ulong.MaxValue"/>) is the production policy - reclamation is bounded only by the live read pins and the backup generation (self-limiting: freed blocks come back as soon as no reader can see them). Drop it to <c>0</c> to retain every generation - nothing freed is ever reclaimed - which is the retain-all-in-memory / inspection policy. This is deliberately one explicit knob, defaulted open: the production reclamation path can never silently inherit the retain-all assumption, it has to be asked for.</remarks>
		public ulong RetainFloor
		{
			get => field;
			set
			{
				// lowering (retaining more) is always safe; raising re-enables promotion of generations the old
				// floor retained - and readers of a retain-all store hold no engine pins at all, so their pages
				// would be reused under them. A raise is therefore only legal while nothing is retained yet.
				if (value > field && this.FreeSpace.PendingBlockCount != 0)
				{
					throw new InvalidOperationException("The floor cannot be raised while older generations are retained: their readers would lose their pages.");
				}
				field = value;
			}
		} = ulong.MaxValue;

		/// <summary>Releases the physical space of freed block runs back to the filesystem at promotion time (on by default; a hole punch is advisory, and pagers or platforms without the capability no-op). Runs smaller than one tree page are kept - shredding the file's extent map with tiny holes costs more than the bytes.</summary>
		public bool PunchFreedSpace { get; set; } = true;

		private Action<uint, uint>? PunchPromotedRange;

		private void PunchPromotedRangeCore(uint firstBlock, uint count)
		{
			if (count >= (uint) this.Pager.Geometry.BlocksPerPage)
			{
				this.Pager.PunchHole(firstBlock, count);
			}
		}

		/// <summary>Read pins per generation (guarded by <see cref="PinLock"/>)</summary>
		private SortedDictionary<ulong, int> Pins { get; } = new();

#if NET9_0_OR_GREATER
		private readonly System.Threading.Lock PinLock = new();
#else
		private readonly object PinLock = new();
#endif

		/// <summary>Creates a new store on a pager that holds no data yet.</summary>
		/// <exception cref="InvalidDataException">The pager already holds data.</exception>
		public static FdbLiteEngine Create(IFdbLitePager pager)
		{
			Contract.NotNull(pager);
			if (!IsBlank(pager))
			{
				throw new InvalidDataException("Cannot create a store here: the file already holds data, and its header is not the header of a store.");
			}

			pager.Grow(3);

			// The file header is on the disk before the first slot is written. After a power loss between the two,
			// Open finds a store that no session ever wrote to, and it can write the first slot again.
			int blockSize = pager.Geometry.BlockSize;
			var buffer = ArrayPool<byte>.Shared.Rent(blockSize);
			try
			{
				var block = buffer.AsSpan(0, blockSize);
				FdbLiteFileHeader.Write(block, pager.Geometry, pager.RegionSizeInBlocks, Guid.NewGuid(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
				pager.WriteBlocks(0, block);
				pager.Flush();
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}
			return WriteFirstGeneration(pager);
		}

		/// <summary>Writes the first slot of a store that has no commit yet.</summary>
		private static FdbLiteEngine WriteFirstGeneration(IFdbLitePager pager)
		{
			var initial = new FdbLiteSnapshotHeader(
				Generation: 1,
				DatabaseVersion: 0,
				RootPageId: 0,
				AllocatedBlockCount: pager.BlockCount,
				FreeListRoot: 0,
				AllocationFrontier: 3,
				KeyCount: 0,
				Horizon: 0);
			WriteSlot(pager, 1, in initial, manifest: null, freeSpace: null);
			pager.Flush();
			return new FdbLiteEngine(pager, new FdbLiteFreeSpaceMap(), initial, durableSlot: 1);
		}

		private static void WriteSlot(IFdbLitePager pager, uint slot, in FdbLiteSnapshotHeader header, FdbLiteCommitManifest? manifest, FdbLiteFreeSpaceMap? freeSpace)
		{
			int blockSize = pager.Geometry.BlockSize;
			var buffer = ArrayPool<byte>.Shared.Rent(blockSize);
			try
			{
				var block = buffer.AsSpan(0, blockSize);
				header.Write(block, slot, manifest, freeSpace);
				pager.WriteBlocks(slot, block);
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}
		}

		/// <summary>Overwrites a slot with zeros, so that no later open can choose it.</summary>
		private static void EraseSlot(IFdbLitePager pager, uint slot)
		{
			pager.WriteBlocks(slot, new byte[pager.Geometry.BlockSize]);
			pager.Flush();
		}

		/// <summary>True when nothing was ever written to the file, from <paramref name="first"/> to the block before <paramref name="end"/>.</summary>
		/// <remarks>A store with a damaged header is not blank, and neither is the file of another program: creating a store there would destroy data.</remarks>
		private static bool IsBlank(IFdbLitePager pager, uint first = 0, uint end = 3)
		{
			end = Math.Min(pager.BlockCount, end);
			for (uint i = first; i < end; i++)
			{
				if (pager.ReadBlocks(i, 1).ContainsAnyExcept((byte) 0))
				{
					return false;
				}
			}
			return true;
		}

		/// <summary>Opens the store that a pager holds, or creates it when the pager is blank.</summary>
		public static FdbLiteEngine OpenOrCreate(IFdbLitePager pager)
		{
			Contract.NotNull(pager);
			return IsBlank(pager) ? Create(pager) : Open(pager);
		}

		/// <summary>Opens the store that a pager holds, at its last commit.</summary>
		/// <remarks>
		/// <para>After a crash, the last commit may have reached the disk only in part. It is then erased, and the store opens at the commit before it. This never drops a commit that returned to its caller.</para>
		/// <para>When the store was closed, its last generation is known. If that commit is unreadable, the disk damaged it: the store opens at the commit before it, and <see cref="LastCommitLost"/> is set.</para>
		/// </remarks>
		/// <exception cref="InvalidDataException">This is not a store, or no commit is readable.</exception>
		public static FdbLiteEngine Open(IFdbLitePager pager)
		{
			Contract.NotNull(pager);
			return Open(pager, pager.BlockCount);
		}

		/// <inheritdoc cref="Open(IFdbLitePager)"/>
		/// <param name="pager">Pager of the store</param>
		/// <param name="fileBlockCount">Blocks that the file had before the pager made it longer: the next ones only hold zeros.</param>
		private static FdbLiteEngine Open(IFdbLitePager pager, uint fileBlockCount)
		{
			if (fileBlockCount < 3)
			{
				throw new InvalidDataException("Store file too short");
			}
			var file = FdbLiteFileHeader.Read(pager.ReadBlocks(0, 1));
			if ((long) pager.RegionSizeInBlocks << pager.Geometry.BlockSizeLog2 != file.RegionSize)
			{ // a page or a large value could cross the end of a region, now or at the next open, and could not be read
				throw new InvalidDataException($"The store uses regions of {file.RegionSize} bytes, and can only be opened with regions of this size.");
			}

			Span<(uint Slot, FdbLiteSnapshotHeader Header)> candidates = stackalloc (uint, FdbLiteSnapshotHeader)[2];
			int count = 0;
			for (uint slot = 1; slot <= 2; slot++)
			{
				if (FdbLiteSnapshotHeader.TryRead(pager.ReadBlocks(slot, 1), slot, out var header))
				{
					candidates[count++] = (slot, header);
				}
			}
			if (count == 2 && candidates[1].Header.Generation > candidates[0].Header.Generation)
			{
				(candidates[0], candidates[1]) = (candidates[1], candidates[0]);
			}
			if (count == 0)
			{
				if ((!file.InUse && file.LastGeneration == 0) || IsBlank(pager, first: 1, end: uint.MaxValue))
				{ // the creation of this store was interrupted: a session marks the file before its first commit
					return WriteFirstGeneration(pager);
				}
				throw new InvalidDataException("Both commit slots are unreadable");
			}

			// a session died: its last commit counts only when everything that it wrote is on the disk
			long verifiedBlocks = 0;
			int chosen = 0;
			if (file.InUse)
			{
				while (chosen < count && !FdbLiteSnapshotHeader.ReadLists(pager.ReadBlocks(candidates[chosen].Slot, 1)).Manifest.IsOnDisk(pager, ref verifiedBlocks))
				{
					chosen++;
				}
				if (chosen == count)
				{
					throw new InvalidDataException($"No commit of this store is complete (the newest is generation {candidates[0].Header.Generation})");
				}
			}
			var (durableSlot, durable) = candidates[chosen];

			var (manifest, freeSpace) = FdbLiteSnapshotHeader.ReadLists(pager.ReadBlocks(durableSlot, 1));
			var chain = new List<uint>();
			bool rebuilt = false;
			if (durable.FreeListRoot != 0)
			{
				try
				{
					freeSpace = FdbLiteFreeListChain.Load(pager, durable.FreeListRoot, durable.Generation, chain);
					rebuilt = !manifest.IsChainOnDisk(pager, chain);
				}
				catch (InvalidDataException)
				{
					rebuilt = true;
				}
				if (rebuilt)
				{ // no key depends on the free list, and the tree tells which blocks are free
					freeSpace = FdbLiteTreeAudit.RebuildFreeSpace(pager, in durable);
					chain.Clear();
				}
			}

			bool shorter = fileBlockCount < durable.AllocationFrontier;
			if (shorter)
			{ // a crash can come after the tail of the file was given back, and before the commit that records it: these blocks are free
				if (!freeSpace.Contains(fileBlockCount, durable.AllocationFrontier - fileBlockCount))
				{
					throw new InvalidDataException($"The store uses {durable.AllocationFrontier} blocks, and the file ends after {fileBlockCount} blocks: the end of the file is lost.");
				}
				if (chosen + 1 < count)
				{ // the generation before this one may use the lost blocks, and the next open could not see that they are lost
					EraseSlot(pager, candidates[chosen + 1].Slot);
				}
				pager.Grow(durable.AllocationFrontier);
			}

			var engine = new FdbLiteEngine(pager, freeSpace, durable, durableSlot)
			{
				Chain = chain,
				FreeListRebuilt = rebuilt,
				RecoveryValidatedPages = verifiedBlocks,
				RecoveryRolledBack = chosen > 0,
				LastCommitLost = !file.InUse && file.LastGeneration > durable.Generation,
			};
			if (!shorter && chosen + 1 < count && candidates[chosen + 1].Header.Generation == durable.Generation - 1)
			{ // the other slot still holds the generation before this one: it stays readable
				engine.PreviousDurable = candidates[chosen + 1].Header;
			}
			if (chosen > 0)
			{ // erased before the flag is cleared: with a clear flag, the next open would choose it again
				EraseSlot(pager, candidates[0].Slot);
			}
			if (file.InUse)
			{
				engine.WriteSession(inUse: false);
			}
			if (rebuilt)
			{ // replaces the damaged list in the file
				engine.Commit(engine.BeginWrite(), durable.DatabaseVersion);
			}
			return engine;
		}

		/// <summary>Opens (or creates) a file-backed store.</summary>
		/// <param name="path">The path to the store file.</param>
		/// <param name="geometry">The geometry of a new store.</param>
		/// <param name="regionSizeInBytes">The size in bytes of each region of a new store.</param>
		/// <param name="initialSizeInBytes">Reserve this much file up front rather than growing into it a region at a time. See <see cref="FdbLiteMemoryMappedPager.Open"/>; it is a hint, not a cap.</param>
		/// <remarks>The file header records the geometry and the region size. For an existing store, both arguments are ignored.</remarks>
		public static FdbLiteEngine OpenOrCreateFile(string path, FdbLiteGeometry geometry, int regionSizeInBytes = FdbLiteMemoryMappedPager.DefaultRegionSizeInBytes, long initialSizeInBytes = 0)
		{
			bool exists = FdbLiteMemoryMappedPager.TryReadGeometry(path, out var existing, out int existingRegionSize);
			if (exists)
			{
				(geometry, regionSizeInBytes) = (existing, existingRegionSize);
			}
			var pager = FdbLiteMemoryMappedPager.Open(path, geometry, regionSizeInBytes, initialSizeInBytes);
			FdbLiteEngine engine;
			try
			{
				if (exists && pager.BlockCountAtOpen >= 3)
				{ // the pager maps whole regions, and another program may have cut the file inside the last one
					pager.Grow((pager.BlockCount + pager.RegionSizeInBlocks - 1) / pager.RegionSizeInBlocks * pager.RegionSizeInBlocks);
				}
				engine = exists ? Open(pager, pager.BlockCountAtOpen) : OpenOrCreate(pager);
				// at every open: the process that created the file may have stopped before this step
				FdbLiteMemoryMappedPager.FlushParentDirectories(path);
			}
			catch
			{ // the lock on the file goes with the pager
				pager.Abandon();
				throw;
			}
			// the file store's shipped default (a caller that needs determinism sets Off explicitly); engines
			// built over a raw pager - the emulator among them - keep the deterministic Off default
			engine.PreCommitConsolidation = FdbLitePreCommitConsolidation.Adaptive;
			return engine;
		}

		#region Writing...

		/// <summary>Append policy handed to every writer this engine starts (see <see cref="FdbLiteTreeWriter.AvoidSequentialAppendSplits"/>).</summary>
		public bool AvoidSequentialAppendSplits { get; set; } = true;

		/// <summary>Benchmark-only, dangerous: skips the data barrier so a commit ends in one flush. A crash can then persist the header without its pages, corrupting the store undetectably. Exists solely to measure the ceiling of the single-fsync commit design (see the 2026-08-06 design note) before its recovery machinery is built; never enable outside a throwaway benchmark store.</summary>
		public bool UnsafeSingleCommitBarrier { get; set; }

		/// <summary>Commit small generations with one flush, recording a validated manifest in the commit slot; a crashed-session recovery verifies the manifest and rolls back one generation on any missing or torn page. On by default (owner format ruling 2026-08-06; measured x1.66-1.76 on small-transaction commits at the crash-consistency the 192-point injection sweep proves); off reproduces the two-barrier protocol.</summary>
		public bool SingleFsyncCommits { get; set; } = true;

		/// <summary>Largest dirty set (tree pages) a single-fsync commit may carry; beyond it the commit takes the ordinary two-barrier path, which caps the worst-case crash validation by construction.</summary>
		public int SingleFsyncMaxManifestPages { get; set; } = 512;

		/// <summary>Commits that took the single-fsync manifest path (execution proof for the crash suite and the A/B).</summary>
		public long SingleFsyncCommitCount { get; private set; }

		/// <summary>Commits whose free list rode the slot inline instead of a chain block (format 4). A small-commit workload where this stays 0 means every commit is paying a chain block it should not.</summary>
		public long InlineFreeListCommitCount { get; private set; }

		/// <summary>Pages (and free-list blocks) verified by recovery at open, because the in-use flag showed a crashed session. Zero after a clean shutdown: the flag's whole point.</summary>
		public long RecoveryValidatedPages { get; private set; }

		/// <summary>True when the last commit of a crashed session was incomplete, and the store opened at the commit before it.</summary>
		public bool RecoveryRolledBack { get; private set; }

		/// <summary>True when the store was closed, and its last commit is now unreadable: the disk lost data that was safe, and the store opened at an older commit.</summary>
		public bool LastCommitLost { get; private set; }

		/// <summary>True when the free list of the last commit was damaged, and was computed again from the tree. No key was lost.</summary>
		public bool FreeListRebuilt { get; private set; }

		/// <summary>Streamed replace-run rebuilds across every committed generation (per-writer counters die with their writer; the merge family fires rarely, so the regression suite needs the lifetime sums).</summary>
		public long LifetimeStreamedReplaceRuns { get; private set; }

		/// <inheritdoc cref="LifetimeStreamedReplaceRuns"/>
		public long LifetimeStreamedDropLeading { get; private set; }

		/// <inheritdoc cref="LifetimeStreamedReplaceRuns"/>
		public long LifetimeStreamedJoins { get; private set; }

		/// <inheritdoc cref="LifetimeStreamedReplaceRuns"/>
		public long LifetimeStreamedMerges { get; private set; }

		/// <summary>Pre-commit consolidation policy (see <see cref="FdbLitePreCommitConsolidation"/>): <see cref="FdbLitePreCommitConsolidation.Off"/> by default, so the emulator and every determinism-sensitive configuration stays deterministic unless explicitly asked otherwise. <see cref="OpenOrCreateFile"/> ships file-backed stores with <see cref="FdbLitePreCommitConsolidation.Adaptive"/>.</summary>
		public FdbLitePreCommitConsolidation PreCommitConsolidation { get; set; } = FdbLitePreCommitConsolidation.Off;

		/// <summary>Hard cap on input pages one commit's consolidation may consume, whatever the budget says (safety against a pathological budget estimate).</summary>
		public const int ConsolidationHardPageCap = 48;

		/// <summary>Fraction of the recent commit cost the adaptive policy may spend per commit: the measured consolidation work runs mean 1-10% (max 13%) of a commit's own page-write bytes, so a tenth of the EMA already covers the median generation on every measured shape.</summary>
		public const double ConsolidationBudgetFraction = 0.10;

		/// <summary>Commits observed before the adaptive policy engages (the EMA seeds on commits that ran without consolidation).</summary>
		private const int AdaptiveSeedCommits = 4;

		/// <summary>EMA of total commit wall time (fsyncs included), in <see cref="Stopwatch"/> ticks</summary>
		private double CommitEmaStopwatchTicks { get; set; }

		private int CommitSamples { get; set; }

		/// <summary>Runs merged by pre-commit consolidation over this engine's lifetime</summary>
		public long ConsolidationRunsMerged { get; private set; }

		/// <summary>Viable runs left unmerged when a commit's consolidation stopped on its budget or caps: the number that distinguishes a heuristic that silently never fires from one that fires and does nothing</summary>
		public long ConsolidationRunsSkipped { get; private set; }

		/// <summary>Net pages freed by pre-commit consolidation over this engine's lifetime</summary>
		public long ConsolidationPagesFreed { get; private set; }

		/// <summary>The current commit-cost EMA the adaptive budget is a fraction of (zero until the first commit)</summary>
		public TimeSpan CommitDurationEma => Stopwatch.GetElapsedTime(0, (long) this.CommitEmaStopwatchTicks);

		/// <summary>The one uncommitted writer, when a write is in flight: the guard that turns a second <see cref="BeginWrite"/>, a foreign <see cref="Commit"/>, or a leaked writer from silent shared-state corruption into a loud exception.</summary>
		private FdbLiteTreeWriter? ActiveWriter;

		/// <summary>1 from the start of <see cref="BeginWrite"/> to the end of the commit or of the rollback. Two threads can call <see cref="BeginWrite"/> at the same time.</summary>
		private int WriteClaimed;

		/// <summary>Starts the writable generation (exactly one at a time; commit or abandon it before starting another).</summary>
		/// <remarks>The raw primitive: the caller owns the cleanup, and a writer that is neither committed nor abandoned blocks the engine and leaks its allocations. Prefer <see cref="Write()"/> (a disposable transaction) or the handler forms of <see cref="Write(ulong, Action{FdbLiteTreeWriter})"/>, which cannot leak.</remarks>
		public FdbLiteTreeWriter BeginWrite()
		{
			if (Interlocked.CompareExchange(ref this.WriteClaimed, 1, 0) != 0)
			{
				throw new InvalidOperationException("A write is already in flight: the engine is single-writer, and the previous writer was neither committed nor abandoned.");
			}
			try
			{
				EraseFailedSlot();
				var writer = new FdbLiteTreeWriter(this.Pager, this.Allocator, this.Durable.Generation + 1, this.Durable.RootPageId, this.PageBufferPool)
				{
					AvoidSequentialAppendSplits = this.AvoidSequentialAppendSplits,
				};
				this.ActiveWriter = writer;
				return writer;
			}
			catch
			{
				Volatile.Write(ref this.WriteClaimed, 0);
				throw;
			}
		}

		/// <summary>Rolls back an uncommitted writer: its buffered pages, its allocations, and the frees it recorded all revert, and the engine accepts a new writer.</summary>
		public void Abandon(FdbLiteTreeWriter writer)
		{
			Contract.NotNull(writer);
			if (!TryAbandon(writer))
			{
				throw new InvalidOperationException("The writer was already committed or abandoned.");
			}
		}

		/// <summary>Abandons <paramref name="writer"/> when (and only when) it is the one in flight; false when it was already committed or abandoned, which makes cleanup paths idempotent and safe to run after a successful publish.</summary>
		public bool TryAbandon(FdbLiteTreeWriter writer)
		{
			Contract.NotNull(writer);
			if (!ReferenceEquals(writer, this.ActiveWriter))
			{
				return false;
			}
			writer.RollbackAllocations();
			foreach (var block in this.NewChain)
			{
				this.FreeSpace.FreeImmediately(block, 1);
			}
			this.NewChain.Clear();
			this.ActiveWriter = null;
			Volatile.Write(ref this.WriteClaimed, 0);
			return true;
		}

		/// <summary>Starts a write transaction whose disposal is the safety net: commit it, or everything rolls back.</summary>
		public FdbLiteWriteTransaction Write() => new(this, BeginWrite());

		/// <summary>Runs <paramref name="handler"/> against a fresh writer and commits at <paramref name="databaseVersion"/>; a throwing handler (or a failing commit) rolls everything back.</summary>
		public void Write(ulong databaseVersion, Action<FdbLiteTreeWriter> handler)
		{
			Contract.NotNull(handler);
			var writer = BeginWrite();
			try
			{
				handler(writer);
				Commit(writer, databaseVersion);
			}
			catch
			{
				if (ReferenceEquals(this.ActiveWriter, writer)) { Abandon(writer); }
				throw;
			}
		}

		/// <inheritdoc cref="Write(ulong, Action{FdbLiteTreeWriter})"/>
		public TResult Write<TResult>(ulong databaseVersion, Func<FdbLiteTreeWriter, TResult> handler)
		{
			Contract.NotNull(handler);
			var writer = BeginWrite();
			try
			{
				var result = handler(writer);
				Commit(writer, databaseVersion);
				return result;
			}
			catch
			{
				if (ReferenceEquals(this.ActiveWriter, writer)) { Abandon(writer); }
				throw;
			}
		}

		/// <inheritdoc cref="Write(ulong, Action{FdbLiteTreeWriter})"/>
		/// <remarks>The writer is not thread-safe: the handler may await, but must touch the writer from one logical flow only.</remarks>
		public async Task WriteAsync(ulong databaseVersion, Func<FdbLiteTreeWriter, Task> handler)
		{
			Contract.NotNull(handler);
			var writer = BeginWrite();
			try
			{
				await handler(writer).ConfigureAwait(false);
				Commit(writer, databaseVersion);
			}
			catch
			{
				if (ReferenceEquals(this.ActiveWriter, writer)) { Abandon(writer); }
				throw;
			}
		}

		/// <summary>Slots the leaf directory reserves each time a splice exhausts its headroom.</summary>
		/// <remarks>Exposed here because the page layout itself is internal, and a benchmark has to be able to measure this both ways in one window. <b>1 reproduces the pre-headroom behaviour</b>, where the key area slides on every insert; the default is 32. Process-wide, and meant for measurement rather than for tuning a live store.</remarks>
		public static int LeafSlotGrowth
		{
			get => FdbLiteTreePage.SlotGrowth;
			set
			{
				Contract.GreaterOrEqual(value, 1);
				FdbLiteTreePage.SlotGrowth = value;
			}
		}

		/// <summary>Process-wide pool of page buffers, shared by all the stores with the same page size.</summary>
		private FdbLitePageBufferPool PageBufferPool => FdbLitePageBufferPool.Shared(this.Pager.Geometry.PageSize);

		/// <summary>Slot that a failed commit may have written (0 = none).</summary>
		private uint FailedSlot { get; set; }

		/// <summary>True when the last commit failed, and its slot could not be erased: after a crash, the store can open at that commit.</summary>
		internal bool HasFailedSlot => this.FailedSlot != 0;

		/// <summary>Erases the slot of a failed commit, before its pages are written again.</summary>
		/// <remarks>The next writer reuses the generation and the pages of the failed commit. Without this, a crash could leave the slot of the first attempt with the pages of the second one.</remarks>
		private void EraseFailedSlot()
		{
			if (this.FailedSlot != 0)
			{
				EraseSlot(this.Pager, this.FailedSlot);
				this.FailedSlot = 0;
			}
		}

		/// <summary>Blocks allocated by the current commit for the list of free ranges. They are free again if the commit fails.</summary>
		private List<uint> NewChain { get; set; } = [ ];

		/// <summary>Blocks that hold the list of free ranges of the last commit. Empty when the list is in the slot.</summary>
		private List<uint> Chain { get; set; } = [ ];

		/// <summary>What the current commit writes. Reused by each commit.</summary>
		private FdbLiteCommitManifest Manifest { get; } = new();

		/// <summary>Publishes a written generation: flush data, then flip the alternate header, then flush again.</summary>
		/// <remarks>When this throws, the writer is abandoned.</remarks>
		public void Commit(FdbLiteTreeWriter writer, ulong databaseVersion)
		{
			Contract.NotNull(writer);
			if (!ReferenceEquals(writer, this.ActiveWriter))
			{
				throw new InvalidOperationException("The writer was already committed or abandoned.");
			}
			Contract.Debug.Assert(writer.Generation == this.Durable.Generation + 1);

			try
			{
				CommitCore(writer, databaseVersion);
			}
			catch
			{
				if (this.ActiveWriter is null)
				{ // the commit is on the disk, and the failure came after it
					Volatile.Write(ref this.WriteClaimed, 0);
					throw;
				}
				try
				{ // the caller sees a failure: a crash must not bring this commit back
					EraseFailedSlot();
				}
				catch (Exception)
				{ // FailedSlot is still set: the next writer tries again
				}
				Abandon(writer);
				throw;
			}
			Volatile.Write(ref this.WriteClaimed, 0);
		}

		private void CommitCore(FdbLiteTreeWriter writer, ulong databaseVersion)
		{
			// the EMA measures the total commit wall time, fsyncs and consolidation included: it is the cost
			// baseline the adaptive budget takes its fraction of
			long commitStart = Stopwatch.GetTimestamp();

			// consolidation runs before the flush, while under-full dirty pages are still in-process buffers:
			// merging them here removes page writes from the flush instead of adding any
			RunPreCommitConsolidation(writer);

			// After consolidation: its merges rebuild parents through the same streamed sites
			this.LifetimeStreamedReplaceRuns += writer.StreamedReplaceRuns;
			this.LifetimeStreamedDropLeading += writer.StreamedDropLeading;
			this.LifetimeStreamedJoins += writer.StreamedJoins;
			this.LifetimeStreamedMerges += writer.StreamedMerges;

			// A small commit sends its data and its slot with one flush. The slot then lists what the commit wrote,
			// and after a crash the next open drops the commit when something is missing.
			// Pages that the writer flushed before this point are not in the list: such a commit takes two flushes.
			int blocksPerPage = this.Pager.Geometry.BlocksPerPage;
			bool singleFlush = this.SingleFsyncCommits
				&& writer.PagesWritten == 0
				&& writer.DirtyPageCount + (writer.ShadowExtentBlocks / blocksPerPage) <= this.SingleFsyncMaxManifestPages
				&& FdbLiteCommitManifest.SizeOf(writer.DirtyPageCount, writer.ShadowExtentCount) <= this.Pager.Geometry.BlockSize - FdbLiteSnapshotHeader.Size;

			// on the disk before the first write of the session: the next open must know that this session died
			MarkSessionInUse();

			this.Manifest.Clear();
			var manifest = singleFlush ? this.Manifest : null;

			// the writer holds its modified page images until now, so they must reach the pager before anything
			// else this commit writes, and well before the first flush barrier below
			writer.FlushDirtyPages(manifest);
			if (manifest is not null)
			{
				writer.AddExtents(manifest);
			}

			// the previous generation's free-list chain dies with this commit (an inline list dies with its slot)
			foreach (var block in this.Chain)
			{
				this.FreeSpace.FreeChainBlock(block, writer.Generation);
			}
			// the list rides the slot when its final range count fits next to this commit's manifest ids
			// (every free of the generation has happened by now, and the inline path allocates nothing, so
			// the count cannot move after the decision); a list that does not fit chains exactly as before
			uint freeRoot = this.FreeSpace.TotalRangeCount <= FdbLiteSnapshotHeader.FreeRangeCapacity(this.Pager.Geometry.BlockSize, manifest is null ? 0 : FdbLiteCommitManifest.SizeOf(manifest.Pages.Count, manifest.Extents.Count))
				? 0
				: FdbLiteFreeListChain.Persist(this.FreeSpace, this.Allocator, this.Pager, writer.Generation, manifest, this.NewChain);

			// barrier 1: every data and free-list block of this generation is durable before the header moves.
			// A manifest commit skips it: the manifest is what makes the missing ordering detectable.
			if (!singleFlush && !this.UnsafeSingleCommitBarrier)
			{
				this.Pager.Flush();
			}

			var header = new FdbLiteSnapshotHeader(
				Generation: writer.Generation,
				DatabaseVersion: databaseVersion,
				RootPageId: writer.Root,
				AllocatedBlockCount: this.Pager.BlockCount,
				FreeListRoot: freeRoot,
				AllocationFrontier: this.Allocator.Frontier,
				KeyCount: (ulong) ((long) this.Durable.KeyCount + writer.KeyCountDelta),
				Horizon: ComputePromoteLimit(writer.Generation));

			uint slot = this.DurableSlot == 1 ? 2u : 1u;
			this.FailedSlot = slot; // until the flush below returns, this commit may still fail
			WriteSlot(this.Pager, slot, in header, manifest, freeRoot == 0 ? this.FreeSpace : null);

			// barrier 2: the header (and with it the generation) becomes the durable truth
			this.Pager.Flush();

			lock (this.PinLock)
			{ // BeginRead/TryBeginReadAtVersion read these under the same lock; the snapshot header is a
			  // multi-field struct, so an unlocked assignment can tear against a concurrent pin and pin the
			  // wrong generation - which un-fences the reclaimer from blocks that root still references
				this.PreviousDurable = this.Durable;
				this.Durable = header;
				this.DurableSlot = slot;
			}
			this.FailedSlot = 0;
			(this.Chain, this.NewChain) = (this.NewChain, this.Chain);
			this.NewChain.Clear();
			this.ActiveWriter = null; // committed: from here on, an exception must not roll this generation back
			if (singleFlush) { this.SingleFsyncCommitCount++; }
			if (freeRoot == 0) { this.InlineFreeListCommitCount++; }

			// blocks freed by generations nothing can see anymore become reusable - and, page-sized runs and up,
			// hole-punched: promotion is the first moment neither retained header nor any pin can reference them,
			// so releasing the physical space is safe by the same fence that makes reuse safe
			this.FreeSpace.Promote(ComputePromoteLimit(this.Durable.Generation + 1), this.PunchFreedSpace ? this.PunchPromotedRange ??= PunchPromotedRangeCore : null);
			// the blocks of old free lists never wait for a pin: once the slot that names their list is replaced, nothing reads them
			this.FreeSpace.PromoteChainBlocks(this.Durable.Generation - 1);

			UpdateCommitEma(commitStart);
		}

		/// <summary>Runs the configured pre-commit consolidation on the writer, before its dirty set flushes.</summary>
		private void RunPreCommitConsolidation(FdbLiteTreeWriter writer)
		{
			var policy = this.PreCommitConsolidation;
			if (policy.IsOff)
			{
				return;
			}

			(int Merged, int Freed) result;
			if (!policy.IsAdaptive)
			{
				result = writer.ConsolidateUnderflow(policy.MaxRuns, ConsolidationHardPageCap);
			}
			else if (this.CommitSamples < AdaptiveSeedCommits)
			{ // the EMA seeds on the first commits running without consolidation, so the very first budget is
			  // derived from this store's real commit cost rather than from a guess
				return;
			}
			else
			{
				// the stopwatch decides only where the loop stops, never the order: two runs of the same
				// commit differ at most in a suffix of the merge list, and that suffix falls to the
				// background vacuum by construction - which is what makes a wall-clock heuristic tolerable
				double budgetTicks = this.CommitEmaStopwatchTicks * ConsolidationBudgetFraction;
				long start = Stopwatch.GetTimestamp();
				result = writer.ConsolidateUnderflow(int.MaxValue, ConsolidationHardPageCap, () => Stopwatch.GetTimestamp() - start > budgetTicks);
			}

			this.ConsolidationRunsMerged += result.Merged;
			this.ConsolidationPagesFreed += result.Freed;
			this.ConsolidationRunsSkipped += writer.ConsolidationRunsSkipped;
		}

		private void UpdateCommitEma(long startTimestamp)
		{
			long elapsed = Stopwatch.GetTimestamp() - startTimestamp;
			// alpha 0.2: a few commits of history, quick to follow a workload change, immune to one outlier
			this.CommitEmaStopwatchTicks = this.CommitSamples == 0 ? elapsed : (this.CommitEmaStopwatchTicks * 0.8) + (elapsed * 0.2);
			this.CommitSamples++;
		}

		/// <summary>Highest freed-at generation that is reusable while building <paramref name="buildingGeneration"/>: below the previous durable root, and at or below the oldest pin.</summary>
		private ulong ComputePromoteLimit(ulong buildingGeneration)
		{
			ulong limit = buildingGeneration - 2; // the backup header's generation stays intact
			lock (this.PinLock)
			{
				if (this.Pins.Count > 0)
				{
					ulong oldest = this.Pins.Keys.First();
					if (oldest < limit) { limit = oldest; }
				}
			}
			// retention policy: never reclaim above the retain floor (production leaves it wide open, so pins and the
			// backup generation govern; a test drops it to 0 to retain every generation - see RetainFloor)
			if (this.RetainFloor < limit) { limit = this.RetainFloor; }
			return limit;
		}

		#endregion

		#region Read pins...

		/// <summary>A pinned, immutable view of one committed generation.</summary>
		public readonly record struct ReadSnapshot(ulong Generation, ulong DatabaseVersion, uint RootPageId, ulong KeyCount);

		/// <summary>Pins the current durable generation for reading; every span read out of it stays valid until the pin is released.</summary>
		public ReadSnapshot BeginRead()
		{
			lock (this.PinLock)
			{
				var d = this.Durable;
				this.Pins.TryGetValue(d.Generation, out int count);
				this.Pins[d.Generation] = count + 1;
				return new(d.Generation, d.DatabaseVersion, d.RootPageId, d.KeyCount);
			}
		}

		/// <summary>Pins the generation that published a database version, when it is still retained: the current generation always, the previous one thanks to the crash-safety rule (its pages are freed at the current generation, which never promotes while current).</summary>
		public bool TryBeginReadAtVersion(ulong databaseVersion, out ReadSnapshot snapshot)
		{
			lock (this.PinLock)
			{
				FdbLiteSnapshotHeader header;
				if (this.Durable.DatabaseVersion == databaseVersion)
				{
					header = this.Durable;
				}
				else if (this.PreviousDurable is { } previous && previous.DatabaseVersion == databaseVersion)
				{
					header = previous;
				}
				else
				{
					snapshot = default;
					return false;
				}

				this.Pins.TryGetValue(header.Generation, out int count);
				this.Pins[header.Generation] = count + 1;
				snapshot = new(header.Generation, header.DatabaseVersion, header.RootPageId, header.KeyCount);
				return true;
			}
		}

		/// <summary>Releases a pin (reclamation of its generation resumes at the next commit).</summary>
		public void EndRead(in ReadSnapshot snapshot)
		{
			lock (this.PinLock)
			{
				if (this.Pins.TryGetValue(snapshot.Generation, out int count))
				{
					if (count <= 1) { this.Pins.Remove(snapshot.Generation); } else { this.Pins[snapshot.Generation] = count - 1; }
				}
			}
		}

		/// <summary>Walks the current durable generation (under its own read pin) and returns its aggregate tree statistics, wasted bytes included.</summary>
		/// <remarks>O(pages): an inspection call for probes, tests and space diagnostics, never a hot-path one.</remarks>
		public FdbLiteTreeStatistics MeasureTreeStatistics()
		{
			var pin = BeginRead();
			try
			{
				return FdbLiteTreeStatistics.Measure(this.Pager, pin.RootPageId);
			}
			finally
			{
				EndRead(in pin);
			}
		}

		/// <summary>Checks the last commit: the structure of the tree, the checksum of every page and large value, the number of keys, and the use of every block of the file.</summary>
		/// <param name="maxProblems">The check stops once this many problems are found.</param>
		/// <returns>The problems, or an empty list when the store is sound.</returns>
		/// <remarks>This reads the whole store. Never call it while a writer is open.</remarks>
		public List<string> CheckIntegrity(int maxProblems = 16)
		{
			Contract.Positive(maxProblems);
			if (this.ActiveWriter is not null)
			{
				throw new InvalidOperationException("The store cannot be checked while a write is in flight.");
			}
			return FdbLiteTreeAudit.Check(this.Pager, this.DurableSlot, this.Durable, this.Allocator.Frontier, this.FreeSpace, maxProblems);
		}

		/// <summary>Sums the free-space map: bytes already reusable, and bytes awaiting their promotion generation.</summary>
		/// <remarks>An inspection call for space diagnostics: together with <see cref="FdbLiteSnapshotHeader.AllocationFrontier"/> and the tree aggregates it decomposes the file into live tree, circulating free space, and allocation headroom. Serialized under the single-writer model: call it between write generations.</remarks>
		public (long ReusableBytes, long PendingBytes) MeasureFreeSpace()
		{
			int blockSizeLog2 = this.Pager.Geometry.BlockSizeLog2;
			long reusable = 0;
			long pending = 0;
			foreach (var (generation, _, count) in this.FreeSpace.Enumerate())
			{
				if (generation == 0) { reusable += (long) count << blockSizeLog2; }
				else { pending += (long) count << blockSizeLog2; }
			}
			return (reusable, pending);
		}

		/// <summary>Blocks given back to the filesystem by <see cref="ReclaimTail"/> over this engine's lifetime</summary>
		public long TailBlocksReclaimed { get; private set; }

		/// <summary>Gives the free space at the file's tail back: the reusable run that ends at the allocation frontier leaves the free map, the frontier moves down to its start, the pager drops the whole regions above it, and a maintenance generation records the new frontier.</summary>
		/// <returns>Blocks taken out of the free map; 0 when no reusable run ends at the frontier, or a read pin is held (the pager's truncation unmaps every region, so it needs a pin-free moment: retry after the readers are gone)</returns>
		/// <remarks>
		/// <para>Serialized under the single-writer model: never call it while a writer is open. The generation it commits changes nothing logically and republishes the current database version, like <see cref="VacuumStep"/>.</para>
		/// <para>Only promoted space qualifies, so neither retained header references a block above the new frontier. A crash between the truncation and the header flush leaves the previous header naming a frontier past the end of file; the allocator grows the file again on its next tail allocation, and no page is lost.</para>
		/// <para>Recovers only the free space that happens to sit at the tail; scattered free space stays in the map. The recovered fraction (<see cref="TailBlocksReclaimed"/> against the reusable block count before the call) is the number that decides whether relocating live pages downward is worth building.</para>
		/// </remarks>
		public uint ReclaimTail()
		{
			if (this.RetainFloor != ulong.MaxValue)
			{ // the readers of a store that keeps every generation hold no pin
				return 0;
			}

			// erases the slot of a failed commit first: its pages can be in the part of the file that goes away
			var writer = BeginWrite();
			uint count;
			try
			{
				lock (this.PinLock)
				{ // BeginRead pins under this lock, so no span over a mapped region is live while the pager unmaps
					if (this.Pins.Count > 0 || !this.FreeSpace.TryTakeTail(this.Allocator.Frontier, out uint start, out count))
					{
						Abandon(writer);
						return 0;
					}
					this.Allocator.LowerFrontier(start);
					this.Pager.Truncate(start);
				}
				Commit(writer, this.Durable.DatabaseVersion);
			}
			catch
			{
				if (ReferenceEquals(this.ActiveWriter, writer)) { Abandon(writer); }
				throw;
			}
			this.TailBlocksReclaimed += count;
			return count;
		}

		/// <summary>Vacuum steps that merged something over this engine's lifetime</summary>
		public long VacuumStepsExecuted { get; private set; }

		/// <summary>Net pages freed by the background vacuum over this engine's lifetime</summary>
		public long VacuumPagesFreed { get; private set; }

		/// <summary>Runs one background-vacuum step: a maintenance generation with no logical changes that merges the worst region's adjacent sparse leaves at the volatility-adaptive fill target.</summary>
		/// <param name="maxInputPages">Bound on leaves one step may consume (the wall-clock bound of a step)</param>
		/// <returns>What the step did; <c>PagesFreed == 0</c> means no viable run exists and nothing was written - the caller's signal to stop its trigger loop</returns>
		/// <remarks>
		/// <para>Serialized under the single-writer model like any write generation: never call it while another writer is open. The step commits at the current database version (readers observe no logical change), the trigger belongs to the caller: <see cref="GetTreeAggregates"/> is the O(1) signal (<c>LeafCount</c> against <c>ceil(LeafLiveBytes / (0.90 x pageSize))</c> is the tree's reclaim opportunity).</para>
		/// <para>Whatever the pre-commit arm skips on budget falls to this arm by construction: its candidacy is occupancy, not the commit-time notes, so any leaf that sits sparse - noted or never noted - is found here. Cross-parent runs (out of the pre-commit arm's scope) are in scope here and only here.</para>
		/// </remarks>
		public FdbLiteTreeWriter.VacuumOutcome VacuumStep(int maxInputPages = 16)
		{
			Contract.GreaterOrEqual(maxInputPages, 2);
			var writer = BeginWrite();
			try
			{
				var outcome = writer.VacuumWorstRegion(maxInputPages);
				if (outcome.InputPages == 0)
				{ // nothing viable: the writer allocated and wrote nothing, and abandoning it releases the write slot
					Abandon(writer);
					return outcome;
				}
				Commit(writer, this.Durable.DatabaseVersion);
				this.VacuumStepsExecuted++;
				this.VacuumPagesFreed += outcome.PagesFreed;
				return outcome;
			}
			catch
			{
				if (ReferenceEquals(this.ActiveWriter, writer)) { Abandon(writer); }
				throw;
			}
		}

		/// <summary>Applies an ordered run of key/value pairs to <c>[begin, end)</c>, grafting whole pages when the run owns the range outright.</summary>
		/// <param name="run">Pairs in strictly ascending key order, every key inside <c>[begin, end)</c>.</param>
		/// <param name="begin">Inclusive lower bound of the range the run targets.</param>
		/// <param name="end">Exclusive upper bound of the range the run targets.</param>
		/// <param name="options">Declared volatility, which selects the fill target; see <see cref="FdbLiteImportOptions"/>.</param>
		/// <param name="databaseVersion">Version the import's generation is published at. The caller owns the version counter, exactly as for <see cref="Commit"/>: the engine never invents one.</param>
		/// <returns>Number of keys applied.</returns>
		/// <remarks>
		/// <para>The gate is exact rather than a share of the range: the graft path clears <c>[begin, end)</c> before it
		/// renders, so it may only run when the run supplies every key the range already holds, and a key the run does
		/// not supply is never dropped. A restore owns 100% of its range by construction and always takes the graft; an
		/// ordinary commit owns a fraction of a percent and always takes the fallback. Grafting around a handful of
		/// survivors (one gap-graft per survivor, the design's situation D) is the follow-up that would move the gate off
		/// zero, and until it exists a partial run is served correctly by the fallback rather than incorrectly by the
		/// graft.</para>
		/// <para>That a fallback exists at all is what the density curve says: the graft is worth its cost only when the
		/// run owns a large share of the range it targets. Measured on 500,000 keys, fill against how much of the range
		/// one ordered run covers is a valley: 74% at 0.2% coverage, bottoming at 67% around a tenth, then 79% at half
		/// and 99% at full, while scattered arrival sits flat at 76%. Ordered arrival therefore only beats scattered from
		/// roughly half the range upward, and below that it packs no better while costing up to 20x the CPU.</para>
		/// <para>Keys and values are stored inline. A key longer than <see cref="FdbLiteGeometry.MaxKeyLength"/> or a
		/// value longer than <see cref="FdbLiteGeometry.MaxInlineValueLength"/> is rejected instead of being silently
		/// truncated: the out-of-line extent path that <c>Insert</c> uses is not wired into the graft renderer yet.</para>
		/// <para>Everything the caller can get wrong is checked before any write begins, so a rejected import leaves the
		/// store exactly as it was.</para>
		/// <para>Commits its own generation, at <paramref name="databaseVersion"/>. An import changes what readers see,
		/// so - unlike <see cref="VacuumStep"/>, which republishes the current version because it changes nothing
		/// logically - reusing the previous version would make that generation unreachable through
		/// <see cref="TryBeginReadAtVersion"/>.</para>
		/// <para>Serialized under the single-writer model like any write generation: never call it while another
		/// writer is open - it opens (and commits) its own.</para>
		/// </remarks>
		/// <exception cref="ArgumentException">The range is empty or its upper bound is too long, or the run is not in strictly ascending key order, or it holds a key outside <c>[begin, end)</c>, an oversized key, or an oversized value.</exception>
		public int Import(IEnumerable<KeyValuePair<Slice, Slice>> run, Slice begin, Slice end, FdbLiteImportOptions options, ulong databaseVersion)
		{
			Contract.NotNull(run);
			if (begin.Span.SequenceCompareTo(end.Span) >= 0)
			{
				throw new ArgumentException("The end key must sort strictly above the begin key: the imported range cannot be empty.", nameof(end));
			}
			// the graft writes `end` as a separator when it repairs the bound the clear left behind, so the range's
			// upper bound is held to the same ceiling as a key
			int maxKeyLength = this.Pager.Geometry.MaxKeyLength;
			if (end.Count > maxKeyLength)
			{
				throw new ArgumentException($"The imported range's upper bound is {end.Count} bytes long, which exceeds the maximum key length of {maxKeyLength}: the bound is written as a separator, so it is held to the same ceiling as a key.", nameof(end));
			}

			int maxInline = this.Pager.Geometry.MaxInlineValueLength;
			var cells = new List<FdbLiteTreeWriter.CellRef>();
			foreach (var kv in run)
			{
				var key = kv.Key.Span;
				var value = kv.Value.Span;
				if (key.Length > maxKeyLength)
				{
					throw new ArgumentException($"The key at index {cells.Count} of the run is {key.Length} bytes long, which exceeds the maximum key length of {maxKeyLength}.", nameof(run));
				}
				if (value.Length > maxInline)
				{
					throw new ArgumentException($"The value at index {cells.Count} of the run is {value.Length} bytes long, which exceeds the maximum inline value length of {maxInline}: a longer value needs the out-of-line extent path, which Import does not implement.", nameof(run));
				}
				if (key.SequenceCompareTo(begin.Span) < 0 || key.SequenceCompareTo(end.Span) >= 0)
				{
					throw new ArgumentException($"The key at index {cells.Count} of the run falls outside the imported range [begin, end).", nameof(run));
				}
				if (cells.Count > 0 && cells[^1].ResolveKey(default).SequenceCompareTo(key) >= 0)
				{
					throw new ArgumentException($"The key at index {cells.Count} of the run does not sort strictly above the one before it: the run must be in strictly ascending key order.", nameof(run));
				}

				// One buffer per cell, key then value, which is the shape both paths below read: the graft renders
				// these cells as they are, and the fallback resolves the two parts back out of them, so the run is
				// materialised once whichever path is taken
				var buffer = new byte[key.Length + value.Length];
				key.CopyTo(buffer);
				value.CopyTo(buffer.AsSpan(key.Length));
				cells.Add(FdbLiteTreeWriter.CellRef.OfLeafBuffer(buffer, key.Length, value.Length, 0));
			}
			if (cells.Count == 0)
			{
				return 0;
			}

			// the list is the backing array: a span over it skips a full copy of the run (~24 MB on a 500k restore)
			ReadOnlySpan<FdbLiteTreeWriter.CellRef> all = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(cells);
			var writer = BeginWrite();
			try
			{
				// stopAfter is 1 because the gate is "no survivor at all": once one exists the answer is settled, and
				// the walk has nothing left to learn. The count is the density test - a run with survivors in its range
				// is by definition not the whole of it.
				if (writer.CountSurvivors(begin.Span, end.Span, all, stopAfter: 1) == 0)
				{
					writer.ImportRun(begin.Span, end.Span, all, options.FillCeiling(this.Pager.Geometry.PageSize), options.Volatility);
				}
				else
				{ // sparse: per-key insertion, which is what the measured curve says is right below about half coverage
					foreach (ref readonly var cell in all)
					{
						writer.Insert(cell.ResolveKey(default), cell.ResolveValue(default));
					}
				}

				Commit(writer, databaseVersion);
				return all.Length;
			}
			catch
			{
				if (ReferenceEquals(this.ActiveWriter, writer)) { Abandon(writer); }
				throw;
			}
		}

		/// <summary>Tree-wide totals of the current durable generation, from its root page's aggregate block: O(1), exact, and safe on any thread.</summary>
		public FdbLiteTreeAggregates GetTreeAggregates()
		{
			var pin = BeginRead();
			try
			{
				return FdbLiteTreeAggregates.Read(this.Pager, pin.RootPageId);
			}
			finally
			{
				EndRead(in pin);
			}
		}

		/// <summary>Slow-reader observability: pin count, the oldest pinned generation, and the blocks retained only by unpromoted frees.</summary>
		public (int PinCount, ulong? OldestPinnedGeneration, long PendingReclaimBlocks) GetStats()
		{
			lock (this.PinLock)
			{
				int pins = 0;
				foreach (var kv in this.Pins) { pins += kv.Value; }
				return (pins, this.Pins.Count > 0 ? this.Pins.Keys.First() : null, this.FreeSpace.PendingBlockCount);
			}
		}

		#endregion

		/// <inheritdoc />
		/// <remarks>Disposing unmaps the store: a reader still holding a pinned snapshot would then dereference
		/// unmapped memory - a native fault, not a managed exception - so live pins fail this loudly instead.</remarks>
		public void Dispose()
		{
			lock (this.PinLock)
			{
				if (this.Pins.Count != 0)
				{
					throw new InvalidOperationException("The store still has pinned readers: closing it would unmap memory that they can still read.");
				}
			}
			try
			{
				if (this.SessionMarkedInUse)
				{ // every commit is on the disk: the next open has nothing to verify
					this.SessionMarkedInUse = false;
					EraseFailedSlot();
					WriteSession(inUse: false);
				}
			}
			finally
			{
				this.Pager.Dispose();
			}
		}

		#region Session...

		private bool SessionMarkedInUse;

		/// <summary>Records that a session is writing to the store, before its first commit writes anything.</summary>
		private void MarkSessionInUse()
		{
			if (!this.SessionMarkedInUse)
			{
				WriteSession(inUse: true);
				this.SessionMarkedInUse = true;
			}
		}

		/// <summary>Writes the session section of the file header, and flushes it.</summary>
		private void WriteSession(bool inUse)
		{
			int blockSize = this.Pager.Geometry.BlockSize;
			var buffer = ArrayPool<byte>.Shared.Rent(blockSize);
			try
			{
				var block = buffer.AsSpan(0, blockSize);
				this.Pager.ReadBlocks(0, 1).CopyTo(block);
				FdbLiteFileHeader.WriteSession(block, inUse, this.Durable.Generation);
				this.Pager.WriteBlocks(0, block);
				this.Pager.Flush();
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}
		}

		#endregion

	}

}
