#region Copyright (c) 2023-2027 SnowBank SAS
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

namespace SnowBank.Networking.PacketCapture
{

	/// <summary>Store that can record a stream of captured packets (to memory, to disk, in a database, ...)</summary>
	public interface IPacketCaptureStore
	{

		/// <summary>Records a captured packet</summary>
		Task AddPacket(CapturedPacket packet, CancellationToken ct);

		/// <summary>Records a batch of captured packets</summary>
		Task AddBatch(ReadOnlyMemory<CapturedPacket> packets, CancellationToken ct);

		/// <summary>Returns a previously captured packet, given its identifier</summary>
		Task<CapturedPacketDescriptor?> GetPacket(CapturedPacketId id, CancellationToken ct);
		
		/// <summary>Returns the next batch of previously captured packets after the given cursor</summary>
		Task<CapturedPacketQueryResult> GetNext(CapturedPacketId cursor, /*TODO: options?*/CancellationToken ct);

		/// <summary>Returns the contents of part of a previously captured packet</summary>
		/// <param name="id">Unique id of the packet</param>
		/// <param name="type">The request part (ex: <c>"request"</c> for the Request Body, <c>"response"</c> for the Response Body, ...)</param>
		/// <param name="ct"></param>
		/// <returns>Buffer that contains the requested part, if found</returns>
		Task<Slice> GetBody(string id, string type, CancellationToken ct);

	}

	public sealed record CapturedPacketDescriptor
	{

		/// <summary>Unique identifier of the packet</summary>
		[JsonProperty("id")]
		public required CapturedPacketId Id { get; init; }

		/// <summary>Captured metadata</summary>
		[JsonProperty("metadata")]
		public required CapturedPacketMetadata Metadata { get; init; }

		/// <summary>Id of the blob that contains the Request body (if there is one)</summary>
		[JsonProperty("requestBodyId")]
		public string? RequestBodyId { get; init; }

		/// <summary>Id of the blob that contains the Response body (if there is one)</summary>
		[JsonProperty("responseBodyId")]
		public string? ResponseBodyId { get; init; }

	}

	public sealed record CapturedPacketQueryResult
	{

		[JsonProperty("missingResults")]
		public bool MissingResults { get; set; }

		[JsonProperty("packets")]
		public List<CapturedPacketDescriptor>? Packets { get; set; }

		[JsonProperty("hasMore")]
		public bool HasMore { get; set; }
		
		[JsonProperty("first")]
		public CapturedPacketId First { get; set; }

		[JsonProperty("last")]
		public CapturedPacketId Last { get; set; }

	}

}
