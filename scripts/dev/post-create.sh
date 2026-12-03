#!/usr/bin/env bash
# =====================================================================
# Dev container postCreateCommand.
#
# 1. Activates the repository's git hooks and verifies git uses them.
# 2. Marks the hooks and scripts executable.
# 3. Verifies that no host or database credentials reached the
#    container (checks names and paths only; never reads or prints a
#    value).
# 4. Verifies each tool and prints its version.
# 5. Runs the guard tests.
# Any failure stops here with a message; the container still opens.
# =====================================================================
set -euo pipefail

repo_root="$(git rev-parse --show-toplevel)"
cd -- "$repo_root"

step() { printf '\n== %s\n' "$1"; }
fail() { printf 'post-create: FAILED: %s\n' "$1" >&2; exit 1; }
warn() { printf 'post-create: WARNING: %s\n' "$1" >&2; }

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
for path in "$HOME/.azure" "$HOME/.ssh" "$HOME/.kube" "$HOME/.docker/config.json" \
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
# The Dev Containers extension can copy the host's .gitconfig and forward
# agents when VS Code attaches; those are user settings on the host
# (docs/open-items.md, Manual steps), checked by Spec 2 A0.
if [ -e "$HOME/.gitconfig" ]; then
  warn "$HOME/.gitconfig exists: the host Git configuration was copied in. Set dev.containers.copyGitConfig to false in your VS Code user settings."
fi
if [ -n "${SSH_AUTH_SOCK:-}" ]; then
  warn "an SSH agent is forwarded (SSH_AUTH_SOCK is set)."
fi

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
version az         az version --query '"azure-cli"' -o tsv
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
step "Guard tests"
scripts/guards/test-guards.sh

printf '\npost-create: done.\n'
