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

	/// <summary>Structural audit of a committed tree generation: checks each page against what its ancestors say it must contain.</summary>
	/// <remarks>
	/// <para>This exists because a page-internal check cannot arbitrate a corrupt page. Whether keys ascend, whether the header agrees with the cells, whether a rebuild preserved what it was handed - all of those are computed from the page under suspicion, so a defect that still satisfies them is invisible no matter how carefully the check is written. A key that lost its last bytes is the standard example: it is a proper prefix of every key after it, so it sorts exactly where a search expects it and every ordering check passes.</para>
	/// <para>A B+tree carries its own oracle. The separators on either side of a child were written by the parent, when that child was created, and they state what the child's key range must be. Nothing inside the child contributes to them, so comparing the two can settle what neither can settle alone. That is the check here, and it is the class of check that finds corruption a page cannot self-report.</para>
	/// <para>Cost is one pass over every page, so this belongs in a verify mode, a test, or a debugging session - not on the read path.</para>
	/// </remarks>
	public static class FdbLiteTreeAudit
	{

		/// <summary>Audits the generation rooted at <paramref name="root"/> and returns what is wrong with it, empty when it is sound.</summary>
		/// <param name="pager">Pager holding the generation (the writer's <see cref="FdbLiteTreeWriter.PagerView"/> to audit a generation being built)</param>
		/// <param name="root">Root page of the generation to walk</param>
		/// <param name="maxProblems">Stops walking once this many problems are found, since one corrupt page usually reports many</param>
		public static List<string> Check(IFdbLitePager pager, uint root, int maxProblems = 16)
		{
			Contract.NotNull(pager);
			Contract.Positive(maxProblems);

			var context = new Context(pager, maxProblems);
			if (root != 0)
			{
				Walk(context, root, null, null, 0, ulong.MaxValue);
			}
			return context.Problems;
		}

		/// <summary>Audits the last commit of a store: the slot, the tree, every checksum, and the owner of every block.</summary>
		/// <param name="pager">Pager of the store</param>
		/// <param name="slot">Slot that holds the last commit</param>
		/// <param name="durable">Header of the last commit</param>
		/// <param name="frontier">End of the allocated blocks. It can be above the one of the header, when a transaction failed after the last commit.</param>
		/// <param name="freeSpace">Free ranges in memory</param>
		/// <param name="maxProblems">Stops once this many problems are found</param>
		internal static List<string> Check(IFdbLitePager pager, uint slot, in FdbLiteSnapshotHeader durable, uint frontier, FdbLiteFreeSpaceMap freeSpace, int maxProblems)
		{
			var context = new Context(pager, maxProblems) { Owners = new Owner[frontier] };
			context.Owners.AsSpan(0, 3).Fill(Owner.Header);

			var slotBlock = pager.ReadBlocks(slot, 1);
			if (!FdbLiteSnapshotHeader.TryRead(slotBlock, slot, out var stored) || stored != durable)
			{
				context.Add($"slot {slot} does not hold generation {durable.Generation}");
				return context.Problems;
			}

			ulong entries = 0;
			if (durable.RootPageId != 0)
			{
				Walk(context, durable.RootPageId, null, null, 0, durable.Generation);
				if (context.Problems.Count == 0)
				{
					entries = FdbLitePageHeader.GetEntryCount(pager.ReadBlocks(durable.RootPageId, pager.Geometry.BlocksPerPage));
				}
			}
			if (context.Problems.Count == 0 && entries != durable.KeyCount)
			{
				context.Add($"the slot counts {durable.KeyCount} keys, the tree has {entries}");
			}

			for (uint block = durable.FreeListRoot; block != 0 && context.Claim(block, 1, Owner.FreeListChain, "free list");)
			{
				var page = pager.ReadBlocks(block, 1);
				if (!FdbLitePageHeader.Verify(page, block) || FdbLitePageHeader.GetPageType(page) != FdbLitePageType.FreeList || FdbLitePageHeader.GetGeneration(page) != durable.Generation)
				{
					context.Add($"free list block {block} is damaged");
					return context.Problems;
				}
				block = FdbLiteFreeListChain.GetNext(page);
			}

			ulong previous = 0;
			foreach (var (generation, start, count) in freeSpace.Enumerate())
			{
				context.Claim(start, count, Owner.Free, $"range freed by generation {generation}");
				if (generation < previous || generation > durable.Generation)
				{
					context.Add($"the range at block {start}, freed by generation {generation}, comes after generation {previous} (the last commit is {durable.Generation})");
				}
				previous = generation;
			}

			// the list in the file can only name blocks that are also free in memory, or after the end of the allocated blocks
			// (the free space at the end of the file leaves the map before the commit that records it, and this commit can fail)
			var onDisk = durable.FreeListRoot != 0 ? FdbLiteFreeListChain.Load(pager, durable.FreeListRoot, durable.Generation) : FdbLiteSnapshotHeader.ReadLists(slotBlock).FreeSpace;
			foreach (var (generation, start, count) in onDisk.Enumerate())
			{
				uint allocated = start < frontier ? Math.Min(count, frontier - start) : 0;
				if (start < 3 || (ulong) start + count > Math.Max(frontier, durable.AllocationFrontier) || context.Owners.AsSpan((int) Math.Min(start, frontier), (int) allocated).ContainsAnyExcept(Owner.Free, Owner.None))
				{
					context.Add($"the file lists the blocks {start} to {start + count - 1} as free (generation {generation}), and they are in use");
				}
			}

			int lost = context.Owners.AsSpan().IndexOf(Owner.None);
			if (lost >= 0)
			{
				context.Add($"{context.Owners.AsSpan().Count(Owner.None)} blocks have no owner, the first is block {lost}");
			}
			return context.Problems;
		}

		/// <summary>Computes the free ranges of a store from its tree: every block that the last commit does not use.</summary>
		/// <remarks>All the ranges count as freed by the last commit, so that the generation before it stays readable.</remarks>
		/// <exception cref="InvalidDataException">The tree is damaged.</exception>
		internal static FdbLiteFreeSpaceMap RebuildFreeSpace(IFdbLitePager pager, in FdbLiteSnapshotHeader durable)
		{
			var owners = new Owner[durable.AllocationFrontier];
			owners.AsSpan(0, 3).Fill(Owner.Header);
			var context = new Context(pager, maxProblems: 1) { Owners = owners };
			if (durable.RootPageId != 0)
			{
				Walk(context, durable.RootPageId, null, null, 0, durable.Generation);
			}
			if (context.Problems.Count != 0)
			{
				throw new InvalidDataException($"The free list is damaged, and so is the tree: {context.Problems[0]}");
			}

			var map = new FdbLiteFreeSpaceMap();
			for (int start = 3; start < owners.Length;)
			{
				int count = owners.AsSpan(start).IndexOfAnyExcept(Owner.None);
				if (count < 0) { count = owners.Length - start; }
				if (count != 0) { map.Free((uint) start, (uint) count, durable.Generation); }
				start += count;
				if (start < owners.Length)
				{
					int used = owners.AsSpan(start).IndexOf(Owner.None);
					start = used < 0 ? owners.Length : start + used;
				}
			}
			return map;
		}

		/// <summary>Use of a block in the last commit</summary>
		private enum Owner : byte { None, Header, TreePage, Extent, FreeListChain, Free }

		/// <summary>State of one audit</summary>
		private sealed class Context(IFdbLitePager pager, int maxProblems)
		{

			public IFdbLitePager Pager { get; } = pager;

			public List<string> Problems { get; } = [ ];

			public bool IsFull => this.Problems.Count >= maxProblems;

			/// <summary>Owner of each block, or <c>null</c> for an audit of the tree alone: a tree under construction has no complete list of owners, and its pages have no checksum yet.</summary>
			public Owner[]? Owners { get; init; }

			/// <summary>Depth of the first leaf, or -1 before it is known</summary>
			public int LeafDepth { get; set; } = -1;

			public void Add(string problem)
			{
				if (!this.IsFull) { this.Problems.Add(problem); }
			}

			/// <summary>Records the owner of a range of blocks. Returns <c>false</c> when the range is outside the file, or has another owner already.</summary>
			public bool Claim(uint start, uint count, Owner owner, string what)
			{
				ulong end = this.Owners is null ? this.Pager.BlockCount : owner is Owner.Free ? (uint) this.Owners.Length : Math.Min(this.Pager.BlockCount, (uint) this.Owners.Length);
				if (start < 3 || count == 0 || start + (ulong) count > end)
				{
					Add($"{what}: blocks {start} to {start + (ulong) count - 1} are outside of the store ({end} blocks)");
					return false;
				}
				if (this.Owners is null)
				{
					return true;
				}
				var range = this.Owners.AsSpan((int) start, (int) count);
				int taken = range.IndexOfAnyExcept(Owner.None);
				if (taken >= 0)
				{
					Add($"{what}: block {start + taken} is already used ({range[taken]})");
					return false;
				}
				range.Fill(owner);
				return true;
			}

		}

		/// <summary>Walks one page, given the bounds its ancestors impose on it: every key must sit in <c>[lower, upper)</c>.</summary>
		private static void Walk(Context context, uint pageId, byte[]? lower, byte[]? upper, int depth, ulong parentGeneration)
		{
			if (context.IsFull)
			{
				return;
			}
			if (depth > 32)
			{
				context.Add($"page {pageId} is more than 32 levels below the root");
				return;
			}

			var pager = context.Pager;
			if (pageId % (uint) pager.Geometry.BlocksPerPage != 0)
			{
				context.Add($"page {pageId} does not start on a page boundary");
				return;
			}
			if (!context.Claim(pageId, (uint) pager.Geometry.BlocksPerPage, Owner.TreePage, $"page {pageId}"))
			{
				return;
			}

			var page = pager.ReadBlocks(pageId, pager.Geometry.BlocksPerPage);
			if (context.Owners is not null && !FdbLitePageHeader.Verify(page, pageId))
			{
				context.Add($"page {pageId} does not match its checksum");
				return;
			}
			ulong generation = FdbLitePageHeader.GetGeneration(page);
			if (generation > parentGeneration)
			{ // a change in a page also rewrites its ancestors
				context.Add($"page {pageId} has generation {generation}, above its parent ({parentGeneration})");
			}
			var type = FdbLitePageHeader.GetPageType(page);
			if (type is not (FdbLitePageType.Leaf or FdbLitePageType.Internal))
			{
				context.Add($"page {pageId} has type {type}");
				return;
			}
			int count = FdbLitePageHeader.GetCellCount(page);

			if (type == FdbLitePageType.Leaf)
			{
				if (context.LeafDepth < 0) { context.LeafDepth = depth; }
				if (context.LeafDepth != depth)
				{
					context.Add($"leaf {pageId} is at depth {depth}, and the first leaf is at depth {context.LeafDepth}");
				}

				// the two heaps grow towards each other, so they crossing is the page holding more than it can:
				// checked first because every key it reports past that point is meaningless
				int keyEnd = FdbLiteTreePage.LeafKeyBase(page) + FdbLitePageHeader.GetKeyAreaLength(page);
				int valueFloor = FdbLitePageHeader.GetCellAreaOffset(page);
				if (count > 0 && valueFloor > 0 && keyEnd > valueFloor)
				{
					context.Add($"leaf {pageId} OVERFLOWS: {count} cells, key heap ends at {keyEnd} but the value heap starts at {valueFloor} ({keyEnd - valueFloor} bytes too many) with prefixLen={FdbLitePageHeader.GetPrefixLength(page)} in a {pager.Geometry.PageSize} byte page");
				}

				// the stored aggregate block against a recount from the cells: the aggregates are maintained
				// incrementally by every mutation path, so a drift here names the path that miscounted
				long keyBytes = 0, valueBytes = 0, extentBlocks = 0;
				for (int i = 0; i < count; i++)
				{
					keyBytes += FdbLitePageHeader.GetPrefixLength(page) + FdbLiteTreePage.LeafKeyExtent(page, i).Length;
					valueBytes += FdbLiteTreePage.LeafLogicalValueLength(FdbLiteTreePage.GetLeafStoredValue(page, i), FdbLiteTreePage.GetLeafFlags(page, i));
					extentBlocks += FdbLiteTreePage.ExtentBlocksOfCell(page, i);
				}
				if (FdbLitePageHeader.GetEntryCount(page) != (ulong) count
				 || FdbLitePageHeader.GetLogicalKeyBytes(page) != (ulong) keyBytes
				 || FdbLitePageHeader.GetLogicalValueBytes(page) != (ulong) valueBytes
				 || FdbLitePageHeader.GetLeafCount(page) != 1
				 || FdbLitePageHeader.GetSubtreeLiveBytes(page) != 0
				 || FdbLitePageHeader.GetExtentBlocks(page) != (ulong) extentBlocks)
				{
					context.Add($"leaf {pageId} AGGREGATES DRIFTED: stored entries={FdbLitePageHeader.GetEntryCount(page)} keyBytes={FdbLitePageHeader.GetLogicalKeyBytes(page)} valueBytes={FdbLitePageHeader.GetLogicalValueBytes(page)} leafCount={FdbLitePageHeader.GetLeafCount(page)} subtreeLive={FdbLitePageHeader.GetSubtreeLiveBytes(page)} extentBlocks={FdbLitePageHeader.GetExtentBlocks(page)}, recounted entries={count} keyBytes={keyBytes} valueBytes={valueBytes} extentBlocks={extentBlocks}");
				}

				byte[]? previous = null;
				for (int i = 0; i < count && !context.IsFull; i++)
				{
					var key = WholeLeafKey(page, i);

					// The cross-level check. The parent derived these bounds when it created this page, so a key
					// outside them is a disagreement between two independently written things - which is exactly
					// what a page-internal check can never produce.
					if (lower is not null && key.AsSpan().SequenceCompareTo(lower) < 0)
					{
						context.Add($"leaf {pageId} cell {i}/{count} (prefixLen={FdbLitePageHeader.GetPrefixLength(page)}) is BELOW the separator its parent routes by: {Describe(key)} < {Describe(lower)}");
					}
					if (upper is not null && key.AsSpan().SequenceCompareTo(upper) >= 0)
					{
						context.Add($"leaf {pageId} cell {i}/{count} is at or ABOVE its parent's next separator: {Describe(key)} >= {Describe(upper)}");
					}
					if (previous is not null && previous.AsSpan().SequenceCompareTo(key) >= 0)
					{
						context.Add($"leaf {pageId} cells {i - 1},{i} are out of order: {Describe(previous)} then {Describe(key)}");
					}
					previous = key;

					if ((FdbLiteTreePage.GetLeafFlags(page, i) & FdbLiteTreePage.FlagValueIsExtent) != 0)
					{ // the read path verifies a page or extent only on its first touch per open; the audit
					  // re-verifies unconditionally, so it also catches rot that develops after that first touch
						var (start, blockCount, totalLength, checksum) = FdbLiteTreePage.GetLeafExtentDescriptor(page, i);
						if (!context.Claim(start, (uint) blockCount, Owner.Extent, $"leaf {pageId} cell {i}"))
						{
							continue;
						}
						var payload = pager.ReadBlocks(start, blockCount)[..(int) totalLength];
						if (FdbLiteTreePage.ComputeExtentChecksum(payload, start) != checksum)
						{
							context.Add($"leaf {pageId} cell {i}: extent at block {start} ({totalLength} bytes) fails its checksum");
						}
					}
				}
				return;
			}

			// the stored subtree sums against the children's own headers: exactness across generations rests on
			// the dirty-chain invariant, so a drift here means a path changed a child without dirtying its chain
			{
				ulong entries = 0, keyBytes = 0, valueBytes = 0, liveBytes = 0, extentBlocks = 0;
				uint leaves = 0;
				int childCount = FdbLiteTreePage.GetChildCount(page);
				for (int i = 0; i < childCount; i++)
				{
					uint child = FdbLiteTreePage.GetChild(page, i);
					if (child < 3 || child + (ulong) pager.Geometry.BlocksPerPage > pager.BlockCount)
					{
						context.Add($"internal {pageId} child {i} is page {child}, outside of the store ({pager.BlockCount} blocks)");
						return;
					}
					var agg = FdbLiteTreeAggregates.ReadFrom(pager.ReadBlocks(child, pager.Geometry.BlocksPerPage));
					entries += agg.EntryCount;
					keyBytes += agg.LogicalKeyBytes;
					valueBytes += agg.LogicalValueBytes;
					liveBytes += agg.LeafLiveBytes;
					leaves += agg.LeafCount;
					extentBlocks += agg.ExtentBlocks;
				}
				if (FdbLitePageHeader.GetEntryCount(page) != entries
				 || FdbLitePageHeader.GetLogicalKeyBytes(page) != keyBytes
				 || FdbLitePageHeader.GetLogicalValueBytes(page) != valueBytes
				 || FdbLitePageHeader.GetSubtreeLiveBytes(page) != liveBytes
				 || FdbLitePageHeader.GetLeafCount(page) != leaves
				 || FdbLitePageHeader.GetExtentBlocks(page) != extentBlocks)
				{
					context.Add($"internal {pageId} AGGREGATES DRIFTED: stored entries={FdbLitePageHeader.GetEntryCount(page)} keyBytes={FdbLitePageHeader.GetLogicalKeyBytes(page)} valueBytes={FdbLitePageHeader.GetLogicalValueBytes(page)} subtreeLive={FdbLitePageHeader.GetSubtreeLiveBytes(page)} leafCount={FdbLitePageHeader.GetLeafCount(page)} extentBlocks={FdbLitePageHeader.GetExtentBlocks(page)}, children sum to entries={entries} keyBytes={keyBytes} valueBytes={valueBytes} subtreeLive={liveBytes} leafCount={leaves} extentBlocks={extentBlocks}");
				}
			}

			// separators must ascend, and each child inherits the pair around it as its own bounds
			byte[]? previousSeparator = null;
			for (int i = 0; i < count && !context.IsFull; i++)
			{
				var separator = FdbLiteTreePage.GetSeparator(page, i).ToArray();
				if (previousSeparator is not null && previousSeparator.AsSpan().SequenceCompareTo(separator) >= 0)
				{
					context.Add($"internal {pageId} separators {i - 1},{i} are out of order: {Describe(previousSeparator)} then {Describe(separator)}");
				}
				if (lower is not null && separator.AsSpan().SequenceCompareTo(lower) < 0)
				{
					context.Add($"internal {pageId} separator {i} is below its own parent's bound: {Describe(separator)} < {Describe(lower)}");
				}
				if (upper is not null && separator.AsSpan().SequenceCompareTo(upper) >= 0)
				{
					context.Add($"internal {pageId} separator {i} is at or above its parent's next separator: {Describe(separator)} >= {Describe(upper)}");
				}
				previousSeparator = separator;
			}

			int children = FdbLiteTreePage.GetChildCount(page);
			for (int i = 0; i < children && !context.IsFull; i++)
			{
				// child i is bounded below by the separator before it and above by the one after it: the first child
				// inherits this page's lower bound, the last inherits its upper
				var childLower = i == 0 ? lower : FdbLiteTreePage.GetSeparator(page, i - 1).ToArray();
				var childUpper = i < count ? FdbLiteTreePage.GetSeparator(page, i).ToArray() : upper;
				Walk(context, FdbLiteTreePage.GetChild(page, i), childLower, childUpper, depth + 1, generation);
			}
		}

		/// <summary>Whole key of a leaf cell, the page prefix put back in front of the stored suffix.</summary>
		private static byte[] WholeLeafKey(ReadOnlySpan<byte> page, int cellIndex)
		{
			var prefix = FdbLiteTreePage.GetPagePrefix(page, isInternal: false);
			var suffix = FdbLiteTreePage.GetLeafKey(page, cellIndex);
			var whole = new byte[prefix.Length + suffix.Length];
			prefix.CopyTo(whole);
			suffix.CopyTo(whole.AsSpan(prefix.Length));
			return whole;
		}

		/// <summary>Hex, with the length, because a key of the wrong length is the interesting case and hex alone hides it.</summary>
		private static string Describe(byte[] key) => $"{Convert.ToHexString(key)}({key.Length}B)";

	}

}
