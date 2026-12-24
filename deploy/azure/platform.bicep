// What the apps stand on: one identity, the image registry, the key vault with its secrets, and the Container Apps environment.
param name string
param location string
param appsSubnetId string
param workspaceId string
param databaseHost string
param databaseName string
@secure()
param databaseAdminPassword string
@secure()
param ownerPassword string
@secure()
param appPassword string
@secure()
param systemPassword string
@secure()
param analystPassword string

var suffix = uniqueString(resourceGroup().id)
// Public ids of two Azure built-in roles, the same for everybody: "AcrPull" and "Key Vault Secrets User".
var roles = {
  roleImagePuller: '7f951dda-4ed3-4680-a7ca-43fe172d538d'
  roleVaultReader: '4633458b-17de-408a-b874-0445c86b69e6'
}
// VerifyFull: the connection is encrypted and the server must prove its name.
var server = 'Host=${databaseHost};Database=${databaseName};Ssl Mode=VerifyFull;GSS Encryption Mode=Disable'

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${name}-apps'
  location: location
}

// The public web app may fetch its image and nothing else: it has no right on the key vault.
resource webIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${name}-web'
  location: location
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-04-01' = {
  name: '${replace(name, '-', '')}${suffix}'
  location: location
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

resource mayPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, identity.id, roles.roleImagePuller)
  scope: registry
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.roleImagePuller)
  }
}

resource webMayPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, webIdentity.id, roles.roleImagePuller)
  scope: registry
  properties: {
    principalId: webIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.roleImagePuller)
  }
}

resource vault 'Microsoft.KeyVault/vaults@2024-11-01' = {
  name: 'kv-${suffix}'
  location: location
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    enablePurgeProtection: true
  }

  resource admin 'secrets' = {
    name: 'database-admin'
    properties: { value: databaseAdminPassword }
  }
  resource ownerRole 'secrets' = {
    name: 'database-owner-password'
    properties: { value: ownerPassword }
  }
  resource appRole 'secrets' = {
    name: 'database-app-password'
    properties: { value: appPassword }
  }
  resource systemRole 'secrets' = {
    name: 'database-system-password'
    properties: { value: systemPassword }
  }
  resource analystRole 'secrets' = {
    name: 'database-analyst-password'
    properties: { value: analystPassword }
  }
  resource owner 'secrets' = {
    name: 'connection-owner'
    properties: { value: '${server};Username=triagehub_owner;Password=${ownerPassword}' }
  }
  resource live 'secrets' = {
    name: 'connection-live'
    properties: { value: '${server};Username=triagehub_app;Password=${appPassword}' }
  }
  resource system 'secrets' = {
    name: 'connection-system'
    properties: { value: '${server};Username=triagehub_system;Password=${systemPassword}' }
  }
  resource analyst 'secrets' = {
    name: 'connection-analyst'
    properties: { value: '${server};Username=triagehub_analyst;Password=${analystPassword}' }
  }
}

resource mayRead 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, identity.id, roles.roleVaultReader)
  scope: vault
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.roleVaultReader)
  }
}

resource environment 'Microsoft.App/managedEnvironments@2025-07-01' = {
  name: '${name}-apps'
  location: location
  properties: {
    vnetConfiguration: { infrastructureSubnetId: appsSubnetId, internal: false }
    workloadProfiles: [{ name: 'Consumption', workloadProfileType: 'Consumption' }]
    // azure-monitor sends the logs through the setting below, so no workspace key is stored here.
    appLogsConfiguration: { destination: 'azure-monitor' }
  }
}

resource logs 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'to-log-analytics'
  scope: environment
  properties: {
    workspaceId: workspaceId
    logs: [
      { category: 'ContainerAppConsoleLogs', enabled: true }
      { category: 'ContainerAppSystemLogs', enabled: true }
    ]
  }
}

output environmentId string = environment.id
output identityId string = identity.id
output webIdentityId string = webIdentity.id
output registryServer string = registry.properties.loginServer
output vaultUri string = vault.properties.vaultUri
