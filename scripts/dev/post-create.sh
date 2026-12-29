#!/usr/bin/env bash
# =====================================================================
# Dev container postCreateCommand.
#
# 1. Activates the repository's git hooks and verifies git uses them.
# 2. Marks the hooks and scripts executable.
# 3. Verifies that no host or database credentials reached the
#    container (checks names and paths only; never reads or prints a
#    value).
# 4. Verifies each tool and prints its version, and renders a test
#    Mermaid diagram.
# The guard tests are not run here: they are slow and needed only when the
# guards or their tools change (docs/development.md).
# Any failure stops here with a message; the container still opens.
# =====================================================================
set -euo pipefail

repo_root="$(git rev-parse --show-toplevel)"
cd -- "$repo_root"

# shellcheck source=scripts/lib/common.sh
source scripts/lib/common.sh
step() { bb_step "$1" 2>&1; }
fail() { printf '%spost-create: FAILED:%s %s\n' "$BB_BAD" "$BB_OFF" "$1" >&2; exit 1; }
warn() { printf '%spost-create: WARNING:%s %s\n' "$BB_CAUTION" "$BB_OFF" "$1" >&2; }

# ---------------------------------------------------------------------
step "Git hooks"
git config --local core.hooksPath .githooks
hooks_dir="$(cd -- "$(git rev-parse --git-path hooks)" && pwd -P)"
[ "$hooks_dir" = "$(cd -- .githooks && pwd -P)" ] || fail "git uses hooks from $hooks_dir, not .githooks."
echo "git hooks: .githooks"

