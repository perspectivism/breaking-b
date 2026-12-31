// Breaking B on Azure (INF-01 to INF-05, deployment.md): everything one deployment owns, in one resource group.
// deploy.sh and azd run it; neither needs the cluster's API server, since Flux installs the chart from inside.
targetScope = 'resourceGroup'

@description('The deployment ID, tagged on every resource (INF-02).')
@minLength(3)
param deploymentId string

@description('Name prefix with its random suffix, such as breakingb7k2q; also keeps clear of soft-deleted names (INF-03).')
@minLength(3)
@maxLength(16)
param name string

param location string = resourceGroup().location

@allowed(['small', 'standard', 'large'])
param size string = 'small'

@description('The custom domain name people use, such as breaking-b.example.com (ADR 0014).')
param hostname string

@description('Whether the hostname is on a domain verified in the Entra tenant: then the app\'s identifier is https://<hostname>/mcp, which interactive MCP sign-in needs (ADR 0011); otherwise api://<tenant ID>/<app name>.')
param hostnameVerified bool = false

@description('Loopback addresses MCP clients sign in at besides /callback, such as the one Codex makes from this deployment\'s address (ADR 0011).')
param mcpClientCallbacks array = []

@description('An Azure DNS zone\'s resource ID for the hostname\'s record; empty when the operator adds it elsewhere.')
param dnsZoneResourceId string = ''
@description('DNS zones the deployment used before, where the gateway may still hold its role: kept as a setting so that deploy.sh and teardown.sh find them after a run that failed (INF-02).')
param previousDnsZones array = []

@description('Whether this deployment created its resource group (INF-02); teardown deletes the group only then.')
param createdResourceGroup bool = false

@description('The person deploying: imports the certificate (Key Vault Certificates Officer).')
param deployerObjectId string
@allowed(['ServicePrincipal', 'User'])
param deployerType string = 'User'

@description('Admins and Users: objectId and type (User or Group) each (IAM-02).')
param admins array = []
param users array = []
@description('People who may read the database through db-connect.sh (DB-09): name, objectId, objectType.')
param readers array = []

@description('Consent for the web app and Grafana sign-in; deploy.sh checks the deployer may grant it.')
param grantConsent bool = true

@description('Addresses allowed to the cluster\'s API server; empty allows only the cluster\'s own (ADR 0014).')
param apiServerAllowedCidrs array = []

@description('Nodes across zones and a zone-redundant database standby (ADR 0019); Standard and Large only.')
param zoneRedundant bool = false

@description('Microsoft Defender for Cloud threat protection on the database server (SEC-15).')
param defender bool = false
@description('Database audit logs of schema and role changes (SEC-15).')
param auditLogs bool = false
@description('The disk the database server has now, in GiB, read by deploy.sh; 0 for a new one. It grows by itself, and Azure cannot make it smaller (https://learn.microsoft.com/azure/postgresql/configure-maintain/concepts-limits, retrieved 2026-12-29), so an update never asks for less.')
param databaseStorageGiB int = 0

@description('When AKS upgrades Kubernetes patches and node images: a day and a time in UTC, such as Sunday-07:00, for four hours.')
param updateWindow string = 'Sunday-07:00'

param aiEnabled bool = false
@description('Each role\'s model deployment, from deploy.sh\'s preflight: role, deployment, format, model, version, sku, capacity.')
param aiDeployments array = []

@description('First-install AI usage limits as JSON (ADM-11); empty keeps the application\'s defaults.')
param aiLimits string = ''

@minValue(1)
param budgetAmount int
param budgetEmails array
@description('Whether the budget also counts the cluster\'s nodes, which are in a resource group of their own: that takes a budget on the subscription, which the deployer must be allowed to create.')
param budgetCoversNodes bool = false
@description('The first day of the month the budget starts in; deploy.sh gives an existing budget\'s own.')
param budgetStartDate string = utcNow('yyyy-MM-01')

@description('The GitHub repository that published the release, as OWNER/NAME (CI-04, SEC-13): Flux reads its deploy/flux, pulls the chart its release workflow pushed, and accepts only that workflow\'s signature.')
param repository string = 'perspectivism/breaking-b'
@description('What deploy.sh left for the operator, such as groups not assigned; kept so --show-endpoints repeats it (DEP-06, DEP-07).')
param attention array = []

