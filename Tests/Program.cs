using System.Net;
using System.IO;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using HydroLink.Alexa;
using HydroLink.Sdk;

const string haToken = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const string skillToken = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
string settingsPath = Path.GetTempFileName();
var host = new TestHost();

var defaultPath = settingsPath + ".json";
try
{
    Settings.CreateDefaultIfMissing(defaultPath);
    var config = Settings.Load(defaultPath);
    Check(config.Backend == "mock" && config.Ha is { AllowPhysicalMotion: false } && config.Skill is null,
        "First start must default to simulation with physical movement disabled");
    var original = File.ReadAllText(defaultPath);
    Settings.CreateDefaultIfMissing(defaultPath);
    Check(File.ReadAllText(defaultPath) == original, "Existing configuration and token must be preserved");
}
finally { File.Delete(defaultPath); }

using (var mock = new MockThreadmill())
{
    var client = new ClientSettings(haToken, ["AutoWalkOn", "AutoWalkOff", "SetTargetSpeed", "SetSpeedLimit", "BeltStop"]);
    Task<(int Status, object Body)> Dispatch(string command, object? payload = null) =>
        VoiceServer.Dispatch(JsonSerializer.SerializeToUtf8Bytes(new { command, payload }), "ha", client, mock, "mock", default);
    Check((await Dispatch("SetTargetSpeed", 1)).Status == 403, "Positive speed must be blocked by default");
    Check((await Dispatch("SetSpeedLimit", 3)).Status == 403, "Physical limit changes must be blocked by default");
    Check((await Dispatch("SetTargetSpeed", "0")).Status == 400, "String speed must be rejected");
    Check((await Dispatch("BeltStop")).Status == 200, "Explicit stop must be allowed");
    Check((await Dispatch("GetStatistics")).Status == 403, "Missing permission must block command");
    Check((await Dispatch("AutoWalkOn", false)).Status == 400, "Fixed aliases must reject payload overrides");
    foreach (bool desired in new[] { true, true, false, false })
    {
        var response = await Dispatch(desired ? "AutoWalkOn" : "AutoWalkOff");
        Check(response.Status == 200, "AutoWalk command rejected");
        var body = JsonSerializer.SerializeToElement(response.Body);
        Check(body.GetProperty("backend").GetString() == "mock", "Simulation must be labelled");
        Check(body.GetProperty("result").GetProperty("data").GetProperty("autoWalk").GetBoolean() == desired,
            "AutoWalk must follow the requested value");
    }
}

using (var adapter = new BusThreadmill(host))
{
    using var responder = host.Subscribe("threadmill/vrti/v1/request", evt =>
    {
        var request = evt.Value;
        Check(request.GetProperty("channel").GetString() == "ha", "Caller channel must be preserved");
        Check(request.GetProperty("command").GetString() == "ToggleAutoWalk", "Wrong VRTI mapping");
        Check(!request.GetProperty("payload").GetBoolean(), "Expected explicit AutoWalk off");
        host.Publish("threadmill/vrti/v1/reply",
            new { id = request.GetProperty("id"), status = "ok", data = new { autoWalk = false } }, "threadmill");
    });
    Check((await adapter.Execute("ha", "ToggleAutoWalk", Commands.Normalize("AutoWalkOff", default), default)).status == "ok",
        "Threadmill reply must be correlated");
    responder.Dispose();
    try
    {
        await adapter.Execute("ha", "ToggleAutoWalk", Commands.Normalize("AutoWalkOff", default), default);
        throw new InvalidOperationException("Missing Threadmill response must time out");
    }
    catch (TimeoutException) { }
}
Console.WriteLine("Alexa policy, simulation and Threadmill bus checks passed.");
if (args.Contains("--unit-only"))
{
    File.Delete(settingsPath);
    return;
}

