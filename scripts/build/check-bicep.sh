#!/usr/bin/env bash
# Checks the Azure templates (INF-01): builds deploy/bicep/main.bicep and each
# module with warnings treated as errors, runs Bicep's linter, and checks the
# compiled template's sign-in and exposure settings (SEC-11, SEC-12). Nothing is
# deployed and no sign-in is needed; the Microsoft Graph extension is restored
# from the Microsoft container registry.
#
# Usage: scripts/build/check-bicep.sh   (needs the Azure CLI with Bicep)
set -euo pipefail
cd "$(dirname "$0")/../.."
# Bicep's update notice would otherwise count as a warning.
export AZURE_BICEP_CHECK_VERSION=false
out="$(mktemp -d)"
export out
trap 'rm -rf -- "${out:?}"' EXIT
status=0
check() {
  local messages status=0
  # Bicep prints warnings and errors on standard error; any line there fails the check.
  if ! messages="$(az bicep build --file "$1" --outdir "$out" 2>&1 >/dev/null)" || [[ -n $messages ]]; then
    printf '%s\n' "$messages" >&2
    status=1
  fi
  if ! messages="$(az bicep lint --file "$1" 2>&1)" || [[ -n $messages ]]; then
    printf '%s\n' "$messages" >&2
    status=1
  fi
  return "$status"
}
export -f check
# main.bicep first, which restores the Microsoft Graph extension for the modules; those then build four at a time.
check deploy/bicep/main.bicep || status=1
# shellcheck disable=SC2016 # the inner bash expands it
printf '%s\0' deploy/bicep/modules/*.bicep | xargs -0 -n 1 -P 4 bash -c 'check "$1"' _ || status=1
node scripts/build/check-azure-settings.mjs "$out/main.json" || status=1
[[ $status -eq 0 ]] && echo "check-bicep: $(find deploy/bicep -name '*.bicep' | wc -l | tr -d ' ') files build and lint clean."
exit "$status"
