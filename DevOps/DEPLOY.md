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
```

Secret name mapping — double-dash (`--`) in KV maps to double-underscore (`__`) in
ASP.NET Core config:

| Key Vault secret name   | App env-var / config key                          |
|-------------------------|---------------------------------------------------|
| `Comms--SigningKey`     | `Comms__SigningKey`                               |
| `Telegram--BotToken`   | `Comms__Channels__telegram__Settings__BotToken`   |
| `Comms--ApiKey`         | `Comms__ApiKey`                                   |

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

## 9. Set the Telegram webhook

The webhook route is `/webhook/telegram/{channelId}`. The channel id matches the
key used in Comms channel config (typically `telegram`):

```
https://<fqdn>/webhook/telegram/telegram
```

Register the webhook with Telegram (replace `<BOT_TOKEN>` with the real token):
```
curl -X POST "https://api.telegram.org/bot<BOT_TOKEN>/setWebhook" \
  -H "Content-Type: application/json" \
  -d '{
    "url": "https://<fqdn>/webhook/telegram/telegram",
    "secret_token": "<webhook-secret-token>"
  }'
```

The `secret_token` value must match `Comms:Channels:telegram:Settings:WebhookSecretToken`
in the app configuration (set in appsettings or as an additional KV secret).

Verify registration:
```
curl "https://api.telegram.org/bot<BOT_TOKEN>/getWebhookInfo"
```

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
