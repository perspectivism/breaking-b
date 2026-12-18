// The monthly budget alert (INF-01, OBS-05) on the subscription, counting only the deployment's resource group and the
// one Azure makes for the cluster's nodes, disks, load balancer and address: mail when actual spending reaches 80 percent
// of the amount, and when the forecast reaches 100 percent. Runbook: docs/runbooks/budget.md.
targetScope = 'subscription'

param name string
@description('Named in each notification, which says whose budget this is: budgets take no tags (INF-02).')
param deploymentId string
@description('The names of the resource groups whose costs count.')
param resourceGroups array
@minValue(1)
param amount int
@minLength(1)
param contactEmails array
@description('The first day of the current month, as yyyy-MM-01.')
param startDate string

// Read by scripts/lib/common.sh (bb_budgets), so deploy.sh and teardown.sh leave another budget of this name alone.
var mark = replace(deploymentId, '-', '_')

resource budget 'Microsoft.Consumption/budgets@2024-08-01' = {
  name: 'budget-${name}'
  properties: {
    category: 'Cost'
    amount: amount
    timeGrain: 'Monthly'
    timePeriod: { startDate: startDate }
    filter: { dimensions: { name: 'ResourceGroupName', operator: 'In', values: resourceGroups } }
    notifications: {
      'actual80_${mark}': {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 80
        thresholdType: 'Actual'
        contactEmails: contactEmails
      }
      'forecast100_${mark}': {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: contactEmails
      }
    }
  }
}

output id string = budget.id
