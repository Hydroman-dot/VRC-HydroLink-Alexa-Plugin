using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

internal static class BridgeChecks
{
    internal static async Task Run()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(san.Build());
            using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now.AddHours(1));
            File.WriteAllText(Path.Combine(folder.FullName, "hydrolink-ha.crt"), certificate.ExportCertificatePem());
            File.WriteAllText(Path.Combine(folder.FullName, "hydrolink-ha.key"), rsa.ExportPkcs8PrivateKeyPem());
            using var backend = new TcpListener(IPAddress.Loopback, 0);
            backend.Start();
            using var blocker = new TcpListener(IPAddress.Loopback, 0);
            blocker.Start();
            var port = ((IPEndPoint)blocker.LocalEndpoint).Port;
            var options = new HydroLink.Alexa.BridgeOptions("127.0.0.1", "127.0.0.1", port, true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using (var bridge = new HydroLink.Alexa.HttpsBridge(folder.FullName, ((IPEndPoint)backend.LocalEndpoint).Port))
            {
                bridge.Start(options, timeout.Token);
                async Task WaitFor(string expected)
                {
                    while (!bridge.Status.Contains(expected))
                    {
                        if (timeout.IsCancellationRequested) throw new Exception(bridge.Status);
                        await Task.Delay(50);
                    }
                }
                await WaitFor("belegt");
                blocker.Stop();
                await WaitFor("HTTPS aktiv");
                using var handler = new HttpClientHandler
                {
                    UseProxy = false,
                    ServerCertificateCustomValidationCallback = (_, cert, _, _) => certificate.Equals(cert)
                };
                using var client = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{port}/") };
                using var forbidden = await client.GetAsync("v1/skill/catalog", timeout.Token);
                if (forbidden.StatusCode != HttpStatusCode.NotFound || backend.Pending()) throw new Exception("Skill route exposed");
                client.DefaultRequestHeaders.Authorization = new("Bearer", "example");
                const string body = "{\"command\":\"GetTreadmillState\"}";
                var sending = client.PostAsync("v1/ha/commands", new StringContent(body, Encoding.UTF8, "application/json"), timeout.Token);
                using var socket = await backend.AcceptTcpClientAsync(timeout.Token);
                using var stream = socket.GetStream();
                using var reader = new StreamReader(stream);
                var headers = new List<string>();
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } line) headers.Add(line);
                var payload = new char[body.Length];
                await reader.ReadBlockAsync(payload.AsMemory(), timeout.Token);
                if (headers[0] != "POST /v1/ha/commands HTTP/1.1" || !headers.Contains("Authorization: Bearer example")
                    || new string(payload) != body) throw new Exception("Incorrect request");
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\n{}"u8.ToArray(), timeout.Token);
                using var result = await sending;
                if (await result.Content.ReadAsStringAsync() != "{}" || !result.IsSuccessStatusCode) throw new Exception("Incorrect reply");
            }
            using var restarted = new TcpListener(IPAddress.Loopback, port);
            restarted.Start();
            Console.WriteLine("TLS, port recovery, HA-only routing, forwarding and disposal passed.");
        }
        finally { folder.Delete(true); }
    }
}
