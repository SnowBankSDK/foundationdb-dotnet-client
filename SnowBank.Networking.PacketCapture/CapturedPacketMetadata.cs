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
	using System.Globalization;
	using System.Text;
	using Microsoft.AspNetCore.Http.Headers;

	/// <summary>Holds the metadata about a captured packet.</summary>
	[DebuggerDisplay("Id={TraceId}, Req={Request.Method} {Uri}")]
	public sealed record CapturedPacketMetadata
	{
		public const string ROLE_SERVER = "SERVER";

		public const string ROLE_CLIENT = "CLIENT";

		[JsonProperty("traceId")]
		public required string TraceId { get; init; }

		[JsonProperty("timestamp")]
		public DateTimeOffset? Timestamp { get; init; }

		[JsonProperty("reconstructed")]
		public bool Reconstructed { get; init; }

		[JsonProperty("role")]
		public required string Role { get; init; }

		[JsonProperty("uri")]
		public string? Uri { get; init; }

		[JsonProperty("startedAt")]
		public required Instant StartedAt { get; init; }

		[JsonProperty("processedAt")]
		public Instant? ProcessedAt { get; init; }

		[JsonProperty("endedAt")]
		public Instant? EndedAt { get; init; }

		[JsonProperty("fieldsAt")]
		public required CapturedHttpFields Fields { get; init; }

		[JsonProperty("actorId")]
		public string? ActorId { get; internal set; } // changed by the capture manager

		[JsonProperty("cid")]
		public string? CorrelationId { get; init; }

		[JsonProperty("connection")]
		public required ConnectionInfo Connection { get; init; }

		public sealed record ConnectionInfo
		{
			[JsonProperty("id")]
			public required string Id { get; init; }

			[JsonProperty("startedAt")]
			public Instant StartedAt { get; init; }

			[JsonProperty("remoteHost")]
			public string? RemoteHost { get; init; }

			[JsonProperty("remotePort")]
			public int? RemotePort { get; init; }

			[JsonProperty("localHost")]
			public string? LocalHost { get; init; }

			[JsonProperty("localPort")]
			public int? LocalPort { get; init; }

		}

		[JsonProperty("request")]
		public required RequestInfo Request { get; init; }

		public sealed record RequestInfo
		{
			[JsonProperty("scheme")]
			public string? Scheme { get; init; }

			[JsonProperty("protocol")]
			public string? Protocol { get; init; }

			[JsonProperty("method")]
			public string? Method { get; init; }

			[JsonProperty("path")]
			public string? Path { get; init; }

			[JsonProperty("queryString")]
			public string? QueryString { get; init; }

			[JsonProperty("headers")]
			public required CapturedHttpHeaders Headers { get; init; }

			[JsonProperty("hasBody")]
			public bool HasBody { get; init; }

			public RequestHeaders GetTypedHeaders() => new(this.Headers);

		}

		[JsonProperty("response")]
		public required ResponseInfo Response { get; init; }

		public sealed record ResponseInfo
		{
			[JsonProperty("status")]
			public required int Status { get; init; }

			[JsonProperty("reasonPhrase")]
			public string? ReasonPhrase { get; init; }

			[JsonProperty("headers")]
			public required CapturedHttpHeaders Headers { get; init; }

			[JsonProperty("hasBody")]
			public bool HasBody { get; init; }

			/// <summary>Indicates that the response was a long-lived stream (gRPC duplex or Server-Sent Events) captured at headers only; its body was passed through untouched and deliberately not recorded (so <see cref="HasBody"/> is <see langword="false"/>).</summary>
			[JsonProperty("streaming")]
			public bool Streaming { get; init; }

			public ResponseHeaders GetTypedHeaders() => new(this.Headers);

		}

		/// <summary>Details of the WebSocket message held by this packet, or <see langword="null"/> when the packet is an HTTP request</summary>
		/// <remarks>The <see cref="ConnectionInfo.Id">connection id</see> of the packet is the <see cref="TraceId"/> of the handshake that opened the connection.</remarks>
		[JsonProperty("webSocket")]
		public WebSocketMessageInfo? WebSocket { get; init; }

		/// <summary>Describes a message sent or received on a WebSocket</summary>
		public sealed record WebSocketMessageInfo
		{

			/// <summary><see langword="true"/> for a message sent by the client (in the request body), or <see langword="false"/> for a message sent by the server (in the response body)</summary>
			[JsonProperty("sent")]
			public required bool Sent { get; init; }

			/// <summary>Type of the message: <c>text</c>, <c>binary</c> or <c>close</c></summary>
			[JsonProperty("type")]
			public required string Type { get; init; }

			/// <summary>Position of the message in its direction, starting from 0</summary>
			[JsonProperty("index")]
			public required long Index { get; init; }

			/// <summary>Size of the message in bytes</summary>
			[JsonProperty("length")]
			public required long Length { get; init; }

			/// <summary><see langword="true"/> when the body of the packet only holds the start of the message (see <see cref="PacketCaptureOptions.MaxWebSocketMessageBody"/>)</summary>
			[JsonProperty("truncated")]
			public bool Truncated { get; init; }

			/// <summary>Status code of a <c>close</c> message</summary>
			[JsonProperty("closeStatus")]
			public int? CloseStatus { get; init; }

			/// <summary>Reason given by a <c>close</c> message, or <see langword="null"/> when there is none or when the bodies of this direction are not captured</summary>
			/// <remarks>The side that closes the connection writes this text.</remarks>
			[JsonProperty("closeDescription")]
			public string? CloseDescription { get; init; }

			/// <inheritdoc />
			public override string ToString()
			{
				// the other side may have written the reason: it is escaped, so that it cannot forge another line of a log
				var details = this.CloseStatus is not { } status ? string.Create(CultureInfo.InvariantCulture, $"{this.Length:N0} bytes{(this.Truncated ? " (truncated)" : "")}")
					: string.IsNullOrEmpty(this.CloseDescription) ? status.ToString(CultureInfo.InvariantCulture)
					: string.Create(CultureInfo.InvariantCulture, $"{status} \"{Escape(this.CloseDescription)}\"");
				return string.Create(CultureInfo.InvariantCulture, $"{(this.Sent ? "sent" : "received")} {this.Type} #{this.Index}, {details}");

				static string Escape(string text)
				{
					var sb = new StringBuilder(text.Length);
					foreach (var c in text)
					{
						if (c is '"' or '\\')
						{
							sb.Append('\\').Append(c);
						}
						else if (char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
						{
							sb.Append(CultureInfo.InvariantCulture, $"\\u{(int) c:x4}");
						}
						else
						{
							sb.Append(c);
						}
					}
					return sb.ToString();
				}
			}

		}

		[JsonProperty("stackTrace")]
		public string? StackTrace { get; init; }

	}

}
