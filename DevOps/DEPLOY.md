# CommsApp — Owner Deployment Guide (Container Apps)

Migrated from Linux App Service per ADR-0005. Supersedes the App Service runbook.

Prerequisites: Azure CLI >= 2.60 with `az bicep install` (Bicep CLI), access to the
target subscription. No local Docker daemon required — image build is cloud-side via
`az acr build`.

---

## 1. Authenticate

```
az login
az account set --subscription 077f269d-223b-4d96-a8ba-77a83ff497b4
az account show --query id -o tsv   # confirm correct subscription
```

---

## 2. Resource group (already exists — skip if present)

```
az group create --name comms-prod-rg --location eastus
```

For dev:
```
az group create --name comms-dev-rg --location eastus
```

---

## 3. ADO service connection

In Azure DevOps:
- Project Settings > Service connections > New > Azure Resource Manager > Service principal (automatic).
- Scope: Subscription, resource group = `comms-prod-rg`.
- Name: e.g. `comms-prod-azure`.
- Grant **Contributor** + **User Access Administrator** on the resource group.
  User Access Administrator is required because Bicep creates role assignments
  (AcrPull, Key Vault Secrets User) for the managed identity.

Grant via CLI if preferred:
```
az role assignment create \
  --assignee <service-principal-object-id> \
  --role "User Access Administrator" \
  --scope /subscriptions/077f269d-223b-4d96-a8ba-77a83ff497b4/resourceGroups/comms-prod-rg
```

---

## 4. Validate Bicep (build + what-if)

```
az bicep build --file DevOps/Bicep/main.bicep

az deployment group what-if \
  --resource-group comms-prod-rg \
  --template-file DevOps/Bicep/main.bicep \
  --parameters @DevOps/Bicep/parameters.prod.json
```

Review what-if output — confirm no unintended deletions before proceeding.

---

## 5. Deploy ACR-bearing infra (first pass — deploys everything except image)

The Container App is included in this deployment. It will be created with the
placeholder image tag. The first revision will fail to pull until step 6 completes;
that is expected — the Container App resource must exist so ACR role assignments
(created by Bicep) are active before the image push.

```
az deployment group create \
  --resource-group comms-prod-rg \
  --template-file DevOps/Bicep/main.bicep \
  --parameters @DevOps/Bicep/parameters.prod.json \
  --name comms-prod-deploy-$(date +%Y%m%d%H%M%S)
```

Note the outputs:
- `acrLoginServer` — needed for image push
- `keyVaultUri` — needed for secret verification
- `containerAppFqdn` — the public hostname
- `uamiPrincipalId` / `uamiClientId` — for audit

---

## 6. Build and push the image (cloud-side, no local Docker)

Run from the repo root. The Dockerfile context is the repo root; the file is at
`CommsApp/Dockerfile`.

```
az acr build \
  --registry commsprodacr \
  --image commsapp:v1.1.0 \
  --file CommsApp/Dockerfile \
  .
```

This command runs the Docker build inside Azure (ACR Tasks) and pushes directly to
`commsprodacr.azurecr.io/commsapp:v1.1.0`. No local Docker daemon required.

For subsequent releases, increment the tag and pass `imageTag` to the deployment:
```
az acr build \
  --registry commsprodacr \
  --image commsapp:<new-tag> \
  --file CommsApp/Dockerfile \
  .

az deployment group create \
  --resource-group comms-prod-rg \
  --template-file DevOps/Bicep/main.bicep \
  --parameters @DevOps/Bicep/parameters.prod.json \
  --parameters imageTag=<new-tag> \
  --name comms-prod-deploy-$(date +%Y%m%d%H%M%S)
```

---

## 7. Set Key Vault secret values (REQUIRED before the app starts)

The Bicep creates secret slots with placeholder values. Replace each one:

```
az keyvault secret set \
  --vault-name comms-prod-kv \
  --name Comms--SigningKey \
  --value "<your-signing-key>"

az keyvault secret set \
  --vault-name comms-prod-kv \
  --name Telegram--BotToken \
  --value "<your-telegram-bot-token>"

az keyvault secret set \
  --vault-name comms-prod-kv \
  --name Comms--ApiKey \
  --value "<your-comms-api-key>"

az keyvault secret set \
  --vault-name comms-prod-kv \
  --name Telegram--WebhookSecretToken \
  --value "<a-strong-random-token — the only authenticator on the public webhook endpoint>"
```

Secret name mapping — double-dash (`--`) in KV maps to double-underscore (`__`) in
ASP.NET Core config:

| Key Vault secret name          | App env-var / config key                                  |
|--------------------------------|-----------------------------------------------------------|
| `Comms--SigningKey`            | `Comms__SigningKey`                                       |
| `Telegram--BotToken`          | `Comms__Channels__telegram__Settings__BotToken`           |
| `Comms--ApiKey`                | `Comms__ApiKey`                                           |
| `Telegram--WebhookSecretToken` | `Comms__Channels__telegram__Settings__WebhookSecretToken` |

`Comms--ApiKey` is **not optional**: the `/api/comms` control-plane gate is fail-closed, so
if it is empty or unset every `/api/comms` request is rejected with `401` (the Telegram
webhook and `/health` stay reachable). Set it before the app serves traffic. See the API
authentication section in the root `README.md`.