@description('The release whose deploy/flux and chart are installed, such as v1.2.0.')
param releaseTag string
@description('The commit that tag named when it was released (40 hex digits), stamped into the release\'s deploy.sh; Flux then reads deploy/flux at that commit, which moving the tag cannot change. Empty: at the tag.')
param releaseCommit string = ''
@description('The application image\'s digest for that release (SEC-13).')
param imageDigest string

var namespace = 'breaking-b'
var release = 'breaking-b'
var tags = { app: 'breaking-b', 'breaking-b-deployment': deploymentId }

// AKS system pools need at least two nodes and a size with at least 4 vCPUs and 4 GB of memory
// (https://learn.microsoft.com/azure/aks/use-system-pools#system-and-user-node-pools, retrieved 2026-12-18), so every
// preset's system pool is two to three nodes of such a size; the app runs on the preset's own size in the user pool.

// Size presets (INF-05, SCL-07): starting points until P3 measures them; the chart's replica ranges come from its
// own preset files, so both read the same numbers. deploy.sh reads every other value from the compiled template, so each
// is a literal, never a variable (check-azure-settings.mjs checks).
var presets = {
  small: {
    tier: 'Free'
    systemVmSize: 'Standard_D4as_v5'
    vmSize: 'Standard_D2as_v5'
    userMin: 1
    userMax: 3
    dbSku: 'Standard_B2s'
    dbTier: 'Burstable'
    dbGiB: 32
    chart: loadYamlContent('../helm/breaking-b/values-small.yaml')
  }
  standard: {
    tier: 'Standard'
    systemVmSize: 'Standard_D4as_v5'
    vmSize: 'Standard_D4as_v5'
    userMin: 2
    userMax: 5
    dbSku: 'Standard_D2ds_v5'
    dbTier: 'GeneralPurpose'
    dbGiB: 64
    chart: loadYamlContent('../helm/breaking-b/values-standard.yaml')
  }
  large: {
    tier: 'Standard'
    systemVmSize: 'Standard_D4as_v5'
    vmSize: 'Standard_D4as_v5'
    userMin: 4
    userMax: 9
    dbSku: 'Standard_D4ds_v5'
    dbTier: 'GeneralPurpose'
    dbGiB: 128
    chart: loadYamlContent('../helm/breaking-b/values-large.yaml')
  }
}
var preset = presets[size]
// Each AI role's deployment and model, for the chart (AI-11); empty when AI is off.
var aiRoles = toObject(aiDeployments, d => d.role, d => d)
var zones = zoneRedundant && size != 'small' ? ['1', '2', '3'] : []

module network 'modules/network.bicep' = {
  name: 'network-${deploymentId}'
  params: { name: name, location: location, tags: tags }
}

module cluster 'modules/cluster.bicep' = {
  name: 'cluster-${deploymentId}'
  params: {
    name: name
    location: location
    tags: tags
    tier: preset.tier
    systemVmSize: preset.systemVmSize
    userVmSize: preset.vmSize
    userMinCount: preset.userMin
    userMaxCount: preset.userMax
    zones: zones
    vnetName: network.outputs.vnetName
    nodeSubnetName: network.outputs.nodeSubnetName
    authorizedIpRanges: apiServerAllowedCidrs
    updateDay: split(updateWindow, '-')[0]
    updateTime: split(updateWindow, '-')[1]
  }
}

module identity 'modules/identity.bicep' = {
  name: 'identity-${deploymentId}'
  params: {
    name: name
    location: location
    tags: tags
    oidcIssuer: cluster.outputs.oidcIssuer
    namespace: namespace
    release: release
  }
}

var ids = toObject(identity.outputs.identities, i => i.unit, i => i)

module database 'modules/database.bicep' = {
  name: 'database-${deploymentId}'
  params: {
    name: name
    location: location
    tags: tags
    skuName: preset.dbSku
    skuTier: preset.dbTier
    storageGiB: max(preset.dbGiB, databaseStorageGiB)
    zoneRedundant: zoneRedundant && size != 'small'
    subnetId: network.outputs.databaseSubnetId
    privateDnsZoneId: network.outputs.databaseZoneId
    migratePrincipalId: ids.migrate.principalId
    migrateName: ids.migrate.name
    defender: defender
    auditLogs: auditLogs
  }
}

module storage 'modules/storage.bicep' = {
  name: 'storage-${deploymentId}'
  params: {
    name: name
    location: location
    tags: tags
    readerPrincipalId: ids.api.principalId
    writerPrincipalId: ids.ingest.principalId
  }
}

