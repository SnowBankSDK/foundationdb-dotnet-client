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

namespace SnowBank.Testing.Framework
{
	using System.Net;
	using System.Net.Http;
	using System.Net.Sockets;
	using Microsoft.AspNetCore.Http;
	using Microsoft.AspNetCore.Http.Features;
	using Microsoft.AspNetCore.TestHost;

	/// <summary>Sends requests to a <see cref="TestServer"/>, including the requests that upgrade the connection to a WebSocket.</summary>
	/// <remarks>
	/// <para>The handler of <see cref="TestServer.CreateHandler()"/> has no support for upgrades, so a <see cref="System.Net.WebSockets.ClientWebSocket"/> cannot connect through it. Here the two sides of an upgraded connection share two byte channels in memory, one per direction.</para>
	/// <para>All other requests go to the handler of the test server unchanged.</para>
	/// </remarks>
	internal sealed class TestServerUpgradeHandler : DelegatingHandler
	{

		public TestServerUpgradeHandler(TestServer server)
			: base(server.CreateHandler())
		{
			this.Server = server;
		}

		private TestServer Server { get; }

		/// <inheritdoc />
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			if (request.Method == HttpMethod.Connect && request.Headers.Protocol is not null)
			{ // WebSocket over HTTP/2: ClientWebSocket falls back to HTTP/1.1 on this error, when its version policy allows it
				throw new HttpRequestException(HttpRequestError.ExtendedConnectNotSupported, "The in-memory test server only supports WebSocket connections over HTTP/1.1.");
			}

			return request.Headers.Upgrade.Any(x => string.Equals(x.Name, "websocket", StringComparison.OrdinalIgnoreCase))
				? SendUpgradeAsync(request, cancellationToken)
				: base.SendAsync(request, cancellationToken);
		}

		private async Task<HttpResponseMessage> SendUpgradeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();

			var connection = new UpgradedConnection();

			using var invoker = new HttpMessageInvoker(this.Server.CreateHandler(ctx =>
			{
				ctx.Request.Scheme = ctx.Request.Scheme switch { "wss" => "https", "ws" => "http", var scheme => scheme };
				// the upgrade uses the response body of the server itself, and not the one that a middleware may put in its place later
				ctx.Features.Set<IHttpUpgradeFeature>(new UpgradeFeature(ctx, ctx.Features.GetRequiredFeature<IHttpResponseBodyFeature>(), connection));
			}));

