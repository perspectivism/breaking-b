#!/usr/bin/env bash
# Prints the digest a registry holds for an image or chart reference, for
# the release workflow's reruns (Spec 2 CI-04): a published version is
# reused, never replaced. Fails closed: only the registry's own answer that
# the reference does not exist counts as absent; any other error (sign-in,
# rate limit, network, outage) stops the run instead of republishing.
#
# Usage: scripts/build/registry-digest.sh REFERENCE   (registry/name:tag)
# Exit 0 with the digest printed when it exists, 3 when the registry says it
# does not, 1 on any other error, 2 on a usage error. Needs docker buildx.
set -euo pipefail

[ $# -eq 1 ] && [[ $1 == *:* ]] || { echo "usage: registry-digest.sh REGISTRY/NAME:TAG" >&2; exit 2; }
err=$(mktemp)
trap 'rm -f -- "$err"' EXIT

if out=$(docker buildx imagetools inspect --format '{{json .Manifest}}' "$1" 2>"$err"); then
  digest=$(jq -r '.digest // empty' <<<"$out")
  [[ $digest =~ ^sha256:[0-9a-f]{64}$ ]] || { echo "registry-digest: no digest in the answer for $1." >&2; exit 1; }
  echo "$digest"
  exit 0
fi
if grep -qiE 'manifest unknown|name unknown|not found' "$err"; then
  exit 3
fi
echo "registry-digest: cannot tell whether $1 exists:" >&2
cat "$err" >&2
exit 1
