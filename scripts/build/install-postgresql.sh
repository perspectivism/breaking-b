#!/usr/bin/env bash
# Installs the PostgreSQL and pgvector that with-test-db.sh needs on a CI
# runner (Ubuntu 24.04), with the versions and signing key pinned in
# .devcontainer/Dockerfile. Needs sudo; not for your own machine.
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.."

pin() {
  local value
  value="$(sed -n "s/^ARG $1=//p" .devcontainer/Dockerfile)"
  [ -n "$value" ] || { echo "no $1 in .devcontainer/Dockerfile" >&2; exit 1; }
  printf '%s' "$value"
}
major="$(pin PG_MAJOR)"
pgvector="$(pin PGVECTOR_VERSION)"
fingerprint="$(pin PGDG_FINGERPRINT)"

key="$(mktemp)"
curl -fsSL -o "$key" https://www.postgresql.org/media/keys/ACCC4CF8.asc
actual="$(gpg --show-keys --with-colons "$key" | awk -F: '$1 == "fpr" { print $10; exit }')"
[ "$actual" = "$fingerprint" ] || { echo "unexpected PostgreSQL signing key" >&2; exit 1; }

sudo install -D -m 644 "$key" /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc
echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt noble-pgdg main" |
  sudo tee /etc/apt/sources.list.d/pgdg.list >/dev/null
sudo mkdir -p /etc/postgresql-common
echo "create_main_cluster = false" | sudo tee /etc/postgresql-common/createcluster.conf >/dev/null
sudo apt-get update -q
sudo apt-get install -qy --no-install-recommends \
  "postgresql-${major}" "postgresql-client-${major}" "postgresql-${major}-pgvector=${pgvector}-*"
echo "/usr/lib/postgresql/${major}/bin" >>"${GITHUB_PATH:-/dev/null}"
