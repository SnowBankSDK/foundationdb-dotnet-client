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

namespace SnowBank.Networking.PacketCapture
{
	using System.Buffers;
	using System.Globalization;
	using System.Net.WebSockets;

	/// <summary>WebSocket that captures the messages of both directions</summary>
	/// <remarks>
	/// <para>Each complete message, and each close, is emitted as one packet. At most <see cref="PacketCaptureOptions.MaxWebSocketMessageBody"/> bytes of the current message are kept in memory for each direction, and nothing is kept between two messages.</para>
	/// <para>A packet never repeats the headers or the query string of the handshake, which may hold an access token: the packet of the handshake already has them, according to the options.</para>
	/// <para>A sent message is captured when its last fragment is handed to the socket, so that its packet always comes before the one of its answer. The send itself may still fail.</para>
	/// <para>An error of the capture has no effect on the connection.</para>
	/// </remarks>
	internal sealed class PacketCaptureWebSocket : WebSocket
	{

		public PacketCaptureWebSocket(WebSocket inner, PacketCaptureManager manager, CapturedPacketMetadata handshake)
		{
			Contract.Debug.Requires(inner is not null && manager is not null && handshake is not null);

			this.Inner = inner;
			this.Manager = manager;
			this.Connection = handshake.Connection;
			this.Request = new() { Scheme = handshake.Request.Scheme, Method = "WS", Path = handshake.Request.Path, Headers = CapturedHttpHeaders.Empty };
			this.Response = new() { Status = handshake.Response.Status, ReasonPhrase = handshake.Response.ReasonPhrase, Headers = CapturedHttpHeaders.Empty };
			this.Uri = System.Uri.TryCreate(handshake.Uri, UriKind.Absolute, out var uri) ? uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped) : null;

			var fields = manager.Options.AllowedFields;
			this.Fields = fields & (CapturedHttpFields.RequestPath | CapturedHttpFields.RequestMethod | CapturedHttpFields.RequestScheme | CapturedHttpFields.ResponseStatusCode | CapturedHttpFields.RequestBody | CapturedHttpFields.ResponseBody);
			int limit = Math.Max(manager.Options.MaxWebSocketMessageBody, 0);
			this.Sent = new(isSent: true, fields.HasFlag(CapturedHttpFields.RequestBody) ? limit : 0);
			this.Received = new(isSent: false, fields.HasFlag(CapturedHttpFields.ResponseBody) ? limit : 0);
		}

		private WebSocket Inner { get; }

		private PacketCaptureManager Manager { get; }

		private CapturedPacketMetadata.ConnectionInfo Connection { get; }

		private CapturedPacketMetadata.RequestInfo Request { get; }

		private CapturedPacketMetadata.ResponseInfo Response { get; }

		/// <summary>URI of the connection, without its query string</summary>
		private string? Uri { get; }

		private CapturedHttpFields Fields { get; }

		/// <summary>State of the messages sent by the client</summary>
		private Direction Sent { get; }

		/// <summary>State of the messages received from the server</summary>
		private Direction Received { get; }

		/// <summary>Current message of one direction</summary>
		/// <remarks>A WebSocket supports a single send and a single receive at a time, so each direction only has one user at a time.</remarks>
		private sealed class Direction(bool isSent, int limit)
		{

			public bool IsSent { get; } = isSent;

			/// <summary>Maximum number of bytes captured from each message</summary>
			private int Limit { get; } = limit;

			public bool HasBody => this.Limit > 0;

			/// <summary>Number of messages already captured</summary>
			private long Count;

			/// <summary>Set once the close message of this direction is captured</summary>
			private int Closed;

			/// <summary>Start of the current message, when it comes in several fragments</summary>
			private byte[]? Buffer;

			/// <summary>Number of bytes in <see cref="Buffer"/></summary>
			private int Captured;

			/// <summary>Size of the current message</summary>
			private long Length;

			private Instant? StartedAt;

			public long NextIndex() => Interlocked.Increment(ref this.Count) - 1;

			public bool TryClose() => Interlocked.Exchange(ref this.Closed, 1) == 0;

