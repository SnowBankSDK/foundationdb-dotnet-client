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

namespace SnowBank.Testing.Framework.Tests
{
	using System.Net;
	using System.Net.Http;
	using System.Net.Security;
	using System.Security.Cryptography.X509Certificates;
	using Microsoft.AspNetCore.Builder;
	using Microsoft.AspNetCore.Http;
	using Microsoft.Extensions.Configuration;
	using Microsoft.Extensions.DependencyInjection;
	using Microsoft.Extensions.Hosting;
	using Microsoft.Extensions.Http;
	using Microsoft.Extensions.Options;
	using NUnit.Framework;
	using SnowBank.Networking;
	using SnowBank.Networking.Http;
	using SnowBank.Networking.PacketCapture;
	using SnowBank.Threading;

	/// <summary>Late-binding self-tests for the unified transport seam (<see cref="INetworkMap.CreateTransportHandler"/>):
	/// ONE long-lived client, built once over the virtual transport, must resolve its target PER-REQUEST against the live
	/// network - so a mid-test host stop/start reroutes the SAME client, and an unresolvable name fails per-request with the
	/// virtual network's historical DNS-failure shape. This is what makes near-singleton clients over pooled handlers correct
	/// (creation-time target binding would freeze the first outcome for the client's whole lifetime).</summary>
	[TestFixture]
	public class BetterHttpLifetimeFacts : DistributedTest
	{

		[Test]
		public async Task Test_Restart_Reroutes_A_Live_Client()
		{
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/ping", (HttpContext _) => "pong"));
				});
			}));
			var web = context.GetWebHost("WEB");

			// ONE transport handler + ONE client, held across the whole stop/start cycle. disposeHandler:false models the
			// long-lived transport whose lifetime the client does NOT own (the point of the seam: clients become cheap shells).
			var map = web.GetRequiredService<INetworkMap>();
			using var client = new HttpClient(map.CreateTransportHandler(new BetterHttpClientOptions()), disposeHandler: false);

			var uri = web.GetUri("/ping");
			Assert.That(await client.GetStringAsync(uri, this.Cancellation), Is.EqualTo("pong"), "healthy host answers");

			await web.StopHost(this.Cancellation);
			// the SAME client's next request must now fail: the target host is resolved per-request against the LIVE map, which
			// sees the node as down (a stopped node drops off the network -> simulated connect failure), not against a target
			// captured when the handler was built.
			await Assert.ThrowsAsync<HttpRequestException>(async () => await client.GetStringAsync(uri, this.Cancellation),
				"a stopped host must fail the SAME client's next request");

			await web.StartHost(this.Cancellation);
			Assert.That(await client.GetStringAsync(uri, this.Cancellation), Is.EqualTo("pong"), "restart must reroute the SAME client");
		}

		[Test]
		public async Task Test_Unknown_Host_Fails_Per_Request_With_Dns_Shape()
		{
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/ping", (HttpContext _) => "pong"));
				});
			}));
			var web = context.GetWebHost("WEB");
			var map = web.GetRequiredService<INetworkMap>();
			using var client = new HttpClient(map.CreateTransportHandler(new BetterHttpClientOptions()), disposeHandler: false);

			// same client: a resolvable host works ...
			Assert.That(await client.GetStringAsync(web.GetUri("/ping"), this.Cancellation), Is.EqualTo("pong"), "resolvable host answers");

			// ... and an intended DNS failure fails per-request with the virtual network's DNS-failure shape. The hard egress
			// defense turns an unregistered real name into a LOUD alarm, so the sanctioned way to get a quiet simulated DNS
			// failure is an explicit Cut(pattern, NameResolution) at the resolution layer.
			context.Topology.Cut("does-not-exist.acme.invalid", VirtualNetworkFault.NameResolution);
			var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
				await client.GetStringAsync(new Uri("https://does-not-exist.acme.invalid/ping"), this.Cancellation),
				"an intended DNS cut must fail the SAME client's request");

			// mirror the exact shape produced by VirtualHttpClientHandler.SimulateNameResolutionError: an HttpRequestException
			// wrapping a WebException whose status is NameResolutionFailure.
			Assert.That(ex!.InnerException, Is.InstanceOf<WebException>(), "a DNS failure must wrap a WebException");
			Assert.That(((WebException) ex.InnerException!).Status, Is.EqualTo(WebExceptionStatus.NameResolutionFailure),
				"an unresolvable name must surface as a name-resolution failure");
		}

		[Test]
		public async Task Test_Disposing_Clients_Does_Not_Kill_The_Pooled_Chain()
		{
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/ping", (HttpContext _) => "pong"));
				});
			}));
			var web = context.GetWebHost("WEB");
			// the test deliberately exercises the obsolete shell-factory surface.
#pragma warning disable CS0618
			var factory = web.GetRequiredService<IBetterHttpClientFactory>();
#pragma warning restore CS0618
			var uri = web.GetUri("/ping");

			// create, use, dispose N clients: every request must succeed - disposing a shell must never tear down the shared chain
			for (int i = 0; i < 5; i++)
			{
				using var client = factory.CreateClient(uri);
				var res = await client.SendAsync(client.CreateGetRequest(uri), async (ctx) =>
					await ctx.Response.Content.ReadAsStringAsync(this.Cancellation), this.Cancellation);
				Assert.That(res, Is.EqualTo("pong"), $"iteration {i}");
			}
		}

		[Test]
		public async Task Test_Pipeline_Handler_Is_Rebuilt_On_Rotation()
		{
			// A pooled handler chain is owned by the platform (Microsoft.Extensions.Http) and ROTATED once its HandlerLifetime
			// elapses: the NEXT request past the lifetime rebuilds the whole chain - including our pipeline handlers. That is the
			// point of moving sockets to the platform (the client no longer owns the connection pool's lifetime), so we guard it:
			// a counting DelegatingHandler on a dedicated name must be re-constructed across a rotation. We assert on a static
			// construction counter (>= 2), never on wall-clock precision.
			RotationProbeHandler.ResetConstructionCount();

			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/ping", (HttpContext _) => "pong"));
					host.ConfigureServices(builder =>
					{
						// a dedicated named policy whose pipeline includes the counting handler; 1s is M.E.Http's documented
						// minimum handler lifetime, so the chain rotates on the first request that arrives after it elapses.
						builder.Services.AddBetterHttpClient("rotation", options => options.WithDelegatingHandler<RotationProbeHandler>());
						builder.Services.AddHttpClient("rotation").SetHandlerLifetime(TimeSpan.FromSeconds(1));
					});
				});
			}));
			var web = context.GetWebHost("WEB");
			// the test deliberately exercises the obsolete shell-factory surface.
