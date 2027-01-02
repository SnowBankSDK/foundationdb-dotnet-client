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

namespace FoundationDB.Storage
{
	using FoundationDB.Client;

	/// <summary>The transaction's local write buffer: every mutation marked so far, plus its write-conflict extent.</summary>
	/// <remarks>
	/// <para>This is the equivalent of the <c>WriteMap</c> of the C++ client. Most transactions write single keys, and read few of their own writes: these writes are appended to <see cref="Tail"/>, and sorted once at the commit.</para>
	/// <para>The first range, or the first read that needs the order, moves the writes to an <see cref="OrderedView"/>, which each later write updates in place.</para>
	/// <para>At any key, the last write wins: a range truncates or removes the previous entries, and a single key splits the range around it.</para>
	/// </remarks>
	internal sealed class FdbWriteMap
	{

		/// <summary>One mark: a point mutation ([k, successor(k)), the dominant case) or a range clear.</summary>
		/// <remarks>This is a class because <see cref="Cursor.Current"/> is <see langword="null"/> before the first and after the last entry.</remarks>
		internal sealed class Entry
		{
			public Entry(Key begin, Key end, Mutation? value, bool noConflict)
			{
				this.Begin = begin;
				this.End = end;
				this.Value = value;
				this.NoConflict = noConflict;
			}

			public readonly Key Begin;

			public readonly Key End;

			public readonly Mutation? Value;

			/// <summary>Whether this write does not conflict with the reads of other transactions</summary>
			public readonly bool NoConflict;

			public override string ToString() => $"[{this.Begin}, {this.End}) = {this.Value}";
		}

		/// <summary>Writes of single keys in arrival order, as long as <see cref="Ordered"/> is <see langword="null"/></summary>
		private List<Entry> Tail { get; } = [ ];

		/// <summary>All the writes in key order, once a range or a read needs them</summary>
		private OrderedView? Ordered { get; set; }

		/// <summary>Whether a caller may still read <see cref="Ordered"/>: the next write then works on a copy</summary>
		private bool IsShared { get; set; }

		/// <summary>Explicit conflict-only ranges (<c>AddConflictRange</c>), which carry no mutation.</summary>
		private List<(Key Begin, Key End)> ExtraConflicts { get; } = new();

		/// <summary>Number of unordered writes that a lookup can scan</summary>
		private const int MaxTail = 128;

		/// <summary>Whether the next mutation must not add a write conflict range. Applies to one mutation.</summary>
		public bool SkipNextConflict { get; set; }

		/// <summary>Whether a mutation of this transaction does not have a write conflict range</summary>
		public bool HasWritesWithoutConflict { get; private set; }

		/// <summary>Error of a read that needed a pending versionstamp, which prevents the commit, or <see cref="FdbError.Success"/></summary>
		public FdbError ReadError { get; private set; }

		/// <summary>Creates the error of a read that needs a pending versionstamp: the commit fails too</summary>
		public FdbException FailRead(FdbError error = FdbError.AccessedUnreadable)
		{
			if (this.ReadError == FdbError.Success) this.ReadError = error;
			return new(error, "Read or wrote an unreadable key: its versionstamp is only known after the commit");
		}

		/// <summary>Applies an atomic mutation for a read made by the transaction</summary>
		/// <remarks>The result for a pending versionstamp has no meaning: a scan can meet such a key outside the range that it needs, and the caller tests this range with <see cref="IsUnreadable"/>.</remarks>
		public Value Coalesce(Arena arena, Value previous, Mutation mutation)
		{
			if (mutation.Op is Operation.VersionStampedValue) return mutation.Parameter;
			return FdbEmulatedDatabase.ReadYourWritesSnapshot.CoalesceAtomic(arena, previous, mutation);
		}

		/// <summary>Writes of versionstamped keys in arrival order. The key ends with the 4 bytes of the offset of its stamp.</summary>
		/// <remarks>They are not with the other writes, because their position is only known at the commit.</remarks>
		public List<(Key Key, Value Value)> StampedKeys { get; } = [ ];

