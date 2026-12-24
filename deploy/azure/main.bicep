// TriageHub on Azure Container Apps (ADR 0004, part 4). Checked offline, NEVER deployed: read README.md first.
// Every resource here can cost money.
targetScope = 'resourceGroup'

@description('base = network, database, secrets, registry, monitoring. jobs = also the two database jobs. apps = also the API and the web app. The images must be in the registry before jobs.')
@allowed(['base', 'jobs', 'apps'])
param stage string = 'base'

@description('Region. Central India keeps the data in India.')
param location string = resourceGroup().location

@description('Short name that starts every resource name.')
@minLength(3)
@maxLength(11)
param name string = 'triagehub'

@description('Tag of the three images, for example the commit id. Not latest: a tag that moves cannot be rolled back.')
param imageTag string

@description('Gets the alerts and the budget mails.')
param alertEmail string

@description('Monthly budget in the currency of the subscription. Azure sends mails when 50 percent is spent and when the forecast passes 90 percent. It does NOT stop anything.')
@minValue(1)
param monthlyBudget int

@description('First day of the month in which the budget starts, as YYYY-MM-01.')
param budgetStart string

@description('Database size. The default is a small server for a trial, not for a hospital.')
param databaseSku { name: string, tier: 'Burstable' | 'GeneralPurpose' | 'MemoryOptimized' } = {
  name: 'Standard_B2s'
  tier: 'Burstable'
}

@description('ZoneRedundant keeps a second server ready in another building. It needs GeneralPurpose or MemoryOptimized, and is billed as a second server.')
@allowed(['Disabled', 'SameZone', 'ZoneRedundant'])
param databaseHighAvailability string = 'Disabled'

@secure()
@minLength(24)
param databaseAdminPassword string
@secure()
@minLength(24)
param ownerPassword string
@secure()
@minLength(24)
param appPassword string
@secure()
@minLength(24)
param systemPassword string
@secure()
@minLength(24)
param analystPassword string

module monitoring 'monitoring.bicep' = {
  params: {
    name: name
    location: location
    alertEmail: alertEmail
    monthlyBudget: monthlyBudget
    budgetStart: budgetStart
  }
}

module network 'network.bicep' = {
  params: { name: name, location: location }
}

module database 'database.bicep' = {
  params: {
    name: name
    location: location
    subnetId: network.outputs.databaseSubnetId
    dnsZoneId: network.outputs.databaseDnsZoneId
    sku: databaseSku
    highAvailability: databaseHighAvailability
    adminPassword: databaseAdminPassword
    workspaceId: monitoring.outputs.workspaceId
    actionGroupId: monitoring.outputs.actionGroupId
  }
}

module platform 'platform.bicep' = {
  params: {
    name: name
    location: location
    appsSubnetId: network.outputs.appsSubnetId
    workspaceId: monitoring.outputs.workspaceId
    databaseHost: database.outputs.host
    databaseName: database.outputs.databaseName
    databaseAdminPassword: databaseAdminPassword
    ownerPassword: ownerPassword
    appPassword: appPassword
    systemPassword: systemPassword
    analystPassword: analystPassword
  }
}

module jobs 'jobs.bicep' = if (stage != 'base') {
  params: {
    name: name
    location: location
    environmentId: platform.outputs.environmentId
    identityId: platform.outputs.identityId
    registryServer: platform.outputs.registryServer
    vaultUri: platform.outputs.vaultUri
    imageTag: imageTag
    databaseHost: database.outputs.host
    databaseName: database.outputs.databaseName
    databaseAdmin: database.outputs.adminName
  }
}

module apps 'apps.bicep' = if (stage == 'apps') {
  params: {
    name: name
    location: location
    environmentId: platform.outputs.environmentId
    identityId: platform.outputs.identityId
    webIdentityId: platform.outputs.webIdentityId
    registryServer: platform.outputs.registryServer
    vaultUri: platform.outputs.vaultUri
    imageTag: imageTag
    actionGroupId: monitoring.outputs.actionGroupId
  }
}

output registry string = platform.outputs.registryServer
output webAddress string = stage == 'apps' ? 'https://${apps!.outputs.webHost}' : 'not deployed yet: stage is ${stage}'
