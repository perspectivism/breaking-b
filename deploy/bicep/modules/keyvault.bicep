// The gateway's certificate (ADR 0031): the operator imports it, or issues it from a Key Vault-integrated
// certificate authority so it renews itself; the gateway reads the unversioned address, so a renewal is picked up.
// The vault holds nothing else. Purge protection stays off (it cannot be turned off once on), so teardown.sh can
// purge the soft-deleted vault when asked (Spec 2 TDN-02, DS-23); soft delete keeps it recoverable for 7 days.

param name string
param location string
param tags object
param gatewayPrincipalId string
@description('Who imports the certificate: the person deploying.')
param certificateOfficerId string
@allowed(['Group', 'ServicePrincipal', 'User'])
param certificateOfficerType string = 'User'

// Built-in role IDs, the same in every tenant: Key Vault Secrets User and Key Vault Certificates Officer.
var gatewayReaderRole = '4633458b-17de-408a-b874-0445c86b69e6'
var certificatesOfficer = 'a4417e6f-fecd-4de8-b567-7b0420556985'

resource vault 'Microsoft.KeyVault/vaults@2025-05-01' = {
  name: take('kv-${name}', 24)
  location: location
  tags: tags
  properties: {
    tenantId: tenant().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    publicNetworkAccess: 'Enabled'
  }
}

resource reader 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, gatewayPrincipalId, gatewayReaderRole)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', gatewayReaderRole)
    principalId: gatewayPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource officer 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(certificateOfficerId)) {
  scope: vault
  name: guid(vault.id, certificateOfficerId, certificatesOfficer)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', certificatesOfficer)
    principalId: certificateOfficerId
    principalType: certificateOfficerType
  }
}

output id string = vault.id
output name string = vault.name
output uri string = vault.properties.vaultUri
output roleAssignmentIds array = concat([reader.id], empty(certificateOfficerId) ? [] : [officer.id])