		/// <summary>Ranges cleared after the first <c>Count</c> entries of <see cref="StampedKeys"/>: the clear also applies to these keys</summary>
		private List<(int Count, Key Begin, Key End)> ClearsAfterStampedKeys { get; } = [ ];

		/// <summary>Keys with a pending versionstamp, which the transaction cannot read: the value of an entry is <see langword="null"/>, or a clear that made these keys readable again</summary>
		private OrderedView? Unreadable { get; set; }

		/// <summary>Writes a versionstamped key</summary>
		/// <param name="key">Key, with the offset of the stamp after it</param>
		/// <param name="value">Value of the key</param>
		/// <param name="first">Lowest key that the stamp can give</param>
		/// <param name="end">Key after the highest one that the stamp can give</param>
		public void AddStampedKey(Key key, Value value, Key first, Key end)
		{
			this.SkipNextConflict = false; // the cluster always adds the conflict range of this key
			this.StampedKeys.Add((key, value));
			MarkUnreadable(first, end);
		}

		/// <summary>Tests if a clear made after the write of a versionstamped key also removes it</summary>
		/// <param name="index">Index in <see cref="StampedKeys"/></param>
		/// <param name="completed">Key with its stamp</param>
		public bool IsStampedKeyCleared(int index, Key completed)
		{
			foreach (var (count, begin, end) in this.ClearsAfterStampedKeys)
			{
				if (index < count && begin <= completed && completed < end) return true;
			}
			return false;
		}

		public void MarkUnreadable(Key begin, Key end) => (this.Unreadable ??= new()).Mark(new(begin, end, null, noConflict: true));

		public bool HasUnreadableKeys => this.Unreadable is not null;

		/// <summary>Tests if the result of a read of this range depends on a pending versionstamp</summary>
		public bool IsUnreadable(Key begin, Key end)
		{
			if (this.Unreadable is null) return false;
			foreach (var entry in this.Unreadable.From(begin))
			{
				if (entry.Begin >= end) break;
				if (entry.Value is null) return true;
			}
			return false;
		}

		private void OnClear(Key begin, Key end)
		{
			this.Unreadable?.Mark(new(begin, end, Mutation.Clear(), noConflict: true));
			if (this.StampedKeys.Count > 0) this.ClearsAfterStampedKeys.Add((this.StampedKeys.Count, begin, end));
		}

		/// <summary>Consumes <see cref="SkipNextConflict"/>, and keeps the conflict ranges of the previous writes that the next mutation replaces.</summary>
		private bool ConsumeSkipNextConflict(Key begin, Key end)
		{
			if (!this.SkipNextConflict) return false;
			this.SkipNextConflict = false;
			this.HasWritesWithoutConflict = true;
			foreach (var e in GetOrdered().From(begin))
			{
				if (e.Begin >= end) break;
				if (!e.NoConflict)
				{
					this.ExtraConflicts.Add((e.Begin < begin ? begin : e.Begin, e.End > end ? end : e.End));
				}
			}
			return true;
		}

		/// <summary>Marks (mutations and explicit conflict ranges alike) accepted so far.</summary>
		/// <remarks>The "does this transaction write anything" test commit uses; the read-merge paths use <see cref="HasMutations"/>, which ignores conflict-only ranges.</remarks>
		public int Count => this.Tail.Count + (this.Ordered?.Count ?? 0) + this.StampedKeys.Count + this.ExtraConflicts.Count;

		/// <summary>Whether any MUTATION has been marked (explicit conflict-only ranges do not affect what a read sees).</summary>
		public bool HasMutations => this.Tail.Count > 0 || this.Ordered is { Count: > 0 } || this.StampedKeys.Count > 0;

		/// <summary>Marks a point mutation over <c>[begin, successor)</c>, superseding whatever was marked at that key before.</summary>
		public void MarkPoint(Key begin, Key end, Mutation value)
		{
			Add(new(begin, end, value, ConsumeSkipNextConflict(begin, end)));
			if (value.Op is Operation.Clear && value.Next is null) OnClear(begin, end);
		}

