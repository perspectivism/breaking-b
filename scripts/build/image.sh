#!/usr/bin/env bash
# Builds the Breaking B image from an exported snapshot of one commit
# (Spec 2 LIC-07, K8S-04): the build context is "git archive" of the commit,
# so no untracked, ignored or uncommitted file can be in the image, and the
# image names that commit in its build metadata and its Open Container
# Initiative (OCI) labels. A build from a working tree (docker build . or
# Compose) stays a local build.
#
# Runs on the maintainer's machine or a CI runner: it needs docker and git.
#
# Usage: scripts/build/image.sh --tag NAME:TAG [--commit REV] [--source URL]
#                               [--version VERSION]
#   --tag      the image name and tag to build (required)
#   --commit   the commit to export (default HEAD)
#   --source   the repository's https address; the image links
#              <source>/tree/<commit> (default: no link, the operator sets one)
#   --version  the version label (default: <Version> in Directory.Build.props
#              at that commit)
# Exit 1 when the build fails, 2 on a usage error.
set -euo pipefail

die() { echo "image: $*" >&2; exit 2; }

tag="" rev=HEAD source="" version=""
while [ $# -gt 0 ]; do
  case "$1" in
    --tag) tag="${2:-}"; shift 2 || die "--tag needs a value." ;;
    --commit) rev="${2:-}"; shift 2 || die "--commit needs a value." ;;
    --source) source="${2:-}"; shift 2 || die "--source needs a value." ;;
    --version) version="${2:-}"; shift 2 || die "--version needs a value." ;;
    *) die "unknown argument $1 (see the header of $0)." ;;
  esac
done
[ -n "$tag" ] || die "--tag is required."
[ -z "$source" ] || [[ "$source" =~ ^https://[A-Za-z0-9._~/-]+$ ]] || die "--source takes an https address."
command -v docker >/dev/null 2>&1 || die "docker not found on PATH."

repo="$(git rev-parse --show-toplevel)"
commit="$(git -C "$repo" rev-parse --verify --quiet "$rev^{commit}")" || die "no commit $rev."
if [ -z "$version" ]; then
  version="$(git -C "$repo" show "$commit:Directory.Build.props" | sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' | head -n 1)"
fi
[[ "$version" =~ ^[0-9A-Za-z.+-]+$ ]] || die "no usable version; pass --version."

echo "image: building $tag from an exported snapshot of $commit (version $version)"
git -C "$repo" archive --format=tar "$commit" |
  docker build -f Dockerfile \
    --build-arg "REVISION=$commit" \
    --build-arg "SOURCE=$source" \
    --build-arg "VERSION=$version" \
    --tag "$tag" -
