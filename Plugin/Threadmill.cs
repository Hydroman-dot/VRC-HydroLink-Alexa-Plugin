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
    private const string RawTopic = "provider/VRTI/raw";
    private readonly IDataBus bus;
    private readonly Func<IDataBus, string, object?, Guid?, string> execute;
    private readonly IDisposable subscription;
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<Reply>> pending = new();

    public BusThreadmill(IDataBus bus)
    {
        this.bus = bus;
        // The installer in 0.17.9 still caps the manifest minimum at 0.17.6.
        // Load the optional SDK method only when the live backend is selected.
        var method = typeof(IDataBus).Assembly.GetType("HydroLink.Sdk.Vrti")?.GetMethod(
            "Execute", [typeof(IDataBus), typeof(string), typeof(object), typeof(Guid?)]);
        if (method is null)
            throw new InvalidOperationException("VRTI-Livebetrieb benötigt HydroLink 0.17.9 oder neuer.");
        execute = method.CreateDelegate<Func<IDataBus, string, object?, Guid?, string>>();
        subscription = bus.Subscribe(RawTopic, Receive);
    }

    private void Receive(DataEvent evt)
    {
        var value = evt.Value;
        if (evt.Topic != RawTopic ||
            value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("refId", out var id) || id.ValueKind != JsonValueKind.String ||
            !id.TryGetGuid(out var key) ||
            !pending.TryGetValue(key, out var completion))
            return;

        if (!value.TryGetProperty("payload", out var result))
            return;

        JsonElement data;
        if (result.ValueKind == JsonValueKind.String)
        {
            try
            {
                using var document = JsonDocument.Parse(result.GetString()!);
                data = document.RootElement.Clone();
            }
            catch (JsonException) { return; }
        }
        else
        {
            data = result.Clone();
        }
        completion.TrySetResult(new Reply("ok", data));
    }

    public async Task<Reply> Execute(string channel, string command, JsonElement payload, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.TryAdd(id, completion);
        try
        {
            token.ThrowIfCancellationRequested();
            string message;
            try
            {
                message = execute(bus, command, payload.ValueKind == JsonValueKind.Null ? null : payload, id);
            }
            catch (InvalidOperationException ex)
            {
                return new Reply("rejected", JsonSerializer.SerializeToElement(new { message = ex.Message }));
            }

            if (!command.StartsWith("Get", StringComparison.Ordinal))
                return new Reply("ok", JsonSerializer.SerializeToElement(new { message, acknowledgement = "hydrolink" }));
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
            case "Start": speed = Math.Min(payload.GetDouble(), limit); break;
            case "Stop": speed = 0; break;
            case "SetTargetSpeed": if (speed > 0) speed = Math.Min(payload.GetDouble(), limit); break;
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
            "GetTreadmillState" or "Start" or "Stop" or "SetTargetSpeed" or "SetSpeedLimit" => new { speed, limit, connected = false },
            "EventSubscribe" or "EventUnsubscribe" => subscriptions[channel].Order().ToArray(),
            "GetStatistics" or "ResetStatistics" => new { distanceKm = 0, steps = 0 },
            "GetHistoricMonthlyStats" or "GetHistoricDailyStats" or "GetHistoricSessions" => Array.Empty<object>(),
            _ => new { autoWalk, yawLock, multiplier, offset, speedOverride, inputMode }
        };
        return Task.FromResult(new Reply("ok", JsonSerializer.SerializeToElement(data)));
    }

    public void Dispose() { }
}
