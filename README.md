# HydroLink Alexa 0.1.6

Separates Windows-Plugin für HydroLink (Plugin-API 1). Der Testmodus läuft ab 0.17.6. Livebetrieb benötigt die VRTI-Schnittstelle aus HydroLink 0.17.9. Der dortige Installer akzeptiert als Manifest-Mindestversion höchstens 0.17.6. Die tatsächliche Verfügbarkeit der VRTI-Schnittstelle wird beim Start des Livebetriebs geprüft.

## Plugin auf dem Windows-PC starten

1. Über **Plugins → Verwaltung** die GitHub-Adresse `Hydroman-dot/VRC-HydroLink-Alexa-Plugin` hinzufügen oder nach Updates suchen. Nach der Installation HydroLink neu starten.
2. Plugin freigeben und starten. Bei der ersten Ausführung erstellt es `%LOCALAPPDATA%/VRC HydroLink/hydro.alexa.json` mit einem zufälligen HA-Token. Eine vorhandene Konfiguration wird weiterverwendet.
3. Nach Änderungen an der JSON-Datei das Plugin neu starten. `backend: "mock"` liefert gekennzeichnete simulierte Antworten und speichert AutoWalk bis zum Plugin-Neustart. Der Plugin-Listener liegt auf `127.0.0.1:48261`.

Der Reiter **HydroLink Alexa** zeigt den laufenden Modus, den lokalen HTTP-Endpunkt und den Pfad zur Konfiguration. Das Token bleibt in der Konfigurationsdatei.

Test lokal in PowerShell nach Setzen von `$haToken` aus der JSON-Datei:

```powershell
Invoke-RestMethod -Uri 'http://127.0.0.1:48261/v1/ha/commands' -Method Post `
  -Headers @{ Authorization = "Bearer $haToken" } -ContentType 'application/json' `
  -Body '{"command":"AutoWalkOn"}'
```

## Home Assistant auf dem Pi 5

- `HomeAssistant/hydrolink_alexa.yaml` unter `/config/packages/` ablegen. Falls noch keine Pakete eingebunden sind, unter dem vorhandenen Schlüssel `homeassistant:` die Zeile `packages: !include_dir_named packages` ergänzen.
- Auf dem Windows-PC einen HTTPS-Reverse-Proxy aufsetzen, der vom Pi erreichbar ist und ausschließlich `/v1/ha/commands` an `127.0.0.1:48261` weiterleitet. Das beiliegende Caddy-Beispiel zeigt die Route samt Host-Header. Hostnamen anpassen und ein Zertifikat verwenden, dem Home Assistant vertraut. Bei `tls internal` muss die eigene CA in der Laufzeitumgebung von Home Assistant als vertrauenswürdig installiert sein. Alternativ ein bereits vertrauenswürdiges Zertifikat verwenden. Den Proxy über Firewall oder privates Netz auf den Pi beschränken.
- Die beiden Einträge aus `HomeAssistant/secrets.example.yaml` mit der HTTPS-URL und dem HA-Token in `/config/secrets.yaml` übernehmen. HA-Konfiguration prüfen und neu laden bzw. neu starten. Die beiden Skripte zuerst in Home Assistant ausführen und ihre Ablaufverfolgung prüfen.
- Amazon Alexa mit Home Assistant verbinden und nur die beiden Skript-Entitäten `script.hydrolink_autowalk_ein` und `script.hydrolink_autowalk_aus` für Alexa freigeben. In Alexa zwei Routinen anlegen, jeweils mit einer eigenen Sprachphrase und dem passenden Skript als Szene. Beispielphrasen sind „Alexa, AutoWalk einschalten“ und „Alexa, AutoWalk ausschalten“. Home Assistant Cloud ist ein möglicher Verbindungsweg. Die Routine startet das HA-Skript. Die Bestätigung der VRTI-Ausführung steht im Skript-Trace, eine Sprachbestätigung durch Alexa ist damit nicht gekoppelt.

[Home Assistant RESTful Command](https://www.home-assistant.io/integrations/rest_command/) · [Home Assistant und Alexa](https://www.home-assistant.io/integrations/alexa/)

## Freigaben

`ha.allowed` und `skill.allowed` enthalten die exakten, einzeln freigegebenen Befehle. Es gibt keine Wildcards. `AutoWalkOn` und `AutoWalkOff` übersetzen zu `ToggleAutoWalk` mit `true` bzw. `false`. Wiederholungen setzen jeweils denselben Zustand. AutoWalk steuert Spielbewegung. Ein physischer Stopp ist ein eigener Befehl.

`BeltStart` braucht eine explizite Geschwindigkeit in km/h, `BeltStart` in `ha.allowed` oder `skill.allowed`. Positive Zielgeschwindigkeiten und Änderungen des Bandlimits bleiben ebenfalls hinter der Bewegungsfreigabe. Der Modus `threadmill` nutzt HydroLinks gemeinsamen VRTI-Dienst. Schalte ihn erst nach der Einrichtung von VRTI unter **Threadmill** ein.

Beispiel für einen ausdrücklich freigegebenen Startauftrag mit 1 km/h: `{"command":"BeltStart","payload":1.0}`. `BeltStop` erfordert nur seine eigene Befehlsfreigabe. Die Home-Assistant-Vorlage enthält AutoWalk, einen Bandstart mit 1 km/h und einen Bandstopp. Bei einer vorhandenen Konfiguration `BeltStart` und `BeltStop` in `ha.allowed` ergänzen, den Modus auf `threadmill` setzen und das Plugin neu starten. Für Alexa das Skript über die vorhandene Alexa-Anbindung als Szene freigeben und mit einer eigenen Sprachphrase verknüpfen.

## Stand und Build

- Der Build verwendet den MIT-lizenzierten SDK-Vertrag aus HydroLinks öffentlichem Repository. Das Installations-ZIP enthält das Plugin; der HydroLink-Host stellt seine eigene SDK-DLL bereit.
- Die Testanbindung ist sofort konfigurierbar. Für das echte Band VRTI über den Threadmill-Reiter verbinden und `backend` auf `threadmill` stellen. Details zur gemeinsamen Schnittstelle stehen in [API.md](API.md).
- Build: `dotnet build Tests/Alexa.Tests.csproj -c Release -m:1`. Tests: `dotnet Tests/bin/Release/net8.0-windows/Alexa.Tests.dll --unit-only`. Ohne `--unit-only` kommt ein HTTP-Smoke-Test über Windows HTTP.sys dazu. Dieser benötigt eine Umgebung, die HTTP.sys-Listener zulässt.
- Geprüft wurden Simulation, Wiederholbarkeit, Freigaben, Band-Sperre, VRTI-Antwort und abgelehnter Start ohne VRTI. HTTP.sys meldete in der Ausführungsumgebung einen ungültigen Handle. Der Test mit dem HydroLink-Host, deinem Pi, Alexa und dem realen Laufband steht aus.
