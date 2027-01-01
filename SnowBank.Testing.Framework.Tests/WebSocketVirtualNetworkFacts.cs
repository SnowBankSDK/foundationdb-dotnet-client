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
	using System.IO;
	using System.Net;
	using System.Net.Http;
	using System.Net.Sockets;
	using System.Net.WebSockets;
	using System.Text;
	using Microsoft.AspNetCore.Builder;
	using Microsoft.AspNetCore.Http;
	using Microsoft.Extensions.DependencyInjection;
	using NUnit.Framework;
	using SnowBank.Networking;
	using SnowBank.Networking.Http;

	/// <summary>Tests the WebSocket connections that cross the virtual network through a named client: the upgrade itself, the faults of the network in both directions, and the release of everything the connection holds.</summary>
	[TestFixture]
	public class WebSocketVirtualNetworkFacts : DistributedTest
	{

		/// <summary>Real time granted to an event that is expected to happen</summary>
		private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

		private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

		private static TaskCompletionSource<T> NewSignal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>Application handler placed in the chain of the named client</summary>
		private sealed class StampHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
		{

			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				request.Headers.Add("X-Stamp", "stamped");
				return await base.SendAsync(request, cancellationToken);
			}

		}

		private async Task<(DistributedTestContext Context, IDistributedWebTestComponent Client, IDistributedWebTestComponent Server)> Setup(RequestDelegate handler)
		{
			var context = await MakeItSo(env => env.AddSimpleLan(lan =>
			{
				lan.WithMinimalWebHost("API", host =>
				{
					host.ConfigureApplication(app =>
					{
						app.UseWebSockets();
						app.Map("/ws", handler);
					});
				});
				lan.WithMinimalWebHost("CLI", host =>
				{
					host.ConfigureServices(builder => builder.Services.AddBetterHttpClient("ws", options => options.Handlers.Add((inner, _, _) => new StampHandler(inner))));
					host.ConfigureApplication(_ => { });
				});
			}));
			return (context, context.GetWebHost("CLI"), context.GetWebHost("API"));
		}

		/// <summary>Opens a WebSocket from a host to another, through the named client of the first one</summary>
		private static async Task<WebSocket> Connect(IDistributedWebTestComponent from, IDistributedWebTestComponent to, CancellationToken ct)
		{
			var handler = from.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler("ws");
			var socket = new ClientWebSocket();
			try
			{
				var uri = new UriBuilder(to.GetUri("/ws?id=42")) { Scheme = "wss" }.Uri;
				await socket.ConnectAsync(uri, new HttpMessageInvoker(handler, disposeHandler: false), ct);
				return socket;
			}
			catch
			{
				socket.Dispose();
				throw;
			}
		}

		private static Task SendText(WebSocket socket, string text, CancellationToken ct)
			=> socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, ct);

		/// <summary>Receives one complete message, or <see langword="null"/> when the peer closed the connection</summary>
		private static async Task<byte[]?> ReceiveMessage(WebSocket socket, CancellationToken ct)
		{
			var message = new MemoryStream();
			var buffer = new byte[16 * 1024];
			while (true)
			{
				var result = await socket.ReceiveAsync(buffer, ct);
				if (result.MessageType == WebSocketMessageType.Close) return null;
				message.Write(buffer, 0, result.Count);
				if (result.EndOfMessage) return message.ToArray();
			}
		}

		private static async Task<string?> ReceiveText(WebSocket socket, CancellationToken ct)
			=> await ReceiveMessage(socket, ct) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

		/// <summary>Sends back each message, until the client closes the connection</summary>
		private static async Task Echo(HttpContext ctx)
		{
			using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
			while (await ReceiveMessage(socket, ctx.RequestAborted) is { } message)
			{
				await socket.SendAsync(message, WebSocketMessageType.Binary, endOfMessage: true, ctx.RequestAborted);
			}
			await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ctx.RequestAborted);
		}

		private static SocketError? FindSocketError(Exception? error)
		{
			for (; error is not null; error = error.InnerException)
			{
				if (error is SocketException socket) return socket.SocketErrorCode;
			}
			return null;
		}

		[Test]
		public async Task Test_Messages_Cross_The_Virtual_Network_In_Both_Directions()
		{
			var seen = NewSignal<string>();
			var (context, cli, api) = await Setup(async ctx =>
			{
				seen.TrySetResult($"{ctx.Request.Scheme}|{ctx.Request.Host}|{ctx.Request.Path}{ctx.Request.QueryString}|{ctx.Request.Headers["X-Stamp"]}|{ctx.Connection.RemoteIpAddress}");
				await Echo(ctx);
			});

			using var socket = await Connect(cli, api, this.Cancellation);
			Assert.That(await seen.Task, Is.EqualTo($"https|{api.GetUri().Host}|/ws?id=42|stamped|{cli.NetworkMap.Host.Addresses[0]}"), "the server sees the same request as with any other call of the named client");

			await SendText(socket, "hello", this.Cancellation);
			Assert.That(await ReceiveText(socket, this.Cancellation), Is.EqualTo("hello"));

			// larger than all the buffers of the connection: the message only arrives when both sides run at the same time
			var large = new byte[3_000_000];
			new Random(12345).NextBytes(large);
			var sending = socket.SendAsync(large, WebSocketMessageType.Binary, endOfMessage: true, this.Cancellation);
			Assert.That(await ReceiveMessage(socket, this.Cancellation), Is.EqualTo(large));
			await sending;

			await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", this.Cancellation);
			Assert.That(socket.State, Is.EqualTo(WebSocketState.Closed));
			Assert.That(socket.CloseStatusDescription, Is.EqualTo("bye"), "the close frame of the server arrives");
		}

		[Test]
		public async Task Test_A_Writer_Waits_For_A_Slow_Reader()
		{
			var gate = NewSignal();
			var (_, cli, api) = await Setup(async ctx =>
			{
				using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
				await gate.Task;
				var message = await ReceiveMessage(socket, ctx.RequestAborted);
				await SendText(socket, message!.Length.ToString(), ctx.RequestAborted);
			});

			using var socket = await Connect(cli, api, this.Cancellation);
			var sending = socket.SendAsync(new byte[1_000_000], WebSocketMessageType.Binary, endOfMessage: true, this.Cancellation);
			Assert.That(sending.IsCompleted, Is.False, "the bytes that nobody reads are not all kept in memory");
			gate.SetResult();
			await Await(sending, Patience);
			Assert.That(await ReceiveText(socket, this.Cancellation), Is.EqualTo("1000000"));
		}

		[Test]
		public async Task Test_A_Refused_Handshake_Returns_The_Response_Of_The_Application()
		{
			var (_, cli, api) = await Setup(ctx =>
			{
				ctx.Response.StatusCode = 401;
				return ctx.Response.WriteAsync("who are you?");
			});

			var handler = cli.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler("ws");
			using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
			using var request = new HttpRequestMessage(HttpMethod.Get, api.GetUri("/ws"));
			request.Headers.TryAddWithoutValidation("Connection", "Upgrade");
			request.Headers.TryAddWithoutValidation("Upgrade", "websocket");
			request.Headers.TryAddWithoutValidation("Sec-WebSocket-Version", "13");
			request.Headers.TryAddWithoutValidation("Sec-WebSocket-Key", "dGhlIHNhbXBsZSBub25jZQ==");
			using var response = await invoker.SendAsync(request, this.Cancellation);
			Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
			Assert.That(await response.Content.ReadAsStringAsync(this.Cancellation), Is.EqualTo("who are you?"));

			var error = await Assert.ThrowsAsync<WebSocketException>(async () => await Connect(cli, api, this.Cancellation));
			Assert.That(error!.Message, Does.Contain("401"));
		}

		[Test]
		public async Task Test_The_Caller_Can_Cancel_The_Handshake()
		{
			var requested = NewSignal();
			var aborted = NewSignal();
			var gate = NewSignal();
			var (_, cli, api) = await Setup(async ctx =>
			{
				ctx.RequestAborted.Register(() => aborted.TrySetResult());
				requested.TrySetResult();
				await gate.Task; // ignores the cancellation, like a handler stuck in some other call
			});

			using var cts = CancellationTokenSource.CreateLinkedTokenSource(this.Cancellation);
			var connecting = Connect(cli, api, cts.Token);
			await Await(requested.Task, Patience);
			await cts.CancelAsync();
			try
			{
				await Assert.CatchAsync<OperationCanceledException>(async () => await connecting.WaitAsync(Patience));
				await Await(aborted.Task, Patience, "the server must know that the client left");
			}
			finally
			{
				gate.TrySetResult();
			}
		}

		[Test]
		public async Task Test_The_Token_Of_The_Handshake_Does_Not_Affect_The_Open_Connection()
		{
			var (_, cli, api) = await Setup(Echo);
			using var cts = CancellationTokenSource.CreateLinkedTokenSource(this.Cancellation);
			using var socket = await Connect(cli, api, cts.Token);
			await cts.CancelAsync();
			await SendText(socket, "still here", this.Cancellation);
			Assert.That(await ReceiveText(socket, this.Cancellation), Is.EqualTo("still here"));
		}

		[Test]
		public async Task Test_The_Server_Sees_The_Client_Leave()
		{
			var aborted = NewSignal();
			var ended = NewSignal<Exception?>();
			var (_, cli, api) = await Setup(async ctx =>
			{
				ctx.RequestAborted.Register(() => aborted.TrySetResult());
				using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
				try
				{
					while (await ReceiveMessage(socket, CancellationToken.None) is not null) { }
					ended.TrySetResult(null);
				}
				catch (Exception e)
				{
					ended.TrySetResult(e);
				}
			});

			var socket = await Connect(cli, api, this.Cancellation);
			await SendText(socket, "hello", this.Cancellation);
			socket.Dispose(); // no close handshake
			await Await(ended.Task, Patience);
			Assert.That(await ended.Task, Is.InstanceOf<WebSocketException>().With.Property("WebSocketErrorCode").EqualTo(WebSocketError.ConnectionClosedPrematurely));
			await Await(aborted.Task, Patience);
		}

		[Test]
		public async Task Test_A_Busy_Server_Still_Reads_The_Last_Message_Of_A_Client_That_Left([Values] bool withClose)
		{
			var left = NewSignal();
			var aborted = NewSignal();
			var received = NewSignal<List<string>>();
			var (_, cli, api) = await Setup(async ctx =>
			{
				ctx.RequestAborted.Register(() => aborted.TrySetResult());
				using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
				await left.Task; // busy until the client has left
				var log = new List<string>();
				try
				{
					while (await ReceiveText(socket, CancellationToken.None) is { } text) log.Add(text);
					log.Add("closed");
				}
				catch (WebSocketException e)
				{
					log.Add(e.WebSocketErrorCode.ToString());
				}
				received.TrySetResult(log);
			});

			var socket = await Connect(cli, api, this.Cancellation);
			await SendText(socket, "last words", this.Cancellation);
			if (withClose) await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", this.Cancellation);
			socket.Dispose();
			await Await(aborted.Task, Patience);
			left.SetResult();
			await Await(received.Task, Patience);
			Assert.That(await received.Task, Is.EqualTo(new [] { "last words", withClose ? "closed" : nameof(WebSocketError.ConnectionClosedPrematurely) }));
		}

		[Test]
		public async Task Test_A_Handshake_Cancelled_During_The_Upgrade_Releases_The_Server()
		{
			using var cts = CancellationTokenSource.CreateLinkedTokenSource(this.Cancellation);
			var ended = NewSignal();
			var (_, cli, api) = await Setup(async ctx =>
			{
				try
				{
					using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
					await cts.CancelAsync(); // the client gives up while the 101 is on its way
					await ReceiveMessage(socket, CancellationToken.None); // does not look at RequestAborted
				}
				finally
				{
					ended.TrySetResult();
				}
			});

			try
			{
				(await Connect(cli, api, cts.Token)).Dispose();
			}
			catch (OperationCanceledException)
			{ // the usual outcome, unless the client saw the 101 first
			}
			await Await(ended.Task, Patience, "the application must not wait for a client that left");
		}

		[Test]
		public async Task Test_The_Messages_Of_A_Real_Socket_Are_Captured_In_Order()
		{
			var (context, cli, api) = await Setup(Echo);
			using var client = cli.CreateHttpClient(api);
			using (var socket = await client.ConnectWebSocketAsync(api.GetUri("/ws"), this.Cancellation))
			{
				var buffer = new byte[100];
				foreach (var size in new [] { 5, 250 })
				{
					await socket.SendAsync(new ReadOnlyMemory<byte>(new byte[size]), WebSocketMessageType.Binary, endOfMessage: true, this.Cancellation);
					Assert.That((await socket.ReceiveAsync(Memory<byte>.Empty, this.Cancellation)).Count, Is.Zero, "an empty read waits for the message");
					int total = 0;
					ValueWebSocketReceiveResult result;
					do
					{
						result = await socket.ReceiveAsync(buffer.AsMemory(), this.Cancellation);
						total += result.Count;
					}
					while (!result.EndOfMessage);
					Assert.That(total, Is.EqualTo(size));
				}
				await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", this.Cancellation);
			}
			await cli.GetRequiredService<SnowBank.Networking.PacketCapture.PacketCaptureManager>().DrainAsync(this.Cancellation);

			Assert.That(context.GetNetworkPackets(p => p.Metadata.WebSocket is not null).Select(p => p.Metadata.WebSocket!.ToString()), Is.EqualTo(new []
			{
				"sent binary #0, 5 bytes",
				"received binary #0, 5 bytes",
				"sent binary #1, 250 bytes",
				"received binary #1, 250 bytes",
				"sent close #2, 1000 \"done\"",
				"received close #2, 1000 \"bye\"",
			}));
		}

		[Test]
		public async Task Test_The_Client_Sees_The_Server_Leave([Values] bool abort)
		{
			var gate = NewSignal();
			var (_, cli, api) = await Setup(async ctx =>
			{
				var socket = await ctx.WebSockets.AcceptWebSocketAsync();
				await SendText(socket, "last words", ctx.RequestAborted);
				await gate.Task;
				if (abort) ctx.Abort();
				// returns without the close handshake
			});

			using var socket = await Connect(cli, api, this.Cancellation);
			Assert.That(await ReceiveText(socket, this.Cancellation), Is.EqualTo("last words"));
			var receiving = ReceiveText(socket, this.Cancellation);
			Assert.That(receiving.IsCompleted, Is.False);
			gate.SetResult();
			var error = await Assert.ThrowsAsync<WebSocketException>(async () => await receiving.WaitAsync(Patience));
			Assert.That(error!.WebSocketErrorCode, Is.EqualTo(WebSocketError.ConnectionClosedPrematurely));
			Assert.That(socket.State, Is.EqualTo(WebSocketState.Aborted));
		}

		[Test]
		public async Task Test_A_Cut_Resets_The_Connection_On_Both_Sides([Values("severed", "server-offline", "client-offline")] string cut)
		{
			var ended = NewSignal<Exception?>();
			var (context, cli, api) = await Setup(async ctx =>
			{
				try
				{
					await Echo(ctx);
					ended.TrySetResult(null);
				}
				catch (Exception e)
				{
					ended.TrySetResult(e);
				}
			});

			void Toggle(bool enabled)
			{
				switch (cut)
				{
					case "server-offline": api.SetOffline(enabled); break;
					case "client-offline": cli.SetOffline(enabled); break;
					default: if (enabled) context.Topology.Cut("CLI", "API", VirtualNetworkFault.Severed); else context.Topology.Restore("CLI", "API"); break;
				}
			}

			using var socket = await Connect(cli, api, this.Cancellation);
			await SendText(socket, "hello", this.Cancellation);
			Assert.That(await ReceiveText(socket, this.Cancellation), Is.EqualTo("hello"));
			var receiving = ReceiveText(socket, this.Cancellation);

			Toggle(true);
			var error = await Assert.ThrowsAsync<WebSocketException>(async () => await receiving.WaitAsync(Patience));
			Assert.That(FindSocketError(error), Is.EqualTo(SocketError.ConnectionReset), "the receive fails like on a socket that the network reset");
			await Await(ended.Task, Patience);
			Assert.That(await ended.Task, Is.Not.Null, "the server must see the end of the connection");
			await Assert.CatchAsync<WebSocketException>(async () => await Connect(cli, api, this.Cancellation), "a new connection fails during the cut");

			Toggle(false);
			await Assert.CatchAsync(async () => await SendText(socket, "ghost", this.Cancellation), "the old connection stays dead");
			using var again = await Connect(cli, api, this.Cancellation);
			await SendText(again, "back", this.Cancellation);
			Assert.That(await ReceiveText(again, this.Cancellation), Is.EqualTo("back"));
		}

		[Test]
		public async Task Test_A_Blackhole_Towards_The_Client_Holds_The_Bytes_Until_The_Link_Returns()
		{
			var go = NewSignal();
			var sent = NewSignal();
			var (context, cli, api) = await Setup(async ctx =>
			{
				using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
				await go.Task;
				await SendText(socket, "one", ctx.RequestAborted);
				sent.TrySetResult();
				Assert.That(await ReceiveText(socket, ctx.RequestAborted), Is.EqualTo("upstream"));
				await SendText(socket, "two", ctx.RequestAborted);
				await ReceiveText(socket, ctx.RequestAborted);
			});

			using var socket = await Connect(cli, api, this.Cancellation);
			var receiving = ReceiveText(socket, this.Cancellation); // already waits for bytes when the link is cut
			context.Topology.Cut("API", "CLI", VirtualNetworkFault.Blackhole());
			go.SetResult();
			await Await(sent.Task, Patience);

			// the other direction still works, and its round trip gives the bytes of the server all the time they need to arrive
			await SendText(socket, "upstream", this.Cancellation);
			Assert.That(receiving.IsCompleted, Is.False, "nothing arrives through a blackhole, even for a read that started before the cut");

			context.Topology.Restore("API", "CLI");
			await Await(receiving, Patience);
			Assert.That(await receiving, Is.EqualTo("one"));
			Assert.That(await ReceiveText(socket, this.Cancellation), Is.EqualTo("two"), "the bytes sent during the cut arrive in order");
		}

		[Test]
		public async Task Test_A_Blackhole_Towards_The_Server_Ends_With_A_Timeout()
		{
			var received = NewSignal<string?>();
			var (context, cli, api) = await Setup(async ctx =>
			{
				using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
				received.TrySetResult(await ReceiveText(socket, ctx.RequestAborted));
			});
			var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
			context.Topology.Time = time;

			using var socket = await Connect(cli, api, this.Cancellation);
			context.Topology.Cut("CLI", "API", VirtualNetworkFault.Blackhole(noticeAfter: TimeSpan.FromSeconds(30)));
			var sending = SendText(socket, "lost", this.Cancellation);
			time.Advance(TimeSpan.FromSeconds(29));
			Assert.That(sending.IsCompleted, Is.False, "the send waits in silence");
			time.Advance(TimeSpan.FromSeconds(2));
			var error = await Assert.CatchAsync(async () => await sending.WaitAsync(Patience));
			Assert.That(FindSocketError(error), Is.EqualTo(SocketError.TimedOut));
			Assert.That(received.Task.IsCompletedSuccessfully && received.Task.Result is not null, Is.False, "the message never arrived");
		}

		[Test]
		public async Task Test_A_Cut_Ends_An_Operation_That_Waits_In_A_Blackhole()
		{
			var (context, cli, api) = await Setup(Echo);
			using var socket = await Connect(cli, api, this.Cancellation);
			context.Topology.Cut("CLI", "API", VirtualNetworkFault.Blackhole());
			var sending = SendText(socket, "lost", this.Cancellation);
			Assert.That(sending.IsCompleted, Is.False);
			context.Topology.Cut("CLI", "API", VirtualNetworkFault.Severed);
			var error = await Assert.CatchAsync(async () => await sending.WaitAsync(Patience));
			Assert.That(FindSocketError(error), Is.EqualTo(SocketError.ConnectionReset));
		}

	}

}
