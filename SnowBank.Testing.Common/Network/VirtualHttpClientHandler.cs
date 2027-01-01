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

#if NET8_0_OR_GREATER

namespace SnowBank.Networking
{
	using System.Net;
	using System.Net.Http;
	using SnowBank.Networking.Http;

	/// <summary>HTTP handler implementation that emulates requests to <see cref="IVirtualNetworkHost">virtual hosts</see> through a <see cref="IVirtualNetworkMap">virtual network</see></summary>
	internal class VirtualHttpClientHandler : DelegatingHandler
	{

		public VirtualHttpClientHandler(VirtualNetworkMap map, BetterHttpClientOptions options)
		{
			this.Map = map;
			this.Options = options;
		}

		/// <summary>Virtual network</summary>
		public VirtualNetworkMap Map { get; }

		/// <summary>Options used for the request</summary>
		public BetterHttpClientOptions Options { get; }

		/// <summary>Real-network handler used to service passthrough hosts (see <see cref="IVirtualNetworkLocation.AddHostPassthrough"/>).</summary>
		/// <remarks>Created lazily on the first passthrough request and reused for the life of this transport: the previous code
		/// built a fresh <see cref="HttpClientHandler"/> (and <see cref="HttpMessageInvoker"/>) on every request, leaking a
		/// socket pool each time. Disposed in <see cref="Dispose(bool)"/>.</remarks>
		private HttpMessageHandler? PassthroughHandler { get; set; }

		/// <summary>Guards the lazy creation of <see cref="PassthroughHandler"/>.</summary>
		private readonly object PassthroughLock = new();

		/// <summary>Returns the shared real-network handler for passthrough hosts, creating and configuring it once.</summary>
		private HttpMessageHandler GetOrCreatePassthroughHandler()
		{
			var handler = this.PassthroughHandler;
			if (handler is not null) return handler;

			lock (this.PassthroughLock)
			{
				// apply only the socket-level knobs to the real-network handler; the filters wrap above this transport, in the
				// pipeline, so they must not be re-applied here (that used to double-wrap them on the passthrough path).
				return this.PassthroughHandler ??= this.Options.ConfigureTransport(new HttpClientHandler());
			}
		}

		/// <summary>Simulated source port for this handler, used only to give the host a distinct peer address in the
		/// <c>X-SBK-ORIGIN</c> tag (see <see cref="SendAsync"/>).</summary>
		/// <remarks>Stable for the life of the handler - i.e. one port per virtualized client/channel. This handler is the
		/// generic transport for all virtual HTTP and cannot observe the real socket/connection lifecycle from inside
		/// <c>SendAsync</c>, so it does not try to model "a reconnect opens a new ephemeral port". Distinguishing a
		/// reconnecting peer from a new one is the protocol's job (a stable connection id in the handshake), not the
		/// transport's.</remarks>
		private int SourcePort { get; } = AllocateSourcePort();

		private static int SourcePortCounter;

		/// <summary>Allocates a distinct simulated source port (in the 49152-65535 range) for a new virtualized client.</summary>
		private static int AllocateSourcePort() => 49152 + (System.Threading.Interlocked.Increment(ref SourcePortCounter) & 0x3FFF);

		protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			// note: we _could_ support non-async request, but I think this would be enough pressure to force the caller to transition to async requests!
			throw new NotImplementedException("Non async client not supported. Why do you need it anyway?");
		}

		/// <summary>Create an exception that replicates a failed Host Name or DNS resolution.</summary>
		/// <param name="hostName">Name of the host that could not be resolved (as part of the request URI)</param>
		/// <param name="debugReason">Text description of the cause of this error (for troubleshooting)</param>
		/// <returns>Returns an <see cref="HttpRequestException"/> with message <c>"An error occurred while sending the request."</c>, with an inner <see cref="WebException"/> with status <see cref="WebExceptionStatus.NameResolutionFailure"/> and message <c>"The remote name could not be resolved: '<paramref name="hostName"/>'"</c></returns>
		public static Exception SimulateNameResolutionError(string hostName, string debugReason)
		{
			var webEx = new WebException($"The remote name could not be resolved: '{hostName}'", WebExceptionStatus.NameResolutionFailure);
			return new HttpRequestException($"An error occurred while sending the request. [{debugReason}]", webEx);
		}

		/// <summary>Create an exception that replicates a tcp connection to a remote host that is alive, but with no remote service bound to the specified port</summary>
		/// <param name="hostName">Name of the remote host (part of the exception message)</param>
		/// <param name="port">Port of the service (part of the exception message)</param>
		/// <param name="debugReason">Text description of the cause of this error (for troubleshooting)</param>
		/// <returns>Returns an <see cref="HttpRequestException"/> with message <c>"An error occurred while sending the request."</c>, with an inner <see cref="WebException"/> with status <see cref="WebExceptionStatus.ConnectFailure"/> and message <c>"No connection could be made because the target machine actively refused it <paramref name="hostName"/>:<paramref name="port"/>"</c></returns>
		public static Exception SimulatePortNotBoundFailure(string hostName, int port, string debugReason)
		{
			var webEx = new WebException($"No connection could be made because the target machine actively refused it {hostName}:{port}", WebExceptionStatus.ConnectFailure);
			return new HttpRequestException($"An error occurred while sending the request. [{debugReason}]", webEx);
		}

