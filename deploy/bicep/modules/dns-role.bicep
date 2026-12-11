// Lets the gateway's identity publish the hostname's record in the operator's Azure DNS zone, which may be in
// another resource group (deployed at that group's scope).

param zoneName string
param principalId string

var dnsZoneContributor = 'befefa01-2a29-4197-83a8-272ff33ce314'

resource zone 'Microsoft.Network/dnsZones@2018-05-01' existing = {
  name: zoneName
}

resource writer 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: zone
  name: guid(zone.id, principalId, dnsZoneContributor)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', dnsZoneContributor)
    principalId: principalId
    principalType: 'ServicePrincipal'
  }
}

output roleAssignmentId string = writer.id
