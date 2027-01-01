#!/usr/bin/env bash
# Makes the release assets deploy.sh, teardown.sh and db-connect.sh (Spec 2
# CI-04, DEP-01, DB-09):
# each a single file that runs on its own, piped from curl or downloaded,
# with scripts/lib/common.sh inline. deploy.sh also carries the compiled
# Azure template and data/ai/models.json, written to a temporary directory
# when it runs, and the release, its commit, the digests of the image and
# the chart it installs and the repository that published it, so its defaults
# are that release's own, for a fork's release too.
#
# Usage: scripts/build/bundle-deploy.sh --release vX.Y.Z --commit SHA
#          --digest sha256:HEX --chart-digest sha256:HEX --repository OWNER/NAME
#          --template MAIN_JSON --out DIR
#   --commit        the commit the release tag names
#   --digest        the image's digest
#   --chart-digest  the chart's digest in the registry
#   --repository    the GitHub repository that published the release
#   --template      deploy/bicep/main.bicep compiled with the pinned Bicep
# Exit 1 on a failure, 2 on a usage error.
# The lines written for the bundle hold variables for it to expand when it runs.
# shellcheck disable=SC2016
set -euo pipefail

die() { echo "bundle-deploy: $*" >&2; exit 2; }
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
release="" commit="" digest="" chart="" repository="" template="" out=""
while [ $# -gt 0 ]; do
  case "$1" in
    --release) release="${2:-}" ;;
    --commit) commit="${2:-}" ;;
    --digest) digest="${2:-}" ;;
    --chart-digest) chart="${2:-}" ;;
    --repository) repository="${2:-}" ;;
    --template) template="${2:-}" ;;
    --out) out="${2:-}" ;;
    *) die "unknown argument $1." ;;
  esac
  shift 2 || die "$1 needs a value."
done
[[ $release =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "--release takes a tag such as v1.2.3."
[[ $commit =~ ^[0-9a-f]{40}$ ]] || die "--commit takes a full commit SHA."
[[ $digest =~ ^sha256:[0-9a-f]{64}$ ]] || die "--digest takes sha256: and 64 hex digits."
[[ $chart =~ ^sha256:[0-9a-f]{64}$ ]] || die "--chart-digest takes sha256: and 64 hex digits."
[[ $repository =~ ^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$ ]] || die "--repository takes OWNER/NAME."
[ -f "$template" ] || die "--template takes the compiled main.json."
# shellcheck source=scripts/lib/common.sh
source "$root/scripts/lib/common.sh"
# deploy.sh reads the presets as they stand (DEP-04).
for size in small standard large; do
  bb_preset "$template" "$size" >/dev/null || die "--template takes the compiled main.json; its $size preset is missing or not literal values."
done
[ -d "$out" ] || die "--out takes an existing directory."

readonly END=BREAKINGB_BUNDLED_FILE_END
library="$root/scripts/lib/common.sh"
models="$root/data/ai/models.json"
for file in "$template" "$models"; do
  ! grep -qx "$END" "$file" || die "$file contains the line $END."
done

# body FILE: the script without its first line (the interpreter line).
body() { tail -n +2 "$1"; }

# usage FILE: the script's help as BB_USAGE, which its usage() prints; piped
# from curl, the script has no file of its own for usage() to read. Read with
# read, not $(cat <<...): bash 3.2, macOS's, misparses a here-document inside
# $( ) whose text has an apostrophe or a parenthesis, and must reach the
# check that asks for bash 5 (ADR 0061).
usage() {
  echo "IFS= read -r -d '' BB_USAGE <<'$END' || true"
  sed -n '/^# Usage:/,/^# =====/p' "$1" | sed '$d' | sed 's/^# \{0,1\}//'
  echo "$END"
  printf '%s\n' "BB_USAGE=\${BB_USAGE%\$'\\n'}"
}

# The stamp lines must exist exactly once, or the asset would not install
# the release it names.
stamp() {
  local count
  count=$(grep -cxE 'STAMPED_RELEASE=""|STAMPED_RELEASE_COMMIT=""|STAMPED_IMAGE_DIGEST=""|STAMPED_CHART_DIGEST=""|STAMPED_REPOSITORY=""' "$1")
  [ "$count" -eq 5 ] || { echo "bundle-deploy: $1 has $count stamp lines, expected 5." >&2; exit 1; }
  sed -e "s|^STAMPED_RELEASE=\"\"\$|STAMPED_RELEASE=\"$release\"|" \
    -e "s|^STAMPED_RELEASE_COMMIT=\"\"\$|STAMPED_RELEASE_COMMIT=\"$commit\"|" \
    -e "s|^STAMPED_IMAGE_DIGEST=\"\"\$|STAMPED_IMAGE_DIGEST=\"$digest\"|" \
    -e "s|^STAMPED_CHART_DIGEST=\"\"\$|STAMPED_CHART_DIGEST=\"$chart\"|" \
    -e "s|^STAMPED_REPOSITORY=\"\"\$|STAMPED_REPOSITORY=\"$repository\"|" "$1"
}

{
  echo '#!/usr/bin/env bash'
  echo "# Breaking B $release deploy.sh, bundled by scripts/build/bundle-deploy.sh:"
  echo "# scripts/lib/common.sh, the compiled template and data/ai/models.json"
  echo "# inline, then deploy/scripts/deploy.sh. Source: the $release tag."
  echo 'set -euo pipefail'
  body "$library"
  echo 'BB_BUNDLE_DIR=$(mktemp -d)'
  # Removed on any exit, with deploy.sh's own directory, by the library's one EXIT trap.
  echo 'bb_at_exit "$BB_BUNDLE_DIR"'
  echo "cat >\"\$BB_BUNDLE_DIR/main.json\" <<'$END'"
  cat "$template"
  echo "$END"
  echo "cat >\"\$BB_BUNDLE_DIR/models.json\" <<'$END'"
  cat "$models"
  echo "$END"
  echo 'export BB_TEMPLATE_FILE=$BB_BUNDLE_DIR/main.json BB_MODELS_FILE=$BB_BUNDLE_DIR/models.json'
  usage "$root/deploy/scripts/deploy.sh"
  stamp "$root/deploy/scripts/deploy.sh" | tail -n +2
} >"$out/deploy.sh"

{
  echo '#!/usr/bin/env bash'
  echo "# Breaking B $release teardown.sh, bundled by scripts/build/bundle-deploy.sh:"
  echo "# scripts/lib/common.sh inline, then deploy/scripts/teardown.sh."
  echo 'set -euo pipefail'
  body "$library"
  usage "$root/deploy/scripts/teardown.sh"
  body "$root/deploy/scripts/teardown.sh"
} >"$out/teardown.sh"

{
  echo '#!/usr/bin/env bash'
  echo "# Breaking B $release db-connect.sh, bundled by scripts/build/bundle-deploy.sh:"
  echo "# scripts/lib/common.sh inline, then deploy/scripts/db-connect.sh."
  echo 'set -euo pipefail'
  body "$library"
  usage "$root/deploy/scripts/db-connect.sh"
  body "$root/deploy/scripts/db-connect.sh"
} >"$out/db-connect.sh"

chmod +x "$out/deploy.sh" "$out/teardown.sh" "$out/db-connect.sh"
bash -n "$out/deploy.sh" && bash -n "$out/teardown.sh" && bash -n "$out/db-connect.sh"
echo "bundle-deploy: $out/deploy.sh, $out/teardown.sh and $out/db-connect.sh for $release"
