# Festical Doomsday API Server

`FesticalDoomsday.Server` is a standalone headless HTTP API server for the shared
Festical Doomsday Core backend. It runs in-process with the same `BackendService`,
protocol client and automation engine as the desktop clients and CLI. It does not
need Avalonia, WPF, a desktop session, an interactive terminal or a CLI process.

Version: **4.4.0** · Framework: ASP.NET Core on **.NET 10** (`net10.0`).

## Configuration — `setting.json`

`setting.json` must sit **next to the Server executable** (not in the current
working directory). On first start, if the file is missing, the Server creates it
with the defaults:

```json
{
  "Host": "127.0.0.1",
  "Port": 5000,
  "ApiKey": ""
}
```

- **Host** — a valid IP address (IPv4/IPv6) or hostname. `127.0.0.1` (loopback) is
  the safe default. `0.0.0.0` / `::` listen on all interfaces.
- **Port** — any valid TCP port, `1`–`65535`.
- **ApiKey** — optional secret for the `X-API-Key` header or
  `Authorization: Bearer <key>` header. Required when `Host` is not loopback.

Rules enforced at startup:

1. The Server reads `setting.json` from the executable directory.
2. A missing file is created automatically with default values.
3. An existing `setting.json` is **never overwritten**, even if it contains a
   configuration error.
4. The host and port are validated before any socket is opened.
5. A non-loopback `Host` without a non-empty `ApiKey` is rejected with a clear
   configuration error. The Server never silently binds to `0.0.0.0`.
6. Invalid configuration writes an error to standard error and exits with code 1.
7. The API key value is never logged or returned in responses.
8. `setting.json` remains outside the single-file executable.

To change the listen address, edit `setting.json` next to the executable and
restart the Server. No recompilation is needed.

```dotnetcli
// Local-only (default)
{ "Host": "127.0.0.1", "Port": 5000, "ApiKey": "" }

// LAN / reverse-proxy deployment: authentication is mandatory
{ "Host": "0.0.0.0", "Port": 5000, "ApiKey": "replace-with-a-long-random-secret" }
```

## Security and HTTPS

- The default binding is loopback only and API key authentication is off for
  loopback-only local tools.
-   Any non-loopback binding requires `ApiKey`. Every route checks
  `X-API-Key` or `Authorization: Bearer <key>` with constant-time comparison.
- The Server itself speaks plain HTTP. For remote deployments put it behind a TLS
  reverse proxy (for example nginx, Caddy, Traefik or IIS with HTTPS) and forward
  only to the loopback listener, or tunnel through an encrypted network. Do not
  expose plain HTTP account-session operations to an untrusted network.
- Never log or share account JSON files or API keys.
- Account-session operations alter live game accounts. Keep rate limits and
  network access under your control.

## API overview

All routes are versioned under `/api/v1`. Commands are asynchronous: accepted
commands return `202 Accepted` with `{ "accepted": true, "action": "..." }`, and
results/errors arrive on the event stream as JSON events. Invalid input returns
`400` with `{ "error": { "code": "...", "message": "..." } }`. A stopped backend
returns `503`.

OpenAPI: `GET /api/v1/openapi.json`.