		/// <summary>Replaces the mutation of a key by its result. This is not a new write: the key keeps its conflict range, or stays without one.</summary>
		public void ReplacePoint(Key begin, Key end, Mutation value)
		{
			Add(new(begin, end, value, FindCoveringEntry(begin) is { NoConflict: true }));
		}

		/// <summary>Marks a range mutation (a clear-range), superseding every earlier mark inside <c>[begin, end)</c>.</summary>
		public void MarkRange(Key begin, Key end, Mutation value)
		{
			bool noConflict = ConsumeSkipNextConflict(begin, end);
			_ = GetOrdered();
			Add(new(begin, end, value, noConflict));
			OnClear(begin, end);
		}

		private void Add(Entry entry)
		{
			if (this.Ordered is not { } view)
			{
				this.Tail.Add(entry);
				return;
			}
			if (this.IsShared)
			{
				this.Ordered = view = view.Clone();
				this.IsShared = false;
			}
			view.Mark(entry);
		}

		/// <summary>Records an explicit write-conflict range that carries no mutation.</summary>
		public void MarkConflictRange(Key begin, Key end)
		{
			this.ExtraConflicts.Add((begin, end));
		}

		/// <summary>Finds the mutation covering <paramref name="key"/> (its begin at or before the key, its END strictly after), or null.</summary>
		public Mutation? FindCovering(Key key) => FindCoveringEntry(key)?.Value;

		private Entry? FindCoveringEntry(Key key)
		{
			if (this.Ordered is null && this.Tail.Count <= MaxTail)
			{
				var tail = this.Tail;
				for (int i = tail.Count - 1; i >= 0; i--)
				{ // the last write of the key wins
					if (tail[i].Begin.Equals(key)) return tail[i];
				}
				return null;
			}
			return GetOrdered().Find(key);
		}

		/// <summary>Point-read form: the effective mutation at <paramref name="key"/>, if any.</summary>
		public bool TryFindCovering(Key key, out Mutation mutation)
		{
			var m = FindCovering(key);
			mutation = m!;
			return m is not null;
		}

		/// <summary>Returns the ordered writes, for a caller that does not write while it reads them</summary>
		private OrderedView GetOrdered()
		{
			if (this.Ordered is null)
			{
				this.Ordered = OrderedView.Create(this.Tail);
				this.Tail.Clear();
			}
			return this.Ordered;
		}

		/// <summary>Returns the writes in key order, without overlap. Later writes do not change the result.</summary>
		public OrderedView GetView()
		{
			var view = GetOrdered();
			this.IsShared = true;
			return view;
		}

		/// <summary>Every write-conflict range of this transaction (mutations plus explicit ranges), begin-ordered with touching ranges coalesced. The ranges of <see cref="StampedKeys"/> are only known at the commit.</summary>
		public List<(Key Begin, Key End)> GetConflictRanges()
		{
			var all = new List<(Key Begin, Key End)>();
			foreach (var e in GetOrdered())
			{
				if (!e.NoConflict) all.Add((e.Begin, e.End));
			}
			all.AddRange(this.ExtraConflicts);
			all.Sort(static (a, b) => a.Begin.CompareTo(b.Begin));
			// coalesce touching/overlapping ranges so the shared conflict map is not fragmented by adjacent point marks
			var res = new List<(Key Begin, Key End)>(all.Count);
			foreach (var r in all)
			{
				if (res.Count > 0 && r.Begin <= res[^1].End)
				{
					if (r.End > res[^1].End) res[^1] = (res[^1].Begin, r.End);
					continue;
				}
				res.Add(r);
			}
			return res;
		}

		/// <summary>Ordered cursor over the carved view, with the floor-seek shape the merge iterator wants.</summary>
		public Cursor GetCursor() => new(GetView());

		/// <summary>Position in an <see cref="OrderedView"/>. This is a class because the copies of the merge iterator share one position.</summary>
		internal sealed class Cursor
		{
			private OrderedView View { get; }

