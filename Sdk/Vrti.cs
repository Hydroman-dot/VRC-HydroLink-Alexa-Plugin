using System.Text.Json;

namespace HydroLink.Sdk;

public static class Vrti
{
    // Subscribe to provider/VRTI/raw before executing if the VRTI reply is needed.
    public static string Execute(IDataBus bus, string command, object? payload = null, Guid? refId = null)
    {
        var id = refId ?? Guid.NewGuid();
        JsonElement? result = null;
        using var subscription = bus.Subscribe("vrti/result/" + id, e => result = e.Value);
        bus.Publish("vrti/command", new { command, payload, refId = id }, "vrti-client");
        if (result is not {} reply) throw new InvalidOperationException("VRTI ist nicht verbunden.");
        var message = reply.GetProperty("message").GetString()!;
        if (!reply.GetProperty("ok").GetBoolean()) throw new InvalidOperationException(message);
        return message;
    }
}
