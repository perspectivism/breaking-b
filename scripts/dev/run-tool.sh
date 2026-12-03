#!/usr/bin/env bash
# =====================================================================
# Host tool runner: run a documentation or lint tool the host may lack.
#
# Uses the native binary when it is on PATH; otherwise runs the tool
# from its container image, pinned by digest, with the repository
# mounted read-only, no network, no added privileges and the caller's
# user ID. Arguments are passed through unchanged, so give paths
# relative to the repository root.
#
# Usage: scripts/dev/run-tool.sh <tool> [args...]
#   - lychee: link checker (offline checks only: there is no network)
#   - mmdc: mermaid-cli, renders Mermaid diagrams (write output under
#     /tmp, the only writable path in the container)
#   - shellcheck: shell script linter
#
# It runs on the maintainer's machine, outside the Claude Code Bash
# sandbox (it needs Docker), so Claude Code asks before each run. Inside
# the dev container the tools are installed natively and no image runs.
# With RUN_TOOL_IMAGE=1 the pinned image runs even when a native binary
# exists; CI sets it so the runner's own tool versions are never used.
# =====================================================================
set -euo pipefail

SHELLCHECK_IMAGE="docker.io/koalaman/shellcheck:v0.11.0@sha256:61862eba1fcf09a484ebcc6feea46f1782532571a34ed51fedf90dd25f925a8d"
LYCHEE_IMAGE="docker.io/lycheeverse/lychee:0.24.2@sha256:e2d19e57cf6ab037026f20b8e449a1f30d9d7f81eef4194763aab2eab20bd28d"
MERMAID_IMAGE="docker.io/minlag/mermaid-cli:12.0.1@sha256:18938e53497376d524e04b1fc0bf7b6d61a491ce9ff7032bb2855d57155acb10"

usage() { sed -n '/^# Usage:/,/^#   - shellcheck/p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
[ "$#" -ge 1 ] || usage
tool="$1"
shift

case "$tool" in
  shellcheck) image="$SHELLCHECK_IMAGE" ;;
  lychee)     image="$LYCHEE_IMAGE" ;;
  mmdc)       image="$MERMAID_IMAGE" ;;
  *) usage ;;
esac

repo_root="$(git rev-parse --show-toplevel)"
cd -- "$repo_root"

if [ "${RUN_TOOL_IMAGE:-0}" != 1 ] && command -v "$tool" >/dev/null 2>&1; then
  exec "$tool" "$@"
fi

if ! command -v docker >/dev/null 2>&1; then
  echo "$tool is not installed and Docker is not available." >&2
  exit 1
fi

echo "run-tool: $tool from ${image%%@*} (pinned digest)" >&2
exec docker run --rm --network none \
  --read-only --tmpfs /tmp \
  --cap-drop ALL --security-opt no-new-privileges \
  --user "$(id -u):$(id -g)" -e HOME=/tmp \
  -v "$repo_root:/work:ro" -w /work \
  "$image" "$@"
