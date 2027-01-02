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

	/// <summary>Tracks freed block ranges and when they become safe to reuse (delayed free).</summary>
	/// <remarks>
	/// <para>A range freed while building generation F was last referenced by the tree of generation F-1: it becomes reusable only when no retained root and no pin can still see that tree. The engine computes the resulting promotion limit (<c>min(durableGeneration - 1, oldest pin)</c>) and calls <see cref="Promote"/>; this class only orders ranges by generation.</para>
	/// <para>Single-writer machinery (used under the engine's commit lock): no synchronization inside.</para>
	/// </remarks>
	public sealed class FdbLiteFreeSpaceMap
	{

		// ponytail: sorted List with O(n) inserts for the reusable set; an interval tree replaces it if allocation ever measures hot

		/// <summary>Reusable ranges, sorted by start block, adjacent ranges coalesced</summary>
		private List<(uint Start, uint Count)> Reusable { get; } = [ ];

		/// <summary>Ranges awaiting their promotion generation, in freed order (generations are monotonic)</summary>
		private Queue<(ulong Generation, uint Start, uint Count)> Pending { get; } = new();

		/// <summary>Blocks of old free lists, in freed order. No reader ever reads them, so they wait only for the two commit slots, and never for a pin.</summary>
		/// <remarks>If they waited for the pins, each commit under a pin would add the blocks of the previous list to the next list, which would then grow at each commit by a part of its own length.</remarks>
		private Queue<(ulong Generation, uint Block)> PendingChainBlocks { get; } = new();

		/// <summary>Generation of the last range added to <see cref="Pending"/> or to <see cref="PendingChainBlocks"/></summary>
		private ulong LastFreedGeneration { get; set; }

		/// <summary>Number of reusable ranges (not blocks)</summary>
		public int ReusableRangeCount => this.Reusable.Count;

		/// <summary>Number of ranges still waiting for promotion</summary>
		public int PendingRangeCount => this.Pending.Count + this.PendingChainBlocks.Count;

		/// <summary>Total number of ranges tracked (the free-list serialization size driver)</summary>
		public int TotalRangeCount => this.Reusable.Count + this.PendingRangeCount;

		/// <summary>Total reusable blocks (allocation capacity before tail growth)</summary>
		public long ReusableBlockCount
		{
			get
			{
				long sum = 0;
				foreach (var r in this.Reusable) { sum += r.Count; }
				return sum;
			}
		}

		/// <summary>Running total of the blocks in <see cref="Pending"/> and <see cref="PendingChainBlocks"/>, maintained by <see cref="Free"/>/<see cref="Promote"/> so <see cref="PendingBlockCount"/> never walks the queue - a monitoring thread reads it while the writer mutates the queue, and an enumeration there would tear.</summary>
		private long PendingBlocks;

		/// <summary>Total blocks retained only because their generation has not been promoted yet (the FL-21 slow-reader observability number). Safe to read from any thread.</summary>
		public long PendingBlockCount => Volatile.Read(ref this.PendingBlocks);

		/// <summary>Records a range freed while building <paramref name="generation"/> (not reusable yet).</summary>
		public void Free(uint start, uint count, ulong generation)
		{
			Contract.Positive(count);
			Contract.Debug.Requires(this.PendingRangeCount == 0 || this.LastFreedGeneration <= generation, "generations are monotonic");
			this.LastFreedGeneration = generation;
			this.Pending.Enqueue((generation, start, count));
			Volatile.Write(ref this.PendingBlocks, this.PendingBlocks + count);
		}

		/// <summary>Records a block of the previous free list, which the commit of <paramref name="generation"/> replaces.</summary>
		/// <remarks>In the file, this block is an ordinary range: no pin survives a restart, so both kinds then follow the same rule.</remarks>
		public void FreeChainBlock(uint block, ulong generation)
		{
			Contract.Debug.Requires(this.PendingRangeCount == 0 || this.LastFreedGeneration <= generation, "generations are monotonic");
			this.LastFreedGeneration = generation;
			this.PendingChainBlocks.Enqueue((generation, block));
			Volatile.Write(ref this.PendingBlocks, this.PendingBlocks + 1);
		}

		/// <summary>Adds a range read from a stored free list (generation 0 = reusable now).</summary>
		internal void Restore(ulong generation, uint start, uint count)
		{
			if (generation == 0) { FreeImmediately(start, count); } else { Free(start, count, generation); }
		}

		/// <summary>Records a range that is immediately reusable (never referenced by any retained tree: allocation waste, startup-sweep finds).</summary>
		public void FreeImmediately(uint start, uint count)
		{
			Contract.Positive(count);
			InsertReusable(start, count);
		}

		/// <summary>Moves every pending range freed at or before <paramref name="reusableUpToInclusive"/> into the reusable set.</summary>
		/// <param name="promoted">Invoked once per promoted range (start, count), after it entered the reusable set: the hook the engine hangs the hole punch on.</param>
		public void Promote(ulong reusableUpToInclusive, Action<uint, uint>? promoted = null)
		{
			while (this.Pending.TryPeek(out var head) && head.Generation <= reusableUpToInclusive)
			{
				this.Pending.Dequeue();
				Volatile.Write(ref this.PendingBlocks, this.PendingBlocks - head.Count);
				InsertReusable(head.Start, head.Count);
				promoted?.Invoke(head.Start, head.Count);
			}
		}

		/// <summary>Moves every block of an old free list, freed at or before <paramref name="reusableUpToInclusive"/>, into the reusable set.</summary>
		/// <param name="reusableUpToInclusive">Last generation that no commit slot can reach. Pins do not lower it.</param>
		public void PromoteChainBlocks(ulong reusableUpToInclusive)
		{
			while (this.PendingChainBlocks.TryPeek(out var head) && head.Generation <= reusableUpToInclusive)
			{
				this.PendingChainBlocks.Dequeue();
				Volatile.Write(ref this.PendingBlocks, this.PendingBlocks - 1);
				InsertReusable(head.Block, 1);
			}
		}

		/// <summary>Takes the first reusable run of <paramref name="count"/> blocks whose start is a multiple of <paramref name="alignment"/> and which does not straddle a <paramref name="regionSizeInBlocks"/> boundary.</summary>
		public bool TryAllocate(uint count, uint alignment, uint regionSizeInBlocks, out uint start, bool fromHighEnd = false)
		{
			Contract.Requires(count > 0 && BitOperations.IsPow2(alignment) && BitOperations.IsPow2(regionSizeInBlocks) && count <= regionSizeInBlocks);

			if (fromHighEnd)
			{
				// Leaf pages allocate from the high end so that, over the churn of copy-on-write, they cluster near
				// the end of the file and leave the low reusable runs for internal pages (which allocate low). Scan
				// ranges high to low, and within a range take the highest aligned run that fits without straddling a
				// region boundary.
				for (int i = this.Reusable.Count - 1; i >= 0; i--)
				{
					var (rangeStart, rangeCount) = this.Reusable[i];
					if (rangeCount < count) { continue; }

					// highest aligned start whose run ends at or before the range end
					uint candidate = (rangeStart + rangeCount - count) & ~(alignment - 1);
					while (candidate >= rangeStart)
					{
						uint region = candidate / regionSizeInBlocks;
						if ((candidate + count - 1) / regionSizeInBlocks != region)
						{ // would straddle: the highest position that still fits ends at this region's last block
							candidate = ((region + 1) * regionSizeInBlocks - count) & ~(alignment - 1);
							continue;
						}

						RemoveFromRange(i, rangeStart, rangeCount, candidate, count);
						start = candidate;
						return true;
					}
				}

				start = 0;
				return false;
			}

			for (int i = 0; i < this.Reusable.Count; i++)
			{
				var (rangeStart, rangeCount) = this.Reusable[i];

				// candidate start: aligned up within the range
				uint candidate = (rangeStart + alignment - 1) & ~(alignment - 1);
				while (candidate + count <= rangeStart + rangeCount)
				{
					uint region = candidate / regionSizeInBlocks;
					if ((candidate + count - 1) / regionSizeInBlocks != region)
					{ // would straddle: the only aligned position that can still work in this range starts at the next region boundary
						candidate = (region + 1) * regionSizeInBlocks;
						continue;
					}

					// take [candidate, candidate + count) out of the range
					RemoveFromRange(i, rangeStart, rangeCount, candidate, count);
					start = candidate;
					return true;
				}
			}

			start = 0;
			return false;
		}

		/// <summary>Tests if all the blocks of a range are free, reusable or not.</summary>
		public bool Contains(uint start, uint count)
		{
			long missing = count;
			foreach (var (_, rangeStart, rangeCount) in Enumerate())
			{ // the ranges never overlap
				long end = Math.Min((long) start + count, (long) rangeStart + rangeCount);
				missing -= Math.Max(0, end - Math.Max(start, rangeStart));
			}
			return missing == 0;
		}

		/// <summary>Takes the reusable run that ends exactly at <paramref name="frontier"/> out of the map: the free space that sits at the file's tail, which the engine gives back to the filesystem instead of keeping it in circulation.</summary>
		/// <remarks>Only reusable space qualifies. A pending range at the tail stays where it is: a retained root may still reference it.</remarks>
		public bool TryTakeTail(uint frontier, out uint start, out uint count)
		{
			int last = this.Reusable.Count - 1;
			if (last >= 0 && this.Reusable[last].Start + this.Reusable[last].Count == frontier)
			{
				(start, count) = this.Reusable[last];
				this.Reusable.RemoveAt(last);
				return true;
			}
			start = 0;
			count = 0;
			return false;
		}

		/// <summary>Removes every pending range freed by <paramref name="generation"/> or later: the rollback of an abandoned writer, whose recorded frees would otherwise release pages the durable tree still references.</summary>
		/// <remarks>The next writer uses the same generation again.</remarks>
		public void RemovePendingFrom(ulong generation)
		{
			if (this.PendingRangeCount == 0 || this.LastFreedGeneration < generation)
			{
				return;
			}

			long removedBlocks = 0;
			for (int i = this.Pending.Count; i > 0; i--)
			{ // one full turn of the queue keeps the order
				var entry = this.Pending.Dequeue();
				if (entry.Generation < generation) { this.Pending.Enqueue(entry); } else { removedBlocks += entry.Count; }
			}
			for (int i = this.PendingChainBlocks.Count; i > 0; i--)
			{
				var entry = this.PendingChainBlocks.Dequeue();
				if (entry.Generation < generation) { this.PendingChainBlocks.Enqueue(entry); } else { removedBlocks++; }
			}
			this.LastFreedGeneration = generation - 1;
			Volatile.Write(ref this.PendingBlocks, this.PendingBlocks - removedBlocks);
		}

		/// <summary>Enumerates every tracked range, reusable first (generation 0), then pending by generation.</summary>
		public IEnumerable<(ulong Generation, uint Start, uint Count)> Enumerate()
		{
			foreach (var r in this.Reusable)
			{
				yield return (0, r.Start, r.Count);
			}

			// the reader of the list expects the generations in order
			using var chainBlocks = this.PendingChainBlocks.GetEnumerator();
			bool hasChainBlock = chainBlocks.MoveNext();
			foreach (var p in this.Pending)
			{
				while (hasChainBlock && chainBlocks.Current.Generation < p.Generation)
				{
					yield return (chainBlocks.Current.Generation, chainBlocks.Current.Block, 1);
					hasChainBlock = chainBlocks.MoveNext();
				}
				yield return p;
			}
			while (hasChainBlock)
			{
				yield return (chainBlocks.Current.Generation, chainBlocks.Current.Block, 1);
				hasChainBlock = chainBlocks.MoveNext();
			}
		}

		private void RemoveFromRange(int index, uint rangeStart, uint rangeCount, uint takenStart, uint takenCount)
		{
			uint before = takenStart - rangeStart;
			uint after = (rangeStart + rangeCount) - (takenStart + takenCount);
			if (before == 0 && after == 0)
			{
				this.Reusable.RemoveAt(index);
			}
			else if (before == 0)
			{
				this.Reusable[index] = (takenStart + takenCount, after);
			}
			else if (after == 0)
			{
				this.Reusable[index] = (rangeStart, before);
			}
			else
			{ // the take splits the range in two
				this.Reusable[index] = (rangeStart, before);
				this.Reusable.Insert(index + 1, (takenStart + takenCount, after));
			}
		}

		private void InsertReusable(uint start, uint count)
		{
			// binary search for the insertion point by start block
			int lo = 0, hi = this.Reusable.Count;
			while (lo < hi)
			{
				int mid = (lo + hi) >> 1;
				if (this.Reusable[mid].Start < start) { lo = mid + 1; } else { hi = mid; }
			}

			// always-on, deliberately: a double free is the free-map signature of the worst corruption class
			// this engine can have (one block handed to two owners), and Release-only silence here converts
			// "loud failure at the offending commit" into "cross-page corruption discovered days later"
			Contract.Requires(lo == this.Reusable.Count || start + count <= this.Reusable[lo].Start, "freed range overlaps a free range (double free)");
			Contract.Requires(lo == 0 || this.Reusable[lo - 1].Start + this.Reusable[lo - 1].Count <= start, "freed range overlaps a free range (double free)");

			// coalesce with the previous and/or next range when adjacent
			bool mergePrev = lo > 0 && this.Reusable[lo - 1].Start + this.Reusable[lo - 1].Count == start;
			bool mergeNext = lo < this.Reusable.Count && start + count == this.Reusable[lo].Start;

			if (mergePrev && mergeNext)
			{
				this.Reusable[lo - 1] = (this.Reusable[lo - 1].Start, this.Reusable[lo - 1].Count + count + this.Reusable[lo].Count);
				this.Reusable.RemoveAt(lo);
			}
			else if (mergePrev)
			{
				this.Reusable[lo - 1] = (this.Reusable[lo - 1].Start, this.Reusable[lo - 1].Count + count);
			}
			else if (mergeNext)
			{
				this.Reusable[lo] = (start, count + this.Reusable[lo].Count);
			}
			else
			{
				this.Reusable.Insert(lo, (start, count));
			}
		}

	}

}
