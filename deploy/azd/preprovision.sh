#!/bin/sh
# azd preprovision hook: deploy.sh's preflight, plan and confirmation; writes the parameters azd deploys to
# deploy/bicep/main.parameters.json (gitignored) and keeps the generated name in the azd environment, so a rerun
# updates the same deployment. Settings come from the azd environment: azd env set BREAKINGB_HOSTNAME ...
set -eu
: "${AZURE_RESOURCE_GROUP:?Set the resource group first: azd env set AZURE_RESOURCE_GROUP rg-breaking-b}"
: "${AZURE_LOCATION:?Set the region first: azd env set AZURE_LOCATION eastus2}"
parameters=deploy/bicep/main.parameters.json
bash deploy/scripts/deploy.sh --parameters-only "$parameters" ${AZURE_SUBSCRIPTION_ID:+--subscription "$AZURE_SUBSCRIPTION_ID"} \
  --resource-group "$AZURE_RESOURCE_GROUP" --location "$AZURE_LOCATION"
azd env set BREAKINGB_NAME "$(jq -r .parameters.name.value "$parameters")"
azd env set BREAKINGB_DEPLOYMENT_ID "$(jq -r .parameters.deploymentId.value "$parameters")"
