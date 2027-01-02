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

	/// <summary>Heap-backed pager: same layout as the file pager, no file.</summary>
	/// <remarks>Serves engine tests and a future non-persistent store mode. <see cref="Flush"/> is a no-op (there is nothing durable to order), which is exactly the "memory-only pager" role the design record assigns to the in-memory story.</remarks>
	public sealed class FdbLiteHeapPager : IFdbLitePager
	{

		/// <summary>Default region size for heap stores: small (1 MiB), so region-boundary handling is exercised constantly by ordinary tests</summary>
		public const int DefaultRegionSizeInBytes = 1 << 20;

		/// <summary>Backing regions, as an immutable snapshot: a published array is never mutated again, which is what lets reads stay lock-free while <see cref="Grow"/> races them (single writer, any readers - the same contract as the file pager). A volatile field rather than a property, because volatile is the publish barrier.</summary>
		private volatile byte[][] Regions = [ ];

		public FdbLiteHeapPager(FdbLiteGeometry geometry, int regionSizeInBytes = DefaultRegionSizeInBytes)
		{
			geometry.EnsureValid(nameof(geometry));
			if (regionSizeInBytes < geometry.PageSize || !BitOperations.IsPow2(regionSizeInBytes))
			{
				throw new ArgumentOutOfRangeException(nameof(regionSizeInBytes), regionSizeInBytes, "The region size must be a power of two, and at least the size of a page.");
			}
			this.Geometry = geometry;
			this.RegionSizeInBlocks = (uint) (regionSizeInBytes >> geometry.BlockSizeLog2);
			// power-of-two region and power-of-two block, so the region index and in-region offset are a shift
			// and a mask (this runs per row on a scan, where divisions showed up in the per-row cost)
			this.RegionSizeInBlocksLog2 = BitOperations.TrailingZeroCount(this.RegionSizeInBlocks);
			this.RegionSizeInBytes = regionSizeInBytes;
		}

		/// <inheritdoc />
		public FdbLiteGeometry Geometry { get; }

		/// <inheritdoc />
		public uint BlockCount { get; private set; }

		/// <inheritdoc />
		public uint RegionSizeInBlocks { get; }

		/// <inheritdoc />
		public bool TrackFirstTouch { get; set; } = true;

		private FdbLiteTouchMap Touched { get; } = new();

		/// <inheritdoc />
		public bool IsTouched(uint firstBlock) => !this.TrackFirstTouch || this.Touched.IsTouched(firstBlock);

		/// <inheritdoc />
		public void MarkTouched(uint firstBlock) => this.Touched.MarkTouched(firstBlock);

		/// <inheritdoc />
		public void ResetFirstTouch() => this.Touched.Reset();

		/// <inheritdoc />
		/// <remarks>No-op: heap memory has no physical backing to release; freed ranges are recycled by the allocator.</remarks>
		public void PunchHole(uint firstBlock, uint count)
		{
		}

		/// <inheritdoc />
		/// <remarks>No-op: heap memory has nothing to fetch ahead of.</remarks>
		public void Prefetch(uint firstBlock, uint count)
		{
		}

		/// <summary>Log2 of <see cref="RegionSizeInBlocks"/>, so the hot path shifts instead of dividing.</summary>
		private int RegionSizeInBlocksLog2 { get; }

		private int RegionSizeInBytes { get; }

		private bool Disposed { get; set; }

		/// <inheritdoc />
		public ReadOnlySpan<byte> ReadBlocks(uint firstBlock, int count) => GetSpan(firstBlock, count);

		/// <inheritdoc />
		/// <remarks>Region arrays are never reallocated once published (Grow copies the array-of-arrays, not the regions), so a held ref stays valid under the same pin/horizon rules as a span.</remarks>
		public FdbLitePageRef ReadBlocksRef(uint firstBlock, int count)
		{
			ObjectDisposedException.ThrowIf(this.Disposed, this);
			Contract.Requires(count > 0 && firstBlock + (uint) count <= this.BlockCount, "block run out of bounds");
			uint region = firstBlock >> this.RegionSizeInBlocksLog2;
			Contract.Requires((firstBlock + (uint) count - 1) >> this.RegionSizeInBlocksLog2 == region, "block run straddles a region boundary");
			int offset = (int) (firstBlock & (this.RegionSizeInBlocks - 1)) << this.Geometry.BlockSizeLog2;
			var regions = this.Regions; // one snapshot read: the array is immutable once published
			return new(regions[(int) region], offset, count << this.Geometry.BlockSizeLog2);
		}

		/// <inheritdoc />
		public void WriteBlocks(uint firstBlock, ReadOnlySpan<byte> data)
		{
			Contract.Requires((data.Length & (this.Geometry.BlockSize - 1)) == 0);
			data.CopyTo(GetSpan(firstBlock, data.Length >> this.Geometry.BlockSizeLog2));
		}

		private Span<byte> GetSpan(uint firstBlock, int count)
		{
			ObjectDisposedException.ThrowIf(this.Disposed, this);
			Contract.Requires(count > 0 && firstBlock + (uint) count <= this.BlockCount, "block run out of bounds");
			uint region = firstBlock >> this.RegionSizeInBlocksLog2;
			uint last = (firstBlock + (uint) count - 1) >> this.RegionSizeInBlocksLog2;
			Contract.Requires(region == last, "block run straddles a region boundary");
			int offset = (int) (firstBlock & (this.RegionSizeInBlocks - 1)) << this.Geometry.BlockSizeLog2;
			var regions = this.Regions; // one snapshot read: the array is immutable once published
			return regions[(int) region].AsSpan(offset, count << this.Geometry.BlockSizeLog2);
		}

		/// <inheritdoc />
		public void Flush()
		{
			ObjectDisposedException.ThrowIf(this.Disposed, this);
		}

		/// <inheritdoc />
		public void Grow(uint minimumBlockCount)
		{
			ObjectDisposedException.ThrowIf(this.Disposed, this);
			if (minimumBlockCount <= this.BlockCount)
			{
				return;
			}
			uint regionsNeeded = (minimumBlockCount + this.RegionSizeInBlocks - 1) / this.RegionSizeInBlocks;
			var regions = this.Regions;
			if ((uint) regions.Length < regionsNeeded)
			{
				var grown = new byte[regionsNeeded][];
				regions.AsSpan().CopyTo(grown);
				for (int i = regions.Length; i < grown.Length; i++)
				{
					grown[i] = new byte[this.RegionSizeInBytes];
				}
				// publish the regions before the block count: a reader that passes the bounds check must find
				// its region present
				this.Regions = grown;
			}
			this.BlockCount = regionsNeeded * this.RegionSizeInBlocks;
		}

		/// <inheritdoc />
		public void Truncate(uint newBlockCount)
		{
			ObjectDisposedException.ThrowIf(this.Disposed, this);
			Contract.Requires(newBlockCount <= this.BlockCount);
			// whole trailing regions are released; the store shrinks in region granularity (same as the file
			// pager, whose mapped regions are the unmapping unit)
			uint regionsKept = (newBlockCount + this.RegionSizeInBlocks - 1) / this.RegionSizeInBlocks;
			var regions = this.Regions;
			if ((uint) regions.Length > regionsKept)
			{
				this.Regions = regions.AsSpan(0, (int) regionsKept).ToArray();
			}
			this.BlockCount = regionsKept * this.RegionSizeInBlocks;
		}

		/// <inheritdoc />
		public void Dispose()
		{
			this.Disposed = true;
			this.Regions = [ ];
		}

	}

}