try
{
    var reservation = new TcpListener(IPAddress.Loopback, 0);
    reservation.Start();
    int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
    reservation.Stop();

    var settings = new Settings(port, "mock",
        new ClientSettings(haToken, ["AutoWalkOn", "AutoWalkOff", "SetTargetSpeed", "SetSpeedLimit", "BeltStop"]),
        new ClientSettings(skillToken, ["GetAutoWalkSettings"]));
    File.WriteAllText(settingsPath, JsonSerializer.Serialize(settings));
    using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

    async Task<JsonElement> Call(string channel, string token, string command, object? payload, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/{channel}/commands")
        {
            Content = JsonContent.Create(new { command, payload })
        };
        // The API requires a bounded Content-Length.
        await request.Content.LoadIntoBufferAsync();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Check(response.StatusCode == expected, $"{command}: expected {expected}, got {response.StatusCode}: {body}");
        return body;
    }

    await using (var server = new VoiceServer(host, settingsPath))
    {
        await server.StartAsync(default);
        await Call("ha", skillToken, "AutoWalkOn", null, HttpStatusCode.Unauthorized);
        await Call("skill", skillToken, "AutoWalkOn", null, HttpStatusCode.Forbidden);
        await Call("ha", haToken, "SetTargetSpeed", 2, HttpStatusCode.Forbidden);
        await Call("ha", haToken, "SetTargetSpeed", "0", HttpStatusCode.BadRequest);
        await Call("ha", haToken, "SetSpeedLimit", 3, HttpStatusCode.Forbidden);
        await Call("ha", haToken, "BeltStop", null, HttpStatusCode.OK);
        foreach (bool desired in new[] { true, true, false, false })
        {
            var response = await Call("ha", haToken, desired ? "AutoWalkOn" : "AutoWalkOff", null, HttpStatusCode.OK);
            Check(response.GetProperty("backend").GetString() == "mock", "mock must be labelled");
            Check(response.GetProperty("result").GetProperty("data").GetProperty("autoWalk").GetBoolean() == desired,
                "AutoWalk must follow the requested value");
        }
        await Call("ha", haToken, "AutoWalkOn", false, HttpStatusCode.BadRequest);
    }

    File.WriteAllText(settingsPath, JsonSerializer.Serialize(settings with { Backend = "threadmill" }));
    await using (var server = new VoiceServer(host, settingsPath))
    {
        await server.StartAsync(default);
        using var responder = host.Subscribe("threadmill/vrti/v1/request", evt =>
        {
            var command = evt.Value;
            Check(command.GetProperty("command").GetString() == "ToggleAutoWalk", "shared command mapping");
            Check(!command.GetProperty("payload").GetBoolean(), "explicit disable argument");
            host.Publish("threadmill/vrti/v1/reply",
                new { id = command.GetProperty("id"), status = "ok", data = new { autoWalk = false } }, "threadmill");
        });
        await Call("ha", haToken, "AutoWalkOff", null, HttpStatusCode.OK);
        responder.Dispose();
        await Call("ha", haToken, "AutoWalkOff", null, HttpStatusCode.GatewayTimeout);
    }

    Console.WriteLine("Alexa HTTP, policy, mock and Threadmill bus checks passed.");
}
finally { File.Delete(settingsPath); }

static void Check(bool success, string message)
{
    if (!success) throw new InvalidOperationException(message);
}

sealed class TestHost : IPluginContext, IDataBus
{
    private readonly List<(string Prefix, Action<DataEvent> Handler)> handlers = [];
    public IDataBus Bus => this;
    public void Register(IComponent component) { }
    public void RegisterPage(PluginPage page) { }
    public void Log(string message) => Console.WriteLine(message);
    public void Publish(string topic, object value, string source)
    {
        var evt = new DataEvent(topic, JsonSerializer.SerializeToElement(value), source, DateTimeOffset.UtcNow);
        foreach (var item in handlers.ToArray())
            if (topic == item.Prefix) item.Handler(evt);
    }

    public IDisposable Subscribe(string topicPrefix, Action<DataEvent> handler)
    {
        var item = (topicPrefix, handler);
        handlers.Add(item);
        return new Subscription(() => handlers.Remove(item));
    }

    private sealed class Subscription(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }
}
