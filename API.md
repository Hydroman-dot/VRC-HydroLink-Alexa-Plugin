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
| BeltStart | explizite Zielgeschwindigkeit 0,01–6 km/h, Befehlsfreigabe erforderlich |
| BeltStop | leer, stoppt das Band |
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

Die Katalog-IDs entsprechen der [VRTI-Referenz](https://raphii.co/vrti/developer/websocket-api/command-reference/), ergänzt um vier zusätzliche Befehle. Subscribe und Unsubscribe bilden die Verwaltung der Abos ab. Asynchrone Events verbleiben bei Threadmill und dessen Datenbus, HTTP liefert pro Aufruf genau eine Antwort.

## Gemeinsame VRTI-Schnittstelle ab HydroLink 0.17.9

Der Modus `threadmill` ruft `HydroLink.Sdk.Vrti.Execute` über den Prozessbus auf. Unter **Threadmill → VRTI verbinden** muss eine Verbindung bestehen. Das Plugin öffnet keinen eigenen VRTI-WebSocket.

`BeltStart` ruft den separaten HydroLink-Befehl `Start` mit der expliziten km/h-Angabe auf. Der Kanal braucht `BeltStart` in `allowed`. `allowPhysicalMotion` gilt für positive Zielgeschwindigkeitsänderungen und Bandlimitänderungen. `BeltStop` ruft `Stop` auf und braucht nur seine eigene Freigabe. Unter HydroLink 0.17.9 wählt `SetTargetSpeed` bei stehendem Band das Tempo vor. Während der Fahrt kann es das Tempo ändern.

Ein erfolgreicher Schreibbefehl bestätigt die Annahme durch HydroLink. Den physisch gemeldeten Zustand separat mit `GetTreadmillState` prüfen. Lesebefehle warten bis zu drei Sekunden auf die über `refId` korrelierte VRTI-Antwort. Befehle werden nicht automatisch wiederholt.

[VRTI-Schnittstelle in HydroLink](https://github.com/Hydroman-dot/VRC-HydroLink/blob/main/docs/VRTI-PLUGIN-API.md)