| Area | Method and route | Body / query | Backend action |
| --- | --- | --- | --- |
| Health | `GET /api/v1/health` | — | — |
| Status | `GET /api/v1/status` | — | — |
| Ping | `POST /api/v1/system/ping` | `{}` | `ping` |
| Live events | `GET /api/v1/events` | `?account=&type=` (SSE) | — |
| Recent events | `GET /api/v1/events/recent` | `?limit=` | — |
| Logs | `GET /api/v1/logs` | `?account=&limit=` | — |
| List accounts | `GET /api/v1/accounts` | — | — |
| Register account | `POST /api/v1/accounts` | `{ "account": "path" }` | — |
| Remove account | `DELETE /api/v1/accounts?account=path` | — | `remove` |
| Connect | `POST /api/v1/accounts/connect` | `{ "account", "capturePath"?, "customServerHost"? }` | `connect` |
| Disconnect | `POST /api/v1/accounts/disconnect` | `{ "account" }` | `disconnect` |
| Bag | `POST /api/v1/accounts/bag` | `{ "account" }` | `bag_items` |
| Use item | `POST /api/v1/accounts/items/use` | `{ "account", "itemId", "count" }` | `item_use` |
| Statistics | `POST /api/v1/accounts/statistics` | `{ "account" }` | `account_stats` |
| City growth toggle/poll/stop | `POST /api/v1/accounts/city-growth/{toggle,poll,stop}` | `{ "account" }` | `city_growth_*` |
| City queue refresh | `POST /api/v1/accounts/city/queue/refresh` | `{ "account" }` | `city_queue_refresh` |
| Alliance refresh | `POST /api/v1/accounts/alliance/refresh` | `{ "account" }` | `guild_refresh` |
| Alliance join | `POST /api/v1/accounts/alliance/join` | `{ "account", "guildId" }` | `guild_join` |
| Alliance join by name | `POST /api/v1/accounts/alliance/join-by-name` | `{ "account", "guildName" }` | `guild_join_by_name` |
| Alliance leave | `POST /api/v1/accounts/alliance/leave` | `{ "account" }` | `guild_leave` |
| Alliance auto help | `POST /api/v1/accounts/alliance/auto-help` | `{ "account", "enabled" }` | `alliance_auto_help` |
| Alliance help mode | `POST /api/v1/accounts/alliance/help-mode` | `{ "account", "mode": "human|fast|instant|disabled" }` | `alliance_help_mode` |
| Alliance tech status | `POST /api/v1/accounts/alliance/technology/status` | `{ "account" }` | `alliance_tech_status` |
| Alliance tech donate | `POST /api/v1/accounts/alliance/technology/donate` | `{ "account", "count"? }` | `alliance_tech_donate` |
| Fleet Auto Connect | `POST /api/v1/automation/auto-connect` | `{ "enabled" }` | `auto_connect_set` |
| Fleet reward collection | `POST /api/v1/automation/rewards/collect` | `{ "enabled" }` | `gift_collect_set` |
| Fleet alliance tech | `POST /api/v1/automation/alliance-tech` | `{ "enabled" }` | `alliance_tech_set` |
| Auto Farm plan | `POST /api/v1/accounts/farm/plan` | `{ "account", "plan": { ... } }` | `farm_plan` |
| Auto Farm state | `POST /api/v1/accounts/farm/state` | `{ "account" }` | `farm_state` |
| Auto Farm recall/resume | `POST /api/v1/accounts/farm/{recall,resume}` | `{ "account", "subType"? }` | `farm_recall` / `farm_resume` |
| Auto Bounty | `POST /api/v1/accounts/bounty/auto` | `{ "account", "enabled" }` | `bounty_auto` |
| Bounty spin | `POST /api/v1/accounts/bounty/spin` | `{ "account", "enabled" }` | `bounty_spin` |
| Refinery start/query | `POST /api/v1/accounts/refinery/{start,query}` | `{ "account", "mode"? }` | `refinery_start` / `refinery_query` |
| Refinery stop | `POST /api/v1/accounts/refinery/stop` | `{ "account" }` | `refinery_stop` |
| GrowUP start | `POST /api/v1/accounts/growup/start` | `{ "account", "mode"?: "city", "research"?, "heroes"?, "useBagResources"? }` | `growup_start` |
| GrowUP stop | `POST /api/v1/accounts/growup/stop` | `{ "account" }` | `growup_stop` |
| GrowUP decision | `POST /api/v1/accounts/growup/resource-decision` | `{ "account", "requestId", "approved" }` | `growup_resource_decision` |
| Transport info | `POST /api/v1/accounts/transport/info` | `{ "account" }` | `transport_info` |
| Transport capacity | `POST /api/v1/accounts/transport/capacity` | `{ "account", "targetId" }` | `transport_capacity` |
| Transport send | `POST /api/v1/accounts/transport/send` | `{ "account", "targetId", "subType", "amount" }` | `transport_send` |

The command JSON sent to the backend uses the existing `BackendService` command
model; the API does not reimplement any game operation.

### Example requests

```bash
# Health and status (loopback, no API key configured)
curl http://127.0.0.1:5000/api/v1/health
curl http://127.0.0.1:5000/api/v1/status

# Register and connect an account
curl -X POST http://127.0.0.1:5000/api/v1/accounts \
  -H "Content-Type: application/json" \
  -d '{"account":"C:\\accounts\\account.json"}'
curl -X POST http://127.0.0.1:5000/api/v1/accounts/connect \
  -H "Content-Type: application/json" \
  -d '{"account":"C:\\accounts\\account.json"}'

# Live event stream (SSE)
curl -N http://127.0.0.1:5000/api/v1/events

# With API key
curl -H "X-API-Key: YOUR_KEY" http://127.0.0.1:5000/api/v1/status
```

### Real-time events

`GET /api/v1/events` is a Server-Sent Events stream. Each message is one backend
event line:

```text
data: {"type":"connection","account":"C:\\accounts\\account.json","connected":true}

```

Optional filters: `?account=<path>` and `?type=<event type>` (for example
`log`, `connection`, `pong`). A comment keepalive is sent every 15 seconds.
The last 500 events stay in memory for `/api/v1/events/recent` and `/api/v1/logs`.

## Running locally

```bash
dotnet run --project src/FesticalDoomsday.Server/FesticalDoomsday.Server.csproj
```

The first run creates `setting.json` in the build output directory next to the
executable (`bin/Debug/net10.0/setting.json`). Stop the process with `Ctrl+C`.
