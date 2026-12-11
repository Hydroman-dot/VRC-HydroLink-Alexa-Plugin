using System.Net;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HydroLink.Sdk;

namespace HydroLink.Alexa;

public sealed class AlexaPlugin : IHydroLinkPlugin
{
    public string Id => "hydro.alexa";
    public string Name => "HydroLink Alexa";
    public int ApiVersion => 1;
    public void Configure(IPluginContext context)
    {
        var server = new VoiceServer(context);
        context.Register(server);
        context.RegisterPage(new PluginPage(Name, () => new AlexaPage(server)));
    }
}

internal sealed record ClientSettings(string Token, string[] Allowed, bool AllowPhysicalMotion = false);

internal sealed record Settings(int Port, string Backend, ClientSettings? Ha, ClientSettings? Skill, BridgeOptions? Bridge = null)
{
    internal static void CreateDefaultIfMissing(string path)
    {
        if (File.Exists(path))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var defaults = new Settings(48261, "mock",
            new ClientSettings(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["AutoWalkOn", "AutoWalkOff", "GetAutoWalkSettings", "BeltStart", "BeltStop"]), null);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(defaults, new JsonSerializerOptions(VoiceServer.Json)
            {
                WriteIndented = true
            }));
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path)) { }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static Settings Load(string path)
    {
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), VoiceServer.Json)
            ?? throw new InvalidDataException("Leere Alexa-Konfiguration.");
        if (settings.Port is < 1024 or > 65535 || settings.Backend is not ("mock" or "threadmill") ||
            (settings.Ha is null && settings.Skill is null))
            throw new InvalidDataException("Backend, Port oder Sprachkanal ungültig.");
        foreach (var client in new[] { settings.Ha, settings.Skill }.OfType<ClientSettings>())
        {
            if (client.Token is null || client.Token.Length != 64 || !client.Token.All(Uri.IsHexDigit) ||
                client.Allowed is null || client.Allowed.Any(command => command is null || !Commands.Catalog.ContainsKey(command)))
                throw new InvalidDataException("Token muss aus 64 Hexzeichen bestehen. Freigaben müssen im Katalog stehen.");
        }

        if (settings.Ha is not null && settings.Ha.Token == settings.Skill?.Token)
            throw new InvalidDataException("HA und Skill brauchen unterschiedliche Tokens.");
        return settings;
    }
}