		/// <summary>Create an exception that replicates a tcp socket connection timeout</summary>
		/// <param name="debugReason">Text description of the cause of this error (for troubleshooting)</param>
		/// <returns>Returns an <see cref="HttpRequestException"/> with message <c>"An error occurred while sending the request."</c>, with an inner <see cref="WebException"/> with status <see cref="WebExceptionStatus.ConnectFailure"/> and message <c>"Unable to connect to the remove server"</c>, and itself with an inner <see cref="System.Net.Sockets.SocketException"/> with error code <c>10060</c> (<c>TimedOut</c>)</returns>
		public static Exception SimulateConnectFailure(string debugReason)
		{
			var sockEx = new System.Net.Sockets.SocketException(10060); // TimedOut
			var webEx = new System.Net.WebException("Unable to connect to the remove server", sockEx, WebExceptionStatus.ConnectFailure, null);
			return new HttpRequestException($"An error occurred while sending the request. [{debugReason}]", webEx);
		}

		/// <summary>Create an exception that replicates a "connection reset by peer" (something in the path is slamming the connection shut with an RST)</summary>
		/// <param name="debugReason">Text description of the cause of this error (for troubleshooting)</param>
		/// <returns>Returns an <see cref="HttpRequestException"/> with an inner <see cref="WebException"/> with status <see cref="WebExceptionStatus.ConnectionClosed"/>, itself with an inner <see cref="System.Net.Sockets.SocketException"/> with error code <c>10054</c> (<c>ConnectionReset</c>)</returns>
		public static Exception SimulateConnectionReset(string debugReason)
		{
			var sockEx = new System.Net.Sockets.SocketException(10054); // ConnectionReset
			var webEx = new System.Net.WebException("An existing connection was forcibly closed by the remote host", sockEx, WebExceptionStatus.ConnectionClosed, null);
			return new HttpRequestException($"An error occurred while sending the request. [{debugReason}]", webEx);
		}

		/// <summary>Create an exception that replicates a "connection actively refused" (the target answers SYN with RST: alive, but not accepting this connection)</summary>
		/// <param name="hostName">Name of the remote host (part of the exception message)</param>
		/// <param name="port">Port of the service (part of the exception message)</param>
		/// <param name="debugReason">Text description of the cause of this error (for troubleshooting)</param>
		/// <returns>Returns an <see cref="HttpRequestException"/> with an inner <see cref="WebException"/> with status <see cref="WebExceptionStatus.ConnectFailure"/>, itself with an inner <see cref="System.Net.Sockets.SocketException"/> with error code <c>10061</c> (<c>ConnectionRefused</c>)</returns>
		public static Exception SimulateConnectionRefused(string hostName, int port, string debugReason)
		{
			var sockEx = new System.Net.Sockets.SocketException(10061); // ConnectionRefused
			var webEx = new System.Net.WebException($"No connection could be made because the target machine actively refused it {hostName}:{port}", sockEx, WebExceptionStatus.ConnectFailure, null);
			return new HttpRequestException($"An error occurred while sending the request. [{debugReason}]", webEx);
		}

		/// <inheritdoc />
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			// The transport is target-agnostic: nothing about the destination is captured at construction, so the request must
			// carry an absolute URI (HttpClient resolves relative URIs against its BaseAddress before the handler runs). A bare
			// invoker with a relative/missing URI has no base to resolve against - fail loudly rather than silently mis-route.
			var uri = request.RequestUri;
			if (uri is null || !uri.IsAbsoluteUri)
			{
				throw new InvalidOperationException("The virtual transport requires an absolute request URI (set HttpClient.BaseAddress or send an absolute URI).");
			}

			// From the host name in the URI of the request, we will check:
			// - if the remote host "exists" in the virtual network topology,
			// - if we can resolve this into an IP address,
			// - if we know the network location that correspond to this IP address,
			// - if the source host can reach this network location,
			// - if the remote host is offline or online
			// - if the port on the remote host is bound to any HTTP service
			// If all the conditions are met, then we will generate a virtual http handler that invokes that service.
			// If not, then we will throw an exception that attempts to replicate the actual exception that would happen in "real life".

			string hostName = uri.DnsSafeHost;
			var host = this.Map.FindHost(hostName);
			if (host == null)
			{ // this host is not defined in the network map: loud if a real name leaked, quiet if it is an intended Cut or a raw IP
				this.Map.Topology.ClassifyUnresolvedName(hostName);
				throw SimulateNameResolutionError(hostName, $"Found no matching host for name '{hostName}' visible from simulated host '{this.Map.Host.Id}' ({this.Map.Host.Fqdn})");
			}

