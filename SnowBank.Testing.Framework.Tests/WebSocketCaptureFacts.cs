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
	using System.Net.WebSockets;
	using System.Text;
	using Microsoft.Extensions.Configuration;
	using Microsoft.Extensions.DependencyInjection;
	using NUnit.Framework;
	using SnowBank.Data.Json;
	using SnowBank.Networking.Http;
	using SnowBank.Networking.PacketCapture;
	using SnowBank.Testing;

	/// <summary>Tests the capture of the messages of a WebSocket</summary>
	[TestFixture]
	public class WebSocketCaptureFacts : SimpleTest
	{

		/// <summary>Transport that accepts every handshake</summary>
		private sealed class AcceptHandler : HttpMessageHandler
		{

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
				=> Task.FromResult(new HttpResponseMessage(HttpStatusCode.SwitchingProtocols) { RequestMessage = request });

		}

		/// <summary>Socket whose received fragments are known in advance</summary>
		private sealed class ScriptedSocket : WebSocket
		{

			public Queue<(byte[] Bytes, WebSocketMessageType Type, bool End)> Incoming { get; } = new();

			public int Sent { get; private set; }

			public WebSocketState CurrentState { get; set; } = WebSocketState.Open;

			private WebSocketCloseStatus? Status { get; set; }

			public override WebSocketCloseStatus? CloseStatus => this.Status;

			public override string? CloseStatusDescription => this.Status is null ? null : "bye";

			public override WebSocketState State => this.CurrentState;

			public override string? SubProtocol => "v2";

			public override void Abort() => this.CurrentState = WebSocketState.Aborted;

			public override void Dispose() => this.CurrentState = WebSocketState.Closed;

			public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
			{
				this.Status = WebSocketCloseStatus.NormalClosure;
				this.CurrentState = WebSocketState.Closed;
				return Task.CompletedTask;
			}

			public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
			{
				this.CurrentState = WebSocketState.CloseSent;
				return Task.CompletedTask;
			}

			public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
			{
				if (this.CurrentState is not (WebSocketState.Open or WebSocketState.CloseReceived)) throw new WebSocketException(WebSocketError.InvalidState);
				this.Sent++;
				return Task.CompletedTask;
			}

			public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
			{
				var (bytes, type, end) = this.Incoming.Dequeue();
				bytes.CopyTo(buffer.AsSpan());
				if (type == WebSocketMessageType.Close)
				{
					this.Status = WebSocketCloseStatus.EndpointUnavailable;
					this.CurrentState = WebSocketState.CloseReceived;
				}
				return Task.FromResult(new WebSocketReceiveResult(bytes.Length, type, end));
			}

		}

		private sealed class Capture : IAsyncDisposable
		{

			public required ServiceProvider Services { get; init; }

			public required InMemoryPacketCaptureSink Sink { get; init; }

			public required WebSocket Socket { get; init; }

			public required ScriptedSocket Inner { get; init; }

			public PacketCaptureManager Manager => this.Services.GetRequiredService<PacketCaptureManager>();

			/// <summary>Returns the packets of the messages, without the one of the handshake</summary>
			public async Task<List<CapturedPacket>> GetMessages(CancellationToken ct)
			{
				await this.Manager.DrainAsync(ct);
				return this.Sink.Dump().Where(p => p.Metadata.WebSocket is not null).ToList();
			}

			public ValueTask DisposeAsync() => this.Services.DisposeAsync();

		}

		/// <summary>Opens a captured connection over a <see cref="ScriptedSocket"/></summary>
		private async Task<Capture> Open(Action<PacketCaptureOptions>? configure = null, bool start = true)
		{
			var sink = new InMemoryPacketCaptureSink();
			var services = new ServiceCollection();
			services.AddLogging();
			services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
			services.AddSingleton<NodaTime.IClock>(NodaTime.SystemClock.Instance);
			services.AddPacketCapture((options, _) =>
			{
				options.Enabled = true;
				options.Sinks.Add(sink);
				configure?.Invoke(options);
			});
			var provider = services.BuildServiceProvider();
			if (start) provider.GetRequiredService<PacketCaptureManager>().Start();

			var capture = provider.GetRequiredKeyedService<DelegatingHandler>(BetterHttpClientExtensions.CaptureHandlerServiceKey);
			capture.InnerHandler = new AcceptHandler();
			using var invoker = new HttpMessageInvoker(capture);
			var request = new HttpRequestMessage(HttpMethod.Get, "https://api.lan.simulated/feed?access_token=SECRET");
			request.Headers.TryAddWithoutValidation("Authorization", "Bearer SECRET");
			using var response = await invoker.SendAsync(request, this.Cancellation);

			var inner = new ScriptedSocket();
			var socket = request.Options.TryGetValue(BetterHttpWebSocketExtensions.WebSocketWrapperKey, out var wrapper) ? wrapper(inner) : inner;
			return new() { Services = provider, Sink = sink, Socket = socket, Inner = inner };
		}

		[Test]
		public async Task Test_Each_Complete_Message_Is_One_Packet()
		{
			await using var capture = await Open();
			var socket = capture.Socket;
			Assert.That(socket, Is.Not.SameAs(capture.Inner));
			Assert.That(socket.SubProtocol, Is.EqualTo("v2"));

			// every overload of SendAsync, with a message in three fragments
			await socket.SendAsync("one"u8.ToArray(), WebSocketMessageType.Text, true, this.Cancellation);
			await socket.SendAsync(new ArraySegment<byte>("tw"u8.ToArray()), WebSocketMessageType.Binary, false, this.Cancellation);
			await socket.SendAsync((ReadOnlyMemory<byte>) "o t"u8.ToArray(), WebSocketMessageType.Binary, false, this.Cancellation);
			await socket.SendAsync((ReadOnlyMemory<byte>) "hree"u8.ToArray(), WebSocketMessageType.Binary, WebSocketMessageFlags.EndOfMessage, this.Cancellation);
			Assert.That(capture.Inner.Sent, Is.EqualTo(4), "the fragments reach the socket as they are");

			var buffer = new byte[16];
			capture.Inner.Incoming.Enqueue(("an"u8.ToArray(), WebSocketMessageType.Text, false));
			capture.Inner.Incoming.Enqueue(("swer"u8.ToArray(), WebSocketMessageType.Text, true));
			capture.Inner.Incoming.Enqueue(([ ], WebSocketMessageType.Binary, true));
			await socket.ReceiveAsync(buffer, this.Cancellation);
			await socket.ReceiveAsync(buffer.AsMemory(), this.Cancellation);
			await socket.ReceiveAsync(buffer, this.Cancellation);

			var messages = await capture.GetMessages(this.Cancellation);
			Assert.That(messages.Select(p => p.Metadata.WebSocket!.ToString()), Is.EqualTo(new [] { "sent text #0, 3 bytes", "sent binary #1, 9 bytes", "received text #0, 6 bytes", "received binary #1, 0 bytes" }));
			Assert.That(messages.Select(p => p.Metadata.WebSocket!.Sent ? p.RequestBody.ToStringUtf8() : p.ResponseBody.ToStringUtf8()), Is.EqualTo(new [] { "one", "two three", "answer", "" }));
			Assert.That(messages.Select(p => p.Metadata.Request.HasBody), Is.EqualTo(new [] { true, true, false, false }));
			Assert.That(messages.Select(p => p.Metadata.Response.HasBody), Is.EqualTo(new [] { false, false, true, true }));

			var handshake = capture.Sink.Dump()[0];
			Assert.That(handshake.Metadata.Response.Status, Is.EqualTo(101));
			Assert.That(handshake.Metadata.Response.Streaming, Is.True);
			Assert.That(messages.Select(p => p.Metadata.Connection.Id), Is.All.EqualTo(handshake.Metadata.TraceId), "the messages are linked to their connection");
		}

		[Test]
		public async Task Test_The_Closes_Are_Captured_Once()
		{
			await using (var capture = await Open())
			{ // the client closes first
				await capture.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", this.Cancellation);
				Assert.That((await capture.GetMessages(this.Cancellation)).Select(p => p.Metadata.WebSocket!.ToString()), Is.EqualTo(new [] { "sent close #0, 1000 \"done\"", "received close #0, 1000 \"bye\"" }));
			}
			await using (var capture = await Open())
			{ // the server closes first
				capture.Inner.Incoming.Enqueue(([ ], WebSocketMessageType.Close, true));
				await capture.Socket.ReceiveAsync(new byte[16], this.Cancellation);
				await capture.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, this.Cancellation);
				Assert.That((await capture.GetMessages(this.Cancellation)).Select(p => p.Metadata.WebSocket!.ToString()), Is.EqualTo(new [] { "received close #0, 1001 \"bye\"", "sent close #0, 1000" }));
			}
		}

		[Test]
		public async Task Test_A_Large_Message_Is_Truncated([Values] bool fragmented)
		{
			await using var capture = await Open(options => options.MaxWebSocketMessageBody = 10_000);
			var message = new byte[1_000_000];
			new Random(1234).NextBytes(message);
			for (int i = 0; i < message.Length;)
			{
				int n = fragmented ? Math.Min(3_000, message.Length - i) : message.Length;
				await capture.Socket.SendAsync(message.AsMemory(i, n), WebSocketMessageType.Binary, i + n == message.Length, this.Cancellation);
				i += n;
			}
			await capture.Socket.SendAsync("small"u8.ToArray(), WebSocketMessageType.Text, true, this.Cancellation);

			var messages = await capture.GetMessages(this.Cancellation);
			Assert.That(messages, Has.Count.EqualTo(2));
			Assert.That(messages[0].Metadata.WebSocket!.Length, Is.EqualTo(1_000_000));
			Assert.That(messages[0].Metadata.WebSocket!.Truncated, Is.True);
			Assert.That(messages[0].RequestBody.ToArray(), Is.EqualTo(message[..10_000]));
			Assert.That(messages[1].Metadata.WebSocket!.Truncated, Is.False);
			Assert.That(messages[1].RequestBody.ToStringUtf8(), Is.EqualTo("small"), "the next message starts from nothing");
		}

		[Test]
		public async Task Test_The_Options_Select_The_Captured_Bodies()
		{
			await using var capture = await Open(options => options.AllowedFields = CapturedHttpFields.All & ~CapturedHttpFields.RequestBody);
			await capture.Socket.SendAsync("question"u8.ToArray(), WebSocketMessageType.Text, true, this.Cancellation);
			capture.Inner.Incoming.Enqueue(("answer"u8.ToArray(), WebSocketMessageType.Text, true));
			await capture.Socket.ReceiveAsync(new byte[16], this.Cancellation);

			var messages = await capture.GetMessages(this.Cancellation);
			Assert.That(messages[0].RequestBody.IsNull, Is.True);
			Assert.That(messages[0].Metadata.WebSocket!.Length, Is.EqualTo(8), "the size of the message is still known");
			Assert.That(messages[1].ResponseBody.ToStringUtf8(), Is.EqualTo("answer"));
		}

		[Test]
		public async Task Test_The_Reason_Of_A_Close_Follows_The_Options_Of_The_Bodies()
		{
			await using (var capture = await Open(options => options.AllowedFields = CapturedHttpFields.All & ~CapturedHttpFields.RequestBody))
			{
				await capture.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "private", this.Cancellation);
				var messages = await capture.GetMessages(this.Cancellation);
				Assert.That(messages.Select(p => p.Metadata.WebSocket!.CloseDescription), Is.EqualTo(new [] { null, "bye" }));
				Assert.That(messages.Select(p => p.Metadata.WebSocket!.CloseStatus), Is.All.EqualTo(1000));
			}
			await using (var capture = await Open())
			{ // the other side writes the reason: it must stay on its line in a dump
				await capture.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "a\r\n# forged \u001b[31m \u0085\u009b\u2028\u202e é \"q\" \\", this.Cancellation);
				var dump = (await capture.GetMessages(this.Cancellation))[0].GetBasicDump();
				Assert.That(dump, Does.Contain("forged"));
				Assert.That(dump.Contains("\n# forged", StringComparison.Ordinal), Is.False);
				Assert.That(dump.IndexOfAny([ '\u001b', '\u0085', '\u009b', '\u2028', '\u202e' ]), Is.EqualTo(-1));
				Assert.That(dump, Does.Contain("""\u0085\u009b\u2028\u202e é \"q\" \\" """.TrimEnd()));
			}
		}

		[Test]
		public async Task Test_A_Disabled_Capture_Leaves_The_Socket_As_It_Is()
		{
			await using var capture = await Open(options => options.Enabled = false);
			Assert.That(capture.Socket, Is.SameAs(capture.Inner));
		}

		[Test]
		public async Task Test_The_Access_Token_Is_Not_Repeated_In_The_Messages()
		{
			await using var capture = await Open();
			await capture.Socket.SendAsync("hello"u8.ToArray(), WebSocketMessageType.Text, true, this.Cancellation);
			await capture.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", this.Cancellation);

			var messages = await capture.GetMessages(this.Cancellation);
			Assert.That(CrystalJson.Serialize(capture.Sink.Dump()[0].Metadata), Does.Contain("SECRET"), "control: the token is in the handshake");
			foreach (var packet in messages)
			{
				var text = packet.GetBasicDump() + CrystalJson.Serialize(packet.Metadata);
				Log(packet.GetBasicDump());
				Assert.That(text, Does.Contain("/feed"));
				Assert.That(text, Does.Not.Contain("SECRET"));
			}
		}

		[Test]
		public async Task Test_A_Send_That_The_Socket_Refuses_Is_Not_Captured()
		{
			await using var capture = await Open();
			capture.Inner.CurrentState = WebSocketState.Closed;
			await Assert.ThrowsAsync<WebSocketException>(async () => await capture.Socket.SendAsync("late"u8.ToArray(), WebSocketMessageType.Text, true, this.Cancellation));
			Assert.That(await capture.GetMessages(this.Cancellation), Is.Empty);
		}

		[Test]
		public async Task Test_The_Messages_Do_Not_Accumulate_Before_The_Capture_Starts()
		{
			await using var capture = await Open(start: false);
			await capture.Socket.SendAsync("before"u8.ToArray(), WebSocketMessageType.Text, true, this.Cancellation);
			capture.Manager.Start();
			await capture.Socket.SendAsync("after"u8.ToArray(), WebSocketMessageType.Text, true, this.Cancellation);
			Assert.That((await capture.GetMessages(this.Cancellation)).Select(p => p.RequestBody.ToStringUtf8()), Is.EqualTo(new [] { "after" }));
		}

		[Test]
		public async Task Test_The_Connection_Survives_The_End_Of_The_Capture()
		{
			await using var capture = await Open();
			capture.Manager.PrepareShutdown();
			await capture.Socket.SendAsync("after"u8.ToArray(), WebSocketMessageType.Text, true, this.Cancellation);
			capture.Inner.Incoming.Enqueue(("answer"u8.ToArray(), WebSocketMessageType.Text, true));
			Assert.That((await capture.Socket.ReceiveAsync(new byte[16], this.Cancellation)).Count, Is.EqualTo(6));
			Assert.That(capture.Inner.Sent, Is.EqualTo(1));
		}

	}

}