			// the token of the caller only covers the handshake: an open connection ends when one of its sides closes it
			var sending = invoker.SendAsync(request, connection.Aborted);
			HttpResponseMessage response;
			try
			{
				response = await sending.WaitAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{ // the application may still run: nobody will look at its response
				connection.Abort();
				_ = sending.ContinueWith(static t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
				throw;
			}

			if (!connection.Upgraded)
			{ // the application answered without an upgrade
				return response;
			}

			var body = response.Content;
			response.Content = new UpgradedContent(connection.Open(body));
			return response;
		}

		/// <summary>Server side of the handshake</summary>
		private sealed class UpgradeFeature(HttpContext context, IHttpResponseBodyFeature body, UpgradedConnection connection) : IHttpUpgradeFeature
		{

			public bool IsUpgradableRequest => true;

			public async Task<Stream> UpgradeAsync()
			{
				if (context.Response.HasStarted) throw new InvalidOperationException("The connection cannot be upgraded once the response has started.");
				if (!connection.TryUpgrade()) throw new InvalidOperationException("The connection was already upgraded.");

				context.Response.StatusCode = StatusCodes.Status101SwitchingProtocols;
				// the first flush sends the headers to the client
				await body.Writer.FlushAsync(context.RequestAborted).ConfigureAwait(false);
				return connection.ServerSide;
			}

		}

		/// <summary>State shared by the two sides of an upgraded connection</summary>
		private sealed class UpgradedConnection
		{

			public UpgradedConnection()
			{
				this.ServerSide = new(this.Upstream, this.Downstream, onDispose: null);
			}

			/// <summary>Bytes sent by the client</summary>
			/// <remarks>The client fails when it sends to a server that left.</remarks>
			private ByteChannel Upstream { get; } = new(throwWhenReaderLeft: true);

			/// <summary>Bytes sent by the server</summary>
			/// <remarks>The bytes sent to a client that left are dropped, like with Kestrel: the application learns it from its next read, or from <see cref="HttpContext.RequestAborted"/>.</remarks>
			private ByteChannel Downstream { get; } = new(throwWhenReaderLeft: false);

			public DuplexStream ServerSide { get; }

			private CancellationTokenSource AbortSource { get; } = new();

			public CancellationToken Aborted => this.AbortSource.Token;

			private int State;

			public bool Upgraded => Volatile.Read(ref this.State) != 0;

			public bool TryUpgrade() => Interlocked.CompareExchange(ref this.State, 1, 0) == 0;

			/// <summary>Set when the client side is disposed</summary>
			private volatile bool IsClientGone;

			/// <summary>Ends the connection when the client gives up during the handshake</summary>
			/// <remarks>The application may have upgraded the connection in the meantime, and may read from it without looking at <see cref="HttpContext.RequestAborted"/>.</remarks>
			public void Abort()
			{
				this.Upstream.Complete(new IOException("Unable to read data from the transport connection: the client aborted the connection.", new SocketException((int) SocketError.ConnectionReset)));
				this.Downstream.ReaderLeft();
				this.AbortSource.Cancel();
			}

			/// <summary>Creates the client side of the connection</summary>
			/// <param name="body">Body of the response of the test server: it ends with the request, and the request is aborted when the body is disposed.</param>
			public DuplexStream Open(HttpContent body)
			{
				_ = WatchServerAsync(body);
				return new(this.Downstream, this.Upstream, onDispose: () =>
				{
					this.IsClientGone = true;
					body.Dispose();
				});
			}

			/// <summary>Closes the connection when the application is done with the request</summary>
			private async Task WatchServerAsync(HttpContent body)
			{
				Exception? error = null;
				try
				{
					var stream = await body.ReadAsStreamAsync().ConfigureAwait(false);
					var buffer = new byte[256];
					while (await stream.ReadAsync(buffer).ConfigureAwait(false) > 0) { }
				}
				catch (Exception)
				{ // the application failed, or aborted the connection (or the client left, and nobody will see this error)
					error = new IOException("Unable to read data from the transport connection: the server aborted the connection.", new SocketException((int) SocketError.ConnectionReset));
				}
				this.Downstream.Complete(error);
				if (!this.IsClientGone)
				{ // the application is done. When the client left first, the application can still read the last bytes that it sent.
					this.Upstream.ReaderLeft();
				}
			}

		}

		/// <summary>One direction of an upgraded connection: a bounded buffer with one reader and one writer</summary>
		/// <remarks>Each side can leave at any time, from any thread, while the other one reads or writes.</remarks>
		private sealed class ByteChannel(bool throwWhenReaderLeft)
		{

			/// <summary>Number of bytes that can wait for the reader. A write waits for room above this size.</summary>
			private const int Capacity = 64 * 1024;

			private readonly object SyncRoot = new();

			private byte[]? Buffer;

			/// <summary>Position of the first byte to read</summary>
			private int Head;

			/// <summary>Number of bytes to read</summary>
			private int Count;

			private bool IsCompleted;

			private Exception? Error;

			private bool IsReaderGone;

			/// <summary>Completed (and removed) when the state changes</summary>
			private TaskCompletionSource? Changed;

			public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken ct)
			{
				while (true)
				{
					ct.ThrowIfCancellationRequested();
					Task changed;
					lock (this.SyncRoot)
					{
						ObjectDisposedException.ThrowIf(this.IsReaderGone, typeof(DuplexStream));
						if (this.Error is not null) throw new IOException(this.Error.Message, this.Error.InnerException);

						if (this.Count > 0)
						{ // an empty destination only waits for the next byte
							int read = Math.Min(destination.Length, this.Count);
							int first = Math.Min(read, Capacity - this.Head);
							this.Buffer.AsSpan(this.Head, first).CopyTo(destination.Span);
							this.Buffer.AsSpan(0, read - first).CopyTo(destination.Span[first..]);
							this.Head = (this.Head + read) % Capacity;
							this.Count -= read;
							if (read > 0) NotifyChanged();
							return read;
						}

						if (this.IsCompleted) return 0;
						changed = WhenChanged();
					}
					await changed.WaitAsync(ct).ConfigureAwait(false);
				}
			}

			public async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken ct)
			{
				while (source.Length > 0)
				{
					ct.ThrowIfCancellationRequested();
					Task changed;
					lock (this.SyncRoot)
					{
						ObjectDisposedException.ThrowIf(this.IsCompleted, typeof(DuplexStream));
						if (this.IsReaderGone)
						{
							if (!throwWhenReaderLeft) return;
							throw new IOException("Unable to write data to the transport connection: the server closed the connection.", new SocketException((int) SocketError.ConnectionReset));
						}

						int written = Math.Min(source.Length, Capacity - this.Count);
						if (written > 0)
						{
							this.Buffer ??= new byte[Capacity];
							int tail = (this.Head + this.Count) % Capacity;
							int first = Math.Min(written, Capacity - tail);
							source.Span[..first].CopyTo(this.Buffer.AsSpan(tail));
							source.Span[first..written].CopyTo(this.Buffer);
							this.Count += written;
							source = source[written..];
							NotifyChanged();
							continue;
						}
						changed = WhenChanged();
					}
					await changed.WaitAsync(ct).ConfigureAwait(false);
				}
			}

