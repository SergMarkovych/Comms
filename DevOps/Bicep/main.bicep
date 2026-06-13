// Bicep template for CommsApp — Container Apps deployment.
// Migrated from Linux App Service (ADR-0005).
// User-assigned managed identity used throughout to avoid first-revision bootstrap failure
// with system-assigned identity (role assignment cannot precede the identity).

@description('Azure region.')
param location string = resourceGroup().location

@description('Name of the user-assigned managed identity.')
param uamiName string = 'comms-prod-id'

@description('Azure Container Registry name (3-50 lowercase alphanumeric, globally unique).')
param acrName string = 'commsprodacr'

@description('Log Analytics workspace name.')
param logAnalyticsName string = 'comms-prod-logs'

@description('Application Insights resource name.')
param appInsightsName string = 'comms-prod-appi'

@description('Storage Account name (3-24 lowercase alphanumeric, globally unique).')
param storageAccountName string = 'commsprodstore'

@description('Azure Files share name for the SQLite database file.')
param fileShareName string = 'comms-data'

@description('Key Vault name (3-24 alphanumeric and hyphens, globally unique).')
param keyVaultName string = 'comms-prod-kv'

@description('Container Apps Environment name.')
param containerAppsEnvName string = 'comms-prod-env'

@description('Container App name.')
param containerAppName string = 'comms-prod-app'

@description('Container image tag to deploy.')
param imageTag string = 'v1.1.0'

@description('Telegram approver chat id. Owner-supplied — the telegram channel will NOT register without it (TelegramChannelOptions.TryFromChannel requires ChatId).')
param telegramChatId string = ''

@description('Public Telegram webhook URL. Set to https://<containerAppFqdn>/webhook/telegram/telegram AFTER the first deploy reveals the FQDN, then redeploy. Empty on the first pass is expected.')
param telegramWebhookUrl string = ''

// ---------------------------------------------------------------------------
// User-assigned managed identity
// Created before the Container App so role assignments can target its principalId
// without any bootstrap cycle.
// ---------------------------------------------------------------------------
resource uami 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: uamiName
  location: location
}

// ---------------------------------------------------------------------------
// Azure Container Registry — admin user disabled; pull via UAMI + AcrPull role.
// ---------------------------------------------------------------------------
resource acr 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: acrName
  location: location
  sku: {
    name: 'Basic'
  }
  properties: {
    adminUserEnabled: false
  }
}

// ---------------------------------------------------------------------------
// Log Analytics workspace
// ---------------------------------------------------------------------------
resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2022-10-01' = {
  name: logAnalyticsName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

// ---------------------------------------------------------------------------
// Application Insights — workspace-based
// ---------------------------------------------------------------------------
resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: appInsightsName
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logAnalytics.id
  }
}

// ---------------------------------------------------------------------------
// Storage Account + File Share
// ---------------------------------------------------------------------------
resource storageAccount 'Microsoft.Storage/storageAccounts@2023-01-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    supportsHttpsTrafficOnly: true
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
  }
}

resource fileService 'Microsoft.Storage/storageAccounts/fileServices@2023-01-01' = {
  parent: storageAccount
  name: 'default'
}

resource fileShare 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-01-01' = {
  parent: fileService
  name: fileShareName
  properties: {
    shareQuota: 5
    enabledProtocols: 'SMB'
  }
}

// ---------------------------------------------------------------------------
// Key Vault — RBAC-authorised; soft-delete 7 days.
// Secret slots seeded with placeholder; owner sets real values post-provision.
// ---------------------------------------------------------------------------
resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: keyVaultName
  location: location
  properties: {
    sku: {
      family: 'A'
      name: 'standard'
    }
    tenantId: subscription().tenantId
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    enabledForDeployment: false
    enabledForTemplateDeployment: false
    enabledForDiskEncryption: false
  }
}

resource secretSigningKey 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'Comms--SigningKey'
  properties: {
    value: 'REPLACE_AFTER_PROVISION'
    contentType: 'text/plain'
  }
}

resource secretBotToken 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'Telegram--BotToken'
  properties: {
    value: 'REPLACE_AFTER_PROVISION'
    contentType: 'text/plain'
  }
}

resource secretApiKey 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'Comms--ApiKey'
  properties: {
    value: 'REPLACE_AFTER_PROVISION'
    contentType: 'text/plain'
  }
}

resource secretWebhookSecretToken 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'Telegram--WebhookSecretToken'
  properties: {
    value: 'REPLACE_AFTER_PROVISION'
    contentType: 'text/plain'
  }
}

// ---------------------------------------------------------------------------
// Container Apps Environment — Log Analytics backend
// ---------------------------------------------------------------------------
resource containerAppsEnv 'Microsoft.App/managedEnvironments@2023-11-02-preview' = {
  name: containerAppsEnvName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalytics.properties.customerId
        sharedKey: logAnalytics.listKeys().primarySharedKey
      }
    }
    zoneRedundant: false
  }
}

