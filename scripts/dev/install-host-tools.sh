#!/usr/bin/env bash
# =====================================================================
# Install the pinned Kubernetes host tools (kind, kubectl, helm, yq),
# each verified by SHA-256, into ${INSTALL_DIR:-$HOME/.local/bin}.
# No sudo. Used on the maintainer's machine for the kind check (Spec 1
# D5) and the host test (Spec 2), and by CI with the same pins.
#
# Usage: scripts/dev/install-host-tools.sh [tool...]
#        (default: all four; for example "yq helm" installs only those)
#
# Checksums come from each project's official release files:
#   kind     github.com/kubernetes-sigs/kind releases, kind-<os>-<arch>.sha256sum
#   kubectl  dl.k8s.io/release/<version>/bin/<os>/<arch>/kubectl.sha256
#   helm     get.helm.sh/helm-<version>-<os>-<arch>.tar.gz.sha256sum
#   yq       github.com/mikefarah/yq releases, "checksums" (SHA-256 column)
# Update a version and all four of its checksums together.
# =====================================================================
set -euo pipefail

KIND_VERSION="v0.33.0"
KUBECTL_VERSION="v1.37.3"
HELM_VERSION="v4.3.2"
YQ_VERSION="v4.54.3"

case "$(uname -s)-$(uname -m)" in
  Linux-x86_64)              os=linux;  arch=amd64 ;;
  Linux-aarch64|Linux-arm64) os=linux;  arch=arm64 ;;
  Darwin-x86_64)             os=darwin; arch=amd64 ;;
  Darwin-arm64)              os=darwin; arch=arm64 ;;
  *) echo "Unsupported platform: $(uname -s) $(uname -m)" >&2; exit 1 ;;
esac
platform="$os-$arch"

sha_for() {
  case "$1:$platform" in
    kind:linux-amd64)     echo aee6151561422756b764a4ae28e7f44cda5af5a9eead3cc9985112b1de8d8e0d ;;
    kind:linux-arm64)     echo 20022bee6cfcd5086cb7234d218e3454e6090022f2a8f55d1fa7fcf42c3867a2 ;;
    kind:darwin-amd64)    echo 5a99f26f57246dc9319dd294803313197a0f34d33c525b3ea8b655db5916ece0 ;;
    kind:darwin-arm64)    echo 0c8c7dbe5e23594a198b786c4bc13dacc101fa6196b0cb0b23a1ca44e61f4b4f ;;
    kubectl:linux-amd64)  echo 9a1b55af2795b25dd288dbef62387db9b5530087ab918d28c6ad067f2e3cb07c ;;
    kubectl:linux-arm64)  echo da160b41491cc5c5e575d78bb665810fb900f70fad666d834094b24ec56d304f ;;
    kubectl:darwin-amd64) echo 82db1bc2b466e9f46ed36d609d8c10523a425664e6e648a666df252b9502fe9e ;;
    kubectl:darwin-arm64) echo 7ac1234e7731e902e5ab2153e2ed29bbe7abddd7b0be5ffd94afb7df47da8f27 ;;
    helm:linux-amd64)     echo d1c0278d46beab79582d7e50f5b3dc206944ba8e577cde618513fd07daa53983 ;;
    helm:linux-arm64)     echo df31cb61680ef728f82c770e5280dd565617bee6b039d37e85c677288be4bbb0 ;;
    helm:darwin-amd64)    echo 9e0068e9ae18c441d27388190ee7f53ae65eba44bfe910b40bdac44c4b51fa71 ;;
    helm:darwin-arm64)    echo 6f3421de3a8cc2ac578c8cfb33b8edde290dde2871bc1bab12e24f2e5caeaa90 ;;
    yq:linux-amd64)       echo 129534601871538efe0ba4c5e62a34fb1d5f469bcb975c4fddeb467d82974973 ;;
    yq:linux-arm64)       echo 89f69310b61b68d1245065a1241d1fc843f7a36cd6103ffd77ad987613bd1b67 ;;
    yq:darwin-amd64)      echo 96d5105ffd693d6845c54fbd825b2d1bbdb8619e0a2ce6af95e5654e841e0984 ;;
    yq:darwin-arm64)      echo a2aebb93b5bdcb61bb76f630e42a0ef6a3ee10842a6516cd7b9e4080786ec593 ;;
    *) echo "No pinned checksum for $1 on $platform" >&2; return 1 ;;
  esac
}

url_for() {
  case "$1" in
    kind)    echo "https://github.com/kubernetes-sigs/kind/releases/download/${KIND_VERSION}/kind-${os}-${arch}" ;;
    kubectl) echo "https://dl.k8s.io/release/${KUBECTL_VERSION}/bin/${os}/${arch}/kubectl" ;;
    helm)    echo "https://get.helm.sh/helm-${HELM_VERSION}-${os}-${arch}.tar.gz" ;;
    yq)      echo "https://github.com/mikefarah/yq/releases/download/${YQ_VERSION}/yq_${os}_${arch}" ;;
  esac
}

sha256() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d' ' -f1
  else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

dest="${INSTALL_DIR:-$HOME/.local/bin}"
tmp="$(mktemp -d)"
trap 'rm -rf -- "${tmp:?}"' EXIT

tools=("$@")
[ "${#tools[@]}" -eq 0 ] && tools=(kind kubectl helm yq)

mkdir -p "$dest"
for tool in "${tools[@]}"; do
  case "$tool" in kind|kubectl|helm|yq) ;; *) echo "Unknown tool: $tool" >&2; exit 1 ;; esac
  want="$(sha_for "$tool")"
  file="$tmp/$tool.download"
  curl -fsSL -o "$file" "$(url_for "$tool")"
  if [ "$(sha256 "$file")" != "$want" ]; then
    echo "Checksum mismatch for $tool; nothing installed." >&2
    exit 1
  fi
  if [ "$tool" = helm ]; then
    tar -xzf "$file" -C "$tmp" "${os}-${arch}/helm"
    install -m 0755 "$tmp/${os}-${arch}/helm" "$dest/helm"
  else
    install -m 0755 "$file" "$dest/$tool"
  fi
  if [ -t 1 ] && [ -z "${NO_COLOR:-}" ] && [ "${TERM:-dumb}" != dumb ]; then
    printf '\033[1;32mInstalled\033[0m \033[1m%s\033[0m to %s\n' "$tool" "$dest"
  else
    echo "Installed $tool to $dest"
  fi
done

case ":$PATH:" in
  *":$dest:"*) ;;
  *) echo "Add $dest to PATH (for example in ~/.profile), then open a new shell." ;;
esac
