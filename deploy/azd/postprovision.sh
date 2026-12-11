#!/bin/sh
# azd postprovision hook: deploy.sh's steps after the deployment (namespace access, certificate, Flux), and the
# summary (DEP-06).
set -eu
exec bash deploy/scripts/deploy.sh --after-deployment --resource-group "$AZURE_RESOURCE_GROUP" \
  --deployment-id "$BREAKINGB_DEPLOYMENT_ID"
