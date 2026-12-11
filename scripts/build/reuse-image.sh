#!/usr/bin/env bash
# Decides whether a release rerun reuses an image already in the registry
# (Spec 2 CI-04, SEC-13). It does only when the image's build provenance was
# attested by release.yml at main, the same workflow and ref, and its
# revision label names the release's commit; then it pulls the image, tags
# it as the version and prints its digest. Anything else stops the run: an
# image someone else pushed under the version, or one left unattested by a
# failed run, is deleted by hand before publishing again.
#
# Usage: scripts/build/reuse-image.sh IMAGE VERSION COMMIT
# Needs docker (with buildx), gh with GH_TOKEN, and GITHUB_REPOSITORY.
# Exit 0 with the digest printed when it reuses the image, 3 when the
# registry has no such version (build it), 1 otherwise, 2 on a usage error.
set -euo pipefail

image="${1:-}" version="${2:-}" commit="${3:-}"
[[ -n $image && -n $version && $commit =~ ^[0-9a-f]{40}$ && -n ${GITHUB_REPOSITORY:-} ]] ||
  { echo "usage: reuse-image.sh IMAGE VERSION COMMIT, with GITHUB_REPOSITORY set" >&2; exit 2; }
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

rc=0
digest=$("$here/registry-digest.sh" "$image:$version") || rc=$?
[ "$rc" -eq 0 ] || exit "$rc"

gh attestation verify "oci://$image@$digest" --repo "$GITHUB_REPOSITORY" \
  --signer-workflow "$GITHUB_REPOSITORY/.github/workflows/release.yml" --source-ref refs/heads/main >&2 ||
  { echo "reuse-image: $image:$version ($digest) has no build provenance from release.yml at main; delete it from the registry, then publish again." >&2; exit 1; }
docker pull "$image@$digest" >&2
docker tag "$image@$digest" "$image:$version"
revision=$(docker image inspect --format '{{ index .Config.Labels "org.opencontainers.image.revision" }}' "$image:$version")
[ "$revision" = "$commit" ] ||
  { echo "reuse-image: $image:$version was built from $revision, not $commit." >&2; exit 1; }
echo "$digest"
