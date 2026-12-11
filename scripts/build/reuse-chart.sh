#!/usr/bin/env bash
# Decides whether a release rerun reuses a Helm chart already in the
# registry (Spec 2 CI-04, SEC-13), before signing it again with the identity
# Flux trusts. It does only when release.yml at main attested the chart, the
# same workflow and ref, and the chart pins the release's image digest; then
# it prints the chart's digest. Anything else stops the run: a chart someone
# else pushed under the version, or one left unattested by a failed run, is
# deleted by hand before publishing again.
#
# Usage: scripts/build/reuse-chart.sh CHART VERSION IMAGE_DIGEST
#   CHART  the chart's registry reference without oci://, for example
#          ghcr.io/example/charts/breaking-b
# Needs docker (with buildx), helm, yq, gh with GH_TOKEN, and
# GITHUB_REPOSITORY.
# Exit 0 with the chart's digest printed when it reuses the chart, 3 when the
# registry has no such version (publish it), 1 otherwise, 2 on a usage error.
set -euo pipefail

chart="${1:-}" version="${2:-}" image_digest="${3:-}"
[[ -n $chart && -n $version && $image_digest =~ ^sha256:[0-9a-f]{64}$ && -n ${GITHUB_REPOSITORY:-} ]] ||
  { echo "usage: reuse-chart.sh CHART VERSION IMAGE_DIGEST, with GITHUB_REPOSITORY set" >&2; exit 2; }
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

rc=0
digest=$("$here/registry-digest.sh" "$chart:$version") || rc=$?
[ "$rc" -eq 0 ] || exit "$rc"

gh attestation verify "oci://$chart@$digest" --repo "$GITHUB_REPOSITORY" \
  --signer-workflow "$GITHUB_REPOSITORY/.github/workflows/release.yml" --source-ref refs/heads/main >&2 ||
  { echo "reuse-chart: $chart:$version ($digest) has no attestation from release.yml at main; delete it from the registry, then publish again." >&2; exit 1; }
pinned=$(helm show values "oci://$chart" --version "$version" | yq '.image.digest')
[ "$pinned" = "$image_digest" ] ||
  { echo "reuse-chart: $chart:$version pins $pinned, not $image_digest." >&2; exit 1; }
# The values were read by version: the version must still be the chart
# that was verified.
again=$("$here/registry-digest.sh" "$chart:$version")
[ "$again" = "$digest" ] || { echo "reuse-chart: $chart:$version changed while it was checked." >&2; exit 1; }
echo "$digest"
