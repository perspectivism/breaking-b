#!/usr/bin/env bash
# =====================================================================
# Install the pinned gitleaks release, verified by SHA-256, into
# ~/.local/bin (or $GITLEAKS_INSTALL_DIR). No sudo.
#
# The pre-commit hook requires this exact version when gitleaks is on
# PATH, and a native binary is what lets commits run inside the Claude
# Code Bash sandbox (the hook's Docker fallback cannot run there).
# Keep GITLEAKS_VERSION in sync with .githooks/pre-commit.
# Checksums are from the release's gitleaks_<version>_checksums.txt.
# =====================================================================
set -euo pipefail

GITLEAKS_VERSION="8.30.1"

case "$(uname -s)-$(uname -m)" in
  Linux-x86_64)               asset=linux_x64;    sha=551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb ;;
  Linux-aarch64|Linux-arm64)  asset=linux_arm64;  sha=e4a487ee7ccd7d3a7f7ec08657610aa3606637dab924210b3aee62570fb4b080 ;;
  Darwin-x86_64)              asset=darwin_x64;   sha=dfe101a4db2255fc85120ac7f3d25e4342c3c20cf749f2c20a18081af1952709 ;;
  Darwin-arm64)               asset=darwin_arm64; sha=b40ab0ae55c505963e365f271a8d3846efbc170aa17f2607f13df610a9aeb6a5 ;;
  *) echo "Unsupported platform: $(uname -s) $(uname -m)" >&2; exit 1 ;;
esac

dest="${GITLEAKS_INSTALL_DIR:-$HOME/.local/bin}"
file="gitleaks_${GITLEAKS_VERSION}_${asset}.tar.gz"
url="https://github.com/gitleaks/gitleaks/releases/download/v${GITLEAKS_VERSION}/${file}"

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

curl -fsSL -o "$tmp/$file" "$url"
if command -v sha256sum >/dev/null 2>&1; then
  actual="$(sha256sum "$tmp/$file" | cut -d' ' -f1)"
else
  actual="$(shasum -a 256 "$tmp/$file" | cut -d' ' -f1)"
fi
if [ "$actual" != "$sha" ]; then
  echo "Checksum mismatch for $file; nothing installed." >&2
  exit 1
fi

tar -xzf "$tmp/$file" -C "$tmp" gitleaks
mkdir -p "$dest"
install -m 0755 "$tmp/gitleaks" "$dest/gitleaks"

echo "Installed gitleaks $("$dest/gitleaks" version) to $dest"
case ":$PATH:" in
  *":$dest:"*) ;;
  *) echo "Add $dest to PATH (for example in ~/.profile), then open a new shell." ;;
esac
