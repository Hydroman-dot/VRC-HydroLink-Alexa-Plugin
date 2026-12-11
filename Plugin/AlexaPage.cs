using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Security.Cryptography.X509Certificates;

namespace HydroLink.Alexa;

internal sealed class AlexaPage : ScrollViewer
{
    internal AlexaPage(VoiceServer server)
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var panel = new StackPanel { Margin = new Thickness(18), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
        var heading = Text("HydroLink Alexa");
        heading.FontSize = 23;
        heading.FontWeight = FontWeights.SemiBold;
        var status = Text("");
        var endpoint = Text("");
        var permissions = new StackPanel();
        panel.Children.Add(heading);
        panel.Children.Add(status);
        panel.Children.Add(endpoint);
        panel.Children.Add(permissions);
        Content = panel;
        var bridgeStatus = Text("");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => bridgeStatus.Text = server.BridgeStatus;
        Unloaded += (_, _) => timer.Stop();
        Loaded += (_, _) =>
        {
            var active = server.RunningEndpoint;
            status.Text = active?.Backend switch
            {
                "mock" => "Gestartet · Testmodus ohne Laufbandverbindung",
                "threadmill" => "Gestartet · Threadmill-Modus",
                _ => "Alexa-HTTP-Dienst ist gestoppt."
            };
            endpoint.Text = active is { } running
                ? $"Lokaler Home-Assistant-Endpunkt: http://127.0.0.1:{running.Port}/v1/ha/commands"
                : "Lokaler Home-Assistant-Endpunkt ist inaktiv.";
            permissions.Children.Clear();
            try
            {
                var configuration = server.ReadPermissions();
                if (configuration.Ha is { } ha)
                {
                    permissions.Children.Add(BridgePanel(server, configuration.Bridge, bridgeStatus));
                    bridgeStatus.Text = server.BridgeStatus;
                    timer.Start();
                    permissions.Children.Add(Permissions(server, "ha", "Home Assistant", ha));
                }
                if (configuration.Skill is { } skill)
                    permissions.Children.Add(Permissions(server, "skill", "Alexa Custom Skill", skill));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                permissions.Children.Add(Text("Die Alexa-Konfiguration konnte nicht gelesen werden."));
            }
        };
    }

    private static StackPanel BridgePanel(VoiceServer server, BridgeOptions? options, TextBlock status)
    {
        var panel = new StackPanel();
        var enabled = Checkbox("HTTPS-Bridge mit HydroLink starten", options?.Enabled == true);
        panel.Children.Add(enabled);
        var detected = "";
        try
        {
            using var cert = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(server.BridgeDirectory, "hydrolink-ha.crt")));
            detected = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>()
                .SelectMany(ext => ext.EnumerateIPAddresses()).FirstOrDefault()?.ToString() ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            panel.Children.Add(Text("Zertifikat hydrolink-ha.crt und Schlüssel hydrolink-ha.key erforderlich in " + server.BridgeDirectory));
        }
        TextBox Field(string label, string value)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var title = Text(label);
            title.Width = 185;
            row.Children.Add(title);
            var input = new TextBox { Text = value, Width = 180, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(input);
            panel.Children.Add(row);
            return input;
        }
        var address = Field("IPv4 dieses PCs", options?.Address ?? detected);
        var peer = Field("IPv4 Home Assistant", options?.Peer ?? "");
        var port = Field("HTTPS-Port", (options?.Port ?? 8443).ToString());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var save = new Button { Content = "HTTPS speichern", Padding = new Thickness(10, 5, 10, 5) };
        var test = new Button { Content = "Laufbandstatus lokal prüfen", Margin = new Thickness(10, 0, 0, 0) };
        var result = Text("");
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            try
            {
                int.TryParse(port.Text, out int number);
                await server.SaveBridge(new BridgeOptions(address.Text.Trim(), peer.Text.Trim(), number, enabled.IsChecked == true));
                result.Text = "HTTPS-Einstellungen gespeichert.";
            }
            catch (Exception ex) { result.Text = ex.Message; }
            finally { save.IsEnabled = true; }
        };
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            try { result.Text = await server.TestStatus(); }
            catch (Exception ex) { result.Text = ex.Message; }
            finally { test.IsEnabled = true; }
        };
        buttons.Children.Add(save);
        buttons.Children.Add(test);
        panel.Children.Add(buttons);
        panel.Children.Add(result);
        if (status.Parent is Panel old) old.Children.Remove(status);
        panel.Children.Add(status);
        return panel;
    }

    private static Expander Permissions(VoiceServer server, string channel, string title, ClientSettings client)
    {
        var body = new StackPanel { Margin = new Thickness(12, 8, 0, 12) };
        var motion = Checkbox("Physische Bewegung über diesen Kanal zulassen", client.AllowPhysicalMotion);
        body.Children.Add(motion);
        var commands = Commands.Catalog.Keys
            .Select(id => (Id: id, Control: Checkbox(id, client.Allowed.Contains(id))))
            .ToArray();
        foreach (var (_, control) in commands)
            body.Children.Add(control);

        var save = new Button
        {
            Content = "Freigaben speichern",
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 8, 0, 6)
        };
        var message = Text("");
        save.Click += (_, _) =>
        {
            try
            {
                server.SavePermissions(channel, commands.Where(item => item.Control.IsChecked == true)
                    .Select(item => item.Id).ToArray(), motion.IsChecked == true);
                message.Text = "Freigaben gespeichert.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                message.Text = "Freigaben konnten nicht gespeichert werden. Prüfe die Plugin-Konfiguration.";
            }
        };
        body.Children.Add(save);
        body.Children.Add(message);
        return new Expander
        {
            Header = $"{title} – Befehlsfreigaben",
            Content = body,
            Foreground = TextElementColor,
            IsExpanded = channel == "ha"
        };
    }

    private static CheckBox Checkbox(string label, bool isChecked) => new()
    {
        Content = label,
        IsChecked = isChecked,
        Foreground = TextElementColor,
        Margin = new Thickness(0, 0, 0, 5)
    };

    private static Brush TextElementColor => new SolidColorBrush(Color.FromRgb(153, 222, 209));

    private static TextBlock Text(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = TextElementColor,
        Margin = new Thickness(0, 0, 0, 10)
    };
}
