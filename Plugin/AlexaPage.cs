using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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
        panel.Children.Add(heading);
        var status = Text("");
        var endpoint = Text("");
        panel.Children.Add(status);
        panel.Children.Add(endpoint);
        panel.Children.Add(Text("Konfigurationsdatei"));
        panel.Children.Add(new TextBox
        {
            Text = server.ConfigurationPath,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = TextElementColor,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 12)
        });
        panel.Children.Add(Text("Befehlsfreigaben und Home-Assistant-Zugangsdaten stehen in dieser Datei. Lade Änderungen über „Neu starten“ in der Plugin-Verwaltung."));
        panel.Children.Add(Text("Für Bandstart und Stopp kannst du BeltStart und BeltStop im Home-Assistant-Kanal freigeben."));
        Content = panel;
        Loaded += (_, _) =>
        {
            var active = server.RunningEndpoint;
            status.Text = active?.Backend switch
            {
                "mock" => "Gestartet · Testmodus ohne Laufbandverbindung",
                "threadmill" => "Gestartet · Threadmill-Modus. Der Verbindungsstatus des Laufbands wird hier nicht geprüft.",
                _ => "Alexa-HTTP-Dienst ist gestoppt."
            };
            endpoint.Text = active is { } running
                ? $"Lokaler Home-Assistant-Endpunkt: http://127.0.0.1:{running.Port}/v1/ha/commands"
                : "Lokaler Home-Assistant-Endpunkt ist inaktiv.";
        };
    }

    private static Brush TextElementColor => new SolidColorBrush(Color.FromRgb(153, 222, 209));

    private static TextBlock Text(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = TextElementColor,
        Margin = new Thickness(0, 0, 0, 10)
    };
}
