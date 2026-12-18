#!/usr/bin/env bash
# Checks the Helm chart (K8S-01, K8S-02, SCL-01, SCL-02, SCL-12): lints it and
# renders it for install and for upgrade, as AKS and the kind host test set it
# and with each size preset; runs the host-configuration guard on it; checks
# the size presets' database connections against the budget, and what the api
# and worker scale on.
#
# Usage: scripts/build/check-chart.sh   (needs helm, yq and node)
set -euo pipefail
cd "$(dirname "$0")/../.."
chart=deploy/helm/breaking-b
for values in azure kind; do
  helm lint --strict --quiet "$chart" -f "$chart/tests/values-$values.yaml"
  scripts/guards/check-host-config.sh --helm-values "$chart/tests/values-$values.yaml" --helm-chart "$chart"
done
for preset in small standard large; do
  for upgrade in false true; do
    helm template breaking-b "$chart" --is-upgrade="$upgrade" \
      -f "$chart/tests/values-azure.yaml" -f "$chart/values-$preset.yaml" > /dev/null
  done
done
node scripts/build/check-connection-budget.mjs
node scripts/build/check-scaling.mjs
node scripts/build/check-chart-render.mjs
