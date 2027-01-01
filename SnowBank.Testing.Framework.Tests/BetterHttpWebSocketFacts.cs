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
	using System.Net.Sockets;
	using System.Net.WebSockets;
	using System.Security.Cryptography;
	using System.Security.Cryptography.X509Certificates;
	using System.Text;
	using Microsoft.AspNetCore.Builder;
	using Microsoft.AspNetCore.Hosting;
	using Microsoft.AspNetCore.Http;
	using Microsoft.Extensions.DependencyInjection;
	using NUnit.Framework;
	using SnowBank.Networking;
	using SnowBank.Networking.Http;
	using SnowBank.Testing;

	/// <summary>Tests the WebSocket connections opened by a named client, against a real server on the loopback interface</summary>
	[TestFixture]
	public class BetterHttpWebSocketFacts : SimpleTest
	{

		/// <summary>Records the URI of each request, and adds a header to it</summary>
		private sealed class SpyHandler(HttpMessageHandler inner, List<string> seen) : DelegatingHandler(inner)
		{

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				lock (seen) seen.Add($"{request.Method} {request.RequestUri}");
				request.Headers.Add("X-Spy", "seen");
				return base.SendAsync(request, cancellationToken);
			}

		}

		private sealed class SpyCredentials(string user) : IBetterCredentials
		{

			public List<string> Seen { get; } = [ ];

			public bool IsPerRequestOnly => true;

			public HttpMessageHandler Configure(HttpMessageHandler handler, BetterHttpClientOptions options, IServiceProvider services) => handler;

			public ValueTask OnBeforeRequest(BetterHttpClientContext context)
			{
				lock (this.Seen) this.Seen.Add(context.Request.RequestUri!.ToString());
				context.Request.Headers.TryAddWithoutValidation("X-User", user);
				return default;
			}

		}

		private static X509Certificate2 CreateServerCertificate()
		{
			using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
			var names = new SubjectAlternativeNameBuilder();
			names.AddDnsName("localhost");
			request.CertificateExtensions.Add(names.Build());
			using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
			// Windows only serves TLS with a private key that was imported
#pragma warning disable SYSLIB0057
			return new X509Certificate2(certificate.Export(X509ContentType.Pfx));
#pragma warning restore SYSLIB0057
		}

		/// <summary>Starts a server that sends a description of the handshake, then closes the connection</summary>
		private async Task<(WebApplication App, int Port)> StartServer(X509Certificate2? certificate = null)
		{
			var builder = WebApplication.CreateSlimBuilder();
			if (certificate is not null) builder.WebHost.UseKestrelHttpsConfiguration();
			builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => { if (certificate is not null) listen.UseHttps(certificate); }));
			var app = builder.Build();
			app.UseWebSockets();
			app.Map("/refused", () => Results.StatusCode(403));
			app.Map("/{**path}", async (HttpContext ctx) =>
			{
				using var socket = await ctx.WebSockets.AcceptWebSocketAsync(ctx.WebSockets.WebSocketRequestedProtocols.FirstOrDefault());
				var text = $"{ctx.Request.Scheme} {ctx.Request.Path}{ctx.Request.QueryString} spy={ctx.Request.Headers["X-Spy"]} user={ctx.Request.Headers["X-User"]} default={ctx.Request.Headers["X-Default"]} custom={ctx.Request.Headers["X-Custom"]}";
				await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ctx.RequestAborted);
				await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, ctx.RequestAborted);
			});
			await app.StartAsync(this.Cancellation);
			return (app, new Uri(app.Urls.First()).Port);
		}

		private static ServiceProvider CreateServices(Action<BetterHttpClientOptions>? configure = null)
		{
			var services = new ServiceCollection();
			services.AddLogging();
			services.AddSingleton<NodaTime.IClock>(NodaTime.SystemClock.Instance);
			services.AddSingleton<INetworkMap, NetworkMap>();
			services.AddBetterHttpClient("site", options => configure?.Invoke(options));
			return services.BuildServiceProvider();
		}

		private async Task<string> ReadText(WebSocket socket)
		{
			var buffer = new byte[4096];
			var result = await socket.ReceiveAsync(buffer, this.Cancellation);
			Assert.That(result.EndOfMessage, Is.True);
			return Encoding.UTF8.GetString(buffer, 0, result.Count);
		}

		[Test]
		public async Task Test_The_Policy_Of_The_Client_Applies_To_The_Handshake()
		{
			using var certificate = CreateServerCertificate();
			var (app, port) = await StartServer(certificate);
			await using var _ = app;
			var seen = new List<string>();
			var credentials = new SpyCredentials("alice");
			await using var services = CreateServices(options =>
			{
				options.TrustServerCertificates(certificate);
				options.Handlers.Add((inner, _, _) => new SpyHandler(inner, seen));
				options.Credentials = credentials;
			});

			using var client = services.CreateBetterHttpClient(new Uri($"https://localhost:{port}/"), name: "site");
			client.DefaultRequestHeaders.Add("X-Default", "yes");

			using var socket = await client.ConnectWebSocketAsync(
				new Uri("feed?id=42", UriKind.Relative),
				options =>
				{
					options.AddSubProtocol("v2");
					options.SetRequestHeader("X-Custom", "abc");
				},
				this.Cancellation);

			Assert.That(socket.State, Is.EqualTo(WebSocketState.Open));
			Assert.That(socket.SubProtocol, Is.EqualTo("v2"));
			Assert.That(await ReadText(socket), Is.EqualTo("https /feed?id=42 spy=seen user=alice default=yes custom=abc"));

			// a signature covers the URI, so the credentials must see the one that the server sees
			Assert.That(seen, Is.EqualTo(new [] { $"GET https://localhost:{port}/feed?id=42" }));
			Assert.That(credentials.Seen, Is.EqualTo(new [] { $"https://localhost:{port}/feed?id=42" }));
		}

		[Test]
		public async Task Test_An_Untrusted_Certificate_Fails_The_Handshake()
		{
			using var certificate = CreateServerCertificate();
			var (app, port) = await StartServer(certificate);
			await using var _ = app;
			await using var services = CreateServices();
			using var client = services.CreateBetterHttpClient(name: "site");
			var error = await Assert.ThrowsAsync<WebSocketException>(async () => await client.ConnectWebSocketAsync(new Uri($"wss://localhost:{port}/"), this.Cancellation));
			Assert.That(error!.ToString(), Does.Contain("AuthenticationException"));
		}

		[Test]
		public async Task Test_The_Options_Of_This_Client_Win_Over_Those_Of_Its_Name()
		{
			var (app, port) = await StartServer();
			await using var _ = app;
			await using var services = CreateServices(options => options.Credentials = new SpyCredentials("name"));
			using var client = services.CreateBetterHttpClient(new Uri($"http://localhost:{port}/"), options => options.Credentials = new SpyCredentials("client"), "site");
			using var socket = await client.ConnectWebSocketAsync(new Uri("/", UriKind.Relative), this.Cancellation);
			Assert.That(await ReadText(socket), Does.Contain("user=client"));
		}

		[Test]
		public async Task Test_Both_Families_Of_Schemes_Are_Supported([Values("ws", "http")] string scheme)
		{
			// "wss" and "https" are covered by the tests over TLS
			var (app, port) = await StartServer();
			await using var _ = app;
			var seen = new List<string>();
			await using var services = CreateServices(options => options.Handlers.Add((inner, _, _) => new SpyHandler(inner, seen)));
			using var client = services.CreateBetterHttpClient(name: "site");
			using var socket = await client.ConnectWebSocketAsync(new Uri($"{scheme}://localhost:{port}/x"), this.Cancellation);
			Assert.That(await ReadText(socket), Does.StartWith("http /x"));
			Assert.That(seen[0], Is.EqualTo($"GET http://localhost:{port}/x"), "a handler sees the URI that the server sees");
		}

		[Test]
		public async Task Test_A_Refused_Handshake_Throws()
		{
			var (app, port) = await StartServer();
			await using var _ = app;
			await using var services = CreateServices();
			using var client = services.CreateBetterHttpClient(new Uri($"http://localhost:{port}/"), name: "site");
			var error = await Assert.ThrowsAsync<WebSocketException>(async () => await client.ConnectWebSocketAsync(new Uri("/refused", UriKind.Relative), this.Cancellation));
			Assert.That(error!.Message, Does.Contain("403"));
		}

		[Test]
		public async Task Test_A_Cancelled_Token_Stops_The_Handshake()
		{
			await using var services = CreateServices();
			using var client = services.CreateBetterHttpClient(name: "site");
			await Assert.CatchAsync<OperationCanceledException>(async () => await client.ConnectWebSocketAsync(new Uri("ws://localhost:1/"), new CancellationToken(canceled: true)));
		}

		[Test]
		public async Task Test_The_Hooks_See_The_Whole_Handshake([Values("open", "no server", "cancelled")] string outcome)
		{
			var (app, port) = await StartServer();
			await using var _ = app;
			await using var services = CreateServices();
			using var cts = CancellationTokenSource.CreateLinkedTokenSource(this.Cancellation);

			var log = new List<string>();
			var hooks = new DefaultBetterHttpHooks()
			{
				Configured = _ => { log.Add("configured"); if (outcome == "cancelled") cts.Cancel(); },
				ResponsePrepared = ctx => log.Add($"prepared {(int) ctx.Response.StatusCode}"),
				ResponseCompleted = _ => log.Add("completed"),
				Failed = (_, e) => log.Add(e is OperationCanceledException ? "cancelled" : "failed"),
				Finalized = ctx => log.Add(ctx.CompletedAt is null ? "finalized too early" : "finalized"),
			};
			using var client = services.CreateBetterHttpClient(new Uri("ws://localhost/"), options => options.Hooks = hooks, name: "site");
			client.BaseAddress = null;

			var uri = new Uri($"ws://localhost:{(outcome == "no server" ? 1 : port)}/x");
			if (outcome == "open")
			{
				using var socket = await client.ConnectWebSocketAsync(uri, cts.Token);
				Assert.That(log, Is.EqualTo(new [] { "configured", "prepared 101", "completed", "finalized" }));
				Assert.That(await ReadText(socket), Does.StartWith("http /x"));
			}
			else
			{
				await Assert.CatchAsync(async () => await client.ConnectWebSocketAsync(uri, cts.Token));
				Assert.That(log, Is.EqualTo(new [] { "configured", outcome == "cancelled" ? "cancelled" : "failed", "finalized" }));
			}
		}

		[Test]
		public async Task Test_The_Base_Address_Can_Use_Both_Families_Of_Schemes([Values("wss", "https")] string scheme, [Values("x", "wss", "https")] string target)
		{
			using var certificate = CreateServerCertificate();
			var (app, port) = await StartServer(certificate);
			await using var _ = app;
			await using var services = CreateServices(options => options.TrustServerCertificates(certificate));

			WebSocket socket;
			using (var client = services.CreateBetterHttpClient(new Uri($"{scheme}://localhost:{port}/"), name: "site"))
			{
				socket = await client.ConnectWebSocketAsync(target == "x" ? new Uri("x", UriKind.Relative) : new Uri($"{target}://localhost:{port}/x"), this.Cancellation);
			}
			using (socket)
			{ // the client is disposed, and the connection stays open
				Assert.That(await ReadText(socket), Does.StartWith("https /x"));
			}
		}

		[Test]
		public async Task Test_Invalid_Uris_Throw()
		{
			await using var services = CreateServices();
			using var client = services.CreateBetterHttpClient(name: "site");
			await Assert.ThrowsAsync<InvalidOperationException>(async () => await client.ConnectWebSocketAsync(new Uri("/feed", UriKind.Relative), this.Cancellation));
			await Assert.ThrowsAsync<ArgumentException>(async () => await client.ConnectWebSocketAsync(new Uri("ftp://localhost/"), this.Cancellation));

			using var bound = services.CreateBetterHttpClient(new Uri("https://localhost/api/"), name: "site");
			await Assert.ThrowsAsync<ArgumentException>(async () => await bound.ConnectWebSocketAsync(new Uri("wss://elsewhere/api/feed"), this.Cancellation), "like any other request of a client that has a base address");
		}

		private static IEnumerable<TestCaseData> TransportOptions()
		{
			yield return new TestCaseData("UseDefaultCredentials", (Action<ClientWebSocketOptions>) (o => o.UseDefaultCredentials = true));
			yield return new TestCaseData("Credentials", (Action<ClientWebSocketOptions>) (o => o.Credentials = new NetworkCredential("a", "b")));
			yield return new TestCaseData("ClientCertificates", (Action<ClientWebSocketOptions>) (o => { using var c = CreateServerCertificate(); o.ClientCertificates.Add(new X509Certificate2(c)); }));
			yield return new TestCaseData("RemoteCertificateValidationCallback", (Action<ClientWebSocketOptions>) (o => o.RemoteCertificateValidationCallback = (_, _, _, _) => true));
			yield return new TestCaseData("Cookies", (Action<ClientWebSocketOptions>) (o => o.Cookies = new()));
			yield return new TestCaseData("Proxy", (Action<ClientWebSocketOptions>) (o => o.Proxy = new WebProxy("http://localhost:1")));
			yield return new TestCaseData("Proxy", (Action<ClientWebSocketOptions>) (o => o.Proxy = null));
		}

		[TestCaseSource(nameof(TransportOptions))]
		public async Task Test_The_Options_Of_The_Transport_Throw(string name, Action<ClientWebSocketOptions> configure)
		{
			await using var services = CreateServices();
			using var client = services.CreateBetterHttpClient(name: "site");
			var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await client.ConnectWebSocketAsync(new Uri("ws://localhost:1/"), configure, this.Cancellation));
			Assert.That(error!.Message, Does.Contain($"'{name}'"));
		}

		/// <summary>Sends the plain requests over TLS, like an HSTS policy</summary>
		private sealed class ForceTlsHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
		{

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				request.RequestUri = new UriBuilder(request.RequestUri!) { Scheme = "https" }.Uri;
				return base.SendAsync(request, cancellationToken);
			}

		}

		[Test]
		public async Task Test_A_Handler_Can_Move_A_Plain_Handshake_To_Tls()
		{
			using var certificate = CreateServerCertificate();
			var (app, port) = await StartServer(certificate);
			await using var _ = app;
			await using var services = CreateServices(options =>
			{
				options.TrustServerCertificates(certificate);
				options.Handlers.Add((inner, _, _) => new ForceTlsHandler(inner));
			});
			using var client = services.CreateBetterHttpClient(name: "site");
			using var socket = await client.ConnectWebSocketAsync(new Uri($"ws://localhost:{port}/x"), this.Cancellation);
			Assert.That(await ReadText(socket), Does.StartWith("https /x"), "the connection must not go back to plain text");
		}

		[Test]
		public async Task Test_A_Plain_WebSocket_Goes_Through_A_Tunnel_Of_The_Proxy()
		{
			// a proxy does not forward the upgrade of an "http" request
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var proxy = new WebProxy($"http://127.0.0.1:{((IPEndPoint) listener.LocalEndpoint).Port}");
			var requested = Task.Run(async () =>
			{
				using var connection = await listener.AcceptTcpClientAsync(this.Cancellation);
				using var reader = new StreamReader(connection.GetStream());
				var line = await reader.ReadLineAsync(this.Cancellation);
				listener.Stop(); // a retry fails at once
				return line;
			});

			var seen = new List<string>();
			await using var services = CreateServices(options =>
			{
				options.Proxy = proxy;
				options.Handlers.Add((inner, _, _) => new SpyHandler(inner, seen));
			});
			using var client = services.CreateBetterHttpClient(name: "site");
			await Assert.CatchAsync<WebSocketException>(async () => await client.ConnectWebSocketAsync(new Uri("ws://api.acme.test/feed"), this.Cancellation));
			Assert.That(await requested, Is.EqualTo("CONNECT api.acme.test:80 HTTP/1.1"));
			Assert.That(seen, Is.EqualTo(new [] { "GET http://api.acme.test/feed" }));
		}

	}

}
