using System.Collections.Concurrent;
using System.Text.Json;
using HydroLink.Sdk;

namespace HydroLink.Alexa;

internal sealed record Reply(string status, JsonElement data);

internal interface IThreadmill : IDisposable
{
    Task<Reply> Execute(string channel, string command, JsonElement payload, CancellationToken token);
}

internal sealed class BusThreadmill : IThreadmill
{
    private const string Root = "threadmill/vrti/v1";
    private readonly IDataBus bus;
    private readonly IDisposable subscription;
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<Reply>> pending = new();

    public BusThreadmill(IDataBus bus)
    {
        this.bus = bus;
        subscription = bus.Subscribe(Root + "/reply", Receive);
    }

    private void Receive(DataEvent evt)
    {
        var value = evt.Value;
        if (evt.Topic != Root + "/reply" || evt.Source != "threadmill" ||
            value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
            !id.TryGetGuid(out var key) ||
            !value.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String ||
            status.GetString() is not ("ok" or "unavailable" or "rejected") ||
            !pending.TryGetValue(key, out var completion))
            return;

        var data = value.TryGetProperty("data", out var result) ? result.Clone() : JsonSerializer.SerializeToElement<object?>(null);
        completion.TrySetResult(new Reply(status.GetString()!, data));
    }

    public async Task<Reply> Execute(string channel, string command, JsonElement payload, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.TryAdd(id, completion);
        try
        {
            token.ThrowIfCancellationRequested();
            bus.Publish(Root + "/request", new
            {
                id, channel, command, payload, expiresAt = DateTimeOffset.UtcNow.AddSeconds(3)
            }, "hydro.alexa");
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
        }
        finally
        {
            pending.TryRemove(id, out _);
        }
    }

    public void Dispose()
    {
        subscription.Dispose();
        bus.Publish(Root + "/detach", new { channels = new[] { "ha", "skill" } }, "hydro.alexa");
    }
}

internal sealed class MockThreadmill : IThreadmill
{
    private bool autoWalk;
    private bool yawLock;
    private double speed;
    private double limit = 6;
    private double multiplier = 1;
    private double offset;
    private double? speedOverride;
    private string inputMode = "VRChatOSC";
    private readonly Dictionary<string, HashSet<string>> subscriptions = new()
    {
        ["ha"] = new(StringComparer.Ordinal),
        ["skill"] = new(StringComparer.Ordinal)
    };

    public Task<Reply> Execute(string channel, string command, JsonElement payload, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        switch (command)
        {
            case "ToggleAutoWalk": autoWalk = payload.GetBoolean(); break;
            case "ToggleYawLock": yawLock = payload.ValueKind == JsonValueKind.Null ? !yawLock : payload.GetBoolean(); break;
            case "SetTargetSpeed": speed = Math.Min(payload.GetDouble(), limit); break;
            case "SetSpeedLimit": limit = payload.GetDouble(); speed = Math.Min(speed, limit); break;
            case "SetAutoWalkSpeedMultiplier": multiplier = payload.GetDouble(); break;
            case "SetAutoWalkSpeedOffset": offset = payload.GetDouble(); break;
            case "SetAutoWalkSpeedOverride": speedOverride = payload.ValueKind == JsonValueKind.Null ? null : payload.GetDouble(); break;
            case "SetInputMode": inputMode = payload.GetString()!; break;
            case "EventSubscribe":
                foreach (var item in payload.EnumerateArray()) subscriptions[channel].Add(item.GetString()!);
                break;
            case "EventUnsubscribe":
                foreach (var item in payload.EnumerateArray()) subscriptions[channel].Remove(item.GetString()!);
                break;
        }

        object? data = command switch
        {
            "GetTreadmillState" or "SetTargetSpeed" or "SetSpeedLimit" => new { speed, limit, connected = false },
            "EventSubscribe" or "EventUnsubscribe" => subscriptions[channel].Order().ToArray(),
            "GetStatistics" or "ResetStatistics" => new { distanceKm = 0, steps = 0 },
            "GetHistoricMonthlyStats" or "GetHistoricDailyStats" or "GetHistoricSessions" => Array.Empty<object>(),
            _ => new { autoWalk, yawLock, multiplier, offset, speedOverride, inputMode }
        };
        return Task.FromResult(new Reply("ok", JsonSerializer.SerializeToElement(data)));
    }

    public void Dispose() { }
}