#pragma warning disable CS0618
			var factory = web.GetRequiredService<IBetterHttpClientFactory>();
#pragma warning restore CS0618
			var uri = web.GetUri("/ping");

			// build #1 of the "rotation" chain (constructs the probe handler once) and use it
			using (var client = factory.CreateClient(uri, "rotation"))
			{
				var res = await client.SendAsync(client.CreateGetRequest(uri), (ctx) => ctx.Response.Content.ReadAsStringAsync(this.Cancellation), this.Cancellation);
				Assert.That(res, Is.EqualTo("pong"), "the counting handler must pass the request through to the target");
			}
			Assert.That(RotationProbeHandler.ConstructionCount, Is.EqualTo(1), "the pipeline handler is built once for the first chain");

			// wait past the 1s handler lifetime so the platform expires the active chain ...
			await Task.Delay(TimeSpan.FromMilliseconds(1500), this.Cancellation);

			// ... the next client asks for a handler, so the platform rebuilds the chain and re-constructs the pipeline handler
			using (var client = factory.CreateClient(uri, "rotation"))
			{
				var res = await client.SendAsync(client.CreateGetRequest(uri), (ctx) => ctx.Response.Content.ReadAsStringAsync(this.Cancellation), this.Cancellation);
				Assert.That(res, Is.EqualTo("pong"), "the rebuilt chain must still reach the target");
			}
			Assert.That(RotationProbeHandler.ConstructionCount, Is.GreaterThanOrEqualTo(2), "rotating the pooled chain must rebuild the pipeline handler");
		}

		/// <summary>Pass-through <see cref="DelegatingHandler"/> that counts how many times it has been constructed, so a test can
		/// observe the platform rebuilding a name's pipeline when the pooled handler chain rotates.</summary>
		public sealed class RotationProbeHandler : DelegatingHandler
		{
			private static int ConstructionCounter;

			public RotationProbeHandler()
			{
				System.Threading.Interlocked.Increment(ref ConstructionCounter);
			}

			/// <summary>Number of times this handler has been constructed since the last <see cref="ResetConstructionCount"/>.</summary>
			public static int ConstructionCount => System.Threading.Volatile.Read(ref ConstructionCounter);

			/// <summary>Resets the construction counter (call at the start of a test).</summary>
			public static void ResetConstructionCount() => System.Threading.Interlocked.Exchange(ref ConstructionCounter, 0);
		}

		[Test]
		public void Test_Named_Clients_Default_To_Infinite_Handler_Lifetime()
		{
			// DNS staleness is already bounded by the transport itself (PooledConnectionLifetime on the SocketsHttpHandler,
			// set by NetworkMap.CreateTransportHandler): the platform's default 2-minute chain rotation stacked on top of it
			// paid pool cold-starts against every active origin and bought nothing. Wired names therefore default to an
			// INFINITE handler lifetime; a named policy that wants periodic chain rebuild opts back in with the stock M.E.Http API
			// (services.AddHttpClient(name).SetHandlerLifetime(...) AFTER the named policy registration - which is exactly what
			// Test_Pipeline_Handler_Is_Rebuilt_On_Rotation does, and why it stays green).
			var services = new ServiceCollection();
			services.AddBetterHttpClientDefaults();
			services.AddBetterHttpClient("custom");
			using var provider = services.BuildServiceProvider();

			var factoryOptions = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>();
			Assert.That(factoryOptions.Get(BetterHttpClientExtensions.DefaultClientName).HandlerLifetime, Is.EqualTo(Timeout.InfiniteTimeSpan),
				"the default client must not rotate its chain (the transport owns DNS freshness)");
			Assert.That(factoryOptions.Get("custom").HandlerLifetime, Is.EqualTo(Timeout.InfiniteTimeSpan),
				"a named client must not rotate its chain (the transport owns DNS freshness)");
		}

		[Test]
		public void Test_Plain_HttpClientFactory_Resolves_A_Policy_Client()
		{
			// The plain IHttpClientFactory used to throw for a policy client: a plain HttpClient over the
			// pooled chain had no BetterHttp runtime, so the client's filters, hooks and credentials silently never ran, and
			// the registration threw to prevent that silent skip. The request stages now live in the chain itself (the
			// BetterHttpPipelineHandler creates the per-request context when none is attached), so a plain factory client
			// carries the full policy and the guard is gone: every client behaves the same.
			var services = new ServiceCollection();
			services.AddSingleton<INetworkMap, NetworkMap>();
			services.AddBetterHttpClientDefaults();
			services.AddBetterHttpClient("signed");
			using var provider = services.BuildServiceProvider();

			var factory = provider.GetRequiredService<IHttpClientFactory>();
			Assert.That(() => factory.CreateClient("signed").Dispose(), Throws.Nothing,
				"a policy client must be resolvable through the plain factory (the request stages live in the chain now)");
			Assert.That(() => factory.CreateClient(BetterHttpClientExtensions.DefaultClientName).Dispose(), Throws.Nothing,
				"the default client is a regular named client, resolvable like any other name");
			Assert.That(() => factory.CreateClient("not-a-name").Dispose(), Throws.Nothing,
				"the plain factory keeps working normally for names that carry no per-name policy");

			// and the chain behind that name carries the request-stage handler
			var handlerFactory = provider.GetRequiredService<System.Net.Http.IHttpMessageHandlerFactory>();
			using var handler = handlerFactory.CreateHandler("signed");
			HttpMessageHandler? h = handler;
			bool found = false;
			while (h is not null)
			{
				if (h.GetType().Name == "BetterHttpPipelineHandler") { found = true; break; }
				h = (h as DelegatingHandler)?.InnerHandler;
			}
			Assert.That(found, Is.True, "the policy client's chain must carry the request-stage pipeline handler");
		}

		[Test]
		public void Test_Certificate_Callback_Maps_Onto_SslOptions_Without_Reflection()
		{
			// The server-certificate callback is a per-name transport policy applied to the shared SocketsHttpHandler. Its
			// shape deliberately has NO HttpRequestMessage argument: the callback validates a CONNECTION (SslStream knows no
			// request), which is what lets it map DIRECTLY onto SslOptions.RemoteCertificateValidationCallback - a
			// request-shaped signature cannot be honored there without reflecting over runtime internals.
			using var handler = new BetterHttpClientHandler(new NetworkMap());

			Func<X509Certificate2?, X509Chain?, SslPolicyErrors, bool> callback = static (_, _, _) => true;
			handler.ServerCertificateCustomValidationCallback = callback;
			Assert.That(handler.ServerCertificateCustomValidationCallback, Is.SameAs(callback), "the handler must report the assigned callback");
			Assert.That(handler.Sockets.SslOptions.RemoteCertificateValidationCallback, Is.Not.Null, "the callback must be mapped onto the socket transport's SslOptions");
			Assert.That(handler.Sockets.SslOptions.RemoteCertificateValidationCallback!.Invoke(this, null, null, SslPolicyErrors.RemoteCertificateChainErrors), Is.True,
				"the mapped callback must invoke the assigned validation logic");

			handler.ServerCertificateCustomValidationCallback = null;
			Assert.That(handler.Sockets.SslOptions.RemoteCertificateValidationCallback, Is.Null, "clearing the callback must clear the socket transport's SslOptions");
		}

		[Test]
		public async Task Test_Cancelling_A_Request_Closes_The_Socket_While_The_Server_Withholds_Its_Response()
		{
			// A real loopback server reads the request and never answers. Cancelling the request makes the HttpClient dispose its
			// connection stream, and that stream must close the socket: otherwise the pending read never completes and the
			// cancelled call never returns. An IP address goes through the single-endpoint connect path.
			using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var port = ((IPEndPoint) listener.LocalEndpoint).Port;

			var serverSawClose = Task.Run(async () =>
			{
				using var accepted = await listener.AcceptTcpClientAsync(this.Cancellation);
				var stream = accepted.GetStream();
				var buffer = new byte[4096];
				// read until the client closes the connection (0 bytes), without ever writing a response
				while (await stream.ReadAsync(buffer, this.Cancellation) > 0) { }
			}, this.Cancellation);

			using var handler = new NetworkMap().CreateTransportHandler(new BetterHttpClientOptions());
			using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

			using var cts = CancellationTokenSource.CreateLinkedTokenSource(this.Cancellation);
			cts.CancelAfter(TimeSpan.FromMilliseconds(250));
			var call = client.GetAsync(new Uri($"http://127.0.0.1:{port}/withheld"), cts.Token);

			var finished = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(10), this.Cancellation));
			Assert.That(finished, Is.SameAs(call), "the cancelled request must return while the server still withholds its response");
			Assert.That(async () => await call, Throws.InstanceOf<OperationCanceledException>(), "the request must end as cancelled");

			finished = await Task.WhenAny(serverSawClose, Task.Delay(TimeSpan.FromSeconds(10), this.Cancellation));
			Assert.That(finished, Is.SameAs(serverSawClose), "the server must see the client close the socket");
		}

		/// <summary>Network map where one host name resolves to a fixed list of addresses</summary>
		private sealed class FixedAddressesNetworkMap(string hostName, params IPAddress[] addresses) : NetworkMap
		{
			public override Task<IPHostEntry> DnsLookup(string hostNameOrAddress, System.Net.Sockets.AddressFamily? family, CancellationToken ct)
			{
				if (!string.Equals(hostNameOrAddress, hostName, StringComparison.OrdinalIgnoreCase)) return base.DnsLookup(hostNameOrAddress, family, ct);
				return Task.FromResult(new IPHostEntry { HostName = hostName, AddressList = addresses });
			}
		}

		/// <summary>Address where a TCP connection fails at once on this machine, without any network traffic</summary>
		private static readonly IPAddress UnreachableAddress = IPAddress.Broadcast;

		/// <summary>Checks that a connection to <see cref="UnreachableAddress"/> fails well before the delay after which the next address is tried (500 ms)</summary>
		private async Task AssumeUnreachableAddressFailsFast(int port)
		{
			using var probe = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
			var sw = System.Diagnostics.Stopwatch.StartNew();
			Exception? error = null;
			try
			{
				using var cts = CancellationTokenSource.CreateLinkedTokenSource(this.Cancellation);
				cts.CancelAfter(TimeSpan.FromSeconds(2));
				await probe.ConnectAsync(new IPEndPoint(UnreachableAddress, port), cts.Token);
			}
			catch (Exception e)
			{
				error = e;
			}
			sw.Stop();
			Log($"Connection to {UnreachableAddress}:{port} ended after {sw.Elapsed.TotalMilliseconds:N1} ms: {error?.GetType().Name ?? "connected"} {error?.Message}");
			Assume.That(error, Is.InstanceOf<System.Net.Sockets.SocketException>(), "This test needs an address where the connection fails");
			Assume.That(sw.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(250)), "This test needs an address where the connection fails at once");
		}

		/// <summary>Starts a loopback server that answers every request with "200 OK", and counts the connections</summary>
		private (int Port, Func<int> Accepted, Task Completion) StartLoopbackServer(System.Net.Sockets.TcpListener listener)
		{
			listener.Start();
			int accepted = 0;
			var completion = Task.Run(async () =>
			{
				while (true)
				{
					using var client = await listener.AcceptTcpClientAsync(this.Cancellation);
					Interlocked.Increment(ref accepted);
					var stream = client.GetStream();
					using var reader = new System.IO.StreamReader(stream, leaveOpen: true);
					// read the request line and the headers, up to the empty line
					while (!string.IsNullOrEmpty(await reader.ReadLineAsync(this.Cancellation))) { }
					await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray(), this.Cancellation);
				}
			}, this.Cancellation);
			return (((IPEndPoint) listener.LocalEndpoint).Port, () => Volatile.Read(ref accepted), completion);
		}

		[Test]
		public async Task Test_Connects_To_The_Second_Address_When_The_First_Address_Fails_At_Once()
		{
			// A host name resolves to two addresses. The connection to the first address fails at once, and a real loopback
			// server listens on the second address. The request must use the second address.
			using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
			var server = StartLoopbackServer(listener);
			await AssumeUnreachableAddressFailsFast(server.Port);

			var map = new FixedAddressesNetworkMap("two-addresses.test", UnreachableAddress, IPAddress.Loopback);
			using var handler = map.CreateTransportHandler(new BetterHttpClientOptions() { UseProxy = false });
			using var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };

			using var response = await client.GetAsync(new Uri($"http://two-addresses.test:{server.Port}/hello"), this.Cancellation);
			Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
			Assert.That(await response.Content.ReadAsStringAsync(this.Cancellation), Is.EqualTo("OK"));
			Assert.That(server.Accepted(), Is.EqualTo(1), "the server must see one connection");

			// the failure of the first address is recorded, the second address is recorded as healthy
			Assert.That(map.GetEndpointQuality(new IPEndPoint(UnreachableAddress, server.Port))?.LastError, Is.Not.Null, "the failed address must keep its error");
			Assert.That(map.GetEndpointQuality(new IPEndPoint(IPAddress.Loopback, server.Port))?.LastError, Is.Null, "the second address must have no error");
		}

		[Test]
		public async Task Test_Fails_With_The_First_Error_When_Every_Address_Fails()
		{
			// reserve a port, then close the listener: nothing answers on the loopback address
			int port;
			using (var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
			{
				listener.Start();
				port = ((IPEndPoint) listener.LocalEndpoint).Port;
			}
			await AssumeUnreachableAddressFailsFast(port);

			var map = new FixedAddressesNetworkMap("two-addresses.test", UnreachableAddress, IPAddress.Loopback);
			using var handler = map.CreateTransportHandler(new BetterHttpClientOptions() { UseProxy = false });
			using var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };

			Assert.That(
				async () => await client.GetAsync(new Uri($"http://two-addresses.test:{port}/hello"), this.Cancellation),
				Throws.InstanceOf<HttpRequestException>().With.InnerException.InstanceOf<System.Net.Sockets.SocketException>()
			);
		}

		[Test]
		public async Task Test_Remap_Reroutes_A_Live_Client_To_A_Different_Node()
		{
			// two distinct backends behind one public VIP; the origin (CLIENT) only lends its map for resolution.
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("CLIENT", host => host.ConfigureApplication(_ => { }));
				lan.WithMinimalWebHost("NODE_A", host => host.ConfigureApplication(app => app.MapGet("/whoami", (HttpContext _) => "NODE_A")));
				lan.WithMinimalWebHost("NODE_B", host => host.ConfigureApplication(app => app.MapGet("/whoami", (HttpContext _) => "NODE_B")));
			}));

			// The client resolves through CLIENT's map; the topology (its hosts AND the mutable VIP alias) is shared by every
			// host on the network. SetAlias lives on the concrete VirtualNetworkTopology - the mutable-VIP / reverse-proxy seam.
			var map = (VirtualNetworkMap) context.GetWebHost("CLIENT").GetRequiredService<INetworkMap>();
			map.Topology.SetAlias("cluster.lan.simulated", "NODE_A");

			using var client = new HttpClient(map.CreateTransportHandler(new BetterHttpClientOptions()), disposeHandler: false);
			var vip = new Uri("https://cluster.lan.simulated/whoami");
			Assert.That(await client.GetStringAsync(vip, this.Cancellation), Is.EqualTo("NODE_A"), "the VIP initially resolves to NODE_A");

			// re-point the VIP to NODE_B: because the transport resolves the target PER-REQUEST against the live topology, the
			// SAME client's next request lands on NODE_B - no client re-creation (a reconnecting peer meeting a different backend
			// behind the same public name).
			map.Topology.SetAlias("cluster.lan.simulated", "NODE_B");
			Assert.That(await client.GetStringAsync(vip, this.Cancellation), Is.EqualTo("NODE_B"), "re-pointing the VIP reroutes the SAME client");
		}

		[Test]
		public async Task Test_Per_Call_Protocol_Configure_Rejects_Transport_Policy()
		{
			// The contract: per-call configure = protocol/client behavior only; transport policy (TLS, proxy, cookies, filters,
			// pipeline handlers) = the named policy, registered at startup. A per-call TLS callback or filter CANNOT reach
			// the shared pooled transport, and silently ignoring it would be a silent security/behavior break: it must
			// throw, naming the offending member.
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/ping", (HttpContext _) => "pong"));
				});
			}));
			var web = context.GetWebHost("WEB");
			var factory = web.GetRequiredService<RestHttpProtocolFactory>();
			var uri = web.GetUri("/ping");

			Assert.That(() => factory.CreateClient(uri, o => o.AcceptSelfSignedServerCertificates()),
				Throws.InvalidOperationException.With.Message.Contains(nameof(BetterHttpClientOptions.ServerCertificateCustomValidationCallback)),
				"a per-call TLS relaxation must throw (it would silently not reach the transport)");
			// the test deliberately exercises the obsolete Filters surface (still the transport-tier policy at this call).
