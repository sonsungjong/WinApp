# WebSocket API

## Quick Start

1. Open **Settings -> API** in NextVideoPlayer.
2. Click **Enable & Open Test Page**. The API configuration is saved and the browser test page opens automatically.
3. Control playback (play, pause, stop, seek, speed, volume) directly from the browser.

The default WebSocket endpoint is `ws://127.0.0.1:49152/api/v1` and the built-in test web page is served at `http://127.0.0.1:49152/`. You can change the IP and port in the API tab and click **Save**. If a port conflict or invalid IP prevents the server from starting, the API tab displays the error status while normal video playback continues unaffected. Ports are never reassigned automatically.

## Configuration File

By default, the API server is disabled on first launch. Settings are stored per user in `config.ini`:

```ini
[API]
Enabled=0
IP=127.0.0.1
Port=49152
```

- Portable / MSI installs use `%LOCALAPPDATA%\NextVideoPlayer\config.ini`.
- MSIX (Microsoft Store) installs use the package `LocalState\config.ini`.
- To control multiple player instances independently, specify a separate config file and port for each process with `Enabled=1` under `[API]`:

```powershell
.\NextVideoPlayer.exe --config C:\PlayerConfig\screen1.ini
.\NextVideoPlayer.exe --config C:\PlayerConfig\screen2.ini
```

The default IP accepts connections only from the local machine. To allow connections from another PC, set the bind IP to your LAN IP (or `0.0.0.0`) and allow the port through Windows Firewall. Note that the API currently does not use authentication or TLS: any program able to reach the bound address can control playback. Browser WebSocket access is restricted to the same origin as the built-in test page.

## Messages

Send UTF-8 JSON text with `"type":"all"`. Omitting any control key or passing `null` / `""` preserves its current value. `false` and `0` are treated as explicit values.

```json
{"type":"all","requestId":"pause-1","playback":"paused"}
```

```json
{"type":"all","speed":1.5,"volume":30,"muted":false}
```

```json
{"type":"all","files":["C:\\Videos\\one.mp4","C:\\Videos\\two.mp4"],"playback":"playing","positionMs":0}
```

| Key | Accepted Values & Behavior |
| --- | --- |
| `type` | Required string `"all"` |
| `requestId` | Optional string (up to 128 bytes), echoed back in the response |
| `files` | Array of existing local file absolute paths (up to 512 entries); appended to the playlist and plays the first added file. An empty array keeps current state |
| `playlistIndex` | Zero-based index in the playlist to play |
| `playback` | `"playing"`, `"paused"`, or `"stopped"` |
| `positionMs` | Non-negative absolute playback position in milliseconds (applied once media is ready if still loading) |
| `speed` | Numeric playback rate between `0.20` and `16.00` |
| `volume` | Integer between `0` and `100` |
| `muted`, `repeat`, `fullscreen`, `topMost` | JSON boolean `true` or `false` |
| `subscribe` | Enable or disable periodic state broadcasts (defaults to `true` on connect) |
| `executeAtMs` | Unix epoch timestamp in milliseconds to schedule execution up to 30 seconds ahead |

`files` opens local files existing on the player PC, deduplicated using standard playlist rules. Providing both `files` and `playlistIndex` appends the files first and then starts playback at `playlistIndex`.

Subtitle and A-B loop commands are not exposed in this message schema. Unknown keys, wrong types, out-of-range values, or duplicate keys return an error response. `positionMs` sent alongside `"playback":"stopped"` is ignored.

## Queries & Responses

Send a message without control keys to query the current state. Set `"subscribe":false` to turn off periodic broadcasts and use request/response mode only.

```json
{"type":"all","requestId":"query-1","subscribe":false}
```

Responses include `type`, `requestId`, `ok`, `status`, and `state`. Error responses contain `error.code` and `error.message` (`state` may be omitted on parse errors).

- `status:"applied"`: The command or query completed immediately.
- `status:"accepted"`: File loading, seeking, or scheduled execution was queued. Poll or wait for `state.ready` / `state.loading` (or check `state.mediaError` on failure).
- Scheduled commands return an `"accepted"` response immediately and an execution response when triggered using the same `requestId`.
- Broadcast state events use `{"type":"all","event":"state","state":{...}}` at up to ~30 Hz (coalescing to the latest state for slower clients).

`state` contains `instanceId`, `version`, `protocolVersion`, `playback`, `file`, `ready`, `loading`, `mediaError`, `positionMs`, `durationMs`, `speed`, `volume`, `muted`, `repeat`, `fullscreen`, `topMost`, `playlistIndex`, `playlistCount`, `playlistRevision`, and `timestampMs`. Direct request replies also include the full `files` array. If no playlist entry is selected, `playlistIndex` is `-1`.

`executeAtMs` is evaluated on the UI timer; cross-PC clock sync and sub-100ms synchronization are outside the player's guarantees. Pending scheduled commands are canceled on API reconfiguration or shutdown.

## Testing from PowerShell

Run the bundled PowerShell helper script with no extra modules installed:

```powershell
powershell -ExecutionPolicy Bypass -File .\API\Send-PlayerCommand.ps1
powershell -ExecutionPolicy Bypass -File .\API\Send-PlayerCommand.ps1 -Message '{"type":"all","playback":"paused"}'
powershell -ExecutionPolicy Bypass -File .\API\Send-PlayerCommand.ps1 -Endpoint ws://127.0.0.1:49153/api/v1 -Message '{"type":"all","speed":2.0}'
```

Up to 8 concurrent connections and messages up to 1 MiB are supported, with bounded command and schedule queues. Excessive bursts return a `busy` error or close the connection.

## Developer Notes

Building requires Visual Studio C++ Desktop Development tools and CMake. `setup_websocket.ps1` verifies the pinned `libwebsockets` archive SHA-256 and builds it as a static library, caching source and artifacts under `artifacts/`. See `ThirdParty/libwebsockets` for upstream notices and license details.

`App` owns `PlayerControlService`, `UiDispatcher`, and `ApiService`. The network thread parses incoming frames and enqueues bounded work to the UI thread, where all model mutations and state captures execute. `ApiServer` manages only socket I/O and connection lifetimes.
