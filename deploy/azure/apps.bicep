// The API (inside only) and the web app (the one public door).
param name string
param location string
param environmentId string
param identityId string
param webIdentityId string
param registryServer string
param vaultUri string
param imageTag string
param actionGroupId string

var connections = { Live: 'connection-live', System: 'connection-system', Analyst: 'connection-analyst' }

// Azure's door adds the visitor's address as the last one in X-Forwarded-For; nginx believes it only from the inside network.
var realIp = '''
set_real_ip_from 10.40.0.0/24;
set_real_ip_from 100.64.0.0/10;
real_ip_header X-Forwarded-For;
'''

// The mount hides the folder of the image, so our own nginx file goes in again beside the new one.
var nginxFiles = {
  'default.conf': { name: 'nginx-default', text: loadTextContent('../web/nginx.conf') }
  'real-ip.conf': { name: 'nginx-real-ip', text: realIp }
}

// The name must stay "api": deploy/web/nginx.conf sends its requests to http://api:8080.
resource api 'Microsoft.App/containerApps@2025-07-01' = {
  name: 'api'
  location: location
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${identityId}': {} } }
  properties: {
    environmentId: environmentId
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      // TCP, not HTTP: the HTTP entry picks the app by the Host header, and nginx keeps the public name in that header.
      ingress: { external: false, transport: 'tcp', targetPort: 8080, exposedPort: 8080 }
      registries: [{ server: registryServer, identity: identityId }]
      // The platform uses the identity; the code in the container cannot ask for its rights.
      identitySettings: [{ identity: identityId, lifecycle: 'None' }]
      secrets: map(
        items(connections),
        item => { name: item.value, keyVaultUrl: '${vaultUri}secrets/${item.value}', identity: identityId }
      )
    }
    template: {
      containers: [
        {
          name: 'api'
          image: '${registryServer}/triagehub-api:${imageTag}'
          env: concat(
            [
              { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
              { name: 'Database__MaxPoolSize', value: '20' }
              { name: 'Ai__Mode', value: 'Off' }
              // No eHealth address: the in-process stand-in answers, as in the hosted demo (ADR 0012).
              { name: 'Ehealth__Adapter', value: 'Fake' }
              // Believe the visitor's address only when the inside network passes it on. Sign-in tries are counted per address.
              { name: 'Proxies__KnownNetworks__0', value: '10.40.0.0/24' }
              { name: 'Proxies__KnownNetworks__1', value: '100.64.0.0/10' }
            ],
            map(items(connections), item => { name: 'ConnectionStrings__${item.key}', secretRef: item.value })
          )
          resources: { cpu: json('0.5'), memory: '1Gi' }
          probes: [
            { type: 'Startup', httpGet: { path: '/health/live', port: 8080 }, periodSeconds: 5, failureThreshold: 30 }
            { type: 'Liveness', httpGet: { path: '/health/live', port: 8080 }, periodSeconds: 30 }
            { type: 'Readiness', httpGet: { path: '/health/ready', port: 8080 }, periodSeconds: 10 }
          ]
        }
      ]
      // One copy: live updates have no backplane yet (ADR 0010). Zero is not allowed: the reminders run inside the API.
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

resource web 'Microsoft.App/containerApps@2025-07-01' = {
  name: '${name}-web'
  location: location
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${webIdentityId}': {} } }
  // nginx looks the API's address up once, when it starts.
  dependsOn: [api]
  properties: {
    environmentId: environmentId
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, transport: 'auto', targetPort: 8080, allowInsecure: false }
      registries: [{ server: registryServer, identity: webIdentityId }]
      // The platform uses the identity; the code in the container cannot ask for its rights.
      identitySettings: [{ identity: webIdentityId, lifecycle: 'None' }]
      // Settings, not secrets: this is the only way to hand a container app a file from here.
      #disable-next-line use-secure-value-for-secure-inputs
      secrets: map(items(nginxFiles), file => { name: file.value.name, value: file.value.text })
    }
    template: {
      containers: [
        {
          name: 'web'
          image: '${registryServer}/triagehub-web:${imageTag}'
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          volumeMounts: [{ volumeName: 'nginx', mountPath: '/etc/nginx/conf.d' }]
          probes: [
            { type: 'Liveness', httpGet: { path: '/', port: 8080 }, periodSeconds: 30 }
            { type: 'Readiness', httpGet: { path: '/', port: 8080 }, periodSeconds: 10 }
          ]
        }
      ]
      volumes: [
        {
          name: 'nginx'
          storageType: 'Secret'
          secrets: map(items(nginxFiles), file => { secretRef: file.value.name, path: file.key })
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 2 }
    }
  }
}

resource errorAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: '${name}-server-errors'
  location: 'global'
  properties: {
    description: 'More than 5 answers with a server error in 5 minutes.'
    severity: 1
    enabled: true
    scopes: [web.id]
    evaluationFrequency: 'PT1M'
    windowSize: 'PT5M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'server-errors'
          criterionType: 'StaticThresholdCriterion'
          metricName: 'Requests'
          dimensions: [{ name: 'statusCodeCategory', operator: 'Include', values: ['5xx'] }]
          operator: 'GreaterThan'
          threshold: 5
          timeAggregation: 'Total'
        }
      ]
    }
    actions: [{ actionGroupId: actionGroupId }]
  }
}

output webHost string = web.properties.configuration.ingress.fqdn
