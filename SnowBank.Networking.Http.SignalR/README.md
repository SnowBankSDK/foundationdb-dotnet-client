SnowBank SDK - SignalR over the HTTP Library
============================================

Connects SignalR clients through the named HTTP clients of `SnowBank.Networking.Http`.

By default, a SignalR client that uses WebSockets opens its connection with a `ClientWebSocket` of its own. This connection goes around the message handlers, the credentials, the TLS policy, the proxy and the packet capture of the application. `UseBetterHttpClient` sends all the traffic of the connection through a named client, whatever the transport.

```c#
builder.Services.AddBetterHttpClient("site", options => options.TrustServerCertificates(siteAuthority));

var connection = new HubConnectionBuilder()
	.WithUrl("https://api.example.com/chat", options =>
	{
		options.Transports = HttpTransportType.WebSockets;
		options.UseBetterHttpClient(services.GetRequiredService<IHttpMessageHandlerFactory>(), "site");
	})
	.Build();
```

To open a WebSocket without SignalR, use `HttpClient.ConnectWebSocketAsync` from `SnowBank.Networking.Http`.