internal sealed class VoiceServer(IPluginContext host, string? configurationPath = null) : IComponent
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly HttpListener listener = new() { IgnoreWriteExceptions = true };
    private CancellationTokenSource? lifetime;
    private Task? worker;
    private HttpsBridge? bridge;
    private readonly SemaphoreSlim bridgeLock = new(1, 1);
    internal string BridgeStatus => bridge is { } current
        ? current.Status + Environment.NewLine + current.LastRequest : "HTTPS deaktiviert";
    internal string BridgeDirectory => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ConfigurationPath))!, "HomeAssistantBridge");
    private Settings? settings;
    private IThreadmill? backend;
    public string Id => "hydro.alexa.http";
    public ComponentKind Kind => ComponentKind.Service;
    internal string ConfigurationPath => configurationPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VRC HydroLink", "hydro.alexa.json");
    internal (string Backend, int Port)? RunningEndpoint => listener.IsListening && settings is { } active
        ? (active.Backend, active.Port) : null;

    internal Settings ReadPermissions() => Settings.Load(ConfigurationPath);

    internal void SavePermissions(string channel, string[] allowed, bool allowPhysicalMotion)
    {
        var path = ConfigurationPath;
        var saved = Settings.Load(path);
        var client = (channel == "ha" ? saved.Ha : saved.Skill)
            ?? throw new InvalidOperationException("Der Sprachkanal ist nicht eingerichtet.");
        var updated = client with { Allowed = allowed, AllowPhysicalMotion = allowPhysicalMotion };
        saved = channel == "ha" ? saved with { Ha = updated } : saved with { Skill = updated };
        SaveSettings(path, saved);

        if (Volatile.Read(ref settings) is { } active)
            Volatile.Write(ref settings, channel == "ha"
                ? active with { Ha = updated with { Token = active.Ha?.Token ?? updated.Token } }
                : active with { Skill = updated with { Token = active.Skill?.Token ?? updated.Token } });
    }

    private static void SaveSettings(string path, Settings saved)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(saved, new JsonSerializerOptions(Json)
            {
                WriteIndented = true
            }));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }

    }

    internal async Task SaveBridge(BridgeOptions options)
    {
        options.Validate();
        await bridgeLock.WaitAsync();
        try
        {
            if (lifetime is null || lifetime.IsCancellationRequested || settings?.Ha is null)
                throw new InvalidOperationException("Home-Assistant-Dienst ist inaktiv.");
            SaveSettings(ConfigurationPath, Settings.Load(ConfigurationPath) with { Bridge = options });
            if (bridge != null) await bridge.DisposeAsync();
            bridge = new HttpsBridge(BridgeDirectory, settings.Port);
            bridge.Start(options, lifetime.Token);
        }
        finally { bridgeLock.Release(); }
    }

    internal async Task<string> TestStatus()
    {
        if (settings?.Ha is not { } ha) return "Home Assistant ist inaktiv.";
        using var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler
            { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(6) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", ha.Token);
        using var content = new System.Net.Http.StringContent("{\"command\":\"GetTreadmillState\"}", Encoding.UTF8, "application/json");
        using var response = await http.PostAsync($"http://127.0.0.1:{settings.Port}/v1/ha/commands", content);
        if (!response.IsSuccessStatusCode) return $"Lokale Statusabfrage: HTTP {(int)response.StatusCode}";
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (settings.Backend == "mock") return "Testmodus aktiv.";
        return json.RootElement.GetProperty("result").GetProperty("data").TryGetProperty("connected", out var connected)
            && connected.ValueKind == JsonValueKind.True ? "Laufband lokal verbunden." : "Keine bestätigte Laufbandverbindung.";
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = ConfigurationPath;
        Settings.CreateDefaultIfMissing(path);
        settings = Settings.Load(path);
        listener.Prefixes.Add($"http://127.0.0.1:{settings.Port}/");
        try
        {
            backend = settings.Backend == "mock" ? new MockThreadmill() : new BusThreadmill(host.Bus);
            listener.Start();
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            worker = Serve(lifetime.Token);
            if (settings.Ha != null && settings.Bridge is { Enabled: true } options)
            {
                bridge = new HttpsBridge(BridgeDirectory, settings.Port);
                try { bridge.Start(options, lifetime.Token); }
                catch (InvalidDataException ex) { bridge.Status = ex.Message; }
            }
        }
        catch
        {
            listener.Close();
            backend?.Dispose();
            backend = null;
            throw;
        }
        host.Log($"Alexa API auf 127.0.0.1:{settings.Port} ({settings.Backend}).");
        return Task.CompletedTask;
    }

    private async Task Serve(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var ctx = await listener.GetContextAsync().WaitAsync(token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await Handle(ctx, deadline.Token);
                }
                catch (JsonException)
                {
                    await Send(ctx.Response, 400, new { error = "invalid_json" }, token);
                }
                catch (TimeoutException)
                {
                    await Send(ctx.Response, 504, new { error = "threadmill_timeout", execution = "unknown" }, token);
                }
                catch (Exception ex) when (ex is IOException or HttpListenerException or OperationCanceledException)
                {
                    ctx.Response.Abort();
                }
                catch (Exception ex)
                {
                    host.Log($"Alexa API: {ex.GetType().Name}");
                    await Send(ctx.Response, 503, new { error = "backend_error", execution = "unknown" }, token);
                }
                finally
                {
                    ctx.Response.Close();
                }
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested &&
            ex is OperationCanceledException or HttpListenerException or ObjectDisposedException)
        {
        }
    }

    private async Task Handle(HttpListenerContext ctx, CancellationToken token)
    {
        var request = ctx.Request;
        var path = request.Url?.AbsolutePath.Split('/');
        if (path is not ["", "v1", "ha" or "skill", "commands" or "catalog"])
        {
            await Send(ctx.Response, 404, new { error = "not_found" }, token);
            return;
        }
        var active = Volatile.Read(ref settings)!;
        var channel = path[2];
        var client = channel == "ha" ? active.Ha : active.Skill;
        var authorization = request.Headers["Authorization"];
        if (client is null || authorization is null || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(authorization[7..]), Encoding.UTF8.GetBytes(client.Token)))
        {
            await Send(ctx.Response, 401, new { error = "unauthorized" }, token);
            return;
        }

        if (path[3] == "catalog" && request.HttpMethod == "GET")
        {
            await Send(ctx.Response, 200, new
            {
                backend = active.Backend,
                allowPhysicalMotion = client.AllowPhysicalMotion,
                commands = Commands.Catalog.Keys.Select(id => new { id, allowed = client.Allowed.Contains(id) })
            }, token);
            return;
        }
        if (path[3] != "commands" || request.HttpMethod != "POST")
        {
            ctx.Response.Headers["Allow"] = path[3] == "catalog" ? "GET" : "POST";
            await Send(ctx.Response, 405, new { error = "method_not_allowed" }, token);
            return;
        }
        if (request.ContentLength64 is < 1 or > 4096 ||
            !string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
        {
            await Send(ctx.Response, 400, new { error = "expected_json_body_up_to_4096_bytes" }, token);
            return;
        }

        var bytes = new byte[(int)request.ContentLength64];
        await request.InputStream.ReadExactlyAsync(bytes, token);
        var result = await Dispatch(bytes, channel, client, backend!, active.Backend, token);
        await Send(ctx.Response, result.Status, result.Body, token);
    }

    internal static async Task<(int Status, object Body)> Dispatch(
        byte[] bytes, string channel, ClientSettings client, IThreadmill backend, string backendName, CancellationToken token)
    {
        var command = JsonSerializer.Deserialize<VoiceCommand>(bytes, Json);
        if (command?.Command is null || !Commands.Catalog.TryGetValue(command.Command, out var definition))
            return (400, new { error = "unknown_command" });
        if (!client.Allowed.Contains(command.Command))
            return (403, new { error = "command_not_allowed" });
        if (!definition.Valid(command.Payload))
            return (400, new { error = "invalid_payload" });

        var payload = Commands.Normalize(command.Command, command.Payload);
        if (!client.AllowPhysicalMotion &&
            (definition.Vrti is "Start" or "SetSpeedLimit" || definition.Vrti == "SetTargetSpeed" && payload.GetDouble() > 0))
            return (403, new { error = "physical_motion_locked" });
        var reply = await backend.Execute(channel, definition.Vrti, payload, token);
        int status = reply.status switch { "ok" => 200, "rejected" => 409, _ => 503 };
        return (status, new { backend = backendName, result = reply });
    }

    private static async Task Send(HttpListenerResponse response, int status, object payload, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        response.KeepAlive = false;
        response.ContentLength64 = bytes.Length;
        try { await response.OutputStream.WriteAsync(bytes, token); }
        catch (Exception ex) when (ex is IOException or HttpListenerException or OperationCanceledException) { response.Abort(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (lifetime is not null)
        {
            await lifetime.CancelAsync();
            await bridgeLock.WaitAsync();
            try { if (bridge != null) await bridge.DisposeAsync(); }
            finally { bridgeLock.Release(); }
            listener.Close();
            try { await worker!; }
            finally
            {
                backend?.Dispose();
                lifetime.Dispose();
            }
        }
        else
        {
            listener.Close();
        }
    }

    private sealed record VoiceCommand(string Command, JsonElement Payload);
}