#pragma warning disable CS0618
			Assert.That(() => factory.CreateClient(uri, o => o.Filters.Add(new NoopFilter())),
				Throws.InvalidOperationException.With.Message.Contains(nameof(BetterHttpClientOptions.Filters)),
				"a per-call filter must throw (the pooled pipeline is built from the client options)");
#pragma warning restore CS0618
			Assert.That(() => factory.CreateClient(uri, o => o.Proxy = new WebProxy("http://proxy.lan.simulated:8080")),
				Throws.InvalidOperationException.With.Message.Contains(nameof(BetterHttpClientOptions.Proxy)),
				"a per-call proxy must throw (socket knobs are per-name transport policy)");
			Assert.That(() => factory.CreateClient(uri, o => o.UseProxy = false),
				Throws.InvalidOperationException.With.Message.Contains(nameof(BetterHttpClientOptions.UseProxy)),
				"a per-call UseProxy must throw (socket knobs are per-name transport policy)");
			Assert.That(() => factory.CreateClient(uri, o => o.UseCookies = true),
				Throws.InvalidOperationException.With.Message.Contains(nameof(BetterHttpClientOptions.UseCookies)),
				"a per-call UseCookies must throw (socket knobs are per-name transport policy)");
			Assert.That(() => factory.CreateClient(uri, o => o.Credentials = new WrappedCredentials(new NetworkCredential("user", "password"))),
				Throws.InvalidOperationException.With.Message.Contains(nameof(BetterHttpClientOptions.Credentials)),
				"per-call TRANSPORT-COUPLED credentials must throw (their handler-configure half cannot run on the pooled chain)");
		}

		[Test]
		public async Task Test_Per_Call_Protocol_Configure_Blesses_Client_Level_Behavior()
		{
			// The blessed half of the same contract: per-connection default headers (the real-world load-bearing per-call
			// usage - e.g. auth headers on a transient protocol client) apply to the SHELL and must reach the server.
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/echo-auth", (HttpContext ctx) => ctx.Request.Headers["X-Acme-Auth"].ToString()));
				});
			}));
			var web = context.GetWebHost("WEB");
			var factory = web.GetRequiredService<RestHttpProtocolFactory>();
			var uri = web.GetUri("/echo-auth");

			using var protocol = factory.CreateClient(uri, o => o.DefaultRequestHeaders.Add("X-Acme-Auth", "token-42"));
			Assert.That(await protocol.GetTextAsync(uri, this.Cancellation), Is.EqualTo("token-42"),
				"per-call default headers are client-level behavior and must reach the server");
		}

		[Test]
		public async Task Test_Per_Call_Protocol_Configure_Carries_Per_Request_Credentials()
		{
			// The other blessed half: a per-request-only credential (a message signer stamping a different identity per
			// client) is client-level behavior, admitted by EnsureOnlyProtocolBehavior, and must run for the protocol's
			// requests. A blessed setting that silently does not run is the exact failure mode the guard exists to prevent.
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/echo-stamp", (HttpContext ctx) => ctx.Request.Headers["X-Stamped"].ToString()));
				});
			}));
			var web = context.GetWebHost("WEB");
			var factory = web.GetRequiredService<RestHttpProtocolFactory>();
			var uri = web.GetUri("/echo-stamp");

			using var protocol = factory.CreateClient(uri, o => o.Credentials = new HeaderStampCredentials());
			Assert.That(await protocol.GetTextAsync(uri, this.Cancellation), Is.EqualTo("stamped"),
				"a per-call per-request-only credential must be invoked for the protocol client's requests");
		}

		[Test]
		public async Task Test_Per_Call_Protocol_Configure_Carries_Timeout()
		{
			// Timeout is client tier (absent from the guard's offender list), so a per-call Timeout must be enforced for
			// the protocol client's requests, in-chain, against the host's TimeProvider (fake-time testable).
			var fake = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
			this.Clock = new NodaTimeProvider(fake);

			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/never", async (HttpContext ctx) =>
					{
						// never completes on its own; the caller giving up (via the timeout) aborts the connection
						var tcs = new TaskCompletionSource();
						await using var registration = ctx.RequestAborted.Register(() => tcs.TrySetResult());
						await tcs.Task;
					}));
				});
			}));
			var web = context.GetWebHost("WEB");
			var factory = web.GetRequiredService<RestHttpProtocolFactory>();
			var uri = web.GetUri("/never");

			using var protocol = factory.CreateClient(uri, o => o.Timeout = TimeSpan.FromSeconds(30));
			var task = protocol.GetTextAsync(uri, this.Cancellation);

			await AdvanceAndPump(fake, TimeSpan.FromSeconds(31));

			// bounded wait on the REAL clock, so a dropped per-call Timeout fails the test instead of hanging it
			var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5), this.Cancellation));
			Assert.That(winner, Is.SameAs(task), "the per-call Timeout must fire once fake time advances past it");

			var ex = await Assert.ThrowsAsync<TaskCanceledException>(async () => await task);
			Assert.That(ex!.InnerException, Is.InstanceOf<TimeoutException>(),
				"a per-call Timeout must surface as a TaskCanceledException wrapping a TimeoutException, the same shape as a real HttpClient.Timeout");
		}

		[Test]
		public async Task Test_Factory_Shell_Options_Apply_To_The_Shell_Only()
		{
			// The factory's per-call surface is the SHELL tier: default headers (and hooks/request options) for THIS client,
			// over the shared pooled chain. A sibling client of the same name must not see them.
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/echo-tag", (HttpContext ctx) => ctx.Request.Headers["X-Tag"].ToString()));
				});
			}));
			var web = context.GetWebHost("WEB");
			// the test deliberately exercises the obsolete shell-factory surface.
