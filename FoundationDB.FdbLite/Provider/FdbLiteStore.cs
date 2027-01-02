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
	using FoundationDB.Client;
	using FoundationDB.Client.Core;
	using FoundationDB.Storage;
	using SnowBank.Threading;

	/// <summary>A store over the memory-mapped engine: the shared emulator (transaction machinery, watches, conflict checking) with <see cref="FdbLiteBackend"/> as its storage instead of the in-memory one.</summary>
	/// <remarks>This type is only the opening surface: it chooses the backend and nothing else. Every behaviour difference against an in-memory store is described on <see cref="FdbLiteBackend"/>.</remarks>
	public class FdbLiteStore : FdbEmulatedDatabase
	{

		public FdbLiteStore(FdbLiteEngine engine, int apiVersion = DEFAULT_API_VERSION, int protocolVersion = MAX_API_VERSION, long initialVersion = 0, TimeProvider? time = null, bool disposeEngine = true, bool retainEveryVersion = false, FdbSnapshotRetentionPolicy? retention = null)
			: base(new FdbLiteBackend(engine, disposeEngine, retainEveryVersion), apiVersion, protocolVersion, initialVersion, time, retention)
		{
			this.Engine = engine;
		}

		/// <summary>The storage engine under this store</summary>
		/// <remarks>Never write through the engine while the store is open. Use <see cref="Vacuum"/> and <see cref="ReclaimTail"/> for the maintenance.</remarks>
		public FdbLiteEngine Engine { get; }

		/// <summary>Merges some of the pages that are mostly empty, between two commits of the application.</summary>
		/// <param name="maxInputPages">Maximum number of pages to merge in this call. The commits wait until the call ends.</param>
		/// <returns>What the call did. There is nothing left to merge when <c>PagesFreed</c> is 0.</returns>
		/// <remarks>Open transactions are not affected. A new transaction can still read the current version, but no longer the version before it.</remarks>
		public FdbLiteTreeWriter.VacuumOutcome Vacuum(int maxInputPages = 16)
		{
			using (this.GlobalLock.GetWriteLock())
			{
				EnsureIsOpen();
				return this.Engine.VacuumStep(maxInputPages);
			}
		}

		/// <summary>Gives the free space at the end of the file back to the file system, between two commits of the application.</summary>
		/// <returns>Number of blocks given back, or 0 when a transaction is open, or when the end of the file is in use.</returns>
		public uint ReclaimTail()
		{
			using (this.GlobalLock.GetWriteLock())
			{
				EnsureIsOpen();
				return this.Engine.ReclaimTail();
			}
		}

		/// <summary>Opens (or creates) a file-backed store.</summary>
		/// <param name="path">Path of the store file, created when missing.</param>
		/// <param name="geometry">Geometry of a new file; an existing file keeps the geometry recorded in its header.</param>
		/// <param name="apiVersion">The API version to use.</param>
		/// <param name="protocolVersion">The protocol version to use.</param>
		/// <param name="time">The time provider to use.</param>
		/// <param name="retention">Retention policy over the versions the engine keeps; <see langword="null"/> keeps everything the engine can serve.</param>
		public static FdbLiteStore OpenOrCreateFile(string path, FdbLiteGeometry geometry, int apiVersion = DEFAULT_API_VERSION, int protocolVersion = MAX_API_VERSION, TimeProvider? time = null, FdbSnapshotRetentionPolicy? retention = null)
			=> new(FdbLiteEngine.OpenOrCreateFile(path, geometry), apiVersion, protocolVersion, time: time, retention: retention);

		/// <summary>Creates a non-persistent store over the heap pager (the engine-under-test and future ephemeral mode).</summary>
		/// <param name="geometry">The geometry for the in-memory store.</param>
		/// <param name="apiVersion">The API version to use.</param>
		/// <param name="protocolVersion">The protocol version to use.</param>
		/// <param name="time">The time provider to use.</param>
		/// <param name="retainEveryVersion">Keeps every published version readable instead of a cluster-like recent-version window, at the cost of unbounded growth. This is the emulator configuration: it is what makes a store's whole history inspectable from a test.</param>
		/// <param name="retention">Retention policy over the versions the engine keeps; <see langword="null"/> keeps everything the engine can serve.</param>
		public static FdbLiteStore CreateInMemory(FdbLiteGeometry geometry, int apiVersion = DEFAULT_API_VERSION, int protocolVersion = MAX_API_VERSION, TimeProvider? time = null, bool retainEveryVersion = false, FdbSnapshotRetentionPolicy? retention = null)
		{
			var engine = FdbLiteEngine.Create(new FdbLiteHeapPager(geometry));
			engine.PreCommitConsolidation = FdbLitePreCommitConsolidation.FixedBudget(4); // a number of merges, not a duration: the same transactions always give the same tree
			return new(engine, apiVersion, protocolVersion, time: time, retainEveryVersion: retainEveryVersion, retention: retention);
		}

	}

}