			// The in-process virtual transport has no real socket, so the server's HttpContext.Connection.RemoteIpAddress
			// (and therefore gRPC's ServerCallContext.Peer) would be unset - making every client look like the same "unknown"
			// peer. Tag the request with this host's address as an X-SBK-ORIGIN header so VirtualNetworkProxyMiddleware can
			// reconstruct RemoteIpAddress/RemotePort on the server side (the "Forwarded-For" trick). We only add it when the
			// caller did not already set it: REST/SignalR clients tag via BetterHttpClientOptions.DefaultRequestHeaders, but
			// the gRPC channel bypasses those (it uses the raw handler), so this is what makes distinct gRPC peers possible.
			if (!request.Headers.Contains("X-SBK-ORIGIN"))
			{
				// Use this host's own primary address as the simulated source. We deliberately do not use
				// GetPublicIPAddressForHost (which only resolves a source IP for same-network peers and returns null across
				// networks, e.g. @lan -> @cloud): for peer distinction any stable, unique-per-connection address works, and
				// the origin's own address + SourcePort is distinct across hosts and across connections from the same host.
				var originIp = this.Map.Host.Addresses.Length > 0 ? this.Map.Host.Addresses[0] : System.Net.IPAddress.Loopback;
				request.Headers.TryAddWithoutValidation(
					"X-SBK-ORIGIN",
					string.CreateInvariant($"\"{this.Map.Host.Id}\"; host=\"{this.Map.Host.Fqdn}\"; peer=\"{originIp}:{this.SourcePort}\"")
				);
			}

			if (host.Passthrough)
			{ // this is an actual real physical host, and the request will be sent "to the real world".
				// Reuse one cached real-network handler (see PassthroughHandler) instead of building a fresh handler + invoker
				// - and leaking its socket pool - on every request. The invoker is a cheap throwaway wrapper; disposeHandler:
				// false keeps the cached handler alive across calls.
				var invoker = new HttpMessageInvoker(GetOrCreatePassthroughHandler(), disposeHandler: false);
				return invoker.SendAsync(request, cancellationToken);
			}

			// attempt to create a path from this host to the remote host
			// - "local" corresponds to the local network adapter by which the request would be sent
			// - "remote" corresponds to the remote network adapter on which the request would arrive
			// - if they are both the same, it means they are on the same physical network (or both localhost)
			var (local, remote) = this.Map.FindNetworkPath(host, hostName);

