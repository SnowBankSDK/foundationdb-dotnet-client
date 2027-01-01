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
	using Microsoft.AspNetCore.Http.Connections.Client;

	/// <summary>Connects SignalR clients through the named HTTP clients of the application</summary>
	[PublicAPI]
	public static class BetterHttpSignalRExtensions
	{

		/// <summary>Sends all the traffic of a SignalR connection through a named HTTP client, whatever its transport</summary>
		/// <param name="options">Options of the SignalR connection</param>
		/// <param name="handlers">Factory of the message handlers, from the services of the application</param>
		/// <param name="name">Name of the client, or <see langword="null"/> for the default client</param>
		/// <returns>Same instance, for chaining</returns>
		/// <remarks>
		/// <para>The message handlers, credentials, TLS policy, proxy, network map and packet capture of the named client apply to the negotiation, to the server-sent events, to the long polling and to the WebSocket. This method does not select the transport: see <see cref="HttpConnectionOptions.Transports"/>.</para>
		/// <para>The connection uses the message handlers of the client, and not the client itself. The headers that the name adds to the clients it creates do not apply: set them with <see cref="HttpConnectionOptions.Headers"/>.</para>
		/// <para>The cookies, certificates, credentials and proxy belong to the named client. The connection fails to start when they are set on <paramref name="options"/>.</para>
		/// <para>This method replaces <see cref="HttpConnectionOptions.HttpMessageHandlerFactory"/> and <see cref="HttpConnectionOptions.WebSocketFactory"/>.</para>
		/// </remarks>
		/// <example><code>
		/// var connection = new HubConnectionBuilder()
		///     .WithUrl("https://api.example.com/chat", options =>
		///     {
		///         options.Transports = HttpTransportType.WebSockets;
		///         options.UseBetterHttpClient(services.GetRequiredService&lt;IHttpMessageHandlerFactory>(), "site");
		///     })
		///     .Build();
		/// </code></example>
		public static HttpConnectionOptions UseBetterHttpClient(this HttpConnectionOptions options, IHttpMessageHandlerFactory handlers, string? name = null)
		{
			Contract.NotNull(options);
			Contract.NotNull(handlers);

			name ??= BetterHttpClientExtensions.DefaultClientName;

			options.HttpMessageHandlerFactory = _ =>
			{
				EnsureNoTransportOptions(options);
				return handlers.CreateHandler(name);
			};

			options.WebSocketFactory = async (context, ct) =>
			{
				EnsureNoTransportOptions(context.Options);

				// with a negotiation, this provider returns the token that the server gave for this connection
				var token = context.Options.AccessTokenProvider is { } provider ? await provider().ConfigureAwait(false) : null;

				using var client = new HttpClient(handlers.CreateHandler(name), disposeHandler: false);
				client.Timeout = Timeout.InfiniteTimeSpan; // the token of the connection covers the handshake
				return await client.ConnectWebSocketAsync(
					context.Uri,
					socket =>
					{ // same content and same order as the default factory of SignalR
						socket.SetRequestHeader("X-Requested-With", "XMLHttpRequest");
						foreach (var header in context.Options.Headers)
						{
							socket.SetRequestHeader(header.Key, header.Value);
						}
						context.Options.WebSocketConfiguration?.Invoke(socket);
						if (!string.IsNullOrEmpty(token))
						{
							socket.SetRequestHeader("Authorization", "Bearer " + token);
						}
					},
					ct
				).ConfigureAwait(false);
			};

			return options;
		}

		/// <summary>Throws when an option would be ignored, because it belongs to the named client</summary>
		private static void EnsureNoTransportOptions(HttpConnectionOptions options)
		{
			var option =
				options.Cookies is { Count: > 0 } ? nameof(options.Cookies)
				: options.ClientCertificates is { Count: > 0 } ? nameof(options.ClientCertificates)
				: options.Credentials is not null ? nameof(options.Credentials)
				: options.UseDefaultCredentials is true ? nameof(options.UseDefaultCredentials)
				: options.Proxy is not null ? nameof(options.Proxy)
				: null;

			if (option is not null)
			{
				throw new InvalidOperationException($"The option '{option}' cannot be set on a SignalR connection that uses a named HTTP client. Set it in the options of this client instead.");
			}
		}

	}

}
