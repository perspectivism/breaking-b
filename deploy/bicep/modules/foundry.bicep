// Microsoft Foundry, only when AI features are on (AI-10, AI-11, SEC-11): key sign-in off; one model deployment per
// role, chosen and checked against the region's models and quota by deploy.sh's preflight; api calls the models
// and ingest the embedding model, each with the Foundry User role.

param name string
param location string
param tags object

@description('Each role\'s deployment: role, deployment, format, model, version, sku, capacity.')
param deployments array
param userPrincipalIds array

// Foundry User (formerly Azure AI User), pinned by ID (ADR 0029).
var foundryUser = '53ca6127-db72-4b80-b1b0-d745d6d5456d'

resource account 'Microsoft.CognitiveServices/accounts@2025-12-01' = {
  name: 'ai-${name}'
  location: location
  tags: tags
  kind: 'AIServices'
  sku: { name: 'S0' }
  identity: { type: 'SystemAssigned' }
  properties: {
    customSubDomainName: 'ai-${name}'
    disableLocalAuth: true
    allowProjectManagement: true
    publicNetworkAccess: 'Enabled'
  }
}

// Prompt Shields for every deployment: attacks typed in a prompt and attacks hidden in a document are blocked (AI-08,
// SEC-02). Foundry's own default leaves the second off. The other filters are Foundry's defaults, said in full. The file is
// ai-setup.sh's too.
resource guardrail 'Microsoft.CognitiveServices/accounts/raiPolicies@2025-12-01' = {
  parent: account
  name: 'breaking-b'
  properties: loadJsonContent('../../../data/ai/guardrail.json')
}

@batchSize(1)
resource models 'Microsoft.CognitiveServices/accounts/deployments@2025-12-01' = [
  for d in deployments: {
    parent: account
    name: d.deployment
    sku: { name: d.sku, capacity: d.capacity }
    properties: {
      model: { format: d.format, name: d.model, version: d.version }
      versionUpgradeOption: 'NoAutoUpgrade'
      raiPolicyName: guardrail.name
    }
  }
]

resource users 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for principalId in userPrincipalIds: {
    scope: account
    name: guid(account.id, principalId, foundryUser)
    properties: {
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', foundryUser)
      principalId: principalId
      principalType: 'ServicePrincipal'
    }
  }
]

output id string = account.id
output name string = account.name
// The endpoint the application's client uses, as ai-setup.sh reads it.
output endpoint string = account.properties.endpoints[?'Azure OpenAI Legacy API - Latest moniker'] ?? account.properties.endpoint
output roleAssignmentIds array = [for (p, i) in userPrincipalIds: users[i].id]
