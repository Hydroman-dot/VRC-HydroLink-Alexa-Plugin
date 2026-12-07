# Sprach-API v1 und Threadmill-Anbindung

## HTTP für Home Assistant und Custom Skill

`POST /v1/{ha|skill}/commands`, `Authorization: Bearer <Token>`, `Content-Type: application/json`, JSON-Body bis 4096 Bytes mit Content-Length. Beispiel:

```json
{"command":"SetAutoWalkSpeedMultiplier","payload":1.2}
```

`GET /v1/{ha|skill}/catalog` zeigt alle Befehls-IDs, Freigaben, Backend und die Bewegungssperre des authentifizierten Kanals. Für den späteren Custom Skill `skill` als eigenes Konfigurationsobjekt mit eigenem Token, `allowed` und optional `allowPhysicalMotion` anlegen. Der spätere Skill übersetzt Intents und Slots in die unten stehenden IDs und ruft die API über einen authentifizierten privaten Relay auf. Der Beispiel-Proxy gibt nur die HA-Route frei. Der Relay ist für die Prüfung von Alexa-Anfragen, Benutzerzuordnung und Übersetzung der Rückgabe in Sprache zuständig.

200 liefert `{"backend":"mock|threadmill","result":{"status":"ok","data":...}}`. 400 steht für ungültige Eingaben, 401 für ungültige Kanal-Anmeldung, 403 für gesperrte Befehle, 409 für Ablehnung durch Threadmill, 503 für ein nicht verfügbares Backend, 504 für fehlende Bestätigung mit unklarem Ausführungsstand. Bei unklarem Stand vorhandenen Zustand abfragen, bevor Änderungen erneut gesendet werden.

| Befehl | Payload |
| --- | --- |
| EventSubscribe, EventUnsubscribe | Array von VRTI-Eventnamen |
| GetTreadmillState | leer |
| SetTargetSpeed, SetSpeedLimit | 0–6 km/h |
| BeltStop | leer, setzt Zielgeschwindigkeit auf 0 |
| GetAutoWalkSettings | leer |
| AutoWalkOn, AutoWalkOff | leer, setzt einen festen Boolean |
| ToggleAutoWalk | Boolean, expliziter Zielzustand |
| SetAutoWalkSpeedMultiplier | 0–2 |
| SetAutoWalkSpeedOffset | -1 bis 1 |
| SetAutoWalkSpeedOverride | 0–1 oder null zum Entfernen |
| ToggleYawLock | Boolean oder null zum Umschalten |
| CenterYawLock | leer |
| SetInputMode | `VRChatOSC` oder `XInput` |
| GetStatistics, ResetStatistics | leer |
| GetHistoricMonthlyStats, GetHistoricDailyStats, GetHistoricSessions | Objekt mit `startTime` und `endTime` als Unix-Millisekunden, Start inklusiv, Ende exklusiv |

Die Katalog-IDs entsprechen der [VRTI-Referenz](https://raphii.co/vrti/developer/websocket-api/command-reference/), ergänzt um drei feste Aliase. Subscribe und Unsubscribe bilden die Verwaltung der Abos ab. Asynchrone Events verbleiben bei Threadmill und dessen Datenbus, HTTP liefert pro Aufruf genau eine Antwort.

## Gemeinsamer HydroLink-Bus für Threadmill

Das Plugin öffnet keine eigene VRTI-WebSocket-Verbindung. Dieses Bus-Protokoll ist der Integrationsvertrag für das Threadmill-Modul:

- Eingabe `threadmill/vrti/v1/request` mit Quelle `hydro.alexa` und `{id,channel,command,payload,expiresAt}`. `id` ist eine GUID, `channel` ist `ha` oder `skill`, `expiresAt` ein UTC-Zeitpunkt. Beispielbefehl nach Übersetzung: `command: "ToggleAutoWalk", payload: false`.
- Threadmill verarbeitet Aufträge über seine gemeinsame VRTI-Schnittstelle. Der synchrone Bus-Handler stellt die Arbeit in eine begrenzte Warteschlange. Abgelaufene Aufträge vor Ausführung verwerfen. Ein doppeltes `id` niemals zweimal ausführen. Aufträge pro VRTI-Verbindung koordinieren und mit den lokalen Sicherheitsbedingungen des Threadmill-Moduls prüfen.
- Antwort `threadmill/vrti/v1/reply` mit Quelle `threadmill` und `{id,status,data}`. `status` ist `ok`, `rejected` oder `unavailable`. Daten in `data` sind optional. Bei bestätigungsfähigen VRTI-Befehlen `ok` erst nach Bestätigung zurückgeben. Bei AutoWalk prüfen, dass der bestätigte Zustand dem übergebenen Boolean entspricht.
- Event-Abos pro Kanal halten und ihre Vereinigungsmenge mit den Abos anderer Module zusammenführen. Empfangene Events bleiben im Threadmill-Modul. Bei `threadmill/vrti/v1/detach` mit Quelle `hydro.alexa` und `{channels:["ha","skill"]}` die Abos dieser Kanäle entfernen und ihre noch nicht gestarteten Aufträge verwerfen.
- Der Plugin-Adapter wartet bis zu drei Sekunden auf die korrelierte Antwort. Er wiederholt keine Befehle automatisch. Falls Threadmill oder die VRTI-Verbindung fehlt, Zeitlimit oder `unavailable` zurückgeben.

Die Simulation ist unabhängig vom Bus und enthält keine Verbindung zu VRTI, keine echten Statistiken und keine Hardwarezustände.
