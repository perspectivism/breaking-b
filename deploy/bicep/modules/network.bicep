// The virtual network (INF-01): one subnet for the nodes and one delegated to PostgreSQL, whose private DNS zone
// resolves the server's name inside the network only. Pods use an overlay range (cluster.bicep) outside both.

param name string
param location string
param tags object

resource vnet 'Microsoft.Network/virtualNetworks@2025-05-01' = {
  name: 'vnet-${name}'
  location: location
  tags: tags
  properties: {
    addressSpace: { addressPrefixes: ['10.240.0.0/16'] }
    subnets: [
      {
        name: 'nodes'
        properties: { addressPrefix: '10.240.0.0/20' }
      }
      {
        name: 'database'
        properties: {
          addressPrefix: '10.240.16.0/24'
          delegations: [
            { name: 'postgresql', properties: { serviceName: 'Microsoft.DBforPostgreSQL/flexibleServers' } }
          ]
        }
      }
    ]
  }
}

resource zone 'Microsoft.Network/privateDnsZones@2024-06-01' = {
  name: '${name}.private.postgres.database.azure.com'
  location: 'global'
  tags: tags
}

resource link 'Microsoft.Network/privateDnsZones/virtualNetworkLinks@2024-06-01' = {
  parent: zone
  name: vnet.name
  location: 'global'
  tags: tags
  properties: {
    registrationEnabled: false
    virtualNetwork: { id: vnet.id }
  }
}

output vnetId string = vnet.id
output vnetName string = vnet.name
output nodeSubnetName string = vnet.properties.subnets[0].name
output databaseSubnetId string = vnet.properties.subnets[1].id
output databaseSubnetPrefix string = vnet.properties.subnets[1].properties.addressPrefix
output databaseZoneId string = zone.id
