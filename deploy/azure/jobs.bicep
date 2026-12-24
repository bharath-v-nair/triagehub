// Two jobs that a person starts, in this order: roles (the database and its four roles), migrate (every module's tables).
param name string
param location string
param environmentId string
param identityId string
param registryServer string
param vaultUri string
param imageTag string
param databaseHost string
param databaseName string
param databaseAdmin string

var passwords = {
  PGPASSWORD: 'database-admin'
  TRIAGEHUB_OWNER_PASSWORD: 'database-owner-password'
  TRIAGEHUB_APP_PASSWORD: 'database-app-password'
  TRIAGEHUB_SYSTEM_PASSWORD: 'database-system-password'
  TRIAGEHUB_ANALYST_PASSWORD: 'database-analyst-password'
}

resource roles 'Microsoft.App/jobs@2025-07-01' = {
  name: '${name}-roles'
  location: location
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${identityId}': {} } }
  properties: {
    environmentId: environmentId
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      manualTriggerConfig: { parallelism: 1, replicaCompletionCount: 1 }
      replicaTimeout: 300
      replicaRetryLimit: 0
      registries: [{ server: registryServer, identity: identityId }]
      // The platform uses the identity; the code in the container cannot ask for its rights.
      identitySettings: [{ identity: identityId, lifecycle: 'None' }]
      secrets: concat(
        map(
          items(passwords),
          item => { name: item.value, keyVaultUrl: '${vaultUri}secrets/${item.value}', identity: identityId }
        ),
        // The same script that the hosted demo runs on every start (deploy/hosted/roles.sql). Safe to run again.
        [{ name: 'roles-sql', value: loadTextContent('../hosted/roles.sql') }]
      )
    }
    template: {
      containers: [
        {
          name: 'roles'
          // Alpine: it holds the public certificates that verify-full needs; the Debian image does not.
          image: '${registryServer}/postgres:18-alpine'
          command: ['bash', '-euc']
          args: [
            '''
            there=$(psql -d postgres -tAc "select 1 from pg_database where datname = '$DATABASE'")
            [ "$there" = 1 ] || createdb "$DATABASE"
            psql -v ON_ERROR_STOP=1 -q -d "$DATABASE" -v db="$DATABASE" -f /sql/roles.sql
            '''
          ]
          env: concat(
            [
              { name: 'PGHOST', value: databaseHost }
              { name: 'PGUSER', value: databaseAdmin }
              { name: 'PGSSLMODE', value: 'verify-full' }
              { name: 'PGSSLROOTCERT', value: 'system' }
              { name: 'DATABASE', value: databaseName }
            ],
            map(items(passwords), item => { name: item.key, secretRef: item.value })
          )
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          volumeMounts: [{ volumeName: 'sql', mountPath: '/sql' }]
        }
      ]
      volumes: [{ name: 'sql', storageType: 'Secret', secrets: [{ secretRef: 'roles-sql', path: 'roles.sql' }] }]
    }
  }
}

resource migrate 'Microsoft.App/jobs@2025-07-01' = {
  name: '${name}-migrate'
  location: location
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${identityId}': {} } }
  properties: {
    environmentId: environmentId
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      manualTriggerConfig: { parallelism: 1, replicaCompletionCount: 1 }
      replicaTimeout: 1800
      replicaRetryLimit: 0
      registries: [{ server: registryServer, identity: identityId }]
      // The platform uses the identity; the code in the container cannot ask for its rights.
      identitySettings: [{ identity: identityId, lifecycle: 'None' }]
      secrets: [{ name: 'connection-owner', keyVaultUrl: '${vaultUri}secrets/connection-owner', identity: identityId }]
    }
    template: {
      containers: [
        {
          name: 'migrate'
          image: '${registryServer}/triagehub-migrate:${imageTag}'
          env: [{ name: 'ConnectionStrings__Owner', secretRef: 'connection-owner' }]
          resources: { cpu: json('0.5'), memory: '1Gi' }
        }
      ]
    }
  }
}