			/// <summary>Ends the channel: the reader gets the bytes that remain then the end of the stream, or the error at once</summary>
			public void Complete(Exception? error)
			{
				lock (this.SyncRoot)
				{
					if (this.IsCompleted) return;
					this.IsCompleted = true;
					this.Error = error;
					NotifyChanged();
				}
			}

			/// <summary>Drops the bytes that remain, and all those that the writer still sends</summary>
			public void ReaderLeft()
			{
				lock (this.SyncRoot)
				{
					this.IsReaderGone = true;
					this.Buffer = null;
					this.Count = 0;
					NotifyChanged();
				}
			}

			private Task WhenChanged() => (this.Changed ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

			private void NotifyChanged()
			{
				var changed = this.Changed;
				this.Changed = null;
				changed?.TrySetResult();
			}

		}

		/// <summary>One side of an upgraded connection</summary>
		private sealed class DuplexStream(ByteChannel input, ByteChannel output, Action? onDispose) : Stream
		{

			private int Disposed;

			/// <inheritdoc />
			public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => input.ReadAsync(buffer, cancellationToken);

			/// <inheritdoc />
			public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => input.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

			/// <inheritdoc />
			public override int Read(byte[] buffer, int offset, int count) => input.ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

			/// <inheritdoc />
			public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => output.WriteAsync(buffer, cancellationToken);

			/// <inheritdoc />
			public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => output.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

			/// <inheritdoc />
			public override void Write(byte[] buffer, int offset, int count) => output.WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

			/// <inheritdoc />
			public override void Flush() { }

			/// <inheritdoc />
			public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

			/// <inheritdoc />
			protected override void Dispose(bool disposing)
			{
				if (disposing && Interlocked.Exchange(ref this.Disposed, 1) == 0)
				{
					output.Complete(null);
					input.ReaderLeft();
					onDispose?.Invoke();
				}
				base.Dispose(disposing);
			}

			/// <inheritdoc />
			public override bool CanRead => true;

			/// <inheritdoc />
			public override bool CanWrite => true;

			/// <inheritdoc />
			public override bool CanSeek => false;

			/// <inheritdoc />
			public override long Length => throw new NotSupportedException();

			/// <inheritdoc />
			public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

			/// <inheritdoc />
			public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

			/// <inheritdoc />
			public override void SetLength(long value) => throw new NotSupportedException();

		}

		/// <summary>Content of a <c>101 Switching Protocols</c> response: the stream of the upgraded connection</summary>
		private sealed class UpgradedContent(Stream stream) : HttpContent
		{

			/// <inheritdoc />
			protected override Stream CreateContentReadStream(CancellationToken cancellationToken) => stream;

			/// <inheritdoc />
			protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(stream);

			/// <inheritdoc />
			protected override Task SerializeToStreamAsync(Stream target, TransportContext? context) => throw new NotSupportedException("An upgraded connection cannot be buffered.");

			/// <inheritdoc />
			protected override bool TryComputeLength(out long length)
			{
				length = 0;
				return false;
			}

			/// <inheritdoc />
			protected override void Dispose(bool disposing)
			{
				if (disposing) stream.Dispose();
				base.Dispose(disposing);
			}

		}

	}

}