			/// <summary>Index of the block: -1 before the first entry, and the number of blocks after the last one</summary>
			private int Block = -1;

			/// <summary>Index in the block</summary>
			private int Index;

			public Cursor(OrderedView view)
			{
				this.View = view;
			}

			public Entry? Current => (uint) this.Block < (uint) this.View.BlockCount ? this.View.Blocks[this.Block].Items[this.Index] : null;

			/// <summary>Positions at the last entry whose begin is at or before (<paramref name="orEqual"/>) or strictly before the key; false when there is none</summary>
			public bool Seek(Key key, bool orEqual)
			{
				return this.View.FindFloor(key, orEqual, out this.Block, out this.Index);
			}

			public bool SeekFirst()
			{
				this.Block = 0;
				this.Index = 0;
				return this.View.BlockCount > 0;
			}

			public bool Next()
			{
				if (this.Block < 0) return SeekFirst();
				if (this.Block >= this.View.BlockCount) return false;
				if (++this.Index >= this.View.Blocks[this.Block].Count)
				{
					this.Block++;
					this.Index = 0;
				}
				return this.Block < this.View.BlockCount;
			}

			public bool Previous()
			{
				if (this.Block < 0) return false;
				if (this.Block >= this.View.BlockCount || this.Index == 0)
				{
					this.Block--;
					if (this.Block < 0) return false;
					this.Index = this.View.Blocks[this.Block].Count;
				}
				this.Index--;
				return true;
			}
		}

		/// <summary>Ordered entries that do not overlap, in blocks of at most <see cref="MaxBlockSize"/> entries</summary>
		/// <remarks>A write changes one block, so its cost does not grow with the size of the transaction. A copy shares its blocks with the original, until one of them changes.</remarks>
		internal sealed class OrderedView
		{

			internal const int MaxBlockSize = 128;

			internal sealed class Block
			{
				/// <summary><see cref="OrderedView.Owner"/> of the only view that can change this block</summary>
				public required object Owner { get; init; }

				public Entry[] Items = [ ];

				public int Count;
			}

			internal Block[] Blocks { get; private set; } = [ ];

			internal int BlockCount { get; private set; }

			/// <summary>Number of entries</summary>
			public int Count { get; private set; }

			private object Owner { get; } = new();

			/// <summary>Creates a view from writes of single keys in arrival order, and sorts <paramref name="points"/></summary>
			public static OrderedView Create(List<Entry> points)
			{
				var view = new OrderedView();
				bool ordered = true;
				for (int i = 1; i < points.Count; i++)
				{
					if (points[i - 1].Begin.CompareTo(points[i].Begin) >= 0) { ordered = false; break; }
				}
				if (ordered)
				{
					foreach (var entry in points) view.Append(entry);
					return view;
				}

				// the sort is not stable: the arrival order decides between two writes of the same key
				var items = new (Entry Entry, int Order)[points.Count];
				for (int i = 0; i < items.Length; i++) items[i] = (points[i], i);
				Array.Sort(items, static (a, b) => a.Entry.Begin.CompareTo(b.Entry.Begin) is var cmp && cmp != 0 ? cmp : a.Order.CompareTo(b.Order));
				for (int i = 0; i < items.Length; i++)
				{
					if (i + 1 < items.Length && items[i + 1].Entry.Begin.Equals(items[i].Entry.Begin)) continue;
					view.Append(items[i].Entry);
				}
				return view;
			}

			private void Append(Entry entry)
			{
				int block = Math.Max(0, this.BlockCount - 1);
				int index = this.BlockCount == 0 ? 0 : this.Blocks[block].Count;
				Insert(ref block, ref index, entry);
			}

			/// <summary>Creates a copy that can change without any effect on this view</summary>
			public OrderedView Clone() => new()
			{
				Blocks = this.Blocks.AsSpan(0, this.BlockCount).ToArray(),
				BlockCount = this.BlockCount,
				Count = this.Count,
			};

