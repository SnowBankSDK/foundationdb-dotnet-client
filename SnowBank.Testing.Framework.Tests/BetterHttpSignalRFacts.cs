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
	using Microsoft.AspNetCore.Builder;
	using Microsoft.AspNetCore.Http;
	using Microsoft.AspNetCore.Http.Connections;
	using Microsoft.AspNetCore.Http.Connections.Client;
	using Microsoft.AspNetCore.Http.Connections.Features;
	using Microsoft.AspNetCore.SignalR;
	using Microsoft.AspNetCore.SignalR.Client;
	using Microsoft.Extensions.DependencyInjection;
	using NUnit.Framework;
	using SnowBank.Networking;
	using SnowBank.Networking.Http;
	using SnowBank.Networking.PacketCapture;

	/// <summary>Tests the SignalR connections that go through a named client</summary>
	[TestFixture]
	public class BetterHttpSignalRFacts : DistributedTest
	{

		private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

		public sealed class EchoHub : Hub
		{

			public string Describe()
			{
				var http = this.Context.GetHttpContext()!;
				var transport = this.Context.Features.Get<IHttpTransportFeature>()!.TransportType;
				return $"{transport}|{http.Request.Headers["X-Stamp"]}|{http.Request.Headers["X-Custom"]}|{http.Request.Headers["X-Requested-With"]}|{http.Request.Headers.Authorization}";
			}

			public int Measure(string text) => text.Length;

		}

		private sealed class StampHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
		{

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				request.Headers.Add("X-Stamp", "stamped");
				return base.SendAsync(request, cancellationToken);
			}

		}

		private async Task<(DistributedTestContext Context, IDistributedWebTestComponent Client, IDistributedWebTestComponent Server)> Setup(bool refuseWebSockets = false)
		{
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("API", host =>
				{
					host.ConfigureServices(builder => builder.Services.AddSignalR(options => options.MaximumReceiveMessageSize = 10_000_000));
					host.ConfigureApplication(app =>
					{
						if (refuseWebSockets)
						{ // same answer as a proxy that blocks WebSockets
							app.Use((ctx, next) =>
							{
								if (ctx.Request.Headers.Upgrade != "websocket") return next(ctx);
								ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
								return Task.CompletedTask;
							});
						}
						app.MapHub<EchoHub>("/hub");
					});
				});
				lan.WithMinimalWebHost("CLI", host =>
				{
					host.ConfigureServices(builder => builder.Services.AddBetterHttpClient("site", options => options.Handlers.Add((inner, _, _) => new StampHandler(inner))));
					host.ConfigureApplication(_ => { });
				});
			}));
			return (context, context.GetWebHost("CLI"), context.GetWebHost("API"));
		}

		private static HubConnection Connect(IDistributedWebTestComponent from, IDistributedWebTestComponent to, HttpTransportType transport, Action<HttpConnectionOptions>? configure = null)
			=> new HubConnectionBuilder()
				.WithUrl(to.GetUri("/hub"), options =>
				{
					options.Transports = transport;
					options.UseBetterHttpClient(from.GetRequiredService<IHttpMessageHandlerFactory>(), "site");
					configure?.Invoke(options);
				})
				.Build();

		[Test]
		public async Task Test_Every_Transport_Goes_Through_The_Named_Client([Values(HttpTransportType.WebSockets, HttpTransportType.ServerSentEvents, HttpTransportType.LongPolling)] HttpTransportType transport)
		{
			var (_, cli, api) = await Setup();
			await using var hub = Connect(cli, api, transport, options =>
			{
				options.Headers["X-Custom"] = "abc";
				options.AccessTokenProvider = () => Task.FromResult<string?>("TOKEN");
			});
			await hub.StartAsync(this.Cancellation);
			Assert.That(await hub.InvokeAsync<string>("Describe", this.Cancellation), Is.EqualTo($"{transport}|stamped|abc|XMLHttpRequest|Bearer TOKEN"));
		}

		[Test]
		public async Task Test_The_Fallback_Goes_Through_The_Named_Client()
		{
			var (_, cli, api) = await Setup(refuseWebSockets: true);
			await using var hub = Connect(cli, api, HttpTransports.All, options =>
			{
				options.Headers["X-Custom"] = "abc";
				options.AccessTokenProvider = () => Task.FromResult<string?>("TOKEN");
			});
			await hub.StartAsync(this.Cancellation);
			Assert.That(await hub.InvokeAsync<string>("Describe", this.Cancellation), Is.EqualTo("ServerSentEvents|stamped|abc|XMLHttpRequest|Bearer TOKEN"));
		}

		[Test]
		public async Task Test_The_Default_Connection_Of_A_Test_Host_Prefers_A_WebSocket([Values] bool refuseWebSockets)
		{
			var (_, cli, api) = await Setup(refuseWebSockets);
			var expected = refuseWebSockets ? "ServerSentEvents" : "WebSockets";
			Func<Task<string?>> token = () => Task.FromResult<string?>("TOKEN");

			await using (var hub = cli.GetHubConnectionBuilder(api, "/hub", token).Build())
			{
				await hub.StartAsync(this.Cancellation);
				Assert.That(await hub.InvokeAsync<string>("Describe", this.Cancellation), Does.StartWith(expected + "|").And.EndsWith("|Bearer TOKEN"));
			}
			await using (var hub = api.GetHubConnectionBuilder("/hub", token).Build())
			{
				await hub.StartAsync(this.Cancellation);
				Assert.That(await hub.InvokeAsync<string>("Describe", this.Cancellation), Does.StartWith(expected + "|").And.EndsWith("|Bearer TOKEN"));
			}
		}

		[Test]
		public async Task Test_The_Default_Connection_Of_A_Test_Host_Survives_A_Restart_Of_The_Server()
		{
			// the same connection starts again after the restart, with the services of the new instance of the host
			var (context, cli, api) = await Setup();
			await using var hub = cli.GetHubConnectionBuilder(api, "/hub").Build();
			await hub.StartAsync(this.Cancellation);
			await hub.StopAsync(this.Cancellation);
			await context.RestartHost("API", this.Cancellation);
			await hub.StartAsync(this.Cancellation);
			Assert.That(await hub.InvokeAsync<string>("Describe", this.Cancellation), Does.StartWith("WebSockets|"));
		}

		[Test]
		public async Task Test_The_Configuration_Of_The_WebSocket_Applies()
		{
			var (_, cli, api) = await Setup();
			await using var hub = Connect(cli, api, HttpTransportType.WebSockets, options =>
			{
				options.SkipNegotiation = true;
				options.WebSocketConfiguration = socket => socket.SetRequestHeader("X-Custom", "from-configuration");
			});
			await hub.StartAsync(this.Cancellation);
			Assert.That(await hub.InvokeAsync<string>("Describe", this.Cancellation), Does.Contain("|from-configuration|"));
		}

		[Test]
		public async Task Test_A_Large_Message_Crosses_The_WebSocket()
		{
			var (_, cli, api) = await Setup();
			await using var hub = Connect(cli, api, HttpTransportType.WebSockets);
			await hub.StartAsync(this.Cancellation);
			Assert.That(await hub.InvokeAsync<int>("Measure", new string('x', 3_000_000), this.Cancellation), Is.EqualTo(3_000_000));
		}

		[Test]
		public async Task Test_The_Messages_Are_In_The_Journal()
		{
			var (context, cli, api) = await Setup();
			await using (var hub = Connect(cli, api, HttpTransportType.WebSockets, options => options.AccessTokenProvider = () => Task.FromResult<string?>("TOKEN")))
			{
				await hub.StartAsync(this.Cancellation);
				await hub.InvokeAsync<int>("Measure", "hello", this.Cancellation);
				await hub.StopAsync(this.Cancellation);
			}
			await cli.GetRequiredService<PacketCaptureManager>().DrainAsync(this.Cancellation);

			var messages = context.GetNetworkPackets(p => p.Metadata.WebSocket is not null);
			Assert.That(messages.Where(p => p.Metadata.WebSocket!.Sent).Select(p => p.RequestBody.ToStringUtf8()), Has.Some.Contain("\"Measure\"").And.Some.Contain("hello"));
			Assert.That(messages.Where(p => !p.Metadata.WebSocket!.Sent).Select(p => p.ResponseBody.ToStringUtf8()), Has.Some.Contain("\"result\":5"));
			Assert.That(messages.Select(p => p.GetBasicDump()), Has.None.Contain("TOKEN"));
			Assert.That(context.GetNetworkPackets(p => p.Metadata.Response.Status == 101 && p.Metadata.WebSocket is null), Has.Count.EqualTo(1));
		}

		[Test]
		public async Task Test_A_Cut_Ends_The_Connection([Values(HttpTransportType.WebSockets, HttpTransportType.ServerSentEvents)] HttpTransportType transport)
		{
			var (context, cli, api) = await Setup();
			await using var hub = (HubConnection) cli.GetHubConnectionBuilder(api, "/hub", transport).Build();
			var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
			hub.Closed += e => { closed.TrySetResult(e); return Task.CompletedTask; };
			await hub.StartAsync(this.Cancellation);
			Assert.That(await hub.InvokeAsync<string>("Describe", this.Cancellation), Does.StartWith(transport.ToString()));

			context.Topology.Cut("CLI", "API", VirtualNetworkFault.Severed);
			var error = await closed.Task.WaitAsync(Patience, this.Cancellation);
			if (transport == HttpTransportType.WebSockets)
			{ // without an error, SignalR does not try to reconnect
				Assert.That(error, Is.Not.Null, "a cut is not a graceful end");
			}
		}

		[Test]
		public async Task Test_The_Options_That_Belong_To_The_Named_Client_Throw([Values("Proxy", "Cookies", "Credentials", "UseDefaultCredentials")] string option, [Values(HttpTransportType.WebSockets, HttpTransportType.ServerSentEvents)] HttpTransportType transport)
		{
			var (_, cli, api) = await Setup();
			await using var hub = Connect(cli, api, transport, options =>
			{
				options.SkipNegotiation = transport == HttpTransportType.WebSockets;
				switch (option)
				{
					case "Proxy": options.Proxy = new WebProxy("http://localhost:1"); break;
					case "Cookies": options.Cookies.Add(new Cookie("a", "b", "/", "api.lan.simulated")); break;
					case "Credentials": options.Credentials = new NetworkCredential("a", "b"); break;
					default: options.UseDefaultCredentials = true; break;
				}
			});
			var error = await Assert.CatchAsync(async () => await hub.StartAsync(this.Cancellation));
			Assert.That(error!.ToString(), Does.Contain($"The option '{option}' cannot be set"));
		}

	}

}
