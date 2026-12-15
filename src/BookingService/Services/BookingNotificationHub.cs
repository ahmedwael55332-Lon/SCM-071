using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using TicketCapacity.Grpc;

namespace BookingService.Services;

public sealed record BookingEventNotification(
    string TransactionId,
    string ResourceId,
    string EventType,
    int RemainingCapacity,
    int Seats,
    string Status)
{
    public string Type => "event";
    public string TimestampUtc { get; } = DateTimeOffset.UtcNow.ToString("O");
}

public sealed class BookingNotificationHub(
    TicketCapacity.Grpc.TicketCapacityService.TicketCapacityServiceClient grpcClient,
    ILogger<BookingNotificationHub> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private sealed class ClientConnection(WebSocket socket)
    {
        public WebSocket Socket { get; } = socket;
        public SemaphoreSlim SendLock { get; } = new(1, 1);
        public HashSet<string> SubscribedResources { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly ConcurrentDictionary<string, ClientConnection> _connections = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _resourceSubscribers =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task HandleConnectionAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                code = "WEBSOCKET_REQUIRED",
                message = "Expected a WebSocket upgrade request."
            });
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var connectionId = Guid.NewGuid().ToString("N");
        var client = new ClientConnection(socket);
        _connections[connectionId] = client;

        logger.LogInformation("WebSocket client {ConnectionId} connected (User={User})",
            connectionId, context.User.Identity?.Name ?? "anonymous");

        try
        {
            var buffer = new byte[4096];
            while (socket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), context.RequestAborted);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseQuietlyAsync(socket);
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                    if (ms.Length > 16 * 1024)
                    {
                        await SendJsonAsync(client, new
                        {
                            type = "error",
                            code = "MESSAGE_TOO_LARGE",
                            message = "Subscription message exceeds 16 KB limit."
                        }, context.RequestAborted);
                        break;
                    }
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    await SendJsonAsync(client, new
                    {
                        type = "error",
                        code = "UNSUPPORTED_FRAME",
                        message = "Only UTF-8 JSON text messages are supported."
                    }, context.RequestAborted);
                    continue;
                }

                var rawMessage = Encoding.UTF8.GetString(ms.ToArray());
                await ProcessClientMessageAsync(connectionId, client, rawMessage, context.RequestAborted);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown or client abort
        }
        catch (WebSocketException ex)
        {
            logger.LogDebug(ex, "WebSocket {ConnectionId} closed unexpectedly", connectionId);
        }
        finally
        {
            RemoveConnection(connectionId, client);
        }
    }

    public async Task NotifyAsync(BookingEventNotification notification, CancellationToken cancellationToken = default)
    {
        if (!_resourceSubscribers.TryGetValue(notification.ResourceId, out var subscriberIds) || subscriberIds.IsEmpty)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            type = notification.Type,
            transactionId = notification.TransactionId,
            resourceId = notification.ResourceId,
            eventType = notification.EventType,
            remainingCapacity = notification.RemainingCapacity,
            seats = notification.Seats,
            status = notification.Status,
            timestampUtc = notification.TimestampUtc
        }, JsonOptions);

        var tasks = new List<Task>();
        foreach (var connectionId in subscriberIds.Keys)
        {
            if (_connections.TryGetValue(connectionId, out var client) && client.Socket.State == WebSocketState.Open)
            {
                tasks.Add(SendRawAsync(client, payload, cancellationToken));
            }
        }

        if (tasks.Count > 0)
        {
            await Task.WhenAll(tasks);
        }
    }

    private async Task ProcessClientMessageAsync(
        string connectionId,
        ClientConnection client,
        string rawMessage,
        CancellationToken cancellationToken)
    {
        ClientCommand? cmd;
        try
        {
            cmd = JsonSerializer.Deserialize<ClientCommand>(rawMessage, JsonOptions);
        }
        catch (JsonException)
        {
            await SendJsonAsync(client, new
            {
                type = "error",
                code = "INVALID_JSON",
                message = "Payload must be valid JSON with 'action' and 'resourceId'."
            }, cancellationToken);
            return;
        }

        if (cmd is null || string.IsNullOrWhiteSpace(cmd.Action))
        {
            await SendJsonAsync(client, new
            {
                type = "error",
                code = "INVALID_ACTION",
                message = "Field 'action' is required ('subscribe' or 'unsubscribe')."
            }, cancellationToken);
            return;
        }

        var action = cmd.Action.Trim().ToLowerInvariant();
        if (action is not ("subscribe" or "unsubscribe"))
        {
            await SendJsonAsync(client, new
            {
                type = "error",
                code = "INVALID_ACTION",
                message = $"Unsupported action '{cmd.Action}'. Supported actions: 'subscribe', 'unsubscribe'."
            }, cancellationToken);
            return;
        }

        if (string.IsNullOrWhiteSpace(cmd.ResourceId))
        {
            await SendJsonAsync(client, new
            {
                type = "error",
                code = "INVALID_RESOURCE_ID",
                message = "Field 'resourceId' is required."
            }, cancellationToken);
            return;
        }

        var requestedResourceId = cmd.ResourceId.Trim();

        if (action == "unsubscribe")
        {
            if (_resourceSubscribers.TryGetValue(requestedResourceId, out var subs))
            {
                subs.TryRemove(connectionId, out _);
            }
            lock (client.SubscribedResources)
            {
                client.SubscribedResources.Remove(requestedResourceId);
            }

            await SendJsonAsync(client, new
            {
                type = "ack",
                action = "unsubscribe",
                resourceId = requestedResourceId,
                message = $"Unsubscribed from resource '{requestedResourceId}'."
            }, cancellationToken);
            return;
        }

        AvailabilityResponse availability;
        try
        {
            availability = await grpcClient.GetAvailabilityAsync(new GetAvailabilityRequest
            {
                ResourceId = requestedResourceId
            }, cancellationToken: cancellationToken);
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.InvalidArgument)
        {
            await SendJsonAsync(client, new
            {
                type = "error",
                code = "INVALID_RESOURCE_ID",
                message = ex.Status.Detail
            }, cancellationToken);
            return;
        }
        catch (RpcException)
        {
            await SendJsonAsync(client, new
            {
                type = "error",
                code = "CAPACITY_SERVICE_UNAVAILABLE",
                message = "Could not verify resource because TicketCapacityService is unavailable."
            }, cancellationToken);
            return;
        }

        var subscribers = _resourceSubscribers.GetOrAdd(availability.ResourceId,
            _ => new ConcurrentDictionary<string, byte>());
        subscribers[connectionId] = 0;

        lock (client.SubscribedResources)
        {
            client.SubscribedResources.Add(availability.ResourceId);
        }

        await SendJsonAsync(client, new
        {
            type = "ack",
            action = "subscribe",
            resourceId = availability.ResourceId,
            availableCapacity = availability.AvailableCapacity,
            message = $"Subscribed to resource '{availability.ResourceId}'."
        }, cancellationToken);
    }

    private void RemoveConnection(string connectionId, ClientConnection client)
    {
        _connections.TryRemove(connectionId, out _);
        List<string> resources;
        lock (client.SubscribedResources)
        {
            resources = client.SubscribedResources.ToList();
            client.SubscribedResources.Clear();
        }

        foreach (var resId in resources)
        {
            if (_resourceSubscribers.TryGetValue(resId, out var subs))
            {
                subs.TryRemove(connectionId, out _);
            }
        }

        client.SendLock.Dispose();
    }

    private static async Task SendJsonAsync(ClientConnection client, object payload, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        await SendRawAsync(client, json, cancellationToken);
    }

    private static async Task SendRawAsync(ClientConnection client, string json, CancellationToken cancellationToken)
    {
        if (client.Socket.State != WebSocketState.Open) return;

        var bytes = Encoding.UTF8.GetBytes(json);
        await client.SendLock.WaitAsync(cancellationToken);
        try
        {
            if (client.Socket.State == WebSocketState.Open)
            {
                await client.Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken);
            }
        }
        catch
        {
            // Ignore send failures on closing sockets
        }
        finally
        {
            client.SendLock.Release();
        }
    }

    private static async Task CloseQuietlyAsync(WebSocket socket)
    {
        try
        {
            if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
            }
        }
        catch
        {
            // Ignore close handshake errors
        }
    }

    private sealed class ClientCommand
    {
        public string? Action { get; set; }
        public string? ResourceId { get; set; }
    }
}