			if (local != null && remote != null)
			{ // we found a valid path through the virtual network!

				// Offline/started state is resolved per-request against the live host, so a client held across a node stop/start
				// sees the outage (and the recovery) on its very next request. This now runs on every path, not just non-LAN
				// hops: a stopped node tears down its listeners and drops off the network in every direction - previously a
				// stopped host reached over the LAN leaked the binding's "server not ready" error instead of a network fault.
				// The simulated fault shapes are unchanged.
				if (this.Map.Host.Offline)
				{ // the local host has no network -> it cannot send anything
					//TODO: maybe this would be a different error? if the local host has no online network adapter, the error may be different

					// => for now, simply simulate a generic connection timeout
					throw SimulateConnectFailure($"Local virtual host '{this.Map.Host.Id}' is currently marked as offline and cannot send any request to remote host {host.Id}.");
				}

				if (host.Offline)
				{ // the remote host is offline (stopped? rebooting? disconnected from ethernet/Wi-Fi?)

					//TODO: depending on the situation, we should either simulate a name resolution failure, OR a tcp connect timeout:
					// - if the DNS entry for the host is statically assigned, OR the caller still as the IP in cache from an earlier query, it would attempt to connect with the remote host, and fail with a timeout.
					// - if the host use DHCP, and/or has a very short TTL, and/or use WINS, then the caller would fail with a name resolution error.

					// => for now, simply assume that the DNS is static and/or already cached, and simulate a socket connection timeout (ie: the host was alive at some point and now suddenly became offline)
					throw SimulateConnectFailure($"Remote virtual host '{host.Id}' is currently marked as offline and will not respond to any request.");
				}

				// The link itself may be cut, directionally (see VirtualNetworkTopology.Cut): resolved per-request too, like
				// the offline state above, so a cut/restore takes effect on the very next request of a held client. The edge
				// object is long-lived (created on first use) because its CutToken must be capturable by connections opened
				// while the edge is still healthy - a later Severed cut aborts them through it.
				var edge = this.Map.Topology.GetOrCreateCutEdge(this.Map.Host.Id, host.Id);
				var fault = edge.ActiveFault;
				if (fault is not null)
				{
					switch (fault.Kind)
					{
						case VirtualNetworkFaultKind.Severed:
						{ // something in the path is slamming new connections shut
							throw SimulateConnectionReset($"The virtual link from '{this.Map.Host.Id}' to '{host.Id}' is cut (severed), and resets new connections.");
						}
						case VirtualNetworkFaultKind.Refused:
						{ // the target answers, but with an RST on the SYN
							throw SimulateConnectionRefused(hostName, uri.Port, $"The virtual link from '{this.Map.Host.Id}' to '{host.Id}' is cut (refused), and rejects new connections.");
						}
						case VirtualNetworkFaultKind.NameResolution:
						{ // the name no longer resolves from this side
							throw SimulateNameResolutionError(hostName, $"The virtual link from '{this.Map.Host.Id}' to '{host.Id}' is cut (dns), and the name no longer resolves.");
						}
						case VirtualNetworkFaultKind.Blackhole:
						{ // packets vanish: the attempt parks silently (no error), racing its connect budget - measured on the
						  // topology's (virtualizable) clock - against a restore of the edge
							return ConnectThroughBlackholedEdgeAsync(fault, edge, request, hostName, cancellationToken);
						}
						default:
						{
							throw new NotSupportedException($"Virtual network fault kind '{fault.Kind}' is not supported yet.");
						}
					}
				}

				// ask the remote host if it can respond on the specified port
				int port = uri.Port;
				var factory = host.FindHandler(remote, port);
				if (factory != null)
				{
					var handler = factory();
					// apply only the socket-level knobs to the target's in-memory handler; the filters (and packet capture) wrap
					// above this transport, in the pipeline, and must not be re-applied here - that used to double-wrap them.
					handler = this.Options.ConfigureTransport(handler);
					var invoker = new HttpMessageInvoker(handler);

					// Link the call to both endpoints' "online" tokens, so that if either host goes offline mid-flight, the
					// in-flight request - and, for a long-lived gRPC duplex stream, the whole connection in both directions -
					// is aborted, like a severed TCP link. The Offline checks above only reject new connections; this is what
					// severs established ones (the connect path never re-runs for a live stream). Tokens are captured here, so
					// a later offline/online cycle leaves this connection aborted (latched) while a freshly-opened one uses
					// the renewed token. The edge's CutToken joins them, so a directional Severed cut aborts the established
					// streams that were initiated over this edge (and only those - the reverse direction keeps flowing).
					var (localOnline, remoteOnline, edgeCut) = (this.Map.Host.OnlineToken, host.OnlineToken, edge.CutToken);
					var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, localOnline, remoteOnline, edgeCut);

					// The byte flow of the established connection is gated per direction, so a Blackhole cut landing later
					// silences it without erroring anything: request bytes flow over this edge (from -> to), response bytes
					// flow over the reverse edge (to -> from). A gated read/write parks (the connection looks alive), then
					// fails with a read/write timeout when the fault's notice window elapses on the topology's clock.
					var reverseEdge = this.Map.Topology.GetOrCreateCutEdge(host.Id, this.Map.Host.Id);
					if (request.Content is not null)
					{
						request.Content = new FaultGatedContent(request.Content, edge, this.Map.Topology, localOnline, remoteOnline);
					}

					// `linked` registers callbacks on the hosts' long-lived OnlineTokens, so it must be disposed or they pile
					// up. It has to outlive SendAsync (a streaming body is read after the headers return), so we release it when
					// the body is done: its read stream ends/errors/disposes, or the response is disposed (see SendAndReleaseAsync).
					// cancellationToken (the caller's own token, as opposed to `linked`, which also folds in the hosts' internal
					// online/cut tokens) is passed through separately, so a mid-flight cancellation can be given the canonical shape.
					return SendAndReleaseAsync(invoker, request, linked, cancellationToken, edge, reverseEdge, this.Map.Topology, localOnline, remoteOnline, edgeCut);
				}

