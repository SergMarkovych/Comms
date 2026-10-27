---
status: active
app: Comms
feature: deploy-to-azure-container-apps
created: 2026-06-11
last-updated: 2026-06-11
purpose: master runbook — read this first. Single source of truth for provisioning, deploying, and live-verifying CommsApp on Azure Container Apps (AB#327). Operational wrapper around DEPLOY.md.
audience: future-self or any agent/human handed this repo cold
---

# CommsApp Deployment Runbook (Azure Container Apps) — AB#327

> **This runbook is the operational manual. `DevOps/DEPLOY.md` is the procedural step source.**
> The 11 raw deploy steps live in DEPLOY.md and are not restated here. This document adds
> what DEPLOY.md does not carry: the hard gating dependency, the pre-flight, the cross-task
> token-rotation constraint, acceptance criteria, troubleshooting, recovery, cost, and a
> reference table. Run Section 1 → 2, then execute DEPLOY.md, then Section 3.

## 0. What this is

CommsApp is a config-driven multi-channel comms service (HITL approvals over Telegram). AB#327 provisions its Azure footprint and deploys it to **Azure Container Apps** (ACA), then live-verifies that the Telegram webhook is registered and answering. The full IaC + pipelines already exist:

```
Comms/
├─ CommsApp/                     # the runnable ASP.NET (net10.0) service; listens :8080 in-container
│  ├─ Dockerfile                 # cloud-built via `az acr build` (no local Docker)
│  └─ Controllers/TelegramWebhookController.cs   # POST /webhook/telegram/{channelId}
├─ DevOps/
│  ├─ Bicep/main.bicep           # complete ACA stack (ACR, KV, env, app, storage, LA, AppInsights)
│  ├─ Bicep/parameters.prod.json # 2 placeholders to fill: telegramChatId, telegramWebhookUrl
│  ├─ BuildPipelines/azure-pipelines.yml   # CI: build/test/pack/publish
│  ├─ ReleasePipelines/release.yml         # CD: deploy bicep → acr build → containerapp update
│  ├─ DEPLOY.md                  # the 11-step procedural guide (canonical step source)
│  └─ RUNBOOK.md                 # this file
└─ docs/adr/0005-app-service-to-container-apps.md   # why ACA
```

ADO area path: `Apps\Comms`. Tracking item: **AB#327**.

## 1. Prerequisites (manual / blocking — cannot start without these)

| # | Step | One-time? | Blocking? | Status |
|---|------|-----------|-----------|--------|
| 1 | **Azure subscription on Pay-As-You-Go** — NOT a provisioning gate. A `what-if` on 2026-06-11 provisioned the whole stack clean on the current subscription (17 resources, `status: Succeeded`, no quota/billing error). PAYG is needed for the deploy to *survive*: the subscription is `FreeTrial_2014-09-01` with **spendingLimit On**, so once the always-on stack bills past the free credit it auto-**suspends**, and the trial **expires ~2026-06-12** (AB#2) after which resources are torn down. | one-time | **survival, not provisioning** | ⚪ pending — see **AB#2 / AB#5** |
| 2 | **Rotated Telegram bot token** — the prod KV `Telegram--BotToken` MUST be the NEW token from the rotation, never the history-leaked dev token. | one-time | **HARD GATE** | ⚪ pending — see **AB#330** |
| 3 | Azure CLI ≥ 2.60 with `az bicep install` | one-time per machine | yes | verify: `az version` |
| 4 | ADO service connection (`comms-prod-azure`) scoped to `comms-prod-rg`, with **Contributor + User Access Administrator** (UAA needed because Bicep creates role assignments) | one-time | yes (only if deploying via pipeline) | DEPLOY.md §3 |
| 5 | Approver Telegram chat id (for `telegramChatId` param) | one-time | yes | ⚪ supply at DEPLOY.md §9 |
| 6 | A strong random `Telegram--WebhookSecretToken` (the ONLY authenticator on the public webhook endpoint) | one-time | yes | generate at DEPLOY.md §7 |

> **#2 is a true hard gate; #1 is conditional.** #2 (rotated token) prevents re-publishing a leaked secret into prod — never deploy without it. #1 (PAYG) is **not** required to provision — the stack deploys clean on the trial (verified by `what-if`, 2026-06-11) — but on the trial it will suspend (spending limit) or be torn down (trial expiry ~2026-06-12). Deploy on the trial ONLY for a throwaway live-verify you tear down immediately; upgrade to PAYG for any deployment meant to persist. Both are user-gated (Azure billing + secret rotation).

## 2. Quick path (execute once prerequisites clear)

Two ways to run the deploy; both produce the same result.

**A. Manual (recommended for first deploy — full visibility):** follow `DevOps/DEPLOY.md` steps 1→11 in order. It is idempotent on re-run. Expected order constraint: the Container App's first revision reports a pull error until the image is pushed (DEPLOY.md §5 note) — this is normal.

**B. Pipeline (for repeat deploys):** `DevOps/ReleasePipelines/release.yml`. Before first run, fill the owner parameters (currently placeholders): `azureServiceConnection`, `subscriptionId` (`077f269d-223b-4d96-a8ba-77a83ff497b4`), `acrName` (`commsprodacr`), `imageTag`, `location` (`eastus`). The pipeline runs: deploy Bicep → `az acr build` → `az containerapp update`.

There is **no single one-shot script** — deployment interleaves a manual KV-secret-set and a param fill-in (FQDN is only known after the first deploy). The minimum cold sequence is DEPLOY.md §1–§11. <!-- gap: no setup-all.ps1 orchestrator exists; sequence is manual by design because FQDN→webhook-URL is a two-pass dependency -->

## 3. Verification (acceptance criteria for AB#327)

AB#327 is **done** only when all of the following pass.

**3.1 Infra provisioned** — confirm each resource from the Section 9 table exists:
```bash
az resource list --resource-group comms-prod-rg -o table
```

**3.2 KV secrets are real (not placeholders)** — all four must be set:
```bash
for s in Comms--SigningKey Telegram--BotToken Comms--ApiKey Telegram--WebhookSecretToken; do
  az keyvault secret show --vault-name comms-prod-kv --name $s --query "attributes.enabled" -o tsv
done
```
Bicep seeds these with placeholder values; if any still equals its placeholder, the app will 401 or fail to register.

**3.3 Container App running:**
```bash
az containerapp revision list --name comms-prod-app --resource-group comms-prod-rg \
  --query "[0].{name:name, active:properties.active, running:properties.runningState}" -o table
```
Expect `active=true`, `runningState=Running`.

**3.4 Health endpoint:**
```bash
curl -i https://<containerAppFqdn>/health     # expect HTTP 200
```

**3.5 Webhook registered with Telegram** (the app self-registers on startup — `TelegramWebhookRegistrar`):
```bash
curl "https://api.telegram.org/bot<ROTATED_BOT_TOKEN>/getWebhookInfo"
```
Expect `result.url = https://<fqdn>/webhook/telegram/telegram` and `pending_update_count` low/zero.

**3.6 End-to-end smoke (the real acceptance test):** trigger an approval through CommsApp (or send the bot a message that produces a confirm/deny inline keyboard), press a button in Telegram, and confirm the callback is processed — check logs for `Registered Telegram webhook for channel` and the pending-request row resolving:
```bash
az containerapp logs show --name comms-prod-app --resource-group comms-prod-rg --follow
```

## 4. Ongoing operations

| Cadence | Activity | Command / reference |
|---------|----------|---------------------|
| **2026-06-12 (CRITICAL)** | Azure subscription → PAYG before the free trial lapses — else the subscription is disabled and all resources torn down. (Provisioning itself is not blocked on the trial; survival is.) | AB#2 / AB#5 |
| Per release | Build + push new image tag, redeploy | DEPLOY.md §6 (`az acr build` with incremented tag) + §9 redeploy |
| On secret rotation | Re-`az keyvault secret set` then restart revision | DEPLOY.md §7 |
| Bot-token rotation (≥ every 90 days from last rotation, or on suspected leak) | Rotate via @BotFather → update `Telegram--BotToken` in KV → restart → re-verify §3.5 | AB#330 establishes the first rotation |
| On FQDN change (rare) | Update `telegramWebhookUrl` param → redeploy (app re-registers) | DEPLOY.md §9 |

## 5. Troubleshooting

**5.1 Container App first revision shows `ImagePullBackOff` / pull error.**
Cause: Bicep creates the Container App resource before the image exists in ACR (ordering constraint). Fix: complete DEPLOY.md §6 (`az acr build`), then the revision pulls on next restart/redeploy. Expected on first deploy — not a real failure. (DEPLOY.md §5 note, §"Deployment ordering note".)

**5.2 Webhook returns 401 / Telegram shows no registered URL.**
Cause: one of the four telegram config values is missing — `BotToken`, `WebhookSecretToken` (KV secrets), or `ChatId`, `WebhookUrl` (params). The channel silently fails to register if any is absent. Fix: confirm all four (DEPLOY.md §7 mapping table + §9), restart the revision, re-check §3.5.

**5.3 Webhook secret-token mismatch after a manual `setWebhook`.**
Cause: manually calling Telegram `setWebhook` races the app's own `TelegramWebhookRegistrar` and can desync the secret token, breaking the constant-time 401 check on the public endpoint. Fix: **never** call `setWebhook` by hand — let the app register from config (DEPLOY.md §9 warning). If desynced, restart the revision to re-register.

**5.4 Bicep deploy fails on storage account name.**
Cause: storage account names are globally unique; `commsprodstore` may be taken. Fix: change `storageAccountName` in `parameters.prod.json`, re-run what-if + deploy (DEPLOY.md §"Storage account name uniqueness").

**5.5 SQLite errors / DB locked over the Azure Files mount.**
Cause: SMB share + SQLite needs WAL. Already handled — `Program.cs` sets `PRAGMA journal_mode=WAL` on first open (guarded by `Database.IsSqlite()`); WAL side-car files land on the share. No action unless WAL files are missing, which indicates the pragma didn't run (check startup logs). (DEPLOY.md §11.)

**5.6 Subscription suspended / resources disappear (free-trial billing).**
Cause: NOT a provisioning quota — provisioning succeeds on the trial (verified by `what-if`). The free trial has **spendingLimit On**: once the always-on stack (min-1 replica + ACR + storage) bills past the free credit the subscription auto-suspends, and the trial fully **expires ~2026-06-12** → resources torn down. Fix: upgrade to PAYG (AB#2/AB#5). This is a survival gate, not a deploy-time error.

<!-- gap: no implementation.md journal exists for Comms; troubleshooting is sourced from DEPLOY.md notes + code (Program.cs, TelegramWebhookController.cs, TelegramWebhookRegistrar.cs) rather than a captured-gotchas log. Add real incidents here after first live deploy. -->

## 6. First-time setup (cold start)

From "nothing provisioned" to a verified deploy:
1. Clear Section 1 #2 (rotated token — hard gate). For #1 (PAYG): required only for a *persisting* deploy; a throwaway live-verify can run on the free trial (it provisions clean) and be torn down. Both are user-gated.
2. `az login`; `az account set --subscription 077f269d-223b-4d96-a8ba-77a83ff497b4` (DEPLOY.md §1).
3. Create resource group `comms-prod-rg` in `eastus` if absent (DEPLOY.md §2).
4. (Pipeline route only) create the ADO service connection with Contributor + UAA (DEPLOY.md §3).
5. Validate Bicep with `what-if`; confirm no unintended deletions (DEPLOY.md §4).
6. Deploy Bicep (DEPLOY.md §5) → note `acrLoginServer`, `keyVaultUri`, `containerAppFqdn` outputs.
7. `az acr build` the image (DEPLOY.md §6).
8. Set the four KV secrets — use the **rotated** bot token (DEPLOY.md §7), restart revision.
9. Read the FQDN (DEPLOY.md §8); set `telegramChatId` + `telegramWebhookUrl=https://<fqdn>/webhook/telegram/telegram` in `parameters.prod.json` (DEPLOY.md §9); redeploy.
10. Run all of Section 3 acceptance checks.

## 7. Cost monitoring

**Keeping this under ~$10/month is a config choice, not a hope.** Monthly cost computed from the **live Azure Retail Prices API** (East US, 2026-06-11), 730 hrs/mo, free grant 180k vCPU-s + 360k GiB-s/mo:

| Resource | As-shipped (min-1 always-on, idle) | With scale-to-zero | Note |
|----------|------------------------------------|--------------------|------|
| Container App (0.5 vCPU / 1 GiB) | **~$10** | **~$0** | Idle min-1 bills at the **idle** vCPU rate ($3e-6/s, not the $2.4e-5 active rate): vCPU ~$3.4 + memory ~$6.8 after the free grant. Memory costs the same idle or active. |
| ACR Basic | **~$5** ($0.1666/day) | **~$5** | Fixed floor for a private registry — the dominant cost under scale-to-zero. Remove only by deleting ACR between deploys or using a public image. |
| Storage (LRS + 5 GiB share) | <$1 | <$1 | Negligible. |
| Log Analytics + App Insights | ~$0–2 | ~$0–2 | First ~5 GB/mo ~free; low volume. Cut retention to reduce. |
| Key Vault, identity, role assignments | ~$0 | ~$0 | Per-operation pennies. |
| **Total** | **~$15/mo** | **~$5/mo** | |

(Rates: vCPU active $2.4e-5/s, vCPU idle $3e-6/s, memory $3e-6/GiB-s either state, requests $0.40/1M, ACR Basic $0.1666/day. List price; verify against the first real bill.)

**To hit a <$10 target, two levers:**
1. **Scale the Container App to zero** — `minReplicas: 0` in `DevOps/Bicep/main.bicep` (already set in the scale block; keep `maxReplicas: 1` — SQLite on the single Azure Files mount is single-writer). Idle cost → ~$0; you pay only when traffic arrives. The app wakes on Telegram's webhook push (delivery is retried, `setWebhook` is durable) and on the consumer's long-poll, so approvals still work — tradeoff is a few-seconds cold start on the first request after idle. Takes the bill from ~$15 to **~$5 (just the ACR floor)**. **Caveat (adversarial review):** while scaled to zero the `TimeoutSweeper` background service doesn't run, so a never-answered request's fail-closed `Reject` is recorded on the *next wake*, not exactly at its 5-min deadline (durable state still resolves correctly — only the wall-clock timing slips). Fine for HITL; if a hard timeout ever matters, add an external wake (an ACA scheduled job / Logic App ping) and pin `Comms:Requests:SweepInterval` in `appsettings.Production.json` (currently unset → code default).
2. **Tear down between uses** — `az group delete --name comms-prod-rg` (Section 8.1) → **$0**, redeploy (~10–15 min) when needed. Best if the service is only needed intermittently.

**Cost control (PAYG removes the free trial's auto-suspend safety net — this matters):** set an Azure budget with email alerts so overruns warn you instead of surprising you:
```bash
az consumption budget create --budget-name comms-cap --amount 10 --time-grain Monthly \
  --category Cost --resource-group comms-prod-rg \
  --start-date <YYYY-MM-01> --end-date <YYYY-12-31>
# add 50/80/100% alert thresholds + your email via the portal or --notifications
```
A budget *alerts*; it does not *stop* spend. For a hard stop, wire the budget's Action Group to a Logic App / Function that runs `az containerapp update --min-replicas 0` (or deletes the RG) at 100% — optional; scale-to-zero + the alert is usually enough at this size.

Monitor actual spend monthly:
```bash
az consumption usage list --start-date <YYYY-MM-01> --end-date <YYYY-MM-DD> \
  --query "[?contains(instanceName,'comms')].{name:instanceName, cost:pretaxCost}" -o table
```
<!-- gap: estimates are list-price order-of-magnitude; record the first real monthly bill here. -->

## 8. Reset / disaster recovery

**8.1 Start completely over (full teardown):**
```bash
az group delete --name comms-prod-rg --yes --no-wait
```
Deletes all Section 9 resources. KV has 7-day soft-delete — purge explicitly if you need the name back immediately:
```bash
az keyvault purge --name comms-prod-kv
```
Then re-run Section 6. Expected duration: teardown ~3–5 min; full re-provision ~10–15 min.

**8.2 Secrets lost / KV recreated:** re-run DEPLOY.md §7 with the four values (signing key, rotated bot token, api key, webhook secret token), restart the revision. The signing key being regenerated invalidates any in-flight correlation tokens — acceptable on a cold restart.

**8.3 Service degraded:** scale checks — confirm replica count and recent revision health:
```bash
az containerapp revision list --name comms-prod-app --resource-group comms-prod-rg -o table
az containerapp update --name comms-prod-app --resource-group comms-prod-rg --min-replicas 1 --max-replicas 1
```
Roll back by pointing traffic at the last-good revision (`az containerapp ingress traffic set`).

## 9. Reference

**9.1 Azure**
| Item | Value |
|------|-------|
| Subscription id | `077f269d-223b-4d96-a8ba-77a83ff497b4` |
| Resource group (prod) | `comms-prod-rg` |
| Region | `eastus` |
| Container App | `comms-prod-app` (1 replica, ingress :8080 external, HTTPS-only) |
| Container Apps env | `comms-prod-env` |
| ACR | `commsprodacr` (Basic, login server `commsprodacr.azurecr.io`) |
| Key Vault | `comms-prod-kv` (RBAC, 7-day soft-delete) |
| Managed identity (UAMI) | `comms-prod-id` (AcrPull + KV Secrets User) |
| Storage / file share | `commsprodstore` / `comms-data` (5 GiB SMB, mounted `/mnt/comms-data`) |
| Log Analytics / App Insights | `comms-prod-logs` / `comms-prod-appi` |
| Container App FQDN | ⚪ known only after first deploy — capture here |
| Image | `commsprodacr.azurecr.io/commsapp:v1.1.0` |

**9.2 App routes & config**
| Item | Value |
|------|-------|
| Health | `GET /health` (open, no auth) |
| Webhook | `POST /webhook/telegram/telegram` (route `/webhook/telegram/{channelId}`, `channelId=telegram`) |
| Webhook auth | header `X-Telegram-Bot-Api-Secret-Token`, constant-time compare |
| API gate | `/api/comms/*` requires `X-Comms-Api-Key` when `Comms:ApiKey` set |
| In-container listen | `http://+:8080` (`ASPNETCORE_URLS`) |

**9.3 KV secret → app config mapping** (`--` → `__`)
| Key Vault secret | App config key |
|------------------|----------------|
| `Comms--SigningKey` | `Comms__SigningKey` |
| `Telegram--BotToken` | `Comms__Channels__telegram__Settings__BotToken` |
| `Comms--ApiKey` | `Comms__ApiKey` |
| `Telegram--WebhookSecretToken` | `Comms__Channels__telegram__Settings__WebhookSecretToken` |

**9.4 Key dates**
| Date | Event |
|------|-------|
| 2026-06-12 | Free trial expires → upgrade to PAYG (AB#2/AB#5) or the subscription is disabled + resources torn down (does NOT block provisioning) |
| +90 days from first rotation | Bot-token rotation cadence (AB#330) |

## 10. Glossary

| Term | Meaning |
|------|---------|
| ACA | Azure Container Apps — serverless container hosting |
| ACR | Azure Container Registry — image store |
| UAMI | User-Assigned Managed Identity — passwordless Azure identity for ACR pull + KV access |
| KV | Azure Key Vault — secret store |
| FQDN | Fully-Qualified Domain Name — the Container App's public hostname |
| WAL | Write-Ahead Logging — SQLite journal mode required over SMB |
| HITL | Human-In-The-Loop — the approval pattern Comms implements |
| PAYG | Pay-As-You-Go — Azure tier needed for the deploy to *persist* (the free trial provisions ACA fine but suspends on its spending limit / expires). Note: PAYG removes the trial's auto-suspend safety net — use a budget alert (§7). |

## 11. Where to ask for help

| Symptom area | Resource |
|--------------|----------|
| Container Apps deploy / scaling | https://learn.microsoft.com/azure/container-apps/ |
| ACR build / push | https://learn.microsoft.com/azure/container-registry/ |
| Key Vault references in ACA | https://learn.microsoft.com/azure/container-apps/manage-secrets |
| Telegram webhook / getWebhookInfo | https://core.telegram.org/bots/api#setwebhook |
| ADO service connections | https://learn.microsoft.com/azure/devops/pipelines/library/service-endpoints |

## 12. Skills / workflow trace

Produced via `/claim-task` (AB#327 local claim) → `Explore` agent (repo deploy-artifact map) → `/create-runbook`. Sourced from `DevOps/DEPLOY.md`, `DevOps/Bicep/main.bicep`, `docs/adr/0005-app-service-to-container-apps.md`, and the app code (`Program.cs`, `Controllers/TelegramWebhookController.cs`, `Channels/Telegram/TelegramWebhookRegistrar.cs`). Improvements → `D:/Git/.claude/evolution/`.

## 13. Always-on (autostart + keepalive) — AB#858

The Azure path above is deferred; today Comms runs on the owner's Windows box (MYSERVER) through
`run-local.ps1`. This section keeps that local instance up without anyone starting it by hand. It is
**not** a Windows service: Comms still runs as a normal app, through the same `run-local.ps1` launch
path, with the same `CommsApp/appsettings.Development.json`, secrets and working dir.

**What runs.** `scripts/install-autostart.ps1` registers ONE per-user Scheduled Task, `\CommsKeepalive`.
It runs `scripts/comms-keepalive.ps1` at logon and then every `-IntervalMinutes` (default **15**), as the
owner, non-elevated, only while the owner is logged on. No password is stored and no admin is needed.

Each keepalive run:

1. `GET http://localhost:5113/health` (5 s timeout). Healthy: nothing else happens.
2. Not healthy, but Comms is already starting or holding the port (a process listening on 5113, a
   `CommsApp` process, or the launcher from an earlier keepalive run that is still alive, matched by PID
   **and** start time): it never starts a second instance. If Comms stays unhealthy past the grace
   period (180 s), it alerts.
3. Nothing running: it launches `run-local.ps1 -Port 5113` hidden, through WMI, so the launch is not a
   child of the task and ending the task can't take Comms down with it. Output is appended to
   `comms.log`. It then waits up to 180 s for `/health`. Still down: it alerts.

A run lock (`keepalive.lock`, opened exclusively) stops two overlapping runs from both launching.

**Launcher pinning.** The launchers are scripts inside repos, and they run as the owner. If an agent ever
works in the Comms or AQueenApp repo, it could edit `run-local.ps1` and get owner code execution at the
next relaunch. To prevent that, `install-autostart.ps1` records the SHA256 of every launcher it will use in
`%LOCALAPPDATA%\Comms\keepalive\launchers.json`: Comms `run-local.ps1`, plus AQueen's with
`-IncludeAQueen`. Before every relaunch the keepalive recomputes each hash. On a mismatch, or if no pin
exists, it does **not** launch. It logs the refusal and sends the alert "launcher changed since install:
<path>; re-run install-autostart.ps1 to accept", rate-limited like the down alerts. After an intended
change, such as a `git pull` that touches `run-local.ps1`, review the change and re-run the installer to
accept it. Git state is deliberately not used for this decision, because a repo's git config can be
agent-controlled. The pin covers the launcher script only. Code that the launcher builds (`dotnet run`)
is not pinned.

**Alerts.** Comms can't announce its own outage, so the keepalive calls the Telegram Bot API
(`sendMessage`) directly, with the `BotToken` + `ChatId` of `Comms:DefaultChannel` read from the same
`CommsApp/appsettings.Development.json`. There is at most one down alert per app per 30 min, and one
recovery message once it is healthy again (sent only after a down alert actually went out). The token is
never logged; send errors are redacted. If the token/chat id is missing, the keepalive still relaunches
Comms but logs "alert not sent".

**AQueen (optional).** With `-IncludeAQueen` the keepalive also watches AQueen on `:5000` and relaunches it
through `AQueenApp/scripts/run-local.ps1`. It does this only once Comms is healthy, so AQueen's launcher
reuses this Comms (it already skips starting Comms when `:5113/health` is healthy) instead of starting
and owning its own. AQueen's launcher needs `-DefaultWorkingDir`: pass `-AQueenDefaultWorkingDir` or set
the `InboxConsumer__DefaultWorkingDir` User env var. The AQueen grace period is 300 s, because its
launcher builds first.

### Install / update / uninstall (owner, from the main clone, normal non-admin pwsh)

```powershell
# Preview: preflight + power check + the exact task it would register. Changes nothing.
pwsh -NoProfile -File D:/Git/Comms/scripts/install-autostart.ps1 -WhatIf

# Install (re-run any time to update in place; idempotent)
pwsh -NoProfile -File D:/Git/Comms/scripts/install-autostart.ps1

# Also keep AQueen up
pwsh -NoProfile -File D:/Git/Comms/scripts/install-autostart.ps1 -IncludeAQueen -AQueenDefaultWorkingDir D:/Git/<repo>

# Different interval
pwsh -NoProfile -File D:/Git/Comms/scripts/install-autostart.ps1 -IntervalMinutes 5

# Remove the task (does NOT stop a running Comms/AQueen)
pwsh -NoProfile -File D:/Git/Comms/scripts/install-autostart.ps1 -Uninstall
```

The first run fires about a minute after install, and again at every logon. If `Register-ScheduledTask`
returns "Access is denied" on this machine, run the same command once from an elevated pwsh. The task
still runs as you, non-elevated.

### Status, logs, pause

| Want | Command |
|------|---------|
| Is Comms up? | `Invoke-WebRequest http://localhost:5113/health -SkipHttpErrorCheck` |
| Task status / last result | `Get-ScheduledTask CommsKeepalive \| Get-ScheduledTaskInfo` |
| Run a check now | `Start-ScheduledTask CommsKeepalive` (or `pwsh -File scripts/comms-keepalive.ps1 -Verbose`) |
| Keepalive decisions | `%LOCALAPPDATA%\Comms\keepalive\keepalive.log` (rolled at 1 MB) |
| Output of a keepalive-launched Comms / AQueen | `%LOCALAPPDATA%\Comms\keepalive\comms.log` / `aqueen.log` (rolled at 20 MB on the next launch) |
| Down-since / launcher / last-alert state | `%LOCALAPPDATA%\Comms\keepalive\state.json` (safe to delete) |
| Pause it (e.g. to debug Comms) | `Disable-ScheduledTask CommsKeepalive`; later `Enable-ScheduledTask CommsKeepalive` |
| Stop a keepalive-launched Comms | it runs hidden: stop the `CommsApp` process (Task Manager / `Stop-Process -Name CommsApp`) |

Running `./run-local.ps1` by hand still works. While your instance is up, the keepalive sees it healthy and
does nothing. When you stop it, the next keepalive run (within `-IntervalMinutes`) relaunches Comms
hidden. Disable the task first if you want Comms to stay down.

**Config changes** (`appsettings.Development.json`) take effect when Comms restarts: stop the `CommsApp`
process and the next keepalive run starts it with the new config. **Code changes** too: `run-local.ps1` is
`dotnet run`, so a relaunch builds whatever is checked out in the main clone. A broken working tree means a
failed relaunch and an outage alert.

### Power / sleep

The keepalive can't help while the box is asleep. `install-autostart.ps1` **checks** the AC sleep and
hibernate timeouts (`powercfg /query SCHEME_CURRENT SUB_SLEEP STANDBYIDLE|HIBERNATEIDLE`) and warns if
either is non-zero. It **never changes** power settings. To keep the box awake on AC, run:

```powershell
powercfg /change standby-timeout-ac 0
powercfg /change hibernate-timeout-ac 0
```

### Limits (by design)

- It runs only while the owner is logged on, because the logon type is Interactive and no password is
  stored. After a reboot, Comms comes back at the owner's next logon, not at boot. Boot-time start would
  need a stored-password task or a service. The service option was dropped by the owner.
- Each task run starts `pwsh -WindowStyle Hidden`, so a console window can flash briefly every interval.
  The relaunched Comms/AQueen windows themselves are created hidden.
- Detection granularity is `-IntervalMinutes`. With the default 15, an outage can last up to about
  15 min plus the 180 s grace before the relaunch or alert.

Tests: `pwsh -NoProfile -File scripts/tests/keepalive.tests.ps1` (self-checking, no Pester. HTTP, process,
launch, clock and Telegram are faked).
