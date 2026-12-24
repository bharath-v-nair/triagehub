// PostgreSQL 18, managed. Azure makes the backups; the pgBackRest setup of ADR 0047 is for servers of our own.
param name string
param location string
param subnetId string
param dnsZoneId string
param sku { name: string, tier: string }
param highAvailability string
@secure()
param adminPassword string
param workspaceId string
param actionGroupId string

var adminName = 'triagehubadmin' // letters and numbers only

resource server 'Microsoft.DBforPostgreSQL/flexibleServers@2025-08-01' = {
  name: '${name}-db-${uniqueString(resourceGroup().id)}'
  location: location
  sku: { name: sku.name, tier: any(sku.tier) }
  properties: {
    version: '18'
    administratorLogin: adminName
    administratorLoginPassword: adminPassword
    storage: { storageSizeGB: 32, autoGrow: 'Enabled' }
    // Restore to any second of the last 35 days, the longest that the service offers.
    backup: { backupRetentionDays: 35, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: any(highAvailability) }
    network: {
      delegatedSubnetResourceId: subnetId
      privateDnsZoneArmResourceId: dnsZoneId
      publicNetworkAccess: 'Disabled'
    }
  }

  // An extension must be on this list before anybody can create it (protocol search, ADR 0031).
  resource extensions 'configurations' = {
    name: 'azure.extensions'
    properties: { value: 'VECTOR', source: 'user-override' }
  }
}

resource logs 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'to-log-analytics'
  scope: server
  properties: { workspaceId: workspaceId, logs: [{ category: 'PostgreSQLLogs', enabled: true }] }
}

resource storageAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: '${name}-database-storage'
  location: 'global'
  properties: {
    description: 'The database disk is more than 80 percent full.'
    severity: 2
    enabled: true
    scopes: [server.id]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'storage'
          criterionType: 'StaticThresholdCriterion'
          metricName: 'storage_percent'
          operator: 'GreaterThan'
          threshold: 80
          timeAggregation: 'Average'
        }
      ]
    }
    actions: [{ actionGroupId: actionGroupId }]
  }
}

output host string = server.properties.fullyQualifiedDomainName
output adminName string = adminName
// The roles job creates it (jobs.bicep), so that the administrator owns it.
output databaseName string = 'triagehub'
