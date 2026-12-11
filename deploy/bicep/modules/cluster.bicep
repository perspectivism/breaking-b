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

@description('Zones for the node pools; empty keeps them in one (ADR 0019).')
param zones array

param nodeSubnetId string

@description('Addresses allowed to reach the API server. Empty holds AKS\'s placeholder, which allows only the cluster\'s own outbound address (ADR 0014).')
param authorizedIpRanges array

resource cluster 'Microsoft.ContainerService/managedClusters@2026-03-01' = {
  name: 'aks-${name}'
  location: location
  tags: tags
  sku: { name: 'Base', tier: tier }
  identity: { type: 'SystemAssigned' }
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
    autoUpgradeProfile: { upgradeChannel: 'patch', nodeOSUpgradeChannel: 'NodeImage' }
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
        count: 1
        enableAutoScaling: true
        minCount: 1
        maxCount: 2
        osType: 'Linux'
        osSKU: 'AzureLinux'
        vnetSubnetID: nodeSubnetId
        availabilityZones: zones
        nodeTaints: ['CriticalAddonsOnly=true:NoSchedule']
      }
      {
        name: 'user'
        mode: 'User'
        vmSize: userVmSize
        count: userMinCount
        enableAutoScaling: true
        minCount: userMinCount
        maxCount: userMaxCount
        osType: 'Linux'
        osSKU: 'AzureLinux'
        vnetSubnetID: nodeSubnetId
        availabilityZones: zones
      }
    ]
  }
}

output id string = cluster.id
output name string = cluster.name
output oidcIssuer string = cluster.properties.oidcIssuerProfile.issuerURL
output kubeletPrincipalId string = cluster.properties.identityProfile.kubeletidentity.objectId
output principalId string = cluster.identity.principalId
output nodeResourceGroup string = cluster.properties.nodeResourceGroup
