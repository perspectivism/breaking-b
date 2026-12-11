#!/bin/sh
# Reads src/build-metadata.txt during the image build and prints the JSON
# the application reads as /app/build-metadata.json (LIC-07):
#   {"commit": <full SHA or null>, "repository": <https URL or null>}
# The commit is set only when git archive filled it in and the build was
# given that same commit as REVISION, which scripts/build/image.sh does. A
# build from a working tree is a local build whatever it contains, and so is
# a build of an extracted archive without REVISION: GitHub's source archives
# are made by git archive too, and someone may have edited one. A REVISION
# that is not the snapshot's commit stops the build, so the image's revision
# label (K8S-04) never names a commit its content was not exported from.
#
# Usage: build-metadata.sh METADATA_FILE [REVISION [REPOSITORY]]
# Exit 1 when REVISION disagrees, 2 on a usage error.
set -eu

[ $# -ge 1 ] && [ $# -le 3 ] || { echo "usage: build-metadata.sh METADATA_FILE [REVISION [REPOSITORY]]" >&2; exit 2; }
file=$1 revision=${2:-} repository=${3:-}

commit=$(sed -n 's/^commit=//p' "$file" | head -n 1)
printf '%s' "$commit" | grep -Eqx '[0-9a-f]{40}' || commit=""

if [ -n "$revision" ] && [ "$revision" != "$commit" ]; then
  echo "build-metadata: REVISION $revision is not the commit this context was exported from; build from git archive of that commit (scripts/build/image.sh)." >&2
  exit 1
fi

# Only a build that named the commit it exported records it.
[ -n "$revision" ] || commit=""

# A link only for a snapshot, and only to an https address without characters
# that would need quoting in JSON.
printf '%s' "$repository" | grep -Eqx 'https://[A-Za-z0-9._~/-]+' || repository=""
[ -n "$commit" ] || repository=""

json() { if [ -n "$1" ]; then printf '"%s"' "$1"; else printf 'null'; fi; }
printf '{"commit": %s, "repository": %s}\n' "$(json "$commit")" "$(json "$repository")"