#pragma warning disable CS0618
			var factory = web.GetRequiredService<IBetterHttpClientFactory>();
			var uri = web.GetUri("/echo-tag");

			var shell = new BetterHttpShellOptions();
			shell.DefaultRequestHeaders.Add("X-Tag", "42");
			using (var tagged = factory.CreateClient(uri, shell))
			{
				var res = await tagged.SendAsync(tagged.CreateGetRequest(uri), (ctx) => ctx.Response.Content.ReadAsStringAsync(this.Cancellation), this.Cancellation);
				Assert.That(res, Is.EqualTo("42"), "the shell options' default headers must be sent on this client's requests");
			}
			using (var plain = factory.CreateClient(uri))
			{
				var res = await plain.SendAsync(plain.CreateGetRequest(uri), (ctx) => ctx.Response.Content.ReadAsStringAsync(this.Cancellation), this.Cancellation);
				Assert.That(res, Is.Empty, "a sibling client of the same name must not inherit another shell's headers");
			}
#pragma warning restore CS0618
		}

		/// <summary>No-op filter used to prove that per-call filter registration is rejected</summary>
		// the test deliberately exercises the obsolete filter surface.
#pragma warning disable CS0618
		private sealed class NoopFilter : IBetterHttpFilter
		{
			public string Name => "noop";
		}
