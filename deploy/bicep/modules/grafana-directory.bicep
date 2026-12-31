// Grafana's own Entra application (ADR 0087), through the Microsoft Graph Bicep extension: one role, Viewer, which
// Grafana maps to its own, so a Breaking B Admin sees the dashboards only when given it here; trust in Grafana's own
// service account in place of a client secret (ADR 0018); and Assignment required.
extension 'br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:1.0.0'

@description('A name unique in the tenant, from the deployment ID.')
param uniqueName string
param displayName string
@description('Which deployment, in which resource group, the application belongs to (INF-02).')
param tags array
@description('Grafana\'s own host name.')
param hostname string
param oidcIssuer string
param subject string

@description('The person deploying, who is the first given the Viewer role; empty for a service principal, which signs in to no web page.')
param viewerObjectId string

@description('Consent, for every person, to signing in (openid, profile, email). Needs an administrator role that may grant it.')
param grantConsent bool

var viewerId = guid(uniqueName, 'role', 'Viewer')

resource app 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: uniqueName
  displayName: displayName
  tags: tags
  signInAudience: 'AzureADMyOrg'
  appRoles: [
    {
      id: viewerId
      value: 'Viewer'
      displayName: 'Viewer'
      description: 'Sees the dashboards.'
      allowedMemberTypes: ['User']
      isEnabled: true
    }
  ]
  web: { redirectUris: ['https://${hostname}/login/azuread'] }

  resource pod 'federatedIdentityCredentials@v1.0' = {
    name: '${app.uniqueName}/grafana'
    audiences: ['api://AzureADTokenExchange']
    issuer: oidcIssuer
    subject: subject
  }
}

resource principal 'Microsoft.Graph/servicePrincipals@v1.0' = {
  appId: app.appId
  appRoleAssignmentRequired: true
}

resource viewer 'Microsoft.Graph/appRoleAssignedTo@v1.0' = if (!empty(viewerObjectId)) {
  appRoleId: viewerId
  principalId: viewerObjectId
  resourceId: principal.id
}

resource graph 'Microsoft.Graph/servicePrincipals@v1.0' existing = {
  appId: '00000003-0000-0000-c000-000000000000'
}

resource signInConsent 'Microsoft.Graph/oauth2PermissionGrants@v1.0' = if (grantConsent) {
  clientId: principal.id
  consentType: 'AllPrincipals'
  resourceId: graph.id
  scope: 'email openid profile'
}

output clientId string = app.appId
output objectId string = app.id
output principalId string = principal.id
