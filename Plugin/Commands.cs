using System.Text.Json;

namespace HydroLink.Alexa;

internal sealed record Command(string Vrti, Func<JsonElement, bool> Valid);

internal static class Commands
{
    internal static readonly Dictionary<string, Command> Catalog = new(StringComparer.Ordinal)
    {
        ["EventSubscribe"] = new("EventSubscribe", EventNames),
        ["EventUnsubscribe"] = new("EventUnsubscribe", EventNames),
        ["GetTreadmillState"] = new("GetTreadmillState", Empty),
        ["SetTargetSpeed"] = new("SetTargetSpeed", v => Number(v, 0, 6)),
        ["SetSpeedLimit"] = new("SetSpeedLimit", v => Number(v, 0, 6)),
        ["GetAutoWalkSettings"] = new("GetAutoWalkSettings", Empty),
        ["ToggleAutoWalk"] = new("ToggleAutoWalk", Boolean),
        ["AutoWalkOn"] = new("ToggleAutoWalk", Empty),
        ["AutoWalkOff"] = new("ToggleAutoWalk", Empty),
        ["SetAutoWalkSpeedMultiplier"] = new("SetAutoWalkSpeedMultiplier", v => Number(v, 0, 2)),
        ["SetAutoWalkSpeedOffset"] = new("SetAutoWalkSpeedOffset", v => Number(v, -1, 1)),
        ["SetAutoWalkSpeedOverride"] = new("SetAutoWalkSpeedOverride", v => Empty(v) || Number(v, 0, 1)),
        ["ToggleYawLock"] = new("ToggleYawLock", v => Empty(v) || Boolean(v)),
        ["CenterYawLock"] = new("CenterYawLock", Empty),
        ["SetInputMode"] = new("SetInputMode", v => v.ValueKind == JsonValueKind.String &&
            v.GetString() is "VRChatOSC" or "XInput"),
        ["GetStatistics"] = new("GetStatistics", Empty),
        ["ResetStatistics"] = new("ResetStatistics", Empty),
        ["GetHistoricMonthlyStats"] = new("GetHistoricMonthlyStats", DateRange),
        ["GetHistoricDailyStats"] = new("GetHistoricDailyStats", DateRange),
        ["GetHistoricSessions"] = new("GetHistoricSessions", DateRange),
        ["BeltStop"] = new("SetTargetSpeed", Empty)
    };

    internal static JsonElement Normalize(string command, JsonElement payload) => command switch
    {
        "AutoWalkOn" => JsonSerializer.SerializeToElement(true),
        "AutoWalkOff" => JsonSerializer.SerializeToElement(false),
        "BeltStop" => JsonSerializer.SerializeToElement(0),
        _ => payload.ValueKind == JsonValueKind.Undefined ? JsonSerializer.SerializeToElement<object?>(null) : payload
    };

    private static bool Empty(JsonElement v) => v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
    private static bool Boolean(JsonElement v) => v.ValueKind is JsonValueKind.True or JsonValueKind.False;
    private static bool Number(JsonElement v, double min, double max) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && n >= min && n <= max;
    private static bool DateRange(JsonElement v) => v.ValueKind == JsonValueKind.Object &&
        v.EnumerateObject().Count() == 2 &&
        v.TryGetProperty("startTime", out var start) && start.ValueKind == JsonValueKind.Number &&
        v.TryGetProperty("endTime", out var end) && end.ValueKind == JsonValueKind.Number &&
        start.TryGetInt64(out long first) && end.TryGetInt64(out long last) &&
        first >= -62135596800000L && last <= 253402300799999L && first < last;
    private static bool EventNames(JsonElement v) => v.ValueKind == JsonValueKind.Array &&
        v.GetArrayLength() is > 0 and <= 16 &&
        v.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String &&
            item.GetString() is { Length: > 0 and <= 64 });
}