			/// <summary>Adds a fragment to the current message</summary>
			/// <returns><see langword="true"/> when the message is complete</returns>
			public bool Append(ReadOnlySpan<byte> fragment, bool endOfMessage, Instant now, out Slice body, out long length, out Instant startedAt)
			{
				this.StartedAt ??= now;
				this.Length += fragment.Length;

				var kept = fragment[..Math.Min(fragment.Length, this.Limit - this.Captured)];
				if (!endOfMessage)
				{
					if (kept.Length > 0)
					{
						EnsureCapacity(this.Captured + kept.Length);
						kept.CopyTo(this.Buffer.AsSpan(this.Captured));
						this.Captured += kept.Length;
					}
					body = default;
					length = 0;
					startedAt = default;
					return false;
				}

				if (this.Limit == 0)
				{
					body = Slice.Nil;
				}
				else
				{
					var bytes = new byte[this.Captured + kept.Length];
					this.Buffer.AsSpan(0, this.Captured).CopyTo(bytes);
					kept.CopyTo(bytes.AsSpan(this.Captured));
					body = bytes.AsSlice();
				}
				length = this.Length;
				startedAt = this.StartedAt.Value;

				if (this.Buffer is not null)
				{
					ArrayPool<byte>.Shared.Return(this.Buffer);
					this.Buffer = null;
				}
				this.Captured = 0;
				this.Length = 0;
				this.StartedAt = null;
				return true;
			}

			private void EnsureCapacity(int capacity)
			{
				var buffer = this.Buffer;
				if (buffer is not null && buffer.Length >= capacity) return;

				var larger = ArrayPool<byte>.Shared.Rent(Math.Max(capacity, Math.Min(this.Limit, 2 * (buffer?.Length ?? 2048))));
				if (buffer is not null)
				{
					buffer.AsSpan(0, this.Captured).CopyTo(larger);
					ArrayPool<byte>.Shared.Return(buffer);
				}
				this.Buffer = larger;
			}

		}

		private void Capture(Direction direction, ReadOnlySpan<byte> fragment, WebSocketMessageType type, bool endOfMessage)
		{
			if (!this.Manager.IsRunning) return; // nothing reads the packets: a long-lived connection would fill the queue

			try
			{
				var now = this.Manager.Clock.GetCurrentInstant();
				if (!direction.Append(fragment, endOfMessage, now, out var body, out var length, out var startedAt)) return;

				Emit(direction, body, startedAt, now, new()
				{
					Sent = direction.IsSent,
					Type = type == WebSocketMessageType.Text ? "text" : "binary",
					Index = direction.NextIndex(),
					Length = length,
					Truncated = !body.IsNull && body.Count < length,
				});
			}
			catch (Exception)
			{ // the connection must not fail because of its capture
			}
		}

		private void CaptureClose(Direction direction, WebSocketCloseStatus? status, string? description)
		{
			if (!this.Manager.IsRunning) return;

			try
			{
				if (!direction.TryClose()) return;

				var now = this.Manager.Clock.GetCurrentInstant();
				Emit(direction, Slice.Nil, now, now, new()
				{
					Sent = direction.IsSent,
					Type = "close",
					Index = direction.NextIndex(),
					Length = 0,
					CloseStatus = (int) (status ?? WebSocketCloseStatus.Empty),
					CloseDescription = direction.HasBody ? description : null, // text of the application, like a body
				});
			}
			catch (Exception)
			{ // the connection must not fail because of its capture
			}
		}

		private void Emit(Direction direction, Slice body, Instant startedAt, Instant endedAt, CapturedPacketMetadata.WebSocketMessageInfo message)
		{
			bool hasBody = !body.IsNull;
			var metadata = new CapturedPacketMetadata()
			{
				TraceId = string.Create(CultureInfo.InvariantCulture, $"{this.Connection.Id}:{(direction.IsSent ? "sent" : "received")}:{message.Index}"),
				Role = CapturedPacketMetadata.ROLE_CLIENT,
				StartedAt = startedAt,
				ProcessedAt = endedAt,
				EndedAt = endedAt,
				Fields = this.Fields,
				Uri = this.Uri,
				Connection = this.Connection,
				Request = direction.IsSent && hasBody ? this.Request with { HasBody = true } : this.Request,
				Response = !direction.IsSent && hasBody ? this.Response with { HasBody = true } : this.Response,
				WebSocket = message,
			};
			// the queue of the manager is unbounded, so this completes at once
			_ = this.Manager.Emit(metadata, direction.IsSent ? body : Slice.Nil, direction.IsSent ? Slice.Nil : body);
		}

