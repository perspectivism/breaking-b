#!/usr/bin/env bash
# Installs the browser the web app's browser tests drive on a CI runner
# (Ubuntu 24.04, x86-64): Chrome for Testing's chrome-headless-shell at
# /opt/chrome-headless-shell, with the version and SHA-256 digest pinned in
# .devcontainer/Dockerfile and the same libraries. Needs sudo; not for your
# own machine.
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.."

version="$(sed -n 's/^ARG CHROME_HEADLESS_SHELL_VERSION=//p' .devcontainer/Dockerfile)"
digest="$(sed -n 's/^ *amd64) cs_plat=linux64; *cs_sha=\([0-9a-f]\{64\}\) ;; \\$/\1/p' .devcontainer/Dockerfile)"
[ -n "$version" ] && [ -n "$digest" ] || { echo "no browser pin in .devcontainer/Dockerfile" >&2; exit 1; }

sudo apt-get update -q
sudo apt-get install -qy --no-install-recommends \
  fonts-liberation libasound2t64 libatk-bridge2.0-0t64 libatk1.0-0t64 libatspi2.0-0t64 \
  libdbus-1-3 libgbm1 libnspr4 libnss3 libx11-6 libxcb1 libxcomposite1 libxdamage1 \
  libxext6 libxfixes3 libxkbcommon0 libxrandr2

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
curl -fsSL -o "$tmp/shell.zip" \
  "https://storage.googleapis.com/chrome-for-testing-public/${version}/linux64/chrome-headless-shell-linux64.zip"
echo "${digest}  $tmp/shell.zip" | sha256sum -c -
unzip -q "$tmp/shell.zip" -d "$tmp"
sudo rm -rf /opt/chrome-headless-shell
sudo mv "$tmp/chrome-headless-shell-linux64" /opt/chrome-headless-shell
sudo chmod -R a+rX /opt/chrome-headless-shell
