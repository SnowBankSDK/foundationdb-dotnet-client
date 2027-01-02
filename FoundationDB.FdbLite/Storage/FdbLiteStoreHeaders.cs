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
	using System.IO.Hashing;
	using System.Runtime.InteropServices;

	/// <summary>The file header, in block 0.</summary>
	/// <remarks>
	/// <para>The first 48 bytes never change after the creation of the store. They have their own checksum, and a second copy at <see cref="CopyOffset"/>: a damaged sector does not make the store unreadable.</para>
	/// <para>The session section follows. It says whether a session is writing to the store (or died), and which generation was the last one when the store was closed. It fits in the first 512 bytes with the rest of the header, so a power loss leaves the old section or the new one.</para>
	/// </remarks>
	public static class FdbLiteFileHeader
	{

		/// <summary>ASCII <c>SBKV01\r\n</c>: the newline canary catches ASCII-mode mangling (no working-name bake-in, per the format ruling)</summary>
		public static ReadOnlySpan<byte> Magic => "SBKV01\r\n"u8;

		/// <summary>Version of the file format. There is no migration path: a file with an older version cannot be opened.</summary>
		/// <remarks>
		/// <para>2: page header of 128 bytes. 3: extent blocks of each subtree. 4: free list in the commit slot.</para>
		/// <para>5: one checksum for the whole commit slot, a hash of everything that a single-flush commit wrote, and a protected file header.</para>
		/// <para>6: region size in the file header, and a separate hash for the free list.</para>
		/// </remarks>
		public const ushort FormatVersion = 6;

		public const ushort MinReaderVersion = 6;

		/// <summary>Bytes to read at the head of the file to decode the header: the smallest block</summary>
		public const int Size = 1 << FdbLiteGeometry.MinBlockSizeLog2;

		/// <summary>Offset of the second copy of the fixed part</summary>
		public const int CopyOffset = Size / 2;

		private const int RegionSizeOffset = 14;
		private const int FixedLength = 48;
		private const int FixedChecksumOffset = 40;

		private const int SessionFlagOffset = 48;
		private const int LastGenerationOffset = 56;
		private const int SessionChecksumOffset = 64;

		/// <summary>Content of a file header</summary>
		/// <param name="Geometry">Geometry of the store</param>
		/// <param name="RegionSize">Size in bytes of the regions that the store was created with. No page and no large value crosses a multiple of this size.</param>
		/// <param name="FileId">Unique id of the store</param>
		/// <param name="InUse">A session is writing to the store, or died before it could close it</param>
		/// <param name="LastGeneration">Generation of the last commit, when the store was closed (0 when no session wrote to it yet). Without meaning when <paramref name="InUse"/> is set.</param>
		public readonly record struct Content(FdbLiteGeometry Geometry, int RegionSize, Guid FileId, bool InUse, ulong LastGeneration);

		/// <summary>Writes the header of a new store into the image of block 0.</summary>
		public static void Write(Span<byte> block, FdbLiteGeometry geometry, uint regionSizeInBlocks, Guid fileId, long creationUnixMillis)
		{
			block.Clear();
			Magic.CopyTo(block);
			BinaryPrimitives.WriteUInt16LittleEndian(block[8..], FormatVersion);
			BinaryPrimitives.WriteUInt16LittleEndian(block[10..], MinReaderVersion);
			block[12] = geometry.BlockSizeLog2;
			block[13] = geometry.PageSizeInBlocksLog2;
			block[RegionSizeOffset] = (byte) (BitOperations.Log2(regionSizeInBlocks) + geometry.BlockSizeLog2);
			fileId.TryWriteBytes(block[16..32]);
			BinaryPrimitives.WriteInt64LittleEndian(block[32..], creationUnixMillis);
			BinaryPrimitives.WriteUInt64LittleEndian(block[FixedChecksumOffset..], XxHash3.HashToUInt64(block[..FixedChecksumOffset]));
			block[..FixedLength].CopyTo(block[CopyOffset..]);
			WriteSession(block, inUse: false, lastGeneration: 0);
		}

		/// <summary>Changes the session section in the image of block 0, and repairs a damaged copy of the fixed part.</summary>
		public static void WriteSession(Span<byte> block, bool inUse, ulong lastGeneration)
		{
			if (!IsIntact(block)) { block.Slice(CopyOffset, FixedLength).CopyTo(block); }
			else if (!IsIntact(block[CopyOffset..])) { block[..FixedLength].CopyTo(block[CopyOffset..]); }

			BinaryPrimitives.WriteUInt64LittleEndian(block[SessionFlagOffset..], inUse ? 1UL : 0UL);
			BinaryPrimitives.WriteUInt64LittleEndian(block[LastGenerationOffset..], lastGeneration);
			BinaryPrimitives.WriteUInt64LittleEndian(block[SessionChecksumOffset..], XxHash3.HashToUInt64(block[SessionFlagOffset..SessionChecksumOffset]));
		}

		/// <summary>Decodes the header of a store.</summary>
		/// <exception cref="InvalidDataException">This is not a store, or its format is not supported, or both copies of the header are damaged.</exception>
		public static Content Read(ReadOnlySpan<byte> block)
		{
			bool first = IsIntact(block);
			var head = first || !IsIntact(block[CopyOffset..]) ? block : block[CopyOffset..];
			if (!head[..8].SequenceEqual(Magic))
			{
				throw new InvalidDataException("Not a store file (bad magic)");
			}
			ushort version = BinaryPrimitives.ReadUInt16LittleEndian(head[8..]);
			ushort minReader = BinaryPrimitives.ReadUInt16LittleEndian(head[10..]);
			if (minReader > FormatVersion)
			{
				throw new InvalidDataException($"Store file requires a newer reader (format {minReader})");
			}
			if (version < FormatVersion)
			{
				throw new InvalidDataException($"Store file was written at format {version}; this reader supports format {FormatVersion} and the Experimental format has no migration path");
			}
			if (!IsIntact(head))
			{
				throw new InvalidDataException("The header of the store file is damaged, and so is its copy");
			}

			// a damaged session section reads as "in use": the next open then verifies the last commit
			bool inUse = true;
			ulong lastGeneration = 0;
			if (first && BinaryPrimitives.ReadUInt64LittleEndian(block[SessionChecksumOffset..]) == XxHash3.HashToUInt64(block[SessionFlagOffset..SessionChecksumOffset]))
			{
				inUse = BinaryPrimitives.ReadUInt64LittleEndian(block[SessionFlagOffset..]) != 0;
				lastGeneration = BinaryPrimitives.ReadUInt64LittleEndian(block[LastGenerationOffset..]);
			}
			return new(new FdbLiteGeometry(head[12], head[13]), 1 << head[RegionSizeOffset], new Guid(head[16..32]), inUse, lastGeneration);
		}

		private static bool IsIntact(ReadOnlySpan<byte> head)
			=> head[..8].SequenceEqual(Magic) && BinaryPrimitives.ReadUInt64LittleEndian(head[FixedChecksumOffset..]) == XxHash3.HashToUInt64(head[..FixedChecksumOffset]);

	}

	/// <summary>List of everything that a single-flush commit wrote, with a hash of its content.</summary>
	/// <remarks>
	/// <para>Such a commit sends its data and its slot to the disk together, and a power loss can keep the slot and lose some of the data. The next open compares what is on the disk with this list.</para>
	/// <para>The ids are not enough: a commit that failed, or a session that died, can leave a page with the same id, the same generation and a valid checksum. The hash covers the checksum of each page and of each extent, so only the pages of this commit match.</para>
	/// <para>The blocks of the free list have their own hash. When they are missing or damaged, the commit still counts: the tree tells which blocks are free.</para>
	/// </remarks>
	internal sealed class FdbLiteCommitManifest
	{

		/// <summary>First block of each tree page</summary>
		public List<uint> Pages { get; } = [ ];

		/// <summary>First block and length in bytes of each extent</summary>
		public List<(uint Start, uint Length)> Extents { get; } = [ ];

		private List<ulong> Checksums { get; } = [ ];

		private List<ulong> ChainChecksums { get; } = [ ];

		/// <summary>Hash of the pages and extents, as read from the slot (0 when they were flushed before the slot)</summary>
		public ulong ExpectedHash { get; init; }

		/// <summary>Hash of the blocks of the free list, as read from the slot (0 when they were flushed before the slot, or when there are none)</summary>
		public ulong ExpectedChainHash { get; init; }

		public void Clear()
		{
			this.Pages.Clear();
			this.Extents.Clear();
			this.Checksums.Clear();
			this.ChainChecksums.Clear();
		}

		public void AddPage(uint pageId, ulong checksum)
		{
			this.Pages.Add(pageId);
			this.Checksums.Add(checksum);
		}

		public void AddExtent(uint start, uint length, ulong checksum)
		{
			this.Extents.Add((start, length));
			this.Checksums.Add(checksum);
		}

		/// <summary>Adds a block of the free list, which the slot doesn't list: the chain starts at <see cref="FdbLiteSnapshotHeader.FreeListRoot"/>.</summary>
		public void AddChainBlock(ulong checksum) => this.ChainChecksums.Add(checksum);

		/// <summary>Hash of the checksums of the pages and extents added so far, or 0 when there are none</summary>
		public ulong ComputeHash() => ComputeHash(this.Checksums);

		/// <summary>Hash of the checksums of the blocks of the free list added so far, or 0 when there are none</summary>
		public ulong ComputeChainHash() => ComputeHash(this.ChainChecksums);

		private static ulong ComputeHash(List<ulong> checksums) => checksums.Count == 0 ? 0 : XxHash3.HashToUInt64(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(checksums)));

		/// <summary>Bytes that a list takes in the slot</summary>
		public static int SizeOf(int pages, int extents) => (pages * 4) + (extents * 8);

		/// <summary>True when all the pages and extents that the commit wrote are on the disk.</summary>
		public bool IsOnDisk(IFdbLitePager pager, ref long verifiedBlocks)
		{
			if (this.ExpectedHash == 0)
			{ // the data was flushed before the slot
				return true;
			}

			var actual = new FdbLiteCommitManifest();
			int blocksPerPage = pager.Geometry.BlocksPerPage;
			foreach (var id in this.Pages)
			{
				if ((long) id + blocksPerPage > pager.BlockCount) { return false; }
				var page = pager.ReadBlocks(id, blocksPerPage);
				if (!FdbLitePageHeader.Verify(page, id)) { return false; }
				actual.AddPage(id, FdbLitePageHeader.GetChecksum(page));
				verifiedBlocks++;
			}
			foreach (var (start, length) in this.Extents)
			{
				int count = (int) ((length + (uint) pager.Geometry.BlockSize - 1) >> pager.Geometry.BlockSizeLog2);
				if ((long) start + count > pager.BlockCount) { return false; }
				actual.AddExtent(start, length, FdbLiteTreePage.ComputeExtentChecksum(pager.ReadBlocks(start, count)[..(int) length], start));
				verifiedBlocks += count;
			}
			return actual.ComputeHash() == this.ExpectedHash;
		}

		/// <summary>True when <paramref name="chain"/> is the free list that the commit wrote.</summary>
		public bool IsChainOnDisk(IFdbLitePager pager, List<uint> chain)
		{
			if (this.ExpectedChainHash == 0)
			{ // the free list was flushed before the slot
				return true;
			}

			var actual = new FdbLiteCommitManifest();
			foreach (var block in chain)
			{
				actual.AddChainBlock(FdbLitePageHeader.GetChecksum(pager.ReadBlocks(block, 1)));
			}
			return actual.ComputeChainHash() == this.ExpectedChainHash;
		}

	}

	/// <summary>One commit, as stored in a commit slot. Blocks 1 and 2 are the two slots, and each commit replaces the older one.</summary>
	/// <remarks>
	/// <para>A slot holds this header, then the list of what a single-flush commit wrote (<see cref="FdbLiteCommitManifest"/>), then the free list when it fits.</para>
	/// <para>One checksum covers all of it, so a slot is valid or it is not: a power loss in the middle of the write of a slot leaves an invalid slot, whatever the part that reached the disk.</para>
	/// </remarks>
	public readonly record struct FdbLiteSnapshotHeader(
		ulong Generation,
		ulong DatabaseVersion,
		uint RootPageId,
		uint AllocatedBlockCount,
		uint FreeListRoot,
		uint AllocationFrontier,
		ulong KeyCount,
		ulong Horizon)
	{

		/// <summary>Bytes of the slot before the lists</summary>
		public const int Size = 128;

		private const int LengthOffset = 56;
		private const int PageCountOffset = 60;
		private const int ExtentCountOffset = 64;
		private const int RangeCountOffset = 68;
		private const int ContentHashOffset = 72;
		private const int ChainHashOffset = 80;

		private const int RangeSize = 16; // start u32, count u32, generation u64 (0 = reusable now)

		/// <summary>Ranges of free blocks that fit in a slot, next to a list of <paramref name="manifestSize"/> bytes.</summary>
		internal static int FreeRangeCapacity(int blockSize, int manifestSize) => (blockSize - Size - manifestSize) / RangeSize;

		/// <summary>Writes the image of a slot.</summary>
		/// <param name="block">Image of the whole block</param>
		/// <param name="slot">Block id of the slot (1 or 2)</param>
		/// <param name="manifest">What this commit wrote, or <c>null</c> when its data was flushed before the slot</param>
		/// <param name="freeSpace">The free list, or <c>null</c> when it is in a chain of blocks (<see cref="FreeListRoot"/>)</param>
		internal void Write(Span<byte> block, uint slot, FdbLiteCommitManifest? manifest, FdbLiteFreeSpaceMap? freeSpace)
		{
			Contract.Debug.Requires(slot is 1 or 2);
			block.Clear();
			BinaryPrimitives.WriteUInt64LittleEndian(block[8..], this.Generation);
			BinaryPrimitives.WriteUInt64LittleEndian(block[16..], this.DatabaseVersion);
			BinaryPrimitives.WriteUInt32LittleEndian(block[24..], this.RootPageId);
			BinaryPrimitives.WriteUInt32LittleEndian(block[28..], this.AllocatedBlockCount);
			BinaryPrimitives.WriteUInt32LittleEndian(block[32..], this.FreeListRoot);
			BinaryPrimitives.WriteUInt32LittleEndian(block[36..], this.AllocationFrontier);
			BinaryPrimitives.WriteUInt64LittleEndian(block[40..], this.KeyCount);
			BinaryPrimitives.WriteUInt64LittleEndian(block[48..], this.Horizon);

			int offset = Size;
			if (manifest is not null)
			{
				foreach (var id in manifest.Pages)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(block[offset..], id);
					offset += 4;
				}
				foreach (var (start, length) in manifest.Extents)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(block[offset..], start);
					BinaryPrimitives.WriteUInt32LittleEndian(block[(offset + 4)..], length);
					offset += 8;
				}
				BinaryPrimitives.WriteUInt32LittleEndian(block[PageCountOffset..], (uint) manifest.Pages.Count);
				BinaryPrimitives.WriteUInt32LittleEndian(block[ExtentCountOffset..], (uint) manifest.Extents.Count);
				BinaryPrimitives.WriteUInt64LittleEndian(block[ContentHashOffset..], manifest.ComputeHash());
				BinaryPrimitives.WriteUInt64LittleEndian(block[ChainHashOffset..], manifest.ComputeChainHash());
			}
			if (freeSpace is not null)
			{
				uint ranges = 0;
				foreach (var (generation, start, count) in freeSpace.Enumerate())
				{
					BinaryPrimitives.WriteUInt32LittleEndian(block[offset..], start);
					BinaryPrimitives.WriteUInt32LittleEndian(block[(offset + 4)..], count);
					BinaryPrimitives.WriteUInt64LittleEndian(block[(offset + 8)..], generation);
					offset += RangeSize;
					ranges++;
				}
				BinaryPrimitives.WriteUInt32LittleEndian(block[RangeCountOffset..], ranges);
			}
			BinaryPrimitives.WriteUInt32LittleEndian(block[LengthOffset..], (uint) offset);
			BinaryPrimitives.WriteUInt64LittleEndian(block, XxHash3.HashToUInt64(block[8..offset], slot));
		}

		/// <summary>Decodes the header of a slot. Returns <c>false</c> when the slot is blank, torn, damaged, a copy of the other slot, or when it names blocks that the store cannot have.</summary>
		public static bool TryRead(ReadOnlySpan<byte> block, uint slot, out FdbLiteSnapshotHeader header)
		{
			header = default;
			uint length = BinaryPrimitives.ReadUInt32LittleEndian(block[LengthOffset..]);
			if (length < Size || length > (uint) block.Length || BinaryPrimitives.ReadUInt64LittleEndian(block) != XxHash3.HashToUInt64(block[8..(int) length], slot))
			{
				return false;
			}
			header = new(
				Generation: BinaryPrimitives.ReadUInt64LittleEndian(block[8..]),
				DatabaseVersion: BinaryPrimitives.ReadUInt64LittleEndian(block[16..]),
				RootPageId: BinaryPrimitives.ReadUInt32LittleEndian(block[24..]),
				AllocatedBlockCount: BinaryPrimitives.ReadUInt32LittleEndian(block[28..]),
				FreeListRoot: BinaryPrimitives.ReadUInt32LittleEndian(block[32..]),
				AllocationFrontier: BinaryPrimitives.ReadUInt32LittleEndian(block[36..]),
				KeyCount: BinaryPrimitives.ReadUInt64LittleEndian(block[40..]),
				Horizon: BinaryPrimitives.ReadUInt64LittleEndian(block[48..]));

			long lists = (BinaryPrimitives.ReadUInt32LittleEndian(block[PageCountOffset..]) * 4L)
				+ (BinaryPrimitives.ReadUInt32LittleEndian(block[ExtentCountOffset..]) * 8L)
				+ (BinaryPrimitives.ReadUInt32LittleEndian(block[RangeCountOffset..]) * (long) RangeSize);
			return Size + lists == length
				&& header.AllocationFrontier >= 3
				&& header.RootPageId is 0 or >= 3 && header.RootPageId < header.AllocationFrontier
				&& header.FreeListRoot is 0 or >= 3 && header.FreeListRoot < header.AllocationFrontier;
		}

		/// <summary>Decodes the lists of a slot that <see cref="TryRead"/> found valid.</summary>
		internal static (FdbLiteCommitManifest Manifest, FdbLiteFreeSpaceMap FreeSpace) ReadLists(ReadOnlySpan<byte> block)
		{
			var manifest = new FdbLiteCommitManifest
			{
				ExpectedHash = BinaryPrimitives.ReadUInt64LittleEndian(block[ContentHashOffset..]),
				ExpectedChainHash = BinaryPrimitives.ReadUInt64LittleEndian(block[ChainHashOffset..]),
			};
			int offset = Size;
			for (uint i = BinaryPrimitives.ReadUInt32LittleEndian(block[PageCountOffset..]); i > 0; i--)
			{
				manifest.Pages.Add(BinaryPrimitives.ReadUInt32LittleEndian(block[offset..]));
				offset += 4;
			}
			for (uint i = BinaryPrimitives.ReadUInt32LittleEndian(block[ExtentCountOffset..]); i > 0; i--)
			{
				manifest.Extents.Add((BinaryPrimitives.ReadUInt32LittleEndian(block[offset..]), BinaryPrimitives.ReadUInt32LittleEndian(block[(offset + 4)..])));
				offset += 8;
			}
			var freeSpace = new FdbLiteFreeSpaceMap();
			for (uint i = BinaryPrimitives.ReadUInt32LittleEndian(block[RangeCountOffset..]); i > 0; i--)
			{
				freeSpace.Restore(BinaryPrimitives.ReadUInt64LittleEndian(block[(offset + 8)..]), BinaryPrimitives.ReadUInt32LittleEndian(block[offset..]), BinaryPrimitives.ReadUInt32LittleEndian(block[(offset + 4)..]));
				offset += RangeSize;
			}
			return (manifest, freeSpace);
		}

	}

}
