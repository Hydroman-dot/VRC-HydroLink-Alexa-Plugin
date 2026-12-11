using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Net.Http;

namespace HydroLink.Alexa;

internal record BridgeOptions(string Address, string Peer, int Port, bool Enabled)
{
    internal void Validate()
    {
        if (!Enabled) return;
        foreach (var value in new[] { Address, Peer })
        {
            if (!IPAddress.TryParse(value, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
                ip.ToString() != value || ip.GetAddressBytes()[0] is 0 or >= 224)
                throw new InvalidDataException("Gültige IPv4-Adressen für PC und Home Assistant eingeben.");
        }
        if (Port is < 1024 or > 65535)
            throw new InvalidDataException("HTTPS-Port zwischen 1024 und 65535 eingeben.");
    }
}

internal sealed class HttpsBridge(string directory, int localPort) : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private Task? worker;
    internal volatile string Status = "HTTPS deaktiviert";
    internal volatile string LastRequest = "";

    internal void Start(BridgeOptions options, CancellationToken lifetime)
    {
        options.Validate();
        if (!options.Enabled) return;
        worker = Task.Run(async () =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, lifetime);
            try { await Run(options, linked.Token); }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        });
    }

    private async Task Run(BridgeOptions options, CancellationToken token)
    {
        var address = IPAddress.Parse(options.Address);
        var peer = IPAddress.Parse(options.Peer);
        using var http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false
        }) { BaseAddress = new Uri($"http://127.0.0.1:{localPort}/"), MaxResponseContentBufferSize = 262144 };
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pem = X509Certificate2.CreateFromPemFile(
                    Path.Combine(directory, "hydrolink-ha.crt"), Path.Combine(directory, "hydrolink-ha.key"));
                if (!pem.MatchesHostname(options.Address) || DateTime.Now < pem.NotBefore || DateTime.Now > pem.NotAfter)
                    throw new InvalidDataException("Zertifikat passt nicht zur PC-IP oder ist zeitlich ungültig.");
                // Schannel needs a persisted key handle for PEM imports on Windows.
                using var listener = new TcpListener(address, options.Port) { ExclusiveAddressUse = true };
                listener.Start(16);
                using var cert = new X509Certificate2(pem.Export(X509ContentType.Pfx));
                Status = $"HTTPS aktiv · https://{address}:{options.Port}/v1/ha/commands";
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync(token);
                    if (!peer.Equals(((IPEndPoint)client.Client.RemoteEndPoint!).Address)) continue;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(8));
                    try
                    {
                        using var stream = new SslStream(client.GetStream());
                        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                        {
                            ServerCertificate = cert, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                        }, deadline.Token);
                        var code = await Relay(stream, http, deadline.Token);
                        LastRequest = $"{DateTime.Now:T} · Home Assistant · HTTP {code}";
                    }
                    catch (Exception ex) when (ex is IOException or AuthenticationException or HttpRequestException
                        or OperationCanceledException or SocketException or InvalidDataException)
                    {
                        LastRequest = $"{DateTime.Now:T} · {ex.Message}";
                    }
                }
            }
            catch (Exception ex) when (ex is SocketException or IOException or CryptographicException
                or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                var reason = ex is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied }
                    ? $"Port {options.Port} belegt oder gesperrt. Alte Python-Bridge prüfen." : ex.Message;
                Status = $"{reason} Neuer Versuch in 5 Sekunden.";
                await Task.Delay(5000, token);
            }
        }
    }

    private static async Task<int> Relay(SslStream stream, HttpClient http, CancellationToken token)
    {
        // Exactly one bounded HTTP/1.x request per connection. Never forward arbitrary URLs or headers.
        var buffer = new byte[8192];
        int used = 0, end = -1;
        while (end < 0 && used < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(used), token);
            if (read == 0) throw new EndOfStreamException();
            used += read;
            end = buffer.AsSpan(0, used).IndexOf("\r\n\r\n"u8);
        }
        if (end < 0) return await Respond(stream, 400, [], token);
        var lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
        var parts = lines[0].Split(' ');
        if (parts is not [_, _, "HTTP/1.1" or "HTTP/1.0"] ||
            parts is not (["GET", "/v1/ha/catalog", _] or ["POST", "/v1/ha/commands", _]))
            return await Respond(stream, 404, [], token);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int split = line.IndexOf(':');
            if (split <= 0 || line.Any(char.IsControl) || !headers.TryAdd(line[..split].Trim(), line[(split + 1)..].Trim()))
                return await Respond(stream, 400, [], token);
        }
        if (headers.ContainsKey("Transfer-Encoding") ||
            !int.TryParse(headers.GetValueOrDefault("Content-Length", "0"), out int length) ||
            length is < 0 or > 4096 || used - end - 4 > length || (parts[0] == "GET" && length != 0))
            return await Respond(stream, 400, [], token);
        using var request = new HttpRequestMessage(new HttpMethod(parts[0]), parts[1]);
        if (headers.TryGetValue("Authorization", out var auth))
            request.Headers.TryAddWithoutValidation("Authorization", auth);
        if (parts[0] == "POST")
        {
            if (length == 0 || !string.Equals(headers.GetValueOrDefault("Content-Type")?.Split(';')[0].Trim(),
                "application/json", StringComparison.OrdinalIgnoreCase))
                return await Respond(stream, 400, [], token);
            var body = new byte[length];
            int buffered = used - end - 4;
            Buffer.BlockCopy(buffer, end + 4, body, 0, buffered);
            await stream.ReadExactlyAsync(body.AsMemory(buffered), token);
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new("application/json");
        }
        using var response = await http.SendAsync(request, token);
        return await Respond(stream, (int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(token), token);
    }

    private static async Task<int> Respond(SslStream stream, int code, byte[] body, CancellationToken token)
    {
        var headers = $"HTTP/1.1 {code} {(HttpStatusCode)code}\r\nConnection: close\r\nContent-Type: application/json\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), token);
        await stream.WriteAsync(body, token);
        return code;
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        if (worker != null) await worker.ConfigureAwait(false);
        stop.Dispose();
    }
}
