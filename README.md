# HydroLink Alexa 0.1.1

Separates Windows-Plugin für HydroLink ab 0.17.2 (Plugin-API 1). Enthält eine Simulation für die Einrichtung auf dem Raspberry Pi 5 und einen Bus-Adapter für die gemeinsame VRTI-Steuerung im Threadmill-Modul.

## Plugin auf dem Windows-PC starten

1. Das Release-ZIP `hydro.alexa-0.1.1.zip` unter **Plugins → Verwaltung** importieren und HydroLink neu starten. Wer 0.1.0 bereits installiert hat, importiert dieses Paket einmalig, damit HydroLink den GitHub-Updatekanal kennt. Danach findet **Updates prüfen** neuere stabile Releases im [Plugin-Repository](https://github.com/Hydroman-dot/VRC-HydroLink-Alexa-Plugin/releases/latest).
2. `hydro.alexa.example.json` als `%LOCALAPPDATA%/VRC HydroLink/hydro.alexa.json` speichern. Für `ha.token` in PowerShell einen zufälligen Token erzeugen:

   ```powershell
   [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
   ```

3. Plugin freigeben und starten. Nach Änderungen an der JSON-Datei das Plugin neu starten. `backend: "mock"` liefert gekennzeichnete simulierte Antworten und speichert AutoWalk bis zum Plugin-Neustart. Der Plugin-Listener liegt auf `127.0.0.1:48261`.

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

`SetTargetSpeed` mit mehr als 0 km/h und `SetSpeedLimit` werden standardmäßig gesperrt, auch wenn sie in der Freigabeliste stehen. Für eine ausdrückliche Freigabe müssen der jeweilige Befehl und `allowPhysicalMotion: true` für denselben Kanal konfiguriert sein. Die Validierung begrenzt Eingaben für Band und Limit auf 0–6 km/h. `BeltStop` setzt Zielgeschwindigkeit 0 und erfordert nur seine eigene Befehlsfreigabe. Die mitgelieferten Routinen enthalten ausschließlich AutoWalk ein und aus.

## Stand und Build

- Der Build verwendet den MIT-lizenzierten SDK-Vertrag aus HydroLinks öffentlichem Repository. Das Installations-ZIP enthält das Plugin; der HydroLink-Host stellt seine eigene SDK-DLL bereit.
- Die Testanbindung ist sofort konfigurierbar. Für das echte Band muss Threadmill den in [API.md](API.md) beschriebenen Bus-Vertrag bereitstellen. Erst dann `backend` auf `threadmill` ändern. Ein fehlender Adapter führt zu einem Timeout. Es gibt keinen automatischen Wechsel auf simulierte Ergebnisse.
- Build: `dotnet build Tests/Alexa.Tests.csproj -c Release -m:1`. Tests: `dotnet Tests/bin/Release/net8.0/Alexa.Tests.dll --unit-only`. Ohne `--unit-only` kommt ein HTTP-Smoke-Test über Windows HTTP.sys dazu. Dieser benötigt eine Umgebung, die HTTP.sys-Listener zulässt.
- Geprüft wurden Simulation, Wiederholbarkeit, Freigaben, Band-Sperre, Bus-Antwort und fehlende Bus-Antwort. HTTP.sys meldete in der Ausführungsumgebung einen ungültigen Handle. Der Test mit dem HydroLink-Host, deinem Pi, Alexa und dem realen Laufband steht aus.