			/// <summary>Finds the last entry whose begin is at or before (<paramref name="orEqual"/>) or strictly before the key. Without result, <paramref name="block"/> is -1.</summary>
			internal bool FindFloor(Key key, bool orEqual, out int block, out int index)
			{
				block = -1;
				index = 0;
				int lo = 0, hi = this.BlockCount - 1;
				while (lo <= hi)
				{
					int mid = (lo + hi) >> 1;
					int cmp = this.Blocks[mid].Items[0].Begin.CompareTo(key);
					if (cmp < 0 || (cmp == 0 && orEqual)) { block = mid; lo = mid + 1; } else { hi = mid - 1; }
				}
				if (block < 0) return false;

				var items = this.Blocks[block].Items;
				lo = 1;
				hi = this.Blocks[block].Count - 1;
				while (lo <= hi)
				{
					int mid = (lo + hi) >> 1;
					int cmp = items[mid].Begin.CompareTo(key);
					if (cmp < 0 || (cmp == 0 && orEqual)) { index = mid; lo = mid + 1; } else { hi = mid - 1; }
				}
				return true;
			}

			/// <summary>Returns the entry that contains the key, or <see langword="null"/></summary>
			public Entry? Find(Key key)
			{
				return FindFloor(key, orEqual: true, out int block, out int index) && this.Blocks[block].Items[index] is var entry && entry.End > key ? entry : null;
			}

			/// <summary>Finds the first entry that ends after the key. The position can be the end of a block.</summary>
			private void FindFirstAfter(Key key, out int block, out int index)
			{
				if (!FindFloor(key, orEqual: true, out block, out index))
				{
					block = 0;
				}
				else if (this.Blocks[block].Items[index].End <= key)
				{
					index++;
				}
			}

			/// <summary>Adds an entry, which replaces what the view had between its begin and its end</summary>
			public void Mark(Entry entry)
			{
				FindFirstAfter(entry.Begin, out int block, out int index);

				// find the entries that the new one replaces, and what stays of the first and of the last of them
				Entry? left = null, right = null;
				int endBlock = block, endIndex = index, removed = 0;
				while (endBlock < this.BlockCount)
				{
					if (endIndex >= this.Blocks[endBlock].Count)
					{
						if (endBlock + 1 >= this.BlockCount || this.Blocks[endBlock + 1].Items[0].Begin >= entry.End) break;
						endBlock++;
						endIndex = 0;
					}
					var e = this.Blocks[endBlock].Items[endIndex];
					if (e.Begin >= entry.End) break;
					if (e.Begin < entry.Begin) left = new(e.Begin, entry.Begin, e.Value, e.NoConflict);
					if (e.End > entry.End) right = new(entry.End, e.End, e.Value, e.NoConflict);
					endIndex++;
					removed++;
				}

				if (removed == 1 && left is null && right is null && block == endBlock)
				{
					GetWritableBlock(block).Items[index] = entry;
					return;
				}

				if (removed > 0) Remove(block, index, endBlock, endIndex);
				this.Count -= removed;
				if (left is not null) Insert(ref block, ref index, left);
				Insert(ref block, ref index, entry);
				if (right is not null) Insert(ref block, ref index, right);

				if (removed > 1 && block + 1 < this.BlockCount && this.Blocks[block].Count + this.Blocks[block + 1].Count <= MaxBlockSize / 2)
				{ // many ranges would otherwise leave many small blocks
					var source = this.Blocks[block + 1];
					var target = GetWritableBlock(block);
					EnsureCapacity(target, target.Count + source.Count);
					Array.Copy(source.Items, 0, target.Items, target.Count, source.Count);
					target.Count += source.Count;
					RemoveBlocks(block + 1, 1);
				}
			}

			/// <summary>Removes the entries between two positions. The first block stays, even when it is empty: the caller then adds an entry to it.</summary>
			private void Remove(int block, int index, int endBlock, int endIndex)
			{
				if (block != endBlock)
				{
					if (endIndex < this.Blocks[endBlock].Count)
					{
						RemoveItems(GetWritableBlock(endBlock), 0, endIndex);
						endBlock--;
					}
					RemoveBlocks(block + 1, endBlock - block);
					endIndex = this.Blocks[block].Count;
				}
				RemoveItems(GetWritableBlock(block), index, endIndex);
			}

