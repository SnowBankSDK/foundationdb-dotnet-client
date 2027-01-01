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

namespace SnowBank.Networking.Http
{
	using System.Net.Http;
	using System.Net.WebSockets;

	/// <summary>Opens WebSocket connections through an <see cref="HttpClient"/></summary>
	/// <remarks>
	/// <para>The handshake is a request of the client like any other: its base address, default headers, message handlers, credentials, TLS policy, proxy, network map and packet capture all apply. A <see cref="ClientWebSocket"/> that connects by itself goes around all of them.</para>
	/// </remarks>
	[PublicAPI]
	public static class BetterHttpWebSocketExtensions
	{

		/// <summary>Request option through which a message handler can wrap the WebSocket opened by the request</summary>
		/// <remarks>
		/// <para>A message handler only sees the bytes of an open connection. A handler that needs the messages (to record them, for example) sets this option on the request, before it returns the response of an accepted handshake. The result of the function replaces the socket that <see cref="ConnectWebSocketAsync(HttpClient,Uri,Action{ClientWebSocketOptions},CancellationToken)"/> returns to the caller.</para>
		/// <para>When several handlers wrap the same socket, each one must call the function that was already set, if there is one.</para>
		/// </remarks>
		public static readonly HttpRequestOptionsKey<Func<WebSocket, WebSocket>> WebSocketWrapperKey = new("SnowBank.Networking.Http.WebSocketWrapper");

		/// <summary>Request option that marks the handshake of a plain <c>ws</c> connection, for <see cref="BetterHttpClientHandler"/></summary>
		internal static readonly HttpRequestOptionsKey<bool> PlainHandshakeKey = new("SnowBank.Networking.Http.PlainWebSocketHandshake");

		/// <summary>Opens a WebSocket through this client</summary>
		/// <param name="client">Client that sends the handshake</param>
		/// <param name="uri">Absolute URI (<c>wss</c>, <c>ws</c>, <c>https</c> or <c>http</c>), or path relative to the <see cref="HttpClient.BaseAddress"/> of the client</param>
		/// <param name="ct">Token used to cancel the handshake. It has no effect on the connection once it is open.</param>
		/// <returns>Open connection, that the caller must dispose</returns>
		/// <exception cref="WebSocketException">The server cannot be reached, or refused to open the connection.</exception>
		public static Task<WebSocket> ConnectWebSocketAsync(this HttpClient client, Uri uri, CancellationToken ct)
			=> ConnectWebSocketAsync(client, uri, null, ct);

		/// <summary>Opens a WebSocket through this client</summary>
		/// <param name="client">Client that sends the handshake</param>
		/// <param name="uri">Absolute URI (<c>wss</c>, <c>ws</c>, <c>https</c> or <c>http</c>), or path relative to the <see cref="HttpClient.BaseAddress"/> of the client</param>
		/// <param name="configure">Configures the connection: sub-protocols, headers of the handshake, keep-alive, compression, HTTP version.</param>
		/// <param name="ct">Token used to cancel the handshake. It has no effect on the connection once it is open.</param>
		/// <returns>Open connection, that the caller must dispose</returns>
		/// <remarks>
		/// <para>The message handlers and the credentials of the client see a <c>GET</c> request to an <c>https</c> (or <c>http</c>) URI.</para>
		/// <para>The options that describe the transport (proxy, cookies, credentials, certificates) belong to the client. They cannot be set here, because the connection is opened by the handlers of the client.</para>
		/// </remarks>
		/// <exception cref="InvalidOperationException"><paramref name="configure"/> has set an option that belongs to the client.</exception>
		/// <exception cref="WebSocketException">The server cannot be reached, or refused to open the connection.</exception>
		/// <example><code>
		/// var client = factory.CreateClient("site");
		/// using var socket = await client.ConnectWebSocketAsync(new Uri("wss://api.example.com/feed"), options => options.AddSubProtocol("v2"), ct);
		/// await socket.SendAsync("hello"u8.ToArray(), WebSocketMessageType.Text, endOfMessage: true, ct);
		/// </code></example>
		public static async Task<WebSocket> ConnectWebSocketAsync(this HttpClient client, Uri uri, Action<ClientWebSocketOptions>? configure, CancellationToken ct)
		{
			Contract.NotNull(client);
			Contract.NotNull(uri);

			var target = GetWebSocketUri(client, uri);

			var socket = new ClientWebSocket();
			try
			{
				var defaultProxy = socket.Options.Proxy;
				configure?.Invoke(socket.Options);
				EnsureNoTransportOptions(socket.Options, defaultProxy);

				var handler = new HandshakeHandler(client);
				await socket.ConnectAsync(target, new HttpMessageInvoker(handler, disposeHandler: false), ct).ConfigureAwait(false);
				return handler.Wrapper?.Invoke(socket) ?? socket;
			}
			catch
			{
				socket.Dispose();
				throw;
			}
		}