		private void CaptureSend(ReadOnlySpan<byte> buffer, WebSocketMessageType type, bool endOfMessage, CancellationToken ct)
		{
			// the other cases fail in the socket before anything is sent
			if (type != WebSocketMessageType.Close && !ct.IsCancellationRequested && this.Inner.State is WebSocketState.Open or WebSocketState.CloseReceived)
			{
				Capture(this.Sent, buffer, type, endOfMessage);
			}
		}

		private void CaptureReceive(ReadOnlySpan<byte> buffer, int count, WebSocketMessageType type, bool endOfMessage)
		{
			if (type == WebSocketMessageType.Close)
			{
				CaptureClose(this.Received, this.Inner.CloseStatus, this.Inner.CloseStatusDescription);
			}
			else
			{
				Capture(this.Received, buffer[..count], type, endOfMessage);
			}
		}

		/// <inheritdoc />
		public override WebSocketCloseStatus? CloseStatus => this.Inner.CloseStatus;

		/// <inheritdoc />
		public override string? CloseStatusDescription => this.Inner.CloseStatusDescription;

		/// <inheritdoc />
		public override WebSocketState State => this.Inner.State;

		/// <inheritdoc />
		public override string? SubProtocol => this.Inner.SubProtocol;

		/// <inheritdoc />
		public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
		{
			CaptureSend(buffer, messageType, endOfMessage, cancellationToken);
			return this.Inner.SendAsync(buffer, messageType, endOfMessage, cancellationToken);
		}

		/// <inheritdoc />
		public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
		{
			CaptureSend(buffer.Span, messageType, endOfMessage, cancellationToken);
			return this.Inner.SendAsync(buffer, messageType, endOfMessage, cancellationToken);
		}

		/// <inheritdoc />
		public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, WebSocketMessageFlags messageFlags, CancellationToken cancellationToken = default)
		{
			CaptureSend(buffer.Span, messageType, messageFlags.HasFlag(WebSocketMessageFlags.EndOfMessage), cancellationToken);
			return this.Inner.SendAsync(buffer, messageType, messageFlags, cancellationToken);
		}

		/// <inheritdoc />
		public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
		{
			var result = await this.Inner.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
			CaptureReceive(buffer, result.Count, result.MessageType, result.EndOfMessage);
			return result;
		}

		/// <inheritdoc />
		public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
		{
			var result = await this.Inner.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
			CaptureReceive(buffer.Span, result.Count, result.MessageType, result.EndOfMessage);
			return result;
		}

		/// <inheritdoc />
		public override async Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
		{
			CaptureCloseSent(closeStatus, statusDescription, cancellationToken);
			await this.Inner.CloseAsync(closeStatus, statusDescription, cancellationToken).ConfigureAwait(false);
			// the socket has read the close message of the server by itself
			CaptureClose(this.Received, this.Inner.CloseStatus, this.Inner.CloseStatusDescription);
		}

		/// <inheritdoc />
		public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
		{
			CaptureCloseSent(closeStatus, statusDescription, cancellationToken);
			return this.Inner.CloseOutputAsync(closeStatus, statusDescription, cancellationToken);
		}

		private void CaptureCloseSent(WebSocketCloseStatus status, string? description, CancellationToken ct)
		{
			if (!ct.IsCancellationRequested && this.Inner.State is WebSocketState.Open or WebSocketState.CloseReceived)
			{
				CaptureClose(this.Sent, status, description);
			}
		}

		/// <inheritdoc />
		public override void Abort() => this.Inner.Abort();

		/// <inheritdoc />
		public override void Dispose() => this.Inner.Dispose();

	}

}
