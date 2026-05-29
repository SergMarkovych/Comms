# CommsApp — Owner Deployment Guide

Prerequisites: Azure CLI >= 2.60, Bicep CLI (installed by `az bicep install`), access to the target subscription.

---

## 1. Authenticate

```
az login
az account set --subscription <subscription-id>
az account show --query id -o tsv   # confirm you are on the right subscription
```

Replace `<subscription-id>` with the GUID from the Azure portal (Subscriptions blade).

---

## 2. Create the resource group (once per environment)

```
az group create --name comms-prod-rg --location eastus
```

For dev:
```
az group create --name comms-dev-rg --location eastus
```

---

## 3. Create the ADO service connection

In Azure DevOps:
- Project Settings > Service connections > New service connection > Azure Resource Manager > Service principal (automatic).
- Scope: Subscription, select your subscription, resource group = `comms-prod-rg` (or leave blank for subscription-scope).
- Name: e.g. `comms-prod-azure`.
- Grant "Contributor" + "User Access Administrator" on the resource group
  (User Access Administrator is required because the Bicep template creates an RBAC role assignment for Key Vault).

If granting User Access Administrator via portal:
```
az role assignment create \
  --assignee <service-principal-object-id> \
  --role "User Access Administrator" \
  --scope /subscriptions/<subscription-id>/resourceGroups/comms-prod-rg
```

---

## 4. Validate and preview the Bicep

```
az bicep build --file DevOps/Bicep/main.bicep

az deployment group what-if \
  --resource-group comms-prod-rg \
  --template-file DevOps/Bicep/main.bicep \
  --parameters @DevOps/Bicep/parameters.prod.json
```

Review the what-if output — confirm no unintended deletions.

---

## 5. Deploy infra (one-off or re-run to converge)

```
az deployment group create \
  --resource-group comms-prod-rg \
  --template-file DevOps/Bicep/main.bicep \
  --parameters @DevOps/Bicep/parameters.prod.json \
  --name comms-prod-deploy-$(date +%Y%m%d%H%M%S)
```

Note the outputs — especially `keyVaultUri` and `appServiceHostName`.

---

## 6. Set Key Vault secret values (REQUIRED before the app starts)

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

Secret name mapping to app settings:
| Key Vault secret name  | App setting                                       |
|------------------------|---------------------------------------------------|
| Comms--SigningKey       | Comms__SigningKey                                 |
| Telegram--BotToken     | Comms__Channels__telegram__Settings__BotToken     |
| Comms--ApiKey          | Comms__ApiKey                                     |

The double-dash (`--`) in KV secret names maps to the double-underscore (`__`) separator
that ASP.NET Core uses for nested config keys.

---

## 7. Verify the Azure Files mount

After first deploy, SSH into the App Service console (Kudu > SSH) and confirm:

```
ls /mnt/comms-data
```

The directory should be present (empty until the app first opens the database).

---

## 8. Deploy the app via pipeline

In ADO, run the release pipeline with:
- `environment` = `prod`
- `azureServiceConnection` = `comms-prod-azure` (name from step 3)
- `subscriptionId` = `<subscription-id>`

Or deploy manually:

```
az webapp deploy \
  --resource-group comms-prod-rg \
  --name comms-prod-app \
  --src-path CommsApp.zip \
  --type zip
```

---

## 9. Required app-code change — WAL mode (OWNER ACTION)

The Azure Files SMB mount works reliably with SQLite only when WAL (Write-Ahead Log) mode
is enabled. Without WAL, concurrent connections use exclusive file locks that stall over SMB.

In the app's DbContext initialization or startup, execute this pragma once on the connection:

```csharp
PRAGMA journal_mode=WAL;
```

With Microsoft.Data.Sqlite this is typically:

```csharp
connection.Execute("PRAGMA journal_mode=WAL;");
```

Or via EFCore in OnConfiguring / after-open event. The exact location depends on where
`DbContext` opens its connection — grep for `DbContextOptionsBuilder` or `SqliteConnection`.

The WAL files (`comms-pending.db-shm` and `comms-pending.db-wal`) will also land on the
Azure Files share, which is correct — they must be co-located with the main `.db` file.

---

## 10. Storage account name uniqueness

Storage account names must be globally unique across all Azure subscriptions.
If `commsprodstore` is taken, pick a different name and update `parameters.prod.json`
`storageAccountName` before deploying.

---

## Resources provisioned by this template

| Resource type               | Name (prod)        | Purpose                              |
|-----------------------------|--------------------|--------------------------------------|
| App Service Plan (Linux B1) | comms-prod-plan    | Hosts the app                        |
| App Service (Linux)         | comms-prod-app     | Runs CommsApp                        |
| Application Insights        | comms-prod-appi    | Telemetry                            |
| Storage Account (LRS)       | commsprodstore     | Azure Files backing store            |
| File Share                  | comms-data         | Mounted at /mnt/comms-data           |
| Key Vault (standard)        | comms-prod-kv      | Secret store                         |
| Role assignment             | KV Secrets User    | App identity reads KV secrets        |
