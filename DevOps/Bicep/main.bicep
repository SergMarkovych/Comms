// Bicep template for CommsApp — Storage, Key Vault, Managed Identity, Azure Files mount.
// Linux App Service chosen over Windows: WAL-mode SQLite over SMB is safe on Linux
// (POSIX advisory locks) but unreliable on Windows App Service (NTFS-over-SMB semantics).
// Owner must enable WAL mode in app code (see DEPLOY.md) — no app-code change is in this file.

@description('Name of the App Service hosting CommsApp.')
param appServiceName string = 'comms-app'

@description('Azure region.')
param location string = resourceGroup().location

@description('Name of the App Service Plan.')
param appServicePlanName string = 'comms-plan'

@description('SKU name for the App Service Plan (e.g. B1, B2, P1v3).')
param appServicePlanSku string = 'B1'

@description('Application Insights resource name.')
param appInsightsName string = 'comms-appi'

@description('Storage Account name (3-24 lowercase alphanumeric, globally unique).')
param storageAccountName string = 'commsstore'

@description('Azure Files share name for the SQLite database file.')
param fileShareName string = 'comms-data'

@description('Key Vault name (3-24 alphanumeric and hyphens, globally unique).')
param keyVaultName string = 'comms-kv'

@description('Path inside the container where the Azure Files share is mounted.')
param dbMountPath string = '/mnt/comms-data'

@description('SQLite database filename on the mounted share.')
param dbFileName string = 'comms-pending.db'

// ---------------------------------------------------------------------------
// App Service Plan — Linux (reserved: true required for Linux)
// ---------------------------------------------------------------------------
resource appServicePlan 'Microsoft.Web/serverfarms@2023-01-01' = {
  name: appServicePlanName
  location: location
  sku: {
    name: appServicePlanSku
  }
  kind: 'linux'
  properties: {
    reserved: true
  }
}

// ---------------------------------------------------------------------------
// Application Insights
// ---------------------------------------------------------------------------
resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: appInsightsName
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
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
// App Service — Linux, system-assigned managed identity
// ---------------------------------------------------------------------------
resource appService 'Microsoft.Web/sites@2023-01-01' = {
  name: appServiceName
  location: location
  kind: 'app,linux'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: appServicePlan.id
    httpsOnly: true
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appSettings: [
        {
          name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
          value: appInsights.properties.ConnectionString
        }
        {
          name: 'ASPNETCORE_ENVIRONMENT'
          value: 'Production'
        }
        // SQLite Data Source points to the Azure Files mount path.
        // WAL mode must be enabled in app code (pragma journal_mode=WAL on first open).
        {
          name: 'ConnectionStrings__Default'
          value: 'Data Source=${dbMountPath}/${dbFileName};Mode=ReadWriteCreate'
        }
        // Secrets injected as Key Vault references — owner must set secret values post-provision.
        {
          name: 'Comms__SigningKey'
          value: '@Microsoft.KeyVault(SecretUri=https://${keyVaultName}${environment().suffixes.keyvaultDns}/secrets/Comms--SigningKey/)'
        }
        {
          name: 'Comms__Channels__telegram__Settings__BotToken'
          value: '@Microsoft.KeyVault(SecretUri=https://${keyVaultName}${environment().suffixes.keyvaultDns}/secrets/Telegram--BotToken/)'
        }
        {
          name: 'Comms__ApiKey'
          value: '@Microsoft.KeyVault(SecretUri=https://${keyVaultName}${environment().suffixes.keyvaultDns}/secrets/Comms--ApiKey/)'
        }
      ]
    }
  }
}

// Azure Files mount — wired via azureStorageAccounts config resource.
// The storage account key is read at provision time; the mount appears at dbMountPath.
resource appServiceStorageConfig 'Microsoft.Web/sites/config@2023-01-01' = {
  parent: appService
  name: 'azurestorageaccounts'
  properties: {
    commsdata: {
      type: 'AzureFiles'
      shareName: fileShareName
      mountPath: dbMountPath
      accountName: storageAccount.name
      accessKey: storageAccount.listKeys().keys[0].value
    }
  }
}

// ---------------------------------------------------------------------------
// Key Vault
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

// Secret slots — values intentionally empty. Owner sets them post-provision via az keyvault secret set.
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

// ---------------------------------------------------------------------------
// RBAC: grant App Service managed identity Key Vault Secrets User role
// Built-in role: Key Vault Secrets User = 4633458b-17de-408a-b874-0445c86b69e6
// ---------------------------------------------------------------------------
var kvSecretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'

resource kvRoleAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: keyVault
  name: guid(keyVault.id, appService.id, kvSecretsUserRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', kvSecretsUserRoleId)
    principalId: appService.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---------------------------------------------------------------------------
// Outputs
// ---------------------------------------------------------------------------
output appServiceHostName string = appService.properties.defaultHostName
output appServicePrincipalId string = appService.identity.principalId
output keyVaultUri string = keyVault.properties.vaultUri
output storageAccountName string = storageAccount.name
output dbMountPath string = dbMountPath
