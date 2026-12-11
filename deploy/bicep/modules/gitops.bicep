// Flux (INF-01, ADR 0014): the cluster pulls deploy/flux from the project's repository at the release tag, which
// installs the chart from GitHub Container Registry once its signature verifies (SEC-13). Nothing outside the
// cluster needs its API server. Values reach the release through Flux's post-build substitution.

param clusterName string
param repositoryUrl string
@description('The release tag whose deploy/flux is applied, such as v1.2.0.')
param tag string
@description('The commit the tag named at release, or empty. Azure requires the branch with a commit; releases are cut from main.')
param commit string = ''
@description('Each variable deploy/flux names and its value.')
param substitute object

resource cluster 'Microsoft.ContainerService/managedClusters@2026-03-01' existing = {
  name: clusterName
}

resource flux 'Microsoft.KubernetesConfiguration/extensions@2024-11-01' = {
  scope: cluster
  name: 'flux'
  properties: {
    extensionType: 'microsoft.flux'
    autoUpgradeMinorVersion: true
    releaseTrain: 'Stable'
  }
}

resource config 'Microsoft.KubernetesConfiguration/fluxConfigurations@2025-04-01' = {
  scope: cluster
  name: 'breaking-b'
  properties: {
    scope: 'cluster'
    namespace: 'flux-system'
    sourceKind: 'GitRepository'
    gitRepository: {
      url: repositoryUrl
      repositoryRef: empty(commit) ? { tag: tag } : { branch: 'main', commit: commit }
      syncIntervalInSeconds: 600
      timeoutInSeconds: 600
    }
    kustomizations: {
      release: {
        path: './deploy/flux'
        prune: true
        wait: true
        syncIntervalInSeconds: 600
        timeoutInSeconds: 1800
        postBuild: { substitute: substitute }
      }
    }
  }
  dependsOn: [flux]
}

output configurationId string = config.id
output extensionId string = flux.id
