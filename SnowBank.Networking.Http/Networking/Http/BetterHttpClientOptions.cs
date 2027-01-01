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
	using System.Net.Security;
	using System.Security.Authentication;
	using System.Security.Cryptography.X509Certificates;
	using Microsoft.Extensions.DependencyInjection;

	/// <summary>Base class of generic options for <see cref="BetterHttpClient">HTTP clients</see></summary>
	[PublicAPI]
	public record BetterHttpClientOptions
	{

		/// <summary>Shared empty instance, used as the placeholder of a <see cref="BetterHttpClientContext"/> until the in-chain pipeline handler fills in the resolved options.</summary>
		/// <remarks>This instance is shared by every request in the process: it must never be mutated (no filter, handler, header or option may be added to it).</remarks>
		internal static readonly BetterHttpClientOptions Empty = new();

		/// <summary>Optional hooks</summary>
		/// <remarks>Mostly used for unit testing or low-level debugging</remarks>
		public IBetterHttpHooks? Hooks { get; set; }

		/// <summary>Timeout applied to each request sent by this client, or <see langword="null"/> to keep the default behavior.</summary>
		/// <remarks>
		/// <para>This timeout is enforced inside the handler chain (by the pipeline handler), not by <see cref="HttpClient.Timeout"/>: it measures time against the host's <see cref="TimeProvider"/>, so a test that uses a fake time provider can simulate a timeout by advancing time, without waiting for it on the wall clock.</para>
		/// <para>The stock <see cref="HttpClient.Timeout"/> (100 seconds by default) still applies on top, on the real clock; set it explicitly on the client when it must be disabled or changed.</para>
		/// </remarks>
		public TimeSpan? Timeout { get; set; }

		/// <summary>Default initial HTTP version for all requests</summary>
		public Version DefaultRequestVersion { get; set; } = HttpVersion.Version11;

		/// <summary>Default policy for selecting the HTTP version of a request</summary>
		public HttpVersionPolicy DefaultVersionPolicy { get; set; } = HttpVersionPolicy.RequestVersionOrHigher;

		/// <summary>List of filters that will be able to intercept and or modify the request and response</summary>
		[Obsolete("Filters are replaced by standard DelegatingHandlers (AddHttpMessageHandler per client, ConfigureHttpClientDefaults(b => b.AddHttpMessageHandler(...)) for process-wide) and by IBetterHttpHooks for pure observation.", error: false)]
		public List<IBetterHttpFilter> Filters { get; } = [ ];

		/// <summary>List of wrappers that can be applied to the underlying HTTP message handler</summary>
		public List<Func<HttpMessageHandler, BetterHttpClientOptions, IServiceProvider, HttpMessageHandler>> Handlers { get; set; } = [ ];

		/// <summary>List of default headers applied to each requests</summary>
		public BetterDefaultHeaders DefaultRequestHeaders { get; set; } = new();

		/// <summary>Specifies whether the client should follow redirection responses.</summary>
		public bool? AllowAutoRedirect { get; set; }

		/// <summary>Specifies the type of decompression method used by the handler for automatic decompression of the HTTP content response.</summary>
		public DecompressionMethods? AutomaticDecompression { get; set; }

		/// <summary>Default cookie container that will be used by each request.</summary>
		public CookieContainer? Cookies { get; set; }

		/// <summary>Specifies whether the handler chain uses cookies for this client name.</summary>
		/// <remarks>
		/// <para><c>null</c> keeps the historical behavior: cookies are configured only when <see cref="Cookies"/> is supplied, and the transport keeps its own default otherwise.</para>
		/// <para><c>false</c> forces cookies OFF for this client, whatever the transport default is; combining it with a non-null <see cref="Cookies"/> is a configuration error.</para>
		/// <para><c>true</c> turns cookies on: when <see cref="Cookies"/> is null, a fresh container is created and stored on these options, so the same client name keeps its cookie state across chain rebuilds and never shares it with another name on the pooled transport.</para>
		/// </remarks>
		public bool? UseCookies { get; set; }

		/// <summary>Default credentials that will be used by each request.</summary>
		public IBetterCredentials? Credentials { get; set; }

		/// <summary>List of custom options that will be added to the <see cref="HttpRequestMessage.Options"/> of the request, before evaluated any filters</summary>
		/// <remarks>Use this to "inject" any custom option that could be used to override the behavior of filters</remarks>
		public List<KeyValuePair<string, object?>>? Options { get; set; }

		/// <summary>Specifies the proxy information used by the client.</summary>
		public IWebProxy? Proxy { get; set; }

		/// <summary>Specifies whether the handler chain uses a proxy for this client name.</summary>
		/// <remarks>
		/// <para><c>null</c> keeps the historical behavior: a proxy is configured only when <see cref="Proxy"/> or <see cref="DefaultProxyCredentials"/> is supplied, and the transport keeps its own default otherwise.</para>
		/// <para><c>false</c> forces the proxy OFF for this client, system proxy included; combining it with a non-null <see cref="Proxy"/> is a configuration error.</para>
		/// <para><c>true</c> turns the proxy on: with a null <see cref="Proxy"/>, the system proxy applies, matching the <see cref="System.Net.Http.SocketsHttpHandler.UseProxy"/> semantics.</para>
		/// </remarks>
		public bool? UseProxy { get; set; }

		/// <summary>Default credentials used to authenticate against a proxy.</summary>
		public ICredentials? DefaultProxyCredentials { get; set; }

		/// <summary>Callback used to validate the certificate presented by the remote server</summary>
		/// <remarks>
		/// <para>This is a per-name transport policy, applied to the shared pooled transport when the name's chain is built. The callback validates a <em>connection</em> (there is no request at TLS-handshake time), so it receives only the certificate, the chain and the policy errors.</para>
		/// </remarks>
		public Func<X509Certificate2?, X509Chain?, SslPolicyErrors, bool>? ServerCertificateCustomValidationCallback { get; set; }

		/// <summary>Options used to configure the certificate that this client will provide when asked to authenticate by the remote server</summary>
		public ClientCertificateOption? ClientCertificateOptions { get; set; }

		/// <summary>Specifies whether the remote server certificate should be checked with the local revocation list</summary>
		public bool? CheckCertificateRevocationList { get; set; }

		/// <summary>Specifies the <see cref="SslProtocols"/> supported by this client.</summary>
		public SslProtocols? SslProtocols { get; set; }

		/// <summary>Specifies a custom collection for the certificates used by this client to authenticate with the remote server</summary>
		public X509CertificateCollection? ClientCertificates { get; set; }

		/// <summary>Accepts any server certificate, even if they are self-signed or expired.</summary>
		/// <remarks>This is a convenience method that will set <see cref="ServerCertificateCustomValidationCallback"/> to a cached callback that always returns <c>true</c></remarks>
		[Obsolete("This is dangerous! Please acknowledge this by using a #pragma to disable this warning.")]
		public void DangerousAcceptAnyServerCertificate()
		{
			this.ServerCertificateCustomValidationCallback = BetterHttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
		}

		/// <summary>Trusts the given certificates as additional roots (a private site CA, or a pinned self-signed server certificate), while keeping full chain validation.</summary>
		/// <param name="trustedRoots">Trust anchors: a private CA whose issued certificates should be accepted, and/or a self-signed server certificate pinned as its own root.</param>
		/// <remarks>
		/// <para>This is the recommended policy for internal deployments where endpoints cannot carry publicly-trusted certificates: trust is <em>extended</em> to the given roots, not relaxed - the presented chain must still build (signatures, lifetime) and the host name must still match.</para>
		/// <para>Certificates the system already trusts (public CAs, an OS-trusted development certificate) remain accepted.</para>
		/// <para>This is a per-name transport policy: register it on a (named) named policy at startup, e.g. <c>services.AddBetterHttpClient("teleport", options => options.TrustServerCertificates(siteCa))</c>.</para>
		/// </remarks>
		public BetterHttpClientOptions TrustServerCertificates(params X509Certificate2[] trustedRoots)
		{
			Contract.NotNullOrEmpty(trustedRoots);
			var roots = new X509Certificate2Collection(trustedRoots);
			this.ServerCertificateCustomValidationCallback = (cert, chain, errors) =>
			{
				if (errors == SslPolicyErrors.None)
				{ // the platform already validated the chain against the system store
					return true;
				}
				if (cert is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
				{ // a missing certificate or a host-name mismatch is never forgiven; extra roots only address chain TRUST
					return false;
				}
				// rebuild the chain against the custom trust anchors only
				using var custom = new X509Chain();
				custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
				custom.ChainPolicy.CustomTrustStore.AddRange(roots);
				custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // private roots publish no CRL
				if (chain is not null)
				{ // make the intermediates presented by the server available to the resolver
					foreach (var element in chain.ChainElements)
					{
						custom.ChainPolicy.ExtraStore.Add(element.Certificate);
					}
				}
				return custom.Build(cert);
			};
			return this;
		}

		/// <summary>Accepts server certificates whose chain is not trusted (self-signed, or issued by an unknown authority), while still requiring a certificate whose host name matches.</summary>
		/// <remarks>
		/// <para>This forgives <em>chain-trust</em> errors only: a host-name mismatch or a missing certificate is still rejected (accepting those is what <see cref="DangerousAcceptAnyServerCertificate"/> would do, and it stays a separate, loud opt-in).</para>
		/// <para>Prefer <see cref="TrustServerCertificates"/> when the expected certificate (or its issuing CA) is available: it keeps full validation instead of forgiving trust for ANY self-signed endpoint.</para>
		/// <para>This is a per-name transport policy: register it on a (named) named policy at startup, e.g. <c>services.AddBetterHttpClient("teleport", options => options.AcceptSelfSignedServerCertificates())</c>.</para>
		/// </remarks>
		public BetterHttpClientOptions AcceptSelfSignedServerCertificates()
		{
			this.ServerCertificateCustomValidationCallback = static (cert, _, errors)
				=> cert is not null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None;
			return this;
		}

		/// <summary>Adds a delegating handler to the chain of handlers used by this client</summary>
		/// <typeparam name="THandler">Type of handler, that must be constructible using the <see cref="IServiceProvider"/> that will be used to build the client</typeparam>
		/// <remarks>
		/// <para>The handlers are applied, in order, to wrap the previous <see cref="HttpMessageHandler"/>.</para>
		/// <para>This handler will wrap all previously defined handlers, and will be wrapped by any following handler.</para>
		/// </remarks>
		public void WithDelegatingHandler<THandler>()
			where THandler : DelegatingHandler
		{
			this.Handlers.Add((inner, _, services) =>
			{
				var handler = ActivatorUtilities.CreateInstance<THandler>(services);
				handler.InnerHandler = inner;
				return handler;
			});
		}

		/// <summary>Throws when this per-call options instance carries transport policy (transport or pipeline tier), which cannot reach the shared pooled transport.</summary>
		/// <param name="context">Short description of the call site (e.g. the protocol type name), included in the exception message.</param>
		/// <remarks>
		/// <para>The contract: per-call configuration = protocol/client behavior only (default headers, request options, hooks, timeout, per-request-only credentials); transport policy = the named policy, registered at startup with <c>AddBetterHttpClient(name, ...)</c>.</para>
		/// <para>Transport policy set at a call site can never reach the shared pooled transport: silently ignoring it would be a silent security/behavior break, so it throws instead.</para>
		/// </remarks>
		/// <exception cref="InvalidOperationException">When a transport- or pipeline-tier member is set on this instance.</exception>
		public void EnsureOnlyProtocolBehavior(string context)
		{
			string? offender =
				  this.ServerCertificateCustomValidationCallback is not null ? nameof(this.ServerCertificateCustomValidationCallback)
				: this.ClientCertificates is not null ? nameof(this.ClientCertificates)
				: this.ClientCertificateOptions is not null ? nameof(this.ClientCertificateOptions)
				: this.CheckCertificateRevocationList is not null ? nameof(this.CheckCertificateRevocationList)
				: this.SslProtocols is not null ? nameof(this.SslProtocols)
				: this.UseProxy is not null ? nameof(this.UseProxy)
				: this.Proxy is not null ? nameof(this.Proxy)
				: this.DefaultProxyCredentials is not null ? nameof(this.DefaultProxyCredentials)
				: this.UseCookies is not null ? nameof(this.UseCookies)
				: this.Cookies is not null ? nameof(this.Cookies)
				: this.AllowAutoRedirect is not null ? nameof(this.AllowAutoRedirect)
				: this.AutomaticDecompression is not null ? nameof(this.AutomaticDecompression)
				: this.Credentials is { IsPerRequestOnly: false } ? nameof(this.Credentials)
#pragma warning disable CS0618 // the legacy Filters list is still part of the transport-policy surface this check guards
				: this.Filters.Count > 0 ? nameof(this.Filters)
#pragma warning restore CS0618
				: this.Handlers.Count > 0 ? nameof(this.Handlers)
				: null;
			if (offender is not null)
			{
				throw new InvalidOperationException($"Per-call configuration can only set protocol/client behavior (default headers, request options, hooks, timeout, per-request-only credentials): '{offender}' is transport policy, which belongs to a named policy registered at startup with AddBetterHttpClient(name, ...). ({context})");
			}
		}

		/// <summary>Checks if a <see cref="HttpMessageHandler"/> is considered a "test" client that is emulating requests "in-process"</summary>
		/// <remarks>A test host can wrap its handler (for example to support WebSocket connections), so the innermost handler decides.</remarks>
		internal static bool IsTestClient(HttpMessageHandler handler)
		{
			while (handler is DelegatingHandler { InnerHandler: { } inner })
			{
				handler = inner;
			}

			// Microsoft.AspNetCore.TestHost.ClientHandler
			var type = handler.GetType();
			if (type.Name == "ClientHandler" && type.Namespace == "Microsoft.AspNetCore.TestHost")
			{
				return true;
			}

			return false;
		}

		/// <summary>Applies the transport-level wrappers (credentials, custom handlers, filter wrappers) on top of a raw transport handler, WITHOUT the <see cref="MagicalHandler"/>.</summary>
		/// <remarks>On the pooled path the <see cref="MagicalHandler"/> is registered separately (as an <c>AddHttpMessageHandler</c>); this method builds the rest of the chain that sits between it and the socket transport.</remarks>
		internal HttpMessageHandler BuildTransportPipeline(HttpMessageHandler handler, IServiceProvider services)
		{
			Contract.Debug.Requires(handler is not null);

			if (this.Credentials is not null)
			{
				handler = this.Credentials.Configure(handler, this, services);
				Contract.Debug.Assert(handler is not null);
			}

			// add any optional wrappers on top of that
			foreach (var factory in this.Handlers)
			{
				handler = factory(handler, this, services);
				Contract.Debug.Assert(handler is not null);
			}

			// filters may also wrap handlers
#pragma warning disable CS0618 // the pipeline still executes legacy filters until consumers migrate to DelegatingHandlers
			foreach (var filter in this.Filters)
			{
				handler = filter.Wrap(this, handler);
				Contract.Debug.Assert(handler is not null);
			}
#pragma warning restore CS0618

			return handler;
		}

		/// <summary>Applies any default configuration to the specified handler</summary>
		protected virtual HttpMessageHandler ConfigureDefaults(HttpMessageHandler handler)
		{
			if (this.AllowAutoRedirect is not null || this.AutomaticDecompression is not null)
			{
				switch (handler)
				{
					case BetterHttpClientHandler clientHandler:
					{
						if (this.AllowAutoRedirect is not null) clientHandler.AllowAutoRedirect = this.AllowAutoRedirect.Value;
						if (this.AutomaticDecompression is not null) clientHandler.AutomaticDecompression = this.AutomaticDecompression.Value;
						return clientHandler;
					}
					case HttpClientHandler clientHandler:
					{
						if (this.AllowAutoRedirect is not null) clientHandler.AllowAutoRedirect = this.AllowAutoRedirect.Value;
						if (this.AutomaticDecompression is not null) clientHandler.AutomaticDecompression = this.AutomaticDecompression.Value;
						return clientHandler;
					}
					default:
					{
#if DEBUG
						//TODO: for delegating handlers, maybe we could try going up the chain of inner handlers until we find something? or should be wrap the handler (similar to how we handle cookies)
						if (System.Diagnostics.Debugger.IsAttached) System.Diagnostics.Debugger.Break();
#endif

						return handler;
					}
				}
			}

			return handler;
		}

		/// <summary>Update the specified handler to properly handle cookies, if they are required</summary>
		/// <remarks><para>If the top handler is <see cref="HttpClientHandler"/> it will be configured directly; otherwise, it will be wrapped with an instance of <see cref="CookieContainerMessageHandler"/> that will handle the <c>Cookie</c> and <c>Set-Cookie</c> headers automatically.</para></remarks>
		protected virtual HttpMessageHandler ConfigureCookies(HttpMessageHandler handler)
		{
			if (this.UseCookies == false)
			{
				if (this.Cookies is not null)
				{
					throw new InvalidOperationException("UseCookies = false conflicts with a non-null Cookies container: remove one of the two.");
				}
				switch (handler)
				{
					case BetterHttpClientHandler clientHandler:
					{
						clientHandler.UseCookies = false;
						return clientHandler;
					}
					case HttpClientHandler clientHandler:
					{
						clientHandler.UseCookies = false;
						return clientHandler;
					}
					default:
					{ // nothing to disable: this chain never had cookie handling added on top of it
						return handler;
					}
				}
			}

			var cookies = this.Cookies;
			if (cookies is null && this.UseCookies == true)
			{ // cookies requested with no container: mint one and keep it on the options, so the same
			  // client name keeps its cookie state across chain rebuilds and never shares it with
			  // another name on the pooled transport
				cookies = new CookieContainer();
				this.Cookies = cookies;
			}

			if (cookies is not null)
			{
				switch (handler)
				{
					case BetterHttpClientHandler clientHandler:
					{
						clientHandler.UseCookies = true;
						clientHandler.CookieContainer = cookies;

						return clientHandler;
					}
					case HttpClientHandler clientHandler:
					{
						clientHandler.UseCookies = true;
						clientHandler.CookieContainer = cookies;

						return clientHandler;
					}
					case CookieContainerMessageHandler:
					{
						throw new InvalidOperationException("Cannot wrap cookies twice on the same HTTP handler");
					}
					default:
					{
						return new CookieContainerMessageHandler(cookies, handler);
					}
				}
			}
			return handler;
		}

		protected virtual HttpMessageHandler ConfigureProxy(HttpMessageHandler handler)
		{
			if (this.UseProxy == false)
			{
				if (this.Proxy is not null)
				{
					throw new InvalidOperationException("UseProxy = false conflicts with a non-null Proxy: remove one of the two.");
				}
				switch (handler)
				{
					case BetterHttpClientHandler clientHandler:
					{
						clientHandler.UseProxy = false;
						return clientHandler;
					}
					case HttpClientHandler clientHandler:
					{
						clientHandler.UseProxy = false;
						return clientHandler;
					}
					default:
					{ // nothing to disable: this chain has no proxy handling of its own
						return handler;
					}
				}
			}

			if (this.UseProxy == true && this.Proxy is null)
			{ // proxy requested with none supplied: the system proxy applies
				switch (handler)
				{
					case BetterHttpClientHandler clientHandler:
					{
						clientHandler.UseProxy = true;
						break;
					}
					case HttpClientHandler clientHandler:
					{
						clientHandler.UseProxy = true;
						break;
					}
				}
			}

			if (this.Proxy is not null || this.DefaultProxyCredentials is not null)
			{
				switch (handler)
				{
					case BetterHttpClientHandler clientHandler:
					{
						if (this.Proxy is not null)
						{
							clientHandler.UseProxy = true;
							clientHandler.Proxy = this.Proxy;
						}

						if (this.DefaultProxyCredentials is not null)
						{
							clientHandler.DefaultProxyCredentials = this.DefaultProxyCredentials;
						}

						return handler;
					}
					case HttpClientHandler clientHandler:
					{
						if (this.Proxy is not null)
						{
							clientHandler.UseProxy = true;
							clientHandler.Proxy = this.Proxy;
						}

						if (this.DefaultProxyCredentials is not null)
						{
							clientHandler.DefaultProxyCredentials = this.DefaultProxyCredentials;
						}

						return handler;
					}
					default:
					{
						if (IsTestClient(handler))
						{ // this is in-memory, there will be no concept of proxy, so we can simply skip all of this
							return handler;
						}

#if DEBUG
						//TODO: for delegating handlers, maybe we could try going up the chain of inner handlers until we find something? or should be wrap the handler (similar to how we handle cookies)
						if (System.Diagnostics.Debugger.IsAttached) System.Diagnostics.Debugger.Break();
#endif

						return handler;
					}
				}
			}

			return handler;
		}

		protected virtual HttpMessageHandler ConfigureHttps(HttpMessageHandler handler)
		{
			if (this.ClientCertificates is not null
			 || this.ServerCertificateCustomValidationCallback is not null
			 || this.ClientCertificateOptions is not null
			 || this.CheckCertificateRevocationList is not null
			 || this.SslProtocols is not null)
			{
				switch (handler)
				{
					case BetterHttpClientHandler betterHandler:
					{
						if (this.ClientCertificates is not null) betterHandler.ClientCertificates.AddRange(this.ClientCertificates);
						if (this.ServerCertificateCustomValidationCallback is not null) betterHandler.ServerCertificateCustomValidationCallback = this.ServerCertificateCustomValidationCallback;
						if (this.ClientCertificateOptions is not  null) betterHandler.ClientCertificateOptions = this.ClientCertificateOptions.Value;
						if (this.CheckCertificateRevocationList is not  null) betterHandler.CheckCertificateRevocationList = this.CheckCertificateRevocationList.Value;
						if (this.SslProtocols is not  null) betterHandler.SslProtocols = this.SslProtocols.Value;

						return betterHandler;
					}
					case HttpClientHandler clientHandler:
					{
						if (this.ClientCertificates is not null) clientHandler.ClientCertificates.AddRange(this.ClientCertificates);
						if (this.ServerCertificateCustomValidationCallback is { } callback)
						{ // the BCL handler's callback still carries the (unused at TLS time) request argument: adapt
							clientHandler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) => callback(cert, chain, errors);
						}
						if (this.ClientCertificateOptions is not null) clientHandler.ClientCertificateOptions = this.ClientCertificateOptions.Value;
						if (this.CheckCertificateRevocationList is not null) clientHandler.CheckCertificateRevocationList = this.CheckCertificateRevocationList.Value;
						if (this.SslProtocols is not null) clientHandler.SslProtocols = this.SslProtocols.Value;

						return clientHandler;
					}
					default:
					{
						if (IsTestClient(handler))
						{ // this is in-memory, there will be no TLS negotiation, so we can simply skip all of this
							return handler;
						}

#if DEBUG
						// this is an unsupported handler type, and we don't really know how to configure TLS
						// => if this is a DelegatingHandler, maybe walk the chain of inner handlers to find a HttpClientHandler?
						if (System.Diagnostics.Debugger.IsAttached) System.Diagnostics.Debugger.Break();
#endif

						return handler;
					}
				}
			}

			return handler;
		}

		/// <summary>Applies the per-name socket-level knobs (TLS, client certs, cookies, proxy, redirects, decompression) to a name's transport handler.</summary>
		/// <param name="handler">Transport handler that will be configured (the socket-backed handler in production, or an in-memory test handler).</param>
		/// <returns>Configured handler. This could be a different instance that wraps the original handler (e.g. when cookies wrap a foreign handler type).</returns>
		/// <remarks>
		/// <para>This is the socket-configuration half of the pooled path: it deliberately does NOT apply the filters (they wrap ABOVE the transport, as pipeline handlers rebuilt with each rotation, exactly once) nor the per-request hooks. The two concerns used to run in a single pass, in the one-shot creation bridges that were retired.</para>
		/// <para>Credentials are applied in the pipeline-build step (<see cref="BuildTransportPipeline"/>), where the DI container needed to resolve them is available; because cookies are set as a <em>property</em> on the pooled <see cref="BetterHttpClientHandler"/> (they only wrap for foreign handler types), the credentials-then-cookies ordering stays safe on the production transport.</para>
		/// <para>The <see cref="BetterHttpClientHandler"/>-specific bits (the racing/heatmap connect callback and <see cref="BetterHttpDefaults.PooledConnectionLifetime"/>) are wired by the map's <see cref="INetworkMap.CreateTransportHandler"/>, not here.</para>
		/// </remarks>
		[MustUseReturnValue]
		public HttpMessageHandler ConfigureTransport(HttpMessageHandler handler)
		{
			Contract.NotNull(handler);

			handler = ConfigureHttps(handler);

			handler = ConfigureDefaults(handler);

			handler = ConfigureProxy(handler);

			handler = ConfigureCookies(handler);

			return handler;
		}

	}

}