#pragma warning restore CS0618

		[Test]
		public async Task Test_Per_Request_Only_Credentials_Are_Shell_Tier()
		{
			// Credentials have two halves: a handler-configure half (transport tier, name-only) and a per-request half
			// (OnBeforeRequest - e.g. a message signer stamping auth onto each request). A credential that declares itself
			// per-request only (IsPerRequestOnly) is CLIENT behavior - the "different identity per transient client" pattern -
			// and must work on the shell; a transport-coupled one (e.g. NTLM via WrappedCredentials) must be rejected with an exception.
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/echo-stamp", (HttpContext ctx) => ctx.Request.Headers["X-Stamped"].ToString()));
				});
			}));
			var web = context.GetWebHost("WEB");
			// the test deliberately exercises the obsolete shell-factory surface.
#pragma warning disable CS0618
			var factory = web.GetRequiredService<IBetterHttpClientFactory>();
			var uri = web.GetUri("/echo-stamp");

			// the per-request half of a shell credential must run for this client's requests
			using (var client = factory.CreateClient(uri, new BetterHttpShellOptions() { Credentials = new HeaderStampCredentials() }))
			{
				var res = await client.SendAsync(client.CreateGetRequest(uri), (ctx) => ctx.Response.Content.ReadAsStringAsync(this.Cancellation), this.Cancellation);
				Assert.That(res, Is.EqualTo("stamped"), "a per-request-only shell credential must be invoked for this client's requests");
			}

			// a transport-coupled credential cannot work per-shell: its configure half will never see the pooled chain
			Assert.That(() => factory.CreateClient(uri, new BetterHttpShellOptions() { Credentials = new WrappedCredentials(new NetworkCredential("user", "password")) }),
				Throws.InvalidOperationException.With.Message.Contains(nameof(WrappedCredentials)),
				"transport-coupled credentials on the shell must throw, not silently skip their configure half");