// Environment-level Azure Files storage binding
resource envStorage 'Microsoft.App/managedEnvironments/storages@2023-11-02-preview' = {
  parent: containerAppsEnv
  name: 'commsdata'
  properties: {
    azureFile: {
      accountName: storageAccount.name
      accountKey: storageAccount.listKeys().keys[0].value
      shareName: fileShareName
      accessMode: 'ReadWrite'
    }
  }
}

// ---------------------------------------------------------------------------
// Container App
// ---------------------------------------------------------------------------
resource containerApp 'Microsoft.App/containerApps@2023-11-02-preview' = {
  name: containerAppName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${uami.id}': {}
    }
  }
  properties: {
    environmentId: containerAppsEnv.id
    configuration: {
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      registries: [
        {
          server: acr.properties.loginServer
          identity: uami.id
        }
      ]
      secrets: [
        {
          name: 'comms-signing-key'
          keyVaultUrl: '${keyVault.properties.vaultUri}secrets/Comms--SigningKey'
          identity: uami.id
        }
        {
          name: 'telegram-bot-token'
          keyVaultUrl: '${keyVault.properties.vaultUri}secrets/Telegram--BotToken'
          identity: uami.id
        }
        {
          name: 'comms-api-key'
          keyVaultUrl: '${keyVault.properties.vaultUri}secrets/Comms--ApiKey'
          identity: uami.id
        }
        {
          name: 'telegram-webhook-secret-token'
          keyVaultUrl: '${keyVault.properties.vaultUri}secrets/Telegram--WebhookSecretToken'
          identity: uami.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'commsapp'
          image: '${acr.properties.loginServer}/commsapp:${imageTag}'
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            {
              name: 'ASPNETCORE_ENVIRONMENT'
              value: 'Production'
            }
            {
              name: 'ASPNETCORE_URLS'
              value: 'http://+:8080'
            }
            {
              name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
              value: appInsights.properties.ConnectionString
            }
            {
              name: 'ConnectionStrings__CommsPending'
              value: 'Data Source=/mnt/comms-data/comms-pending.db;Mode=ReadWriteCreate'
            }
            {
              name: 'ConnectionStrings__CommsInbox'
              value: 'Data Source=/mnt/comms-data/comms-inbox.db;Mode=ReadWriteCreate'
            }
            {
              name: 'Comms__SigningKey'
              secretRef: 'comms-signing-key'
            }
            {
              name: 'Comms__Channels__telegram__Settings__BotToken'
              secretRef: 'telegram-bot-token'
            }
            {
              name: 'Comms__ApiKey'
              secretRef: 'comms-api-key'
            }
            {
              name: 'Comms__Channels__telegram__Settings__ChatId'
              value: telegramChatId
            }
            {
              name: 'Comms__Channels__telegram__Settings__WebhookUrl'
              value: telegramWebhookUrl
            }
            {
              name: 'Comms__Channels__telegram__Settings__WebhookSecretToken'
              secretRef: 'telegram-webhook-secret-token'
            }
          ]
          volumeMounts: [
            {
              volumeName: 'commsdata'
              mountPath: '/mnt/comms-data'
            }
          ]
          probes: [
            {
              type: 'Liveness'
              httpGet: {
                path: '/health/live'
                port: 8080
              }
            }
            {
              type: 'Readiness'
              httpGet: {
                path: '/health/ready'
                port: 8080
              }
            }
          ]
        }
      ]
      volumes: [
        {
          name: 'commsdata'
          storageType: 'AzureFile'
          storageName: 'commsdata'
        }
      ]
      scale: {
        // min 0 = scale-to-zero: ~$0 idle compute, the app wakes on Telegram's webhook push
        // (delivery is retried; setWebhook is durable) and on the consumer's long-poll. Tradeoff:
        // a few-seconds cold start on the first request after idle — fine for HITL approvals.
        // max MUST stay 1: the SQLite pending-request store lives on a single Azure Files mount and
        // is single-writer (WAL); a second replica would corrupt it. Do not raise maxReplicas.
        minReplicas: 0
        maxReplicas: 1
      }
    }
  }
}

// ---------------------------------------------------------------------------
// Role assignments scoped to UAMI principalId
// AcrPull — allows the UAMI to pull images from the registry
// ---------------------------------------------------------------------------
var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d'
var kvSecretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'

resource acrPullRoleAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: acr
  name: guid(acr.id, uami.id, acrPullRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
    principalId: uami.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource kvSecretsUserRoleAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: keyVault
  name: guid(keyVault.id, uami.id, kvSecretsUserRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', kvSecretsUserRoleId)
    principalId: uami.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---------------------------------------------------------------------------
// Outputs
// ---------------------------------------------------------------------------
output containerAppFqdn string = containerApp.properties.configuration.ingress.fqdn
output acrLoginServer string = acr.properties.loginServer
output keyVaultUri string = keyVault.properties.vaultUri
output uamiClientId string = uami.properties.clientId
output uamiPrincipalId string = uami.properties.principalId
