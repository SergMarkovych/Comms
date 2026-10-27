---
status: active
app: Comms
feature: run-local-helper
created: 2026-06-13
purpose: Run a LOCAL CommsApp instance for development. Companion to run-local.ps1. Azure deploy is deferred — see DevOps/RUNBOOK.md for the cloud path.
audience: future-self or any agent/human running Comms on a dev box
tracking: AB#536
---

# Run Comms locally (AB#536)

Local dev instance of the Comms service (`CommsApp`, ASP.NET Core net10.0). Azure Container Apps
deployment is deferred; for that path see `DevOps/RUNBOOK.md`. This document and `run-local.ps1`
are the local-run story only — no runtime code is changed by either.

## Run

```powershell
./run-local.ps1                 # http://localhost:5113, Development
./run-local.ps1 -Port 8080      # http://localhost:8080
```

Or raw, from the repo root:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --project CommsApp --no-launch-profile --urls "http://localhost:5113"
```

**Ctrl+C** stops it. Logs stream to the console.

## Prereqs

- **.NET 10 SDK** (`dotnet --version` → 10.x).
- **`CommsApp/appsettings.Development.json` must exist.** It is **gitignored** (holds the dev
  Telegram `BotToken` + `SigningKey`). On a fresh machine, copy the tracked example and fill it in:

  ```powershell
  Copy-Item CommsApp/appsettings.Development.example.json CommsApp/appsettings.Development.json
  ```

  Then edit `CommsApp/appsettings.Development.json` and set, under the `approvals` channel and root:
  - `Comms:Channels:approvals:Settings:BotToken` — your own dev bot token (`<your-bot-token>`)
  - `Comms:Channels:approvals:Settings:ChatId` — your Telegram chat id (`<your-chat-id>`)
  - `Comms:SigningKey` — a local random signing key (`<your-signing-key>`)
  - `Comms:ApiKey` — the example ships `dev-local-comms-key` (documented non-secret dev placeholder)

  The example file is `CommsApp/appsettings.Development.example.json` (verified present this session).

## Config (dev)

From `CommsApp/appsettings.Development.example.json` (the dev file inherits this shape):

| Key | Dev value | Note |
|-----|-----------|------|
| `Comms:DefaultChannel` | `approvals` | the channel used when a request omits `channelId` |
| `Comms:Channels:approvals:Mode` | `LongPoll` | bot polls Telegram; no public webhook needed locally |
| `Comms:Store` | `Sqlite` | local file-backed store |
| `Comms:ApiKey` | `dev-local-comms-key` | documented non-secret dev placeholder; the API-key gate value |
| `Comms:Requests:DefaultTimeout` | `00:05:00` | unanswered requests fail closed (`DefaultOnTimeout: Reject`) |

## Storage

SQLite files are created on first boot **relative to the run CWD** (the repo root when launched via
`run-local.ps1`, which `cd`s there):

- `CommsApp/comms-pending.db` — pending-approval store (`StoreServicesExtensions.cs:27`)
- `CommsApp/comms-inbox.db` — inbound owner-message inbox (`InboxStoreExtensions.cs:34`)

Both are **gitignored**. **Data persists across restarts** — verified end-to-end (AB#517): a pending
approval and an inbound inbox message both survive a process restart.

## Auth

Every `/api/comms/*` endpoint is **closed by default** (authorization fallback policy, ADR-0008) and
requires the header:

```
X-Comms-Api-Key: dev-local-comms-key
```

(the value of `Comms:ApiKey`). Health endpoints are anonymous: `/health`, `/health/live`,
`/health/ready` (`Startup.cs:97-107`).

## Endpoints

Verified against the controllers (paths relative to `http://localhost:<port>`):

| Method | Route | Body / query | Returns |
|--------|-------|--------------|---------|
| GET | `/health` `/health/live` `/health/ready` | — | health (anonymous) |
| POST | `/api/comms/notify` | `{ text, channelId? }` | 202 Accepted |
| POST | `/api/comms/requests` | `{ question, choices? }` | 202 `{ requestId, ... }` |
| GET | `/api/comms/requests/{id}` | — | request status |
| GET | `/api/comms/requests/{id}/answer?wait=N` | `wait` = seconds (0–60) | answer, or **204** if still pending |
| GET | `/api/comms/inbox?after=<cursor>&wait=N` | long-poll owner inbound | messages, or **204** if none |
| POST | `/webhook/telegram/{channelId}` | Telegram update (Webhook mode only) | header `X-Telegram-Bot-Api-Secret-Token` gates it |

Notes: `notify` body is `NotifyMessage` (`Text` required; `ChannelId` optional). `requests` body is
`ApprovalRequest` (`Question` required; `Choices` optional). The `answer` and `inbox` long-polls cap
`wait` at 60s and return 204 when nothing is ready — re-poll with the same cursor. The Telegram
webhook is only used in `Webhook` mode; the local `approvals` channel runs `LongPoll`, so you do not
call it locally.

### Examples

Health check:

```powershell
Invoke-WebRequest -Uri http://localhost:5113/health -Method GET
```

```bash
curl -i http://localhost:5113/health
```

Create an approval request (note the API-key header):

```powershell
$body = @{ question = 'Deploy build 123 to prod?'; choices = @('approve','reject') } | ConvertTo-Json
Invoke-WebRequest -Uri http://localhost:5113/api/comms/requests -Method POST `
  -Headers @{ 'X-Comms-Api-Key' = 'dev-local-comms-key' } `
  -ContentType 'application/json' -Body $body
```

```bash
curl -i -X POST http://localhost:5113/api/comms/requests \
  -H "X-Comms-Api-Key: dev-local-comms-key" \
  -H "Content-Type: application/json" \
  -d '{"question":"Deploy build 123 to prod?","choices":["approve","reject"]}'
```

## Consumer wiring (AQueenApp / other apps via the CommsHelper NuGet)

`CommsHelper`'s `AddCommsClient(...)` binds the config section **`CommsClient`** and reads these keys
(`CommsClientOptions.cs:5,7,13`):

| Config key | Purpose |
|------------|---------|
| `CommsClient:BaseAddress` | base URL of the Comms service — point at `http://localhost:<port>` |
| `CommsClient:ApiKey` | sent as the `X-Comms-Api-Key` header on every request (`CommsClientServiceCollectionExtensions.cs:10,29`); must equal the service's `Comms:ApiKey` |

`BaseAddress` must be an absolute URI (`CommsClientServiceCollectionExtensions.cs:23`). The `ApiKey`
is treated as a secret in the consuming app — supply it via user-secrets / environment, **not** a
committed config file (`CommsClientOptions.cs:9-12`). Other (optional) keys: `PollWaitSeconds`,
`MaxTotalWait`, `RetryBackoff`.

Snippet shape in the **consuming** app's config (e.g. AQueenApp — do not edit it from here):

```json
{
  "CommsClient": {
    "BaseAddress": "http://localhost:5113",
    "ApiKey": "dev-local-comms-key"
  }
}
```

## Troubleshooting

- **Host won't start, exits immediately.** The host now **fails loud on bad channel config** (AB#522).
  Read the startup error — it names the misconfigured channel. Common causes: missing/empty
  `BotToken` or `ChatId` for the `approvals` channel, or `appsettings.Development.json` not yet copied
  from the example.
- **Every `/api/comms/*` call returns 401.** Missing or wrong `X-Comms-Api-Key` header — it must equal
  `Comms:ApiKey` (dev: `dev-local-comms-key`).
- **Port already in use.** Pass a free port: `./run-local.ps1 -Port 8080`.
- **DB files appear in an unexpected folder.** They are created relative to the run CWD; launch via
  `run-local.ps1` (which `cd`s to the repo root) for consistent placement under `CommsApp/`.
- **Want it always running?** `scripts/install-autostart.ps1` registers a logon + every-15-min keepalive
  task that relaunches Comms through this same `run-local.ps1` and alerts on Telegram if it stays down.
  See `DevOps/RUNBOOK.md` section 13.
