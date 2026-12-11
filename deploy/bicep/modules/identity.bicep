// One managed identity per unit (IAM-08, deployment.md#identities), each trusted only for its own Kubernetes
// service account through the cluster's OIDC issuer. The autoscaler's is KEDA's operator account.

param name string
param location string
param tags object
param oidcIssuer string
param namespace string
param release string

var units = ['api', 'gateway', 'ingest', 'migrate', 'scaler', 'worker']
// The service account each identity is federated with; the gateway's reads its certificate and writes its DNS record.
var subjects = {
  api: 'system:serviceaccount:${namespace}:${release}-api'
  gateway: 'system:serviceaccount:${namespace}:${release}-certificate'
  ingest: 'system:serviceaccount:${namespace}:${release}-ingest'
  migrate: 'system:serviceaccount:${namespace}:${release}-migrate'
  scaler: 'system:serviceaccount:kube-system:keda-operator'
  worker: 'system:serviceaccount:${namespace}:${release}-worker'
}

resource identities 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = [
  for unit in units: {
    name: 'id-${name}-${unit}'
    location: location
    tags: tags
  }
]

@batchSize(1)
resource credentials 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2024-11-30' = [
  for (unit, i) in units: {
    parent: identities[i]
    name: 'kubernetes'
    properties: {
      issuer: oidcIssuer
      subject: subjects[unit]
      audiences: ['api://AzureADTokenExchange']
    }
  }
]

@description('Each unit\'s identity: unit, name, clientId, principalId.')
output identities array = [
  for (unit, i) in units: {
    unit: unit
    name: identities[i].name
    id: identities[i].id
    clientId: identities[i].properties.clientId
    principalId: identities[i].properties.principalId
  }
]