Two further telegram-channel values are **non-secret deployment params** in
`parameters.prod.json` (not KV secrets) — `telegramChatId` (approver chat id) and
`telegramWebhookUrl` (set after the FQDN is known). See step 9. Without all four of
ChatId / BotToken / WebhookUrl / WebhookSecretToken the channel silently fails to
register and the webhook returns 401.

After setting secrets, restart the Container App to pick them up:
```
az containerapp revision restart \
  --name comms-prod-app \
  --resource-group comms-prod-rg \
  --revision $(az containerapp revision list \
                --name comms-prod-app \
                --resource-group comms-prod-rg \
                --query "[0].name" -o tsv)
```

---

## 8. Get the FQDN

From deployment outputs:
```
az deployment group show \
  --resource-group comms-prod-rg \
  --name <deployment-name> \
  --query properties.outputs.containerAppFqdn.value -o tsv
```

Or directly:
```
az containerapp show \
  --name comms-prod-app \
  --resource-group comms-prod-rg \
  --query properties.configuration.ingress.fqdn -o tsv
```

---

## 9. Complete the Telegram channel config — the app self-registers the webhook

The app registers its own Telegram webhook on startup (`TelegramWebhookRegistrar`
calls `SetWebhook` from config) — you do **NOT** call `setWebhook` by hand. The
webhook secret token was set in step 7 (`Telegram--WebhookSecretToken`). Now set the
two non-secret params in `parameters.prod.json`:

1. **`telegramChatId`** — the approver's Telegram chat id (replace
   `REPLACE_WITH_APPROVER_CHAT_ID`).
2. **`telegramWebhookUrl`** — now that step 8 gave you the FQDN, set it to
   `https://<fqdn>/webhook/telegram/telegram` (replace
   `REPLACE_AFTER_FIRST_DEPLOY_WITH_FQDN`).

Redeploy so the new env values reach the revision — the app re-registers the webhook
on the next start:
```
az deployment group create \
  --resource-group comms-prod-rg \
  --template-file DevOps/Bicep/main.bicep \
  --parameters @DevOps/Bicep/parameters.prod.json \
  --name comms-prod-deploy-$(date +%Y%m%d%H%M%S)
```

The route is `/webhook/telegram/{channelId}`; `channelId` = `telegram` (the channel
key in prod config), so the registered URL is `https://<fqdn>/webhook/telegram/telegram`.

**Optional verification** (the app already did the registration):
```
curl "https://api.telegram.org/bot<BOT_TOKEN>/getWebhookInfo"
```
Do **not** manually `setWebhook` — it races the app's own registration and can desync
the secret token, breaking the 401 check on the public endpoint.

---

## 10. Live verify

```
# Health endpoint
curl -i https://<fqdn>/health

# Expected: HTTP 200
```

Check Container App logs in Azure Portal or:
```
az containerapp logs show \
  --name comms-prod-app \
  --resource-group comms-prod-rg \
  --follow
```

---

## 11. WAL mode — already implemented (no owner action)

SQLite WAL mode is required for reliability over the Azure Files SMB mount.
This is already applied in `CommsApp/Program.cs` (`PRAGMA journal_mode=WAL;` on
first open, guarded by `Database.IsSqlite()`). The WAL side-car files
(`comms-pending.db-shm`, `comms-pending.db-wal`) land on the share alongside the
main `.db` — this is correct.

---

## Deployment ordering note

**Image must exist in ACR before the Container App revision can pull it.**

The full sequence is:
1. Deploy Bicep (creates ACR + UAMI + role assignments + Container App resource)
2. `az acr build` pushes the image to ACR
3. For the first image push: restart or re-deploy the Container App so it picks up
   the now-available image (Bicep deploy in step 5 above handles this on re-runs)

The Container App's first revision will report a pull error until step 2 completes.
This is a known ordering constraint — it does not require any template changes.

---

## Resources provisioned by this template

| Resource type                        | Name (prod)        | Purpose                              |
|--------------------------------------|--------------------|--------------------------------------|
| User-assigned managed identity       | comms-prod-id      | ACR pull + KV secrets access         |
| Container Registry (Basic)           | commsprodacr       | Stores CommsApp images               |
| Log Analytics workspace              | comms-prod-logs    | Container Apps log backend           |
| Application Insights (workspace)     | comms-prod-appi    | Telemetry                            |
| Storage Account (LRS)                | commsprodstore     | Azure Files backing store            |
| File Share (5 GiB, SMB)              | comms-data         | Mounted at /mnt/comms-data           |
| Key Vault (standard, RBAC)           | comms-prod-kv      | Secret store                         |
| Container Apps Environment           | comms-prod-env     | Managed environment                  |
| Environment storage                  | commsdata          | Binds Azure Files share to env       |
| Container App (1 replica)            | comms-prod-app     | Runs CommsApp                        |
| Role assignment: AcrPull             | on commsprodacr    | UAMI pulls images                    |
| Role assignment: KV Secrets User     | on comms-prod-kv   | UAMI reads secrets                   |

---

## Storage account name uniqueness

Storage account names must be globally unique across all Azure subscriptions.
If `commsprodstore` is already taken, choose a different name, update
`parameters.prod.json` `storageAccountName`, and re-run what-if + deploy.