#pragma warning restore CS0618
		}

		/// <summary>Per-request-only credential that stamps a header on each request (a stand-in for a message signer)</summary>
		private sealed class HeaderStampCredentials : IBetterCredentials
		{
			public bool IsPerRequestOnly => true;

			HttpMessageHandler IBetterCredentials.Configure(HttpMessageHandler handler, BetterHttpClientOptions options, IServiceProvider services) => handler;

			ValueTask IBetterCredentials.OnBeforeRequest(BetterHttpClientContext context)
			{
				context.Request!.Headers.Add("X-Stamped", "stamped");
				return default;
			}
		}

		[Test]
		public async Task Test_Bare_Handler_From_Factory_Is_Captured()
		{
			// A bare handler straight from the pooled factory carries the FULL pipeline, packet
			// capture included. A plain HttpClient over IHttpMessageHandlerFactory.CreateHandler(default client name) - the shape a
			// gRPC/SignalR consumer uses - never goes through the BetterHttpClient send extension, yet its traffic must
			// still land in the journal. This is the pinned regression for the historical half-applied-hooks dark spot, where
			// capture only fired for requests that went through the send extension.
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/ping", (HttpContext _) => "pong"));
				});
			}));
			var web = context.GetWebHost("WEB");

			// a bare handler from the factory, wrapped in a PLAIN HttpClient (no BetterHttpClient, no send extension).
			var handlerFactory = web.GetRequiredService<IHttpMessageHandlerFactory>();
			using var client = new HttpClient(handlerFactory.CreateHandler(BetterHttpClientExtensions.DefaultClientName), disposeHandler: false);

			var uri = web.GetUri("/ping");
			Assert.That(await client.GetStringAsync(uri, this.Cancellation), Is.EqualTo("pong"), "the bare handler must still reach the target");

			// the manager emits through an async channel: poll briefly until the packet lands (like WebBrowserBaseFacts).
			List<CapturedPacket> packets = [ ];
			for (int i = 0; i < 40 && packets.Count == 0; i++)
			{
				packets = context.GetNetworkPackets(p => p.Metadata.Uri != null && p.Metadata.Uri.Contains("/ping", StringComparison.Ordinal));
				if (packets.Count == 0) await Task.Delay(25, this.Cancellation);
			}

			Assert.That(packets, Is.Not.Empty, "a bare handler obtained from IHttpMessageHandlerFactory must go through the full pipeline and be captured");
			Assert.That(packets[0].Metadata.Uri, Does.Contain(uri.Host), "the captured packet must record the request host");
			Assert.That(packets[0].Metadata.Uri, Does.Contain("/ping"), "the captured packet must record the request path");
		}

		[Test]
		public async Task Test_Streaming_Response_Is_Captured_At_Headers_Without_Tearing_The_Stream()
		{
			// A long-lived streaming response (here a Server-Sent Events feed; a gRPC duplex body behaves the same way) must
			// flow through the CAPTURED pooled chain without being torn. Its body stays open for the connection's whole life, so the
			// capture layer must record the packet at headers (metadata only) and pass the live body through completely
			// untouched. Mirroring such a body would never emit a packet (the body never ends), grow without bound, and couple
			// the capture wrapper's disposal to the transport's live stream - which is exactly what tears real duplex streams.
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("WEB", host =>
				{
					host.ConfigureApplication(app => app.MapGet("/events", async (HttpContext ctx) =>
					{
						// an SSE feed: emit an event, flush, repeat, until the client goes away
						ctx.Response.Headers.ContentType = "text/event-stream";
						var stop = ctx.RequestAborted;
						try
						{
							for (int n = 0; !stop.IsCancellationRequested; n++)
							{
								await ctx.Response.WriteAsync($"data: event-{n}\n\n", stop);
								await ctx.Response.Body.FlushAsync(stop);
								await Task.Delay(20, stop);
							}
						}
						catch (OperationCanceledException) { /* client disconnected: the normal end of an SSE feed */ }
					}));
				});
			}));
			var web = context.GetWebHost("WEB");

			// consume the feed through a CAPTURED pooled handler (the shape a gRPC/SignalR sink uses), headers-first so the body
			// streams live instead of being buffered.
			var handlerFactory = web.GetRequiredService<IHttpMessageHandlerFactory>();
			using var client = new HttpClient(handlerFactory.CreateHandler(BetterHttpClientExtensions.DefaultClientName), disposeHandler: false);

			var uri = web.GetUri("/events");
			using var consumer = CancellationTokenSource.CreateLinkedTokenSource(this.Cancellation);
			consumer.CancelAfter(TimeSpan.FromSeconds(30)); // hard cap so a buffering transport fails fast instead of hanging

			var events = new List<string>();
			using (var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, consumer.Token))
			{
				Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the streaming endpoint must answer");
				Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("text/event-stream"), "the response must be an SSE feed");

				// (a) several events must be read LIVE - a torn/disposed body would throw here instead of yielding events.
				using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(consumer.Token));
				while (events.Count < 3)
				{
					var line = await reader.ReadLineAsync(consumer.Token);
					if (line is null) break; // the stream ended (would mean it was torn); the assert below then fails
					if (line.StartsWith("data: ", StringComparison.Ordinal)) events.Add(line);
				}
				Assert.That(events, Has.Count.EqualTo(3), "several live events must be read without the stream being torn");
				Assert.That(events[0], Is.EqualTo("data: event-0"), "the first live event must arrive intact");

				// (b) the packet must ALREADY be captured while the feed is still open - proving it was emitted at headers, not
				// on the (never-arriving) close of the stream. The manager emits via an async channel, so poll briefly.
				List<CapturedPacket> packets = [ ];
				for (int i = 0; i < 40 && packets.Count == 0; i++)
				{
					packets = context.GetNetworkPackets(p => p.Metadata.Uri != null && p.Metadata.Uri.Contains("/events", StringComparison.Ordinal));
					if (packets.Count == 0) await Task.Delay(25, this.Cancellation);
				}
				Assert.That(packets, Is.Not.Empty, "a streaming response must be captured at headers, while it is still open");
				Assert.That(packets[0].Metadata.Response.Status, Is.EqualTo(200), "the response status must be captured at headers");
				Assert.That(packets[0].Metadata.Response.Streaming, Is.True, "the streaming body must be flagged as streaming, not mirrored");
				Assert.That(packets[0].Metadata.Response.HasBody, Is.False, "the streaming body must NOT be captured");
			}

			// (c)/(d) reading through the untouched body never raised ObjectDisposedException, and disposing the response above
			// closed the feed cleanly (the server's RequestAborted fired). Cancel any residual just to be tidy.
			consumer.Cancel();
		}

		[Test]
		public void Test_Replaced_Primary_Handler_Is_Disposed()
		{
			// The primary handler of a factory client is always the map's transport. A handler set with
			// ConfigurePrimaryHttpMessageHandler is replaced, and nothing else references it, so it must be disposed.
			var replaced = new TrackingHandler();
			var services = new ServiceCollection();
			services.AddSingleton<INetworkMap, NetworkMap>();
			services.AddBetterHttpClientDefaults();
			services.AddBetterHttpClient("custom");
			services.AddHttpClient("custom").ConfigurePrimaryHttpMessageHandler(() => replaced);
			using var provider = services.BuildServiceProvider();

			using var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler("custom");
			Assert.That(replaced.Disposed, Is.True, "the handler replaced by the map transport must be disposed");
		}

		[Test]
		public async Task Test_Disabled_Packet_Capture_Does_Not_Capture_Outbound_Requests()
		{
			Assert.That(await CountCapturedOutboundRequests(enabled: true), Is.EqualTo(1), "an enabled capture records the request");
			Assert.That(await CountCapturedOutboundRequests(enabled: false), Is.Zero, "a disabled capture must not record the request");
		}

		private async Task<int> CountCapturedOutboundRequests(bool enabled)
		{
			var sink = new InMemoryPacketCaptureSink();
			var services = new ServiceCollection();
			services.AddLogging();
			services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
			services.AddSingleton<NodaTime.IClock>(NodaTime.SystemClock.Instance);
			services.AddPacketCapture((options, _) =>
			{
				options.Enabled = enabled;
				options.Sinks.Add(sink);
			});
			await using var provider = services.BuildServiceProvider();

			var manager = provider.GetRequiredService<PacketCaptureManager>();
			manager.Start();

			var capture = provider.GetRequiredKeyedService<DelegatingHandler>(BetterHttpClientExtensions.CaptureHandlerServiceKey);
			capture.InnerHandler = new TrackingHandler();
			using var invoker = new HttpMessageInvoker(capture);
			using (var response = await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://capture.lan.simulated/ping"), this.Cancellation))
			{ // the packet is emitted when the response content is disposed
				Assert.That(await response.Content.ReadAsStringAsync(this.Cancellation), Is.EqualTo("pong"));
			}

			await manager.DrainAsync(this.Cancellation);
			return sink.Count;
		}

		[Test]
		public async Task Test_Generic_Host_Starts_Packet_Capture()
		{
			// A generic host has no ASP.NET Core pipeline, so UsePacketCapture never runs: the capture must still start
			// with the host, or captured packets queue in memory and never reach a sink.
			var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
			builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["PacketCapture:Enabled"] = "true" });
			builder.Services.AddSingleton<NodaTime.IClock>(NodaTime.SystemClock.Instance);
			builder.Services.AddPacketCapture();
			using var host = builder.Build();

			var manager = host.Services.GetRequiredService<PacketCaptureManager>();
			Assert.That(manager.IsRunning, Is.False, "nothing starts the capture before the host starts");

			await host.StartAsync(this.Cancellation);
			Assert.That(manager.IsRunning, Is.True, "the capture must start with the host");
			manager.Start(); // a second start (UsePacketCapture, a test host) has no effect

			await host.StopAsync(this.Cancellation);
			await manager.DrainAsync(this.Cancellation);
		}

		[Test]
		public async Task Test_Drain_Waits_For_The_Last_Packets_When_The_Capture_Is_Stopping()
		{
			// PrepareShutdown completes the queue while the sinks still process the last packets: a drain must wait for
			// these packets, although no signal can enter the queue any more.
			var sink = new GatedSink();
			await using var provider = CreateCaptureServices(sink);
			var manager = provider.GetRequiredService<PacketCaptureManager>();
			manager.Start();

			await SendThroughCapture(provider, new StringContent("pong"));
			await sink.Entered.Task.WaitAsync(this.Cancellation);

			manager.PrepareShutdown();
			var drain = manager.DrainAsync(this.Cancellation);
			Assert.That(drain.IsCompleted, Is.False, "the sink still holds the last packet");

			sink.Release.SetResult();
			await drain.WaitAsync(this.Cancellation);
			Assert.That(sink.Count, Is.EqualTo(1), "the last packet must reach the sink before the drain completes");
			Assert.That(async () => await manager.DrainAsync(this.Cancellation), Throws.Nothing, "nothing remains to drain");
		}

		[Test]
		public async Task Test_Requests_Still_Succeed_When_The_Capture_Is_Stopping()
		{
			// A host that stops completes the queue of the capture before its last outbound requests end. These requests
			// are not captured, and the caller must see their own outcome.
			var sink = new GatedSink();
			sink.Release.SetResult();
			await using var provider = CreateCaptureServices(sink);
			var manager = provider.GetRequiredService<PacketCaptureManager>();
			manager.Start();
			manager.PrepareShutdown();

			// a streaming response is emitted at headers, from inside the send
			Assert.That(await SendThroughCapture(provider, new StringContent("data: pong", mediaType: new("text/event-stream"))), Is.EqualTo("data: pong"));

			// a failed request is emitted before its error reaches the caller
			Assert.That(async () => await SendThroughCapture(provider, null), Throws.InstanceOf<HttpRequestException>());

			await manager.DrainAsync(this.Cancellation);
			Assert.That(sink.Count, Is.Zero, "a capture that stops records nothing more");
		}

		private static ServiceProvider CreateCaptureServices(IPacketCaptureSink sink)
		{
			var services = new ServiceCollection();
			services.AddLogging();
			services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
			services.AddSingleton<NodaTime.IClock>(NodaTime.SystemClock.Instance);
			services.AddPacketCapture((options, _) =>
			{
				options.Enabled = true;
				options.Sinks.Add(sink);
			});
			return services.BuildServiceProvider();
		}

		/// <summary>Sends one request through the capture handler, and returns the body of the response</summary>
		/// <param name="content">Content of the response, or <c>null</c> for a request that fails</param>
		private async Task<string> SendThroughCapture(IServiceProvider provider, HttpContent? content)
		{
			var capture = provider.GetRequiredKeyedService<DelegatingHandler>(BetterHttpClientExtensions.CaptureHandlerServiceKey);
			capture.InnerHandler = new CannedHandler(content);
			using var invoker = new HttpMessageInvoker(capture);
			using var response = await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://capture.lan.simulated/ping"), this.Cancellation);
			return await response.Content.ReadAsStringAsync(this.Cancellation);
		}

		private sealed class CannedHandler(HttpContent? content) : HttpMessageHandler
		{
			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
				=> content is not null
					? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = content })
					: Task.FromException<HttpResponseMessage>(new HttpRequestException("unreachable"));
		}

		/// <summary>Sink that holds each batch until the test releases it</summary>
		private sealed class GatedSink : IPacketCaptureSink
		{
			public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

			public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

			public int Count;

			public string Name => "gated";

			public async ValueTask Emit(ReadOnlyMemory<CapturedPacket> packets, CancellationToken cancellationToken)
			{
				this.Entered.TrySetResult();
				await this.Release.Task.WaitAsync(cancellationToken);
				Interlocked.Add(ref this.Count, packets.Length);
			}
		}

		private sealed class TrackingHandler : HttpMessageHandler
		{
			public bool Disposed { get; private set; }

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
				=> Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent("pong") });

			protected override void Dispose(bool disposing)
			{
				this.Disposed = true;
				base.Dispose(disposing);
			}
		}

	}

}
