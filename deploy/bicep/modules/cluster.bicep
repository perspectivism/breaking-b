// AKS (INF-01, SEC-11, SEC-12, ADR 0014): Entra sign-in with Azure roles and no local accounts, workload identity,
// KEDA, the application routing Gateway API implementation without NGINX, the Key Vault and Blob drivers, the
// cluster autoscaler, automatic upgrades and an API server limited to allowed addresses.

@description('The deployment\'s name prefix.')
param name string
param location string
param tags object

@description('Free or Standard control plane (deployment.md#size-presets).')
@allowed(['Free', 'Standard'])
param tier string
param systemVmSize string
param userVmSize string
param userMinCount int
param userMaxCount int
@description('The nodes each pool has now, read by deploy.sh; 0 on the first deployment. An update states them again, since the count in a template is applied and the autoscaler would have to add the nodes back.')
param systemNodeCount int
param userNodeCount int

@description('Zones for the node pools; empty keeps them in one (ADR 0019).')
param zones array

@description('The virtual network and subnet the nodes use, in this resource group.')
param vnetName string
param nodeSubnetName string

@description('Addresses allowed to reach the API server. Empty holds AKS\'s placeholder, which allows only the cluster\'s own outbound address (ADR 0014).')
param authorizedIpRanges array

@description('The day and the time in UTC the weekly window for automatic upgrades opens.')
param updateDay string
param updateTime string

// A cluster in its own virtual network needs Network Contributor, or its permissions, on the node subnet for its
// identity (https://learn.microsoft.com/azure/aks/concepts-network-cni-overview, AKS CNI networking prerequisites,
// retrieved 2026-12-18). A system-assigned identity exists only once the cluster does, so the control plane uses a
// user-assigned one, given the role on the subnet before the cluster is created.
var networkContributor = '4d97b98b-1d4f-4787-a291-c67834d212e7'

resource subnet 'Microsoft.Network/virtualNetworks/subnets@2025-05-01' existing = {
  name: '${vnetName}/${nodeSubnetName}'
}

resource controlPlane 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: 'id-${name}-cluster'
  location: location
  tags: tags
}

resource subnetAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: subnet
  name: guid(subnet.id, controlPlane.id, networkContributor)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', networkContributor)
    principalId: controlPlane.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// AKS's DNS proxy on each node stays off. From Kubernetes 1.37.2, AKS turns it on in a node pool that says nothing, when
// the cluster has no network policy yet, as on a first deployment; pods then ask a node address that the chart's DNS
// policy, which names the kube-dns pods, refuses (https://learn.microsoft.com/azure/aks/localdns-custom, retrieved
// 2026-12-18). Written out in each pool, as check-azure-settings.mjs reads it.
resource cluster 'Microsoft.ContainerService/managedClusters@2026-03-01' = {
  name: 'aks-${name}'
  location: location
  tags: tags
  sku: { name: 'Base', tier: tier }
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${controlPlane.id}': {} } }
  dependsOn: [subnetAccess]
  properties: {
    dnsPrefix: name
    disableLocalAccounts: true
    aadProfile: { managed: true, enableAzureRBAC: true }
    oidcIssuerProfile: { enabled: true }
    securityProfile: { workloadIdentity: { enabled: true } }
    workloadAutoScalerProfile: { keda: { enabled: true } }
    apiServerAccessProfile: {
      authorizedIPRanges: empty(authorizedIpRanges) ? ['0.0.0.0/32'] : authorizedIpRanges
    }
    // Stable moves the cluster to newer minor versions in the window below. Patch never does, and AKS then upgrades a cluster
    // that is out of support at a time of its own (https://learn.microsoft.com/azure/aks/platform-initiated-upgrades,
    // retrieved 2027-01-01).
    autoUpgradeProfile: { upgradeChannel: 'stable', nodeOSUpgradeChannel: 'NodeImage' }
    // A worker may finish its job for 51 minutes after it is told to stop (the chart's worker.stopGraceSeconds). Azure waits
    // 10 minutes when it removes a node, and 30 when it upgrades one, unless told otherwise here and in the app's pool.
    autoScalerProfile: { 'max-graceful-termination-sec': '3060' }
    networkProfile: {
      networkPlugin: 'azure'
      networkPluginMode: 'overlay'
      networkDataplane: 'cilium'
      networkPolicy: 'cilium'
      outboundType: 'loadBalancer'
      podCidr: '10.244.0.0/16'
      serviceCidr: '10.245.0.0/16'
      dnsServiceIP: '10.245.0.10'
    }
    ingressProfile: {
      gatewayAPI: { installation: 'Standard' }
      webAppRouting: {
        enabled: true
        nginx: { defaultIngressControllerType: 'None' }
        gatewayAPIImplementations: { appRoutingIstio: { mode: 'Enabled' } }
      }
    }
    addonProfiles: {
      azureKeyvaultSecretsProvider: { enabled: true, config: { enableSecretRotation: 'true' } }
    }
    storageProfile: { blobCSIDriver: { enabled: true } }
    agentPoolProfiles: [
      {
        name: 'system'
        mode: 'System'
        vmSize: systemVmSize
        // At least two nodes (main.bicep, systemVmSize); deploy.sh's SYSTEM_MIN_NODES and SYSTEM_MAX_NODES match.
        count: max(2, min(systemNodeCount, 3))
        enableAutoScaling: true
        minCount: 2
        maxCount: 3
        osType: 'Linux'
        osSKU: 'AzureLinux'
        vnetSubnetID: subnet.id
        availabilityZones: zones
        nodeTaints: ['CriticalAddonsOnly=true:NoSchedule']
        localDNSProfile: { mode: 'Disabled' }
      }
      {
        name: 'user'
        mode: 'User'
        vmSize: userVmSize
        count: max(userMinCount, min(userNodeCount, userMaxCount))
        enableAutoScaling: true
        minCount: userMinCount
        maxCount: userMaxCount
        osType: 'Linux'
        osSKU: 'AzureLinux'
        vnetSubnetID: subnet.id
        availabilityZones: zones
        upgradeSettings: { drainTimeoutInMinutes: 60 }
        localDNSProfile: { mode: 'Disabled' }
      }
    ]
  }
}

// The automatic upgrades restart the app's pods, so they start only in this window; four hours is the least Microsoft
// advises (https://learn.microsoft.com/azure/aks/planned-maintenance, retrieved 2026-12-29).
var updateWindow = {
  schedule: { weekly: { intervalWeeks: 1, dayOfWeek: updateDay } }
  startTime: updateTime
  utcOffset: '+00:00'
  durationHours: 4
}

resource patchWindow 'Microsoft.ContainerService/managedClusters/maintenanceConfigurations@2026-03-01' = {
  parent: cluster
  name: 'aksManagedAutoUpgradeSchedule'
  properties: { maintenanceWindow: updateWindow }
}

resource nodeImageWindow 'Microsoft.ContainerService/managedClusters/maintenanceConfigurations@2026-03-01' = {
  parent: cluster
  name: 'aksManagedNodeOSUpgradeSchedule'
  properties: { maintenanceWindow: updateWindow }
  dependsOn: [patchWindow]
}

output id string = cluster.id
output name string = cluster.name
output oidcIssuer string = cluster.properties.oidcIssuerProfile.issuerURL
output kubeletPrincipalId string = cluster.properties.identityProfile.kubeletidentity.objectId
output identityId string = controlPlane.id
output nodeResourceGroup string = cluster.properties.nodeResourceGroup