module vault 'modules/keyvault.bicep' = {
  name: 'keyvault-${deploymentId}'
  params: {
    name: name
    location: location
    tags: tags
    gatewayPrincipalId: ids.gateway.principalId
    certificateOfficerId: deployerObjectId
    certificateOfficerType: deployerType
  }
}

var dnsZone = empty(dnsZoneResourceId) ? {} : {
  subscription: split(dnsZoneResourceId, '/')[2]
  group: split(dnsZoneResourceId, '/')[4]
  name: last(split(dnsZoneResourceId, '/'))
}

module dns 'modules/dns-role.bicep' = if (!empty(dnsZoneResourceId)) {
  name: 'dns-role-${deploymentId}'
  scope: resourceGroup(dnsZone.?subscription ?? subscription().subscriptionId, dnsZone.?group ?? resourceGroup().name)
  params: {
    zoneName: dnsZone.?name ?? ''
    principalId: ids.gateway.principalId
  }
}

module foundry 'modules/foundry.bicep' = if (aiEnabled) {
  name: 'foundry-${deploymentId}'
  params: {
    name: name
    location: location
    tags: tags
    deployments: aiDeployments
    userPrincipalIds: [ids.api.principalId, ids.ingest.principalId]
  }
}

module directory 'modules/directory.bicep' = {
  name: 'directory-${deploymentId}'
  params: {
    uniqueName: 'breaking-b-${deploymentId}'
    displayName: 'Breaking B (${deploymentId})'
    // The unique name repeats in another subscription or resource group of the tenant; these do not (INF-02).
    tags: ['breaking-b-deployment=${deploymentId}', 'breaking-b-scope=${toLower(resourceGroup().id)}']
    hostname: hostname
    hostnameVerified: hostnameVerified
    mcpClientCallbacks: mcpClientCallbacks
    oidcIssuer: cluster.outputs.oidcIssuer
    grafanaSubject: 'system:serviceaccount:${namespace}:${release}-grafana'
    admins: admins
    users: users
    grantConsent: grantConsent
  }
}

module budget 'modules/budget.bicep' = if (!budgetCoversNodes) {
  name: 'budget-${deploymentId}'
  params: {
    name: name
    deploymentId: deploymentId
    amount: budgetAmount
    contactEmails: budgetEmails
    startDate: budgetStartDate
  }
}

module subscriptionBudget 'modules/budget-subscription.bicep' = if (budgetCoversNodes) {
  // Unique in the subscription, where the same name in another region would be refused.
  name: 'budget-${deploymentId}-${uniqueString(resourceGroup().id, resourceGroup().location)}'
  scope: subscription()
  params: {
    name: name
    deploymentId: deploymentId
    resourceGroups: [resourceGroup().name, cluster.outputs.nodeResourceGroup]
    amount: budgetAmount
    contactEmails: budgetEmails
    startDate: budgetStartDate
  }
}

var publicUrl = 'https://${hostname}'
// Where the release workflow publishes the chart (CHARTS in release.yml), and the identity its keyless signature
// names: release.yml at main, from which alone it publishes.
var chartUrl = 'oci://ghcr.io/${toLower(split(repository, '/')[0])}/charts/breaking-b'
var signingSubject = '^https://github\\.com/${replace(repository, '.', '\\.')}/\\.github/workflows/release\\.yml@refs/heads/main$'
var certificateName = 'breaking-b'

