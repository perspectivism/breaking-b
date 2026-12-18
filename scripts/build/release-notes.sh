#!/usr/bin/env bash
# =====================================================================
# Adds the image's digest to a release's notes (SEC-13), which deploy.sh
# asks for when it installs a release other than its own (--image-digest).
# Reads the notes on standard input and writes them on standard output with
# one "Container image" section at the end, replacing one already there.
#
# Usage: scripts/build/release-notes.sh IMAGE DIGEST <notes.md >new.md
#   IMAGE   the image's name, such as ghcr.io/owner/name
#   DIGEST  its digest, as sha256: and 64 hex digits
# Exit 2 on a usage error.
# =====================================================================
set -euo pipefail

[[ $# -eq 2 && -n $1 && $2 =~ ^sha256:[0-9a-f]{64}$ ]] || {
  sed -n '/^# Usage:/,/^# Exit/p' "$0" | sed 's/^# \{0,1\}//' >&2
  exit 2
}
readonly MARK='<!-- container-image -->'
# Command substitution drops the blank lines the section left behind it.
notes=$(tr -d '\r' | sed "/^$MARK\$/,\$d")
# shellcheck disable=SC2016 # the backquotes are Markdown
printf '%s\n\n%s\n### Container image\n\nFor `deploy.sh --image-digest`:\n\n```\n%s\n```\n\nImage: `%s@%s`\n' "$notes" "$MARK" "$2" "$1" "$2"
