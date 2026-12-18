// The monthly budget alert (INF-01, OBS-05) for a deployer who may not create budgets on the subscription: mail when
// actual spending in the resource group reaches 80 percent of the amount, and when the forecast reaches 100 percent.
// It misses the cluster's nodes, which are in another group; budget-subscription.bicep, the same otherwise, counts them.
// Runbook: docs/runbooks/budget.md.

param name string
@description('Named in each notification, which says whose budget this is: budgets take no tags (INF-02).')
param deploymentId string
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