# ---------------------------------------------------------------------
step "Executable bits"
chmod +x .githooks/* scripts/dev/*.sh scripts/guards/*.sh
echo "hooks and scripts marked executable"

# ---------------------------------------------------------------------
step "No host or database credentials"
problems=0
# VS Code can copy the host's known_hosts (server public keys, not a
# credential) into ~/.ssh. Succeeds only if ~/.ssh is a real directory
# that is empty or holds just a regular known_hosts file, and neither is
# a mount: a mounted host directory could gain a private key later. A
# check that cannot run counts as a failure.
ssh_dir_allowed() {
  local dir extra
  dir="$(cd -- "$HOME" && pwd -P)/.ssh" || return 1
  [ -d "$dir" ] && [ ! -L "$dir" ] || return 1
  # Field 5 of mountinfo is the mount point.
  awk -v d="$dir" '$5 == d || $5 == d "/known_hosts" { found = 1 } END { exit (found || NR == 0) ? 1 : 0 }' \
    /proc/self/mountinfo || return 1
  # find does not follow symlinks, so a symlinked known_hosts is extra.
  extra="$(find "$dir" -mindepth 1 -maxdepth 1 ! \( -name known_hosts -type f \) -print -quit)" || return 1
  [ -z "$extra" ]
}
if [ -e "$HOME/.ssh" ] || [ -L "$HOME/.ssh" ]; then
  if ! ssh_dir_allowed; then
    echo "present: $HOME/.ssh (allowed only if empty or holding just a regular known_hosts file, with no symlink or mount)"
    problems=1
  fi
fi
for path in "$HOME/.azure" "$HOME/.kube" "$HOME/.docker/config.json" \
            "$HOME/.config/gh" "$HOME/.git-credentials" "$HOME/.netrc" "$HOME/.pgpass" \
            /var/run/docker.sock /run/docker.sock /run/secrets; do
  if [ -e "$path" ]; then
    echo "present: $path"
    problems=1
  fi
done
# Variable names only; values are never printed.
while IFS= read -r name; do
  echo "set: $name"
  problems=1
done < <(compgen -e | sort -u | grep -E \
  '^(PGPASSWORD|PGPASSFILE|DATABASE_URL|ConnectionStrings__.*|AZURE_CLIENT_SECRET|AZURE_CLIENT_CERTIFICATE_PATH|ARM_CLIENT_SECRET|GITHUB_TOKEN|GH_TOKEN|GH_ENTERPRISE_TOKEN|KUBECONFIG|DOCKER_HOST|ANTHROPIC_API_KEY)$' || true)
[ "$problems" -eq 0 ] || fail "host or database credentials are mounted or set in the container (listed above). Remove them from the container configuration; see ADR 0002."
echo "none found"
# The Dev Containers extension can copy the host's .gitconfig and add
# credential helpers to the global or system git configuration when VS
# Code attaches. devcontainer.json keeps both out for this project:
# containerEnv makes git ignore global and system configuration, so only
# the repository's own configuration applies (ADR 0002).
if [ "${GIT_CONFIG_GLOBAL:-}" != /dev/null ] || [ "${GIT_CONFIG_NOSYSTEM:-}" != 1 ]; then
  fail "git would read global or system configuration (GIT_CONFIG_GLOBAL and GIT_CONFIG_NOSYSTEM are not set as in devcontainer.json)."
fi
if [ -n "$(git config --show-origin --get-regexp '^credential\.' 2>/dev/null)" ]; then
  fail "a git credential helper is configured; the container must have none."
fi
echo "git: repository configuration only, no credential helper"
# The container is the only wall around Bash commands (ADR 0003). Listing
# works without a password if any sudo rule does.
if command -v sudo >/dev/null 2>&1 && sudo -n -l >/dev/null 2>&1; then
  fail "passwordless sudo works; the container must have none. Rebuild the container; see ADR 0003."
fi
echo "sudo: not available without a password"

# ---------------------------------------------------------------------
step "Tools"
missing=0
version() {
  local name="$1"
  shift
  if ! command -v "$1" >/dev/null 2>&1; then
    printf '%-12s MISSING\n' "$name"
    missing=1
    return 0
  fi
  local out
  out="$("$@" 2>&1 | grep -m1 -E '[0-9]+\.[0-9]+' || true)"
  printf '%-12s %s\n' "$name" "${out:-(no version output)}"
}
version dotnet     dotnet --version
version node       node --version
version npm        npm --version
# The Azure CLI writes its configuration on first run. A disposable
# directory keeps ~/.azure absent, so the credential check above passes
# when this script runs again in the same container.
az_config="$(mktemp -d)"
AZURE_CONFIG_DIR="$az_config" version az az version --query '"azure-cli"' -o tsv
rm -rf -- "${az_config:?}"
version bicep      bicep --version
version azd        azd version
version kubectl    kubectl version --client
version helm       helm version --short
version gh         gh --version
version jq         jq --version
version yq         yq --version
version gitleaks   gitleaks version
version shellcheck shellcheck --version
version lychee     lychee --version
version mmdc       mmdc --version
version mawk       mawk -W version
version gawk       gawk --version
version busybox    busybox
version bwrap      bwrap --version
version socat      socat -V
version postgres   postgres --version
version psql       psql --version
version pgvector   sed -n "s/^default_version = '\(.*\)'/pgvector \1/p" /usr/share/postgresql/*/extension/vector.control
version k6         k6 version
version claude     claude --version
[ "$missing" -eq 0 ] || fail "tools are missing (listed above)."

# ---------------------------------------------------------------------
step "Mermaid rendering"
mermaid_check="$(mktemp -d)"
printf 'flowchart LR\n  A --> B\n' >"$mermaid_check/check.mmd"
if ! mmdc -q -i "$mermaid_check/check.mmd" -o "$mermaid_check/check.svg" || [ ! -s "$mermaid_check/check.svg" ]; then
  rm -rf -- "${mermaid_check:?}"
  fail "mermaid-cli could not render a test diagram."
fi
rm -rf -- "${mermaid_check:?}"
echo "mmdc rendered a test diagram"

printf '\n%spost-create: done.%s\n' "$BB_GOOD" "$BB_OFF"