module gitops 'modules/gitops.bicep' = {
  name: 'gitops-${deploymentId}'
  params: {
    clusterName: cluster.outputs.name
    repositoryUrl: 'https://github.com/${repository}'
    tag: releaseTag
    commit: releaseCommit
    // Flux drops a manifest's quotes before it fills these in, so a value that could read as something other than a
    // string (empty, JSON, or a resource group named 12345) carries its own; scripts/build/check-flux.mjs renders it so.
    substitute: {
      ai_deployment_type: '\'${empty(aiDeployments) ? '' : aiDeployments[0].sku}\''
      ai_embeddings_deployment: '\'${aiRoles.?embeddings.?deployment ?? ''}\''
      ai_embeddings_model: '\'${aiRoles.?embeddings.?model ?? ''}\''
      ai_explanations_deployment: '\'${aiRoles.?explanations.?deployment ?? ''}\''
      ai_explanations_model: '\'${aiRoles.?explanations.?model ?? ''}\''
      ai_limits: '\'${aiLimits}\''
      ai_proposals_deployment: '\'${aiRoles.?proposals.?deployment ?? ''}\''
      ai_proposals_model: '\'${aiRoles.?proposals.?model ?? ''}\''
      api_client_id: ids.api.clientId
      api_max_replicas: string(preset.chart.api.autoscaling.maxReplicas)
      api_min_replicas: string(preset.chart.api.autoscaling.minReplicas)
      api_name: ids.api.name
      api_object_id: ids.api.principalId
      archive_account: storage.outputs.name
      archive_group: '\'${resourceGroup().name}\''
      certificate_uri: '${vault.outputs.uri}certificates/${certificateName}'
      chart_url: chartUrl
      chart_version: startsWith(releaseTag, 'v') ? substring(releaseTag, 1) : releaseTag
      client_id: directory.outputs.clientId
      db_host: database.outputs.host
      db_name: database.outputs.databaseName
      db_readers: string(readers)
      dns_zone_id: '\'${dnsZoneResourceId}\''
      foundry_endpoint: '\'${aiEnabled ? foundry!.outputs.endpoint : ''}\''
      foundry_region: location
      gateway_client_id: ids.gateway.clientId
      hostname: hostname
      image_digest: imageDigest
      ingest_client_id: ids.ingest.clientId
      ingest_name: ids.ingest.name
      ingest_object_id: ids.ingest.principalId
      // People can sign in over MCP only on a domain verified in the tenant (ADR 0011).
      mcp_client_id: hostnameVerified ? directory.outputs.mcpClientId : ''
      migrate_client_id: ids.migrate.clientId
      migrate_name: ids.migrate.name
      public_url: publicUrl
      scaler_client_id: ids.scaler.clientId
      scaler_name: ids.scaler.name
      scaler_object_id: ids.scaler.principalId
      signing_subject: signingSubject
      tenant_id: tenant().tenantId
      web_scope: directory.outputs.webScope
      worker_client_id: ids.worker.clientId
      worker_max_replicas: string(preset.chart.worker.maxReplicas)
      worker_name: ids.worker.name
      worker_object_id: ids.worker.principalId
    }
  }
}

// Everything to find the deployment again from any machine (DEP-07, INF-04) and what teardown removes (INF-02).
output deploymentId string = deploymentId
output size string = size
output createdResourceGroup bool = createdResourceGroup
output urls object = {
  app: '${publicUrl}/'
  apiDocs: '${publicUrl}/openapi'
  mcp: '${publicUrl}/mcp'
  grafana: '${publicUrl}/grafana/'
  health: '${publicUrl}/health/ready'
}
output clusterName string = cluster.outputs.name
output nodeResourceGroup string = cluster.outputs.nodeResourceGroup
output databaseHost string = database.outputs.host
output databaseName string = database.outputs.databaseName
output storageAccount string = storage.outputs.name
output keyVault string = vault.outputs.name
output certificateName string = certificateName
output foundryEndpoint string = aiEnabled ? foundry!.outputs.endpoint : ''
output clientId string = directory.outputs.clientId
output mcpClientId string = directory.outputs.mcpClientId
output appRoles object = directory.outputs.appRoles
output mcpScope string = directory.outputs.mcpScope
output identities array = identity.outputs.identities
output attention array = attention
output previousDnsZones array = previousDnsZones
output owned object = {
  resources: concat(
    [
      budgetCoversNodes ? subscriptionBudget!.outputs.id : budget!.outputs.id
      cluster.outputs.id
      cluster.outputs.identityId
      database.outputs.id
      network.outputs.databaseZoneId
      network.outputs.vnetId
      storage.outputs.id
      vault.outputs.id
    ],
    map(identity.outputs.identities, i => i.id),
    aiEnabled ? [foundry!.outputs.id] : []
  )
  directoryObjects: [
    directory.outputs.objectId
    directory.outputs.principalId
    directory.outputs.mcpClientObjectId
  ]
  roleAssignments: concat(
    storage.outputs.roleAssignmentIds,
    vault.outputs.roleAssignmentIds,
    aiEnabled ? foundry!.outputs.roleAssignmentIds : [],
    empty(dnsZoneResourceId) ? [] : [dns!.outputs.roleAssignmentId]
  )
}