				throw SimulatePortNotBoundFailure(hostName, port, $"Found no port {port} bound on location '{remote}' of target host '{host.Id}', visible from host '{this.Map.Host.Id}' ({this.Map.Host.Fqdn})");
			}

			// we don't have a valid path between the local and remote host
			if (IPAddress.TryParse(hostName, out var ip))
			{ // request included the IP ("https://1.2.3.4/...") so it would fail with a socket connection timeout or maybe a "bad gateway"
				throw SimulateConnectFailure($"Found not matching host for IP {ip} visible from host '{this.Map.Host.Id}' ({this.Map.Host.Fqdn})");
			}
			else
			{ // request included a host name ("https://somehost/...") so it would most probably fail the name resolution
				throw SimulateNameResolutionError(hostName, $"Found no matching host for name '{hostName}' visible from simulated host '{this.Map.Host.Id}' ({this.Map.Host.Fqdn})");
			}
		}

		/// <summary>Parks a connection attempt over a blackholed edge: silence first, then a lazily-manufactured timeout.</summary>
		/// <remarks>
		/// <para>This is the park-then-throw pattern: the fault injector supplies silence only, and the timeout is the
		/// victim's own budget (<see cref="VirtualNetworkFault.ConnectTimeout"/>), manufactured in its own call stack when
		/// the topology's clock crosses the deadline - never a deferred <c>Cancel()</c> (wrong shape, wrong owner, wrong
		/// scope). Under a frozen fake clock the attempt stays parked forever, which is the silence; the test cranks
		/// virtual time to make the timeout "pop up".</para>
		/// <para>If the edge is restored before the budget elapses, the attempt proceeds like a SYN retransmit that finally
		/// lands: it re-enters the full per-request decision tree (the network may have changed again while parked).</para>
		/// </remarks>
		private async Task<HttpResponseMessage> ConnectThroughBlackholedEdgeAsync(VirtualNetworkFault fault, VirtualNetworkCutEdge edge, HttpRequestMessage request, string hostName, CancellationToken cancellationToken)
		{
			var restored = edge.WhenRestored;
			var deadline = Task.Delay(fault.ConnectTimeout, this.Map.Topology.Time, cancellationToken);
			var winner = await Task.WhenAny(deadline, restored).ConfigureAwait(false);
			if (winner == restored)
			{ // the cable was plugged back in before the budget ran out
				return await SendAsync(request, cancellationToken).ConfigureAwait(false);
			}
			await deadline.ConfigureAwait(false); // propagates the caller's own cancellation, if that is what completed it
			throw SimulateConnectFailure($"The virtual link from '{this.Map.Host.Id}' towards '{hostName}' is blackholed: the connection attempt timed out after {fault.ConnectTimeout}.");
		}

		/// <summary>Sends the request and releases <paramref name="linked"/> (unlinking it from the hosts' long-lived
		/// OnlineTokens) when the response is disposed. The linked source must outlive <c>SendAsync</c> (a streaming body is
		/// read after the headers return), so its lifetime is tied to the response rather than to this call.</summary>
		/// <remarks>NOTE: this still relies on the consumer disposing the response. A long-lived connection whose consumer
		/// never disposes its response (e.g. a SignalR connection kept open for the host's whole life) holds its linked
		/// source until GC. That is bounded (one per live connection) and not a per-request leak - completed and
		/// reconnected calls release deterministically. Releasing those at host-teardown would require either the sinks
		/// disposing their calls/connections, or a host-teardown signal plumbed into the virtual transport.</remarks>
		private static async Task<HttpResponseMessage> SendAndReleaseAsync(HttpMessageInvoker invoker, HttpRequestMessage request, CancellationTokenSource linked, CancellationToken callerCancellationToken, VirtualNetworkCutEdge edge, VirtualNetworkCutEdge reverseEdge, VirtualNetworkTopology topology, CancellationToken localOnline, CancellationToken remoteOnline, CancellationToken edgeCut)
		{
			HttpResponseMessage response;
			try
			{
				response = await invoker.SendAsync(request, linked.Token).ConfigureAwait(false);
			}
			catch (Exception) when (callerCancellationToken.IsCancellationRequested)
			{ // the caller's own token fired during the inner send: normalize to the canonical shape, whatever the inner exception was
				linked.Dispose();
				throw new OperationCanceledException(callerCancellationToken);
			}
			catch
			{ // SendAsync faulted before ownership was handed off, for a reason other than the caller's own cancellation -> release now
				linked.Dispose();
				throw;
			}

			// A real socket transport surfaces a mid-flight cancellation as an OperationCanceledException from SendAsync; the
			// in-memory transport (TestHost-backed) can instead complete the inner send normally and defer the abort into the
			// response body, which the caller would then observe as an HttpRequestException from content buffering. Restore
			// the canonical shape here, but only for the caller's own token: `linked` also folds in the hosts' internal
			// online/cut tokens, and those must keep producing their own (different) failure shapes.
			if (callerCancellationToken.IsCancellationRequested)
			{
				response.Dispose();
				linked.Dispose();
				throw new OperationCanceledException(callerCancellationToken);
			}

			if (response.StatusCode == HttpStatusCode.SwitchingProtocols)
			{ // an upgraded connection (WebSocket): a single stream carries the bytes of both directions, and outlives the request
				var inner = await response.Content.ReadAsStreamAsync(CancellationToken.None).ConfigureAwait(false);
				response.Content = new UpgradedContent(new UpgradedStream(inner, readEdge: reverseEdge, writeEdge: edge, topology, localOnline, remoteOnline, edgeCut));
				linked.Dispose(); // the new stream watches the network by itself, and the token of the caller only covers the handshake
				return response;
			}

			if (response.Content is not null)
			{
				// gate the response bytes against the reverse edge (they flow target -> source), then tie the linked
				// source's release to the (outermost) content lifetime
				response.Content = new ReleasingContent(new FaultGatedContent(response.Content, reverseEdge, topology, localOnline, remoteOnline), linked);
			}
			else
			{ // no body to attach the lifetime to -> release now
				linked.Dispose();
			}
			return response;
		}

		/// <inheritdoc />
		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				this.PassthroughHandler?.Dispose();
				this.PassthroughHandler = null;
			}
			base.Dispose(disposing);
		}

		/// <summary>Forwards an <see cref="HttpContent"/> while gating its byte flow on the state of one directional edge of the virtual network, and on the state of the two hosts.</summary>
		/// <remarks>Wrapped around every virtual request/response body, so that a <see cref="VirtualNetworkFaultKind.Blackhole"/> cut landing later (mid-stream) can silence the flow: while the edge is healthy the gate is a single volatile read per operation.</remarks>
		private sealed class FaultGatedContent : HttpContent
		{
			private readonly HttpContent Inner;
			private readonly VirtualNetworkCutEdge Edge;
			private readonly VirtualNetworkTopology Topology;
			private readonly CancellationToken LocalOnline;
			private readonly CancellationToken RemoteOnline;

			/// <param name="inner">Body to forward</param>
			/// <param name="edge">Directional edge that the bytes cross</param>
			/// <param name="topology">Topology of the virtual network, for its clock</param>
			/// <param name="localOnline">Online token of the host that opened the connection, captured when it opened</param>
			/// <param name="remoteOnline">Online token of the host that accepted the connection, captured when it opened</param>
			public FaultGatedContent(HttpContent inner, VirtualNetworkCutEdge edge, VirtualNetworkTopology topology, CancellationToken localOnline, CancellationToken remoteOnline)
			{
				this.Inner = inner;
				this.Edge = edge;
				this.Topology = topology;
				this.LocalOnline = localOnline;
				this.RemoteOnline = remoteOnline;
				foreach (var header in inner.Headers)
				{
					this.Headers.TryAddWithoutValidation(header.Key, header.Value);
				}
			}

			// the inner content pushes its bytes (CopyToAsync -> inner.SerializeToStreamAsync) into a write-gated view of
			// the destination, so a duplex/streaming body that keeps writing for the connection's whole life parks on the
			// gate the moment the edge is blackholed
			protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => this.Inner.CopyToAsync(new FaultGateStream(stream, this.Edge, this.Topology, this.LocalOnline, this.RemoteOnline, leaveInnerOpen: true));

			protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) => this.Inner.CopyToAsync(new FaultGateStream(stream, this.Edge, this.Topology, this.LocalOnline, this.RemoteOnline, leaveInnerOpen: true), cancellationToken);

			// the consumer pulls the bytes through a read-gated view of the inner stream
			protected override async Task<Stream> CreateContentReadStreamAsync() => new FaultGateStream(await this.Inner.ReadAsStreamAsync().ConfigureAwait(false), this.Edge, this.Topology, this.LocalOnline, this.RemoteOnline, leaveInnerOpen: false);

			protected override bool TryComputeLength(out long length)
			{
				var len = this.Inner.Headers.ContentLength;
				length = len ?? 0;
				return len.HasValue;
			}

			protected override void Dispose(bool disposing)
			{
				if (disposing)
				{
					this.Inner.Dispose();
				}
				base.Dispose(disposing);
			}
		}

		/// <summary>Stream wrapper that consults the state of one directional edge before every read/write, parking the operation while the edge is blackholed.</summary>
		/// <remarks>
		/// <para>The park-then-throw pattern, applied to established connections: a blackholed edge makes reads/writes park
		/// silently (no error - the connection looks alive, there are just no bytes), racing the fault's
		/// <see cref="VirtualNetworkFault.NoticeAfter"/> window - measured on the topology's (virtualizable) clock - against
		/// a restore of the edge. The deadline manufactures the classic read/write timeout shape (an <see cref="IOException"/>
		/// carrying a <see cref="System.Net.Sockets.SocketException"/>(TimedOut)) in the victim's own call stack; a restore
		/// resumes the operation with the data that piled up, like a link flap that healed.</para>
		/// <para>A read already awaiting inside the in-process pipe when the cut lands may still deliver one buffered chunk
		/// (same as bytes already in the kernel buffer when a real cable is yanked); every subsequent operation parks.</para>
		/// </remarks>
		private sealed class FaultGateStream : Stream
		{
			private readonly Stream Inner;
			private readonly VirtualNetworkCutEdge Edge;
			private readonly VirtualNetworkTopology Topology;
			private readonly bool LeaveInnerOpen;
			private readonly CancellationToken LocalOnline;
			private readonly CancellationToken RemoteOnline;

			public FaultGateStream(Stream inner, VirtualNetworkCutEdge edge, VirtualNetworkTopology topology, CancellationToken localOnline, CancellationToken remoteOnline, bool leaveInnerOpen)
			{
				this.Inner = inner;
				this.Edge = edge;
				this.Topology = topology;
				this.LocalOnline = localOnline;
				this.RemoteOnline = remoteOnline;
				this.LeaveInnerOpen = leaveInnerOpen;
			}

			/// <summary>Throws when one of the two hosts went offline since the connection opened</summary>
			/// <remarks>The cut of a host aborts its connections one callback at a time. Code woken by an earlier callback can still write on a
			/// connection whose own callback did not run yet. The token of the host is cancelled before any callback runs, so this check stops those bytes.</remarks>
			private void ThrowIfHostOffline()
			{
				if (this.LocalOnline.IsCancellationRequested) throw new OperationCanceledException(this.LocalOnline);
				if (this.RemoteOnline.IsCancellationRequested) throw new OperationCanceledException(this.RemoteOnline);
			}

			private static IOException SimulateReadTimeout() => new("Unable to read data from the transport connection: the read operation timed out.", new System.Net.Sockets.SocketException(10060));

			private static IOException SimulateWriteTimeout() => new("Unable to write data to the transport connection: the write operation timed out.", new System.Net.Sockets.SocketException(10060));

			/// <summary>Parks while the edge is blackholed; throws the read/write timeout shape if the notice window elapses (on virtual time) before a restore.</summary>
			private async ValueTask GateAsync(bool writing, CancellationToken ct)
			{
				ThrowIfHostOffline();
				var fault = this.Edge.ActiveFault;
				while (fault is { Kind: VirtualNetworkFaultKind.Blackhole })
				{
					var restored = this.Edge.WhenRestored;
					var deadline = Task.Delay(fault.NoticeAfter ?? Timeout.InfiniteTimeSpan, this.Topology.Time, ct);
					var winner = await Task.WhenAny(deadline, restored).ConfigureAwait(false);
					if (winner != restored)
					{
						await deadline.ConfigureAwait(false); // propagates the caller's own cancellation, if that is what completed it
						throw writing ? SimulateWriteTimeout() : SimulateReadTimeout();
					}
					fault = this.Edge.ActiveFault; // the edge may have been cut again while we were parked
				}
				// Severed cuts ride the connection's linked CutToken (the whole stream aborts); the other kinds do not affect established connections
			}

			public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
			{
				await GateAsync(writing: false, cancellationToken).ConfigureAwait(false);
				int read = await this.Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
				// a read that waited across the cut of a host may complete with bytes written after the cut: they never arrive
				ThrowIfHostOffline();
				return read;
			}

			public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

			public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
			{
				await GateAsync(writing: true, cancellationToken).ConfigureAwait(false);
				await this.Inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
			}

			public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

			public override async Task FlushAsync(CancellationToken cancellationToken)
			{
				await GateAsync(writing: true, cancellationToken).ConfigureAwait(false);
				await this.Inner.FlushAsync(cancellationToken).ConfigureAwait(false);
			}

			// the virtual transport stack is async end-to-end; the sync entry points exist only to satisfy the Stream
			// contract for exotic consumers, and pay sync-over-async through the same gate
			public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

			public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

			public override void Flush() => FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

			public override bool CanRead => this.Inner.CanRead;

			public override bool CanWrite => this.Inner.CanWrite;

			public override bool CanSeek => false;

			public override long Length => this.Inner.Length;

			public override long Position
			{
				get => this.Inner.Position;
				set => throw new NotSupportedException();
			}

			public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

			public override void SetLength(long value) => throw new NotSupportedException();

			protected override void Dispose(bool disposing)
			{
				if (disposing && !this.LeaveInnerOpen)
				{
					this.Inner.Dispose();
				}
				base.Dispose(disposing);
			}

			public override async ValueTask DisposeAsync()
			{
				if (!this.LeaveInnerOpen)
				{
					await this.Inner.DisposeAsync().ConfigureAwait(false);
				}
				await base.DisposeAsync().ConfigureAwait(false);
			}
		}

		/// <summary>Stream of an upgraded connection (WebSocket), subject to the faults of the virtual network in both directions</summary>
		/// <remarks>
		/// <para>Each direction crosses its own edge. While its edge is blackholed, a read or a write waits in silence, then fails with a timeout after <see cref="VirtualNetworkFault.NoticeAfter"/>. The bytes that a pending read receives during the blackhole are held until the edge is restored.</para>
		/// <para>When one of the two hosts goes offline, or when the edge used to open the connection is severed, the connection is reset: the pending operations and all the later ones fail with an <see cref="IOException"/> that carries a <see cref="System.Net.Sockets.SocketException"/> (<c>ConnectionReset</c>), and the server side is closed. They never fail with an <see cref="OperationCanceledException"/>, which a caller would read as its own cancellation.</para>
		/// <para>The stream stays registered with the two hosts and with the edge until the first of these events: it is disposed, the peer ends the connection, or the network resets it. A caller that drops an open connection without disposing it keeps this one registration until then.</para>
		/// </remarks>
		private sealed class UpgradedStream : Stream
		{

			public UpgradedStream(Stream inner, VirtualNetworkCutEdge readEdge, VirtualNetworkCutEdge writeEdge, VirtualNetworkTopology topology, CancellationToken localOnline, CancellationToken remoteOnline, CancellationToken edgeCut)
			{
				this.Inner = inner;
				this.ReadEdge = readEdge;
				this.WriteEdge = writeEdge;
				this.Topology = topology;
				this.NetworkCut = CancellationTokenSource.CreateLinkedTokenSource(localOnline, remoteOnline, edgeCut);
				this.NetworkCut.Token.UnsafeRegister(static state => ((UpgradedStream) state!).OnNetworkCut(), this);
			}

			private Stream Inner { get; }

			/// <summary>Edge crossed by the bytes that arrive from the remote host</summary>
			private VirtualNetworkCutEdge ReadEdge { get; }

			/// <summary>Edge crossed by the bytes sent to the remote host</summary>
			private VirtualNetworkCutEdge WriteEdge { get; }

			private VirtualNetworkTopology Topology { get; }

			/// <summary>Cancelled when the network resets this connection</summary>
			private CancellationTokenSource NetworkCut { get; }

			/// <summary>Completed when the network resets this connection</summary>
			private TaskCompletionSource Reset { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

			private bool IsReset => this.Reset.Task.IsCompleted;

			private void OnNetworkCut()
			{
				this.Reset.TrySetResult();
				// wakes up the pending operations, and closes the connection on the server
				this.Inner.Dispose();
			}

			private static IOException SimulateFailure(bool writing, System.Net.Sockets.SocketError error)
			{
				var cause = new System.Net.Sockets.SocketException((int) error);
				return new(writing ? $"Unable to write data to the transport connection: {cause.Message}" : $"Unable to read data from the transport connection: {cause.Message}", cause);
			}

			/// <summary>Waits while the edge is blackholed</summary>
			private async ValueTask WaitForEdgeAsync(VirtualNetworkCutEdge edge, bool writing, CancellationToken ct)
			{
				while (true)
				{
					if (this.IsReset) throw SimulateFailure(writing, System.Net.Sockets.SocketError.ConnectionReset);

					var restored = edge.WhenRestored; // must be read before the fault, or a restore between the two would be missed
					if (edge.ActiveFault is not { Kind: VirtualNetworkFaultKind.Blackhole } fault) return;

					using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
					var deadline = Task.Delay(fault.NoticeAfter ?? Timeout.InfiniteTimeSpan, this.Topology.Time, cts.Token);
					var winner = await Task.WhenAny(this.Reset.Task, restored, deadline).ConfigureAwait(false);
					if (winner == deadline)
					{
						await deadline.ConfigureAwait(false); // throws if the caller cancelled the operation
						throw SimulateFailure(writing, System.Net.Sockets.SocketError.TimedOut);
					}
					await cts.CancelAsync().ConfigureAwait(false); // releases the timer
				}
			}

			/// <inheritdoc />
			public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
			{
				await WaitForEdgeAsync(this.ReadEdge, writing: false, cancellationToken).ConfigureAwait(false);
				int read;
				try
				{
					read = await this.Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
				}
				catch (Exception) when (this.IsReset)
				{
					throw SimulateFailure(writing: false, System.Net.Sockets.SocketError.ConnectionReset);
				}
				// the edge may have changed while the read was waiting for these bytes
				await WaitForEdgeAsync(this.ReadEdge, writing: false, cancellationToken).ConfigureAwait(false);

				if (read == 0 && buffer.Length > 0)
				{ // the peer ended the connection
					this.NetworkCut.Dispose();
				}
				return read;
			}

			/// <inheritdoc />
			public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
			{
				await WaitForEdgeAsync(this.WriteEdge, writing: true, cancellationToken).ConfigureAwait(false);
				try
				{
					await this.Inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
				}
				catch (Exception) when (this.IsReset)
				{
					throw SimulateFailure(writing: true, System.Net.Sockets.SocketError.ConnectionReset);
				}
			}

			/// <inheritdoc />
			public override async Task FlushAsync(CancellationToken cancellationToken)
			{
				await WaitForEdgeAsync(this.WriteEdge, writing: true, cancellationToken).ConfigureAwait(false);
				try
				{
					await this.Inner.FlushAsync(cancellationToken).ConfigureAwait(false);
				}
				catch (Exception) when (this.IsReset)
				{
					throw SimulateFailure(writing: true, System.Net.Sockets.SocketError.ConnectionReset);
				}
			}

			/// <inheritdoc />
			public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

			/// <inheritdoc />
			public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

			/// <inheritdoc />
			public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

			/// <inheritdoc />
			public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

			/// <inheritdoc />
			public override void Flush() => FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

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

			/// <inheritdoc />
			protected override void Dispose(bool disposing)
			{
				if (disposing)
				{
					this.NetworkCut.Dispose();
					this.Inner.Dispose();
				}
				base.Dispose(disposing);
			}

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

		/// <summary>Forwards an <see cref="HttpContent"/> and disposes the linked token source when the content is disposed.</summary>
		private sealed class ReleasingContent : HttpContent
		{
			private readonly HttpContent Inner;
			private readonly CancellationTokenSource Linked;

			public ReleasingContent(HttpContent inner, CancellationTokenSource linked)
			{
				this.Inner = inner;
				this.Linked = linked;
				foreach (var header in inner.Headers)
				{
					this.Headers.TryAddWithoutValidation(header.Key, header.Value);
				}
			}

			protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => this.Inner.CopyToAsync(stream);

			protected override Task<Stream> CreateContentReadStreamAsync() => this.Inner.ReadAsStreamAsync();

			protected override bool TryComputeLength(out long length)
			{
				var len = this.Inner.Headers.ContentLength;
				length = len ?? 0;
				return len.HasValue;
			}

			protected override void Dispose(bool disposing)
			{
				if (disposing)
				{
					this.Inner.Dispose();
					this.Linked.Dispose();
				}
				base.Dispose(disposing);
			}
		}

	}

}

#endif