			private static void RemoveItems(Block block, int begin, int end)
			{
				int count = block.Count - (end - begin);
				Array.Copy(block.Items, end, block.Items, begin, block.Count - end);
				Array.Clear(block.Items, count, block.Count - count);
				block.Count = count;
			}

			private void RemoveBlocks(int begin, int count)
			{
				if (count <= 0) return;
				Array.Copy(this.Blocks, begin + count, this.Blocks, begin, this.BlockCount - begin - count);
				Array.Clear(this.Blocks, this.BlockCount - count, count);
				this.BlockCount -= count;
			}

			/// <summary>Inserts an entry at this position, and moves the position after it</summary>
			private void Insert(ref int block, ref int index, Entry entry)
			{
				var target = this.BlockCount == 0 ? InsertBlock(0) : GetWritableBlock(block);
				if (target.Count == MaxBlockSize)
				{
					if (index == MaxBlockSize && block == this.BlockCount - 1)
					{ // writes in key order fill their blocks
						target = InsertBlock(++block);
						index = 0;
					}
					else
					{
						const int HALF = MaxBlockSize / 2;
						var upper = InsertBlock(block + 1);
						upper.Items = new Entry[MaxBlockSize];
						Array.Copy(target.Items, HALF, upper.Items, 0, MaxBlockSize - HALF);
						upper.Count = MaxBlockSize - HALF;
						Array.Clear(target.Items, HALF, MaxBlockSize - HALF);
						target.Count = HALF;
						if (index > HALF)
						{
							target = upper;
							block++;
							index -= HALF;
						}
					}
				}
				EnsureCapacity(target, target.Count + 1);
				Array.Copy(target.Items, index, target.Items, index + 1, target.Count - index);
				target.Items[index] = entry;
				target.Count++;
				index++;
				this.Count++;
			}

			private Block InsertBlock(int position)
			{
				if (this.BlockCount == this.Blocks.Length)
				{
					var blocks = new Block[Math.Max(4, this.BlockCount * 2)];
					Array.Copy(this.Blocks, blocks, this.BlockCount);
					this.Blocks = blocks;
				}
				Array.Copy(this.Blocks, position, this.Blocks, position + 1, this.BlockCount - position);
				this.BlockCount++;
				return this.Blocks[position] = new() { Owner = this.Owner };
			}

			/// <summary>Returns a block that this view can change: a copy, if the block belongs to another view</summary>
			private Block GetWritableBlock(int position)
			{
				var block = this.Blocks[position];
				if (!ReferenceEquals(block.Owner, this.Owner))
				{
					this.Blocks[position] = block = new() { Owner = this.Owner, Items = (Entry[]) block.Items.Clone(), Count = block.Count };
				}
				return block;
			}

			private static void EnsureCapacity(Block block, int count)
			{
				if (count > block.Items.Length)
				{
					Array.Resize(ref block.Items, Math.Min(MaxBlockSize, Math.Max(count, Math.Max(8, block.Items.Length * 2))));
				}
			}

			public Enumerator GetEnumerator() => new(this, 0, 0);

			/// <summary>Enumerates the entries that end after the key</summary>
			public Enumerator From(Key key)
			{
				FindFirstAfter(key, out int block, out int index);
				return new(this, block, index);
			}

			public struct Enumerator
			{
				private readonly OrderedView View;
				private int Block;
				private int Index;

				internal Enumerator(OrderedView view, int block, int index)
				{
					this.View = view;
					this.Block = block;
					this.Index = index - 1;
				}

				public readonly Enumerator GetEnumerator() => this;

				public readonly Entry Current => this.View.Blocks[this.Block].Items[this.Index];

				public bool MoveNext()
				{
					if (this.Block >= this.View.BlockCount) return false;
					if (++this.Index < this.View.Blocks[this.Block].Count) return true;
					this.Index = 0;
					return ++this.Block < this.View.BlockCount;
				}
			}

		}

	}

}