		/// <summary>Returns the absolute <c>ws</c> or <c>wss</c> URI of the connection</summary>
		private static Uri GetWebSocketUri(HttpClient client, Uri uri)
		{
			if (!uri.IsAbsoluteUri)
			{
				uri = new Uri(client.BaseAddress ?? throw new InvalidOperationException("A relative URI can only be used with a client that has a base address."), uri);
			}

			var (httpScheme, socketScheme) = uri.Scheme switch
			{
				"wss" or "https" => ("https", "wss"),
				"ws" or "http" => ("http", "ws"),
				_ => throw new ArgumentException("The URI of a WebSocket must use the scheme 'wss', 'ws', 'https' or 'http'.", nameof(uri)),
			};

			if (client.BaseAddress is { Scheme: "ws" or "wss" } address)
			{ // same check as EnsureRelativeUri, which compares the schemes
				if (!address.IsBaseOf(WithScheme(uri, socketScheme)))
				{
					throw new ArgumentException("The URI must be under the base address of the client.", nameof(uri));
				}
			}
			else
			{
				client.EnsureRelativeUri(WithScheme(uri, httpScheme));
			}
			return WithScheme(uri, socketScheme);
		}

		/// <summary>Changes the scheme of a URI, and keeps its port when it is not the default one</summary>
		internal static Uri WithScheme(Uri uri, string scheme)
			=> uri.Scheme == scheme ? uri : new UriBuilder(uri) { Scheme = scheme, Port = uri.IsDefaultPort ? -1 : uri.Port }.Uri;

		/// <summary>Throws when the caller has set an option that <see cref="ClientWebSocket"/> only supports when it opens the connection by itself</summary>
		private static void EnsureNoTransportOptions(ClientWebSocketOptions options, IWebProxy? defaultProxy)
		{
			// ClientWebSocket also throws for most of these, but its message does not say where the option must be set instead.
			// A proxy set to null ("no proxy") is the exception: it would be ignored in silence.
			var (option, remedy) =
				options.UseDefaultCredentials ? (nameof(options.UseDefaultCredentials), nameof(BetterHttpClientOptions.Credentials))
				: options.Credentials is not null ? (nameof(options.Credentials), nameof(BetterHttpClientOptions.Credentials))
				: options.ClientCertificates.Count > 0 ? (nameof(options.ClientCertificates), nameof(BetterHttpClientOptions.ClientCertificates))
				: options.RemoteCertificateValidationCallback is not null ? (nameof(options.RemoteCertificateValidationCallback), nameof(BetterHttpClientOptions.ServerCertificateCustomValidationCallback))
				: options.Cookies is not null ? (nameof(options.Cookies), nameof(BetterHttpClientOptions.Cookies))
				: !ReferenceEquals(options.Proxy, defaultProxy) ? (nameof(options.Proxy), nameof(BetterHttpClientOptions.Proxy))
				: default;

			if (option is not null)
			{
				throw new InvalidOperationException($"The option '{option}' cannot be set on a WebSocket that connects through an HTTP client. Set '{remedy}' in the options of the client instead.");
			}
		}

		/// <summary>Sends the handshake of a <see cref="ClientWebSocket"/> through an <see cref="HttpClient"/></summary>
		private sealed class HandshakeHandler(HttpClient client) : HttpMessageHandler
		{

			/// <summary>Function set by a handler of the client, that wraps the open socket</summary>
			public Func<WebSocket, WebSocket>? Wrapper { get; private set; }

			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				var uri = request.RequestUri!;
				if (uri.Scheme == "ws")
				{ // the transport needs this one back: it opens a tunnel through a proxy for "ws", and not for "http"
					request.Options.Set(PlainHandshakeKey, true);
				}
				// the handlers, the credentials and the capture see the URI that the server will see
				request.RequestUri = WithScheme(uri, uri.Scheme == "ws" ? "http" : "https");

				var response = await BetterHttpRequestExtensions.SendHandshakeAsync(client, request, cancellationToken).ConfigureAwait(false);

				this.Wrapper = request.Options.TryGetValue(WebSocketWrapperKey, out var wrapper) ? wrapper : null;
				return response;
			}

		}

	}

}
