#!/usr/bin/env bash
# Builds the mapping pack a release attaches (Spec 2 ING-15, CI-04):
# mapping-pack.zip with data/mapping-pack/pack.yaml and every definition in
# data/sources/, beside mapping-pack.zip.sha256, the checksum instances
# verify. The archive is the same bytes for the same files: fixed order and
# timestamps, no extra fields, so rebuilding a release's pack changes
# nothing.
#
# Usage: scripts/build/mapping-pack.sh OUT_DIR
# Prints the pack version. Exit 1 on a failure, 2 on a usage error.
set -euo pipefail

[ $# -eq 1 ] && [ -d "$1" ] || { echo "usage: mapping-pack.sh OUT_DIR (an existing directory)" >&2; exit 2; }
out="$(cd "$1" && pwd)"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
command -v zip >/dev/null 2>&1 || { echo "mapping-pack: zip not found." >&2; exit 1; }

version="$(sed -n 's/^version: *\([0-9][0-9]*\) *$/\1/p' "$root/data/mapping-pack/pack.yaml")"
[ -n "$version" ] || { echo "mapping-pack: data/mapping-pack/pack.yaml has no version." >&2; exit 1; }

stage="$(mktemp -d)"
trap 'rm -rf -- "$stage"' EXIT
mkdir "$stage/sources"
cp "$root/data/mapping-pack/pack.yaml" "$stage/"
cp "$root"/data/sources/*.yaml "$stage/sources/"
# One mode and timestamp for every entry, not the checkout's.
find "$stage" -type f -exec chmod 644 {} +
find "$stage" -exec touch -h -d 2000-01-01T00:00:00Z {} +
rm -f "$out/mapping-pack.zip"
(cd "$stage" && LC_ALL=C find pack.yaml sources -type f | LC_ALL=C sort |
  TZ=UTC zip -q -X -D -@ "$out/mapping-pack.zip")
(cd "$out" && sha256sum mapping-pack.zip >mapping-pack.zip.sha256)
echo "$version"
