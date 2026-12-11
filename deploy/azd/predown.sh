#!/bin/sh
# azd predown hook: stops `azd down`, which deletes the whole resource group, with resources the deployment does not
# own and without removing its app registrations (TDN-02).
echo "Use teardown.sh instead: bash deploy/scripts/teardown.sh --resource-group ${AZURE_RESOURCE_GROUP:-<group>} --deployment-id ${BREAKINGB_DEPLOYMENT_ID:-<id>}" >&2
echo "It deletes only what this deployment owns, including its app registrations." >&2
exit 1
