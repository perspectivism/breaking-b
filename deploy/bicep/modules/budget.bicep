// The monthly budget alert (INF-01, OBS-05): mail when actual spending in the resource group reaches 80 percent of
// the amount, and when the forecast reaches 100 percent. Runbook: docs/runbooks/budget.md.

param name string
@minValue(1)
param amount int
@minLength(1)
param contactEmails array
@description('The first day of the current month, as yyyy-MM-01.')
param startDate string

resource budget 'Microsoft.Consumption/budgets@2024-08-01' = {
  name: 'budget-${name}'
  properties: {
    category: 'Cost'
    amount: amount
    timeGrain: 'Monthly'
    timePeriod: { startDate: startDate }
    notifications: {
      actual80: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 80
        thresholdType: 'Actual'
        contactEmails: contactEmails
      }
      forecast100: {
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
