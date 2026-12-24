// Breaking B's Entra application (INF-01, IAM-02, IAM-03, ADR 0011), through the Microsoft Graph Bicep extension:
// the four roles, the app.access and mcp.access scopes with version 2 tokens, the web app's and Grafana's redirect
// addresses, Grafana's trust in its own service account, Assignment required, the people given roles, and one
// public client for MCP clients with loopback redirects.
extension 'br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:1.0.0'

@description('A name unique in the tenant, from the deployment ID.')
param uniqueName string
param displayName string
@description('Which deployment, in which resource group, the applications belong to (INF-02).')
param tags array
param hostname string
@description('Whether the hostname is on a domain verified in the tenant, where Entra accepts an https identifier.')
param hostnameVerified bool
@description('Loopback addresses MCP clients sign in at besides the ones every deployment registers.')
param mcpClientCallbacks array
param oidcIssuer string
param grafanaSubject string

@description('People or groups given the Admin role: objectId and type (User or Group).')
param admins array
@description('People or groups given the User role.')
param users array

@description('Consent, for every person, to the web app\'s app.access and to signing in (openid, profile, email, offline_access). Needs an administrator role that may grant it.')
param grantConsent bool

var roles = [
  { value: 'Admin', name: 'Admin', members: ['User'], text: 'Administers Breaking B, and prices like a User.' }
  { value: 'User', name: 'User', members: ['User'], text: 'Searches, prices, explains and reads the catalog.' }
  { value: 'ApiClient', name: 'API client', members: ['Application'], text: 'A program that searches, prices and explains.' }
  { value: 'BatchClient', name: 'Batch client', members: ['Application'], text: 'A program that runs batch jobs.' }
]
var appScopeId = guid(uniqueName, 'app.access')
var mcpScopeId = guid(uniqueName, 'mcp.access')
var roleId = toObject(roles, r => r.value, r => guid(uniqueName, 'role', r.value))
// Entra accepts an https identifier only on a verified domain; api://<tenant ID>/<string> needs none
// (https://learn.microsoft.com/entra/identity-platform/identifier-uri-restrictions).
var identifier = hostnameVerified ? 'https://${hostname}/mcp' : 'api://${tenant().tenantId}/${uniqueName}'

resource app 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: uniqueName
  displayName: displayName
  tags: tags
  signInAudience: 'AzureADMyOrg'
  identifierUris: [identifier]
  appRoles: [
    for r in roles: {
      id: roleId[r.value]
      value: r.value
      displayName: r.name
      description: r.text
      allowedMemberTypes: r.members
      isEnabled: true
    }
  ]
  api: {
    requestedAccessTokenVersion: 2
    oauth2PermissionScopes: [
      {
        id: appScopeId
        value: 'app.access'
        type: 'Admin'
        isEnabled: true
        adminConsentDisplayName: 'Use Breaking B'
        adminConsentDescription: 'Use Breaking B\'s web app and REST API as the signed-in person.'
      }
      {
        id: mcpScopeId
        value: 'mcp.access'
        type: 'User'
        isEnabled: true
        adminConsentDisplayName: 'Use Breaking B through MCP'
        adminConsentDescription: 'Use Breaking B\'s MCP tools as the signed-in person.'
        userConsentDisplayName: 'Use Breaking B through MCP'
        userConsentDescription: 'Lets this agent use Breaking B\'s MCP tools as you.'
      }
    ]
  }
  spa: { redirectUris: ['https://${hostname}/'] }
  web: { redirectUris: ['https://${hostname}/grafana/login/azuread'] }

  // Grafana signs people in as this application, with its pod's token instead of a secret (ADR 0018).
  resource grafana 'federatedIdentityCredentials@v1.0' = {
    name: '${app.uniqueName}/grafana'
    audiences: ['api://AzureADTokenExchange']
    issuer: oidcIssuer
    subject: grafanaSubject
  }
}

resource principal 'Microsoft.Graph/servicePrincipals@v1.0' = {
  appId: app.appId
  appRoleAssignmentRequired: true
}

// Users only: deploy.sh gives groups their roles afterwards, so a tenant without Microsoft Entra ID P1 or P2 fails
// only those assignments and the rest deploys (IAM-05).
resource adminAssignments 'Microsoft.Graph/appRoleAssignedTo@v1.0' = [
  for a in filter(admins, a => a.type != 'Group'): {
    appRoleId: roleId.Admin
    principalId: a.objectId
    resourceId: principal.id
  }
]

resource userAssignments 'Microsoft.Graph/appRoleAssignedTo@v1.0' = [
  for u in filter(users, u => u.type != 'Group'): {
    appRoleId: roleId.User
    principalId: u.objectId
    resourceId: principal.id
  }
]

resource mcpClient 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${uniqueName}-mcp'
  displayName: '${displayName} MCP clients'
  tags: tags
  signInAudience: 'AzureADMyOrg'
  isFallbackPublicClient: true
  // Entra ignores a loopback address's port but matches its path, and clients such as Claude Code and Codex use /callback
  // (https://learn.microsoft.com/entra/identity-platform/reply-url#localhost-exceptions).
  publicClient: {
    redirectUris: union(['http://localhost', 'http://localhost/callback', 'http://127.0.0.1', 'http://127.0.0.1/callback'], mcpClientCallbacks)
  }
  requiredResourceAccess: [
    { resourceAppId: app.appId, resourceAccess: [{ id: mcpScopeId, type: 'Scope' }] }
  ]
}

resource mcpClientPrincipal 'Microsoft.Graph/servicePrincipals@v1.0' = {
  appId: mcpClient.appId
}

resource graph 'Microsoft.Graph/servicePrincipals@v1.0' existing = {
  appId: '00000003-0000-0000-c000-000000000000'
}

resource webConsent 'Microsoft.Graph/oauth2PermissionGrants@v1.0' = if (grantConsent) {
  clientId: principal.id
  consentType: 'AllPrincipals'
  resourceId: principal.id
  scope: 'app.access'
}

resource signInConsent 'Microsoft.Graph/oauth2PermissionGrants@v1.0' = if (grantConsent) {
  clientId: principal.id
  consentType: 'AllPrincipals'
  resourceId: graph.id
  scope: 'email offline_access openid profile'
}

output clientId string = app.appId
output objectId string = app.id
output principalId string = principal.id
@description('For the group assignments deploy.sh makes: the service principal and the Admin and User role IDs.')
output appRoles object = { principalId: principal.id, Admin: roleId.Admin, User: roleId.User }
output mcpClientId string = mcpClient.appId
output mcpClientObjectId string = mcpClient.id
output webScope string = '${identifier}/app.access'
output mcpScope string = '${identifier}/mcp.access'
