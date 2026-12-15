using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

var url = GetArg(args, "--url") ?? "ws://localhost:5001/ws/bookings";
var resourceId = GetArg(args, "--resource") ?? "4072-R1";
var token = GetArg(args, "--token") ?? Environment.GetEnvironmentVariable("JWT_TOKEN");

if (string.IsNullOrWhiteSpace(token))
{
    Console.Error.WriteLine("JWT token is required. Pass --token <jwt> or set JWT_TOKEN.");
    return 1;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

using var ws = new ClientWebSocket();
ws.Options.SetRequestHeader("Authorization", $"Bearer {token}");

Console.WriteLine($"Connecting to {url} ...");
try
{
    await ws.ConnectAsync(new Uri(url), cts.Token);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"WebSocket handshake failed: {ex.Message}");
    return 1;
}

Console.WriteLine($"Connected. Subscribing to resource '{resourceId}'...");
var subscribeJson = JsonSerializer.Serialize(new { action = "subscribe", resourceId });
await ws.SendAsync(Encoding.UTF8.GetBytes(subscribeJson), WebSocketMessageType.Text, true, cts.Token);

var buffer = new byte[4096];
try
{
    while (ws.State == WebSocketState.Open && !cts.IsCancellationRequested)
    {
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                Console.WriteLine($"Server closed connection: {result.CloseStatus} {result.CloseStatusDescription}");
                return 0;
            }
            ms.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        var message = Encoding.UTF8.GetString(ms.ToArray());
        Console.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] {message}");
    }
}
catch (OperationCanceledException)
{
    if (ws.State == WebSocketState.Open)
    {
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client exiting", CancellationToken.None);
    }
}

return 0;

static string? GetArg(string[] args, string name)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
        {
            return args[i + 1];
        }
    }
    return null;
}
