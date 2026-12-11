#!/usr/bin/env bash
# =====================================================================
# Local database credentials for the Compose stack (Spec 2 LOC-03).
#
# Runs once before PostgreSQL starts, as root in a throwaway container:
#   credentials.sh DATA_DIR SECRETS_DIR [UID:DIR...]
# DATA_DIR is the database volume (read-only here); SECRETS_DIR holds
# one mounted volume per credential: bootstrap (PostgreSQL's superuser,
# read by postgres and migrate), and api, worker, ingest and reader
# (each unit's own login, read by that unit and by migrate, which sets
# it). Compose mounts each volume only into the services that use it.
# Each UID:DIR, a volume another service writes (the archive, the
# Foundry sign-in, Grafana's and Prometheus's data), is given to the user
# that service runs as, since Docker creates new volumes owned by root.
#
# A missing password is generated; an existing one is kept, so a
# restart changes nothing. Deleting a unit's volume resets its password
# on the next start. A database without its bootstrap password stops
# the start: that password lives inside the database too.
#
# Passwords are never printed, logged or passed as arguments.
# =====================================================================
set -euo pipefail

readonly POSTGRES_UID=999 # the official postgres image's user and group
readonly APP_UID=1654      # the .NET image's $APP_UID
readonly UNITS=(api ingest reader worker)

data=${1:?usage: credentials.sh DATA_DIR SECRETS_DIR}
secrets=${2:?usage: credentials.sh DATA_DIR SECRETS_DIR}
shift 2

# The PostgreSQL 18 image keeps its cluster in 18/docker under its volume.
if [[ -f $data/18/docker/PG_VERSION && ! -s $secrets/bootstrap/password ]]; then
  cat >&2 <<'MSG'
Error: the database volume exists, but its credentials volume is missing.
The database's superuser password lives in both, so a new one cannot be made.
To recover, either:
  - restore the breaking-b_secrets-bootstrap volume from your backup, or
  - start over, losing loaded data and jobs (public data loads again on start):
      docker compose down --volumes && docker compose up
See docs/deployment/docker-compose.md#local-credentials.
MSG
  exit 1
fi

# make DIR OWNER MODE: a new random password in DIR/password unless one
# exists, then the owner and mode it must have.
make() {
  local dir=$1 owner=$2 mode=$3 tmp
  [[ -d $dir ]] || {
    printf 'Error: %s is not mounted.\n' "$dir" >&2
    exit 1
  }
  if [[ ! -s $dir/password ]]; then
    tmp=$(mktemp "$dir/.password.XXXXXX")
    chmod 600 "$tmp"
    # 32 random bytes as 43 URL-safe characters: nothing for a shell or
    # a connection string to misread.
    head -c 32 /dev/urandom | base64 | tr '+/' '-_' | tr -d '=\n' >"$tmp"
    mv "$tmp" "$dir/password"
    printf 'Generated %s.\n' "$(basename "$dir")"
  fi
  if [[ $(id -u) == 0 ]]; then
    chown "$owner" "$dir/password"
  fi
  chmod "$mode" "$dir/password"
}

make "$secrets/bootstrap" "$POSTGRES_UID:$POSTGRES_UID" 440
for unit in "${UNITS[@]}"; do
  make "$secrets/$unit" "$APP_UID:$APP_UID" 400
done
for pair in "$@"; do
  [[ $pair =~ ^([0-9]+):(/.+)$ ]] || {
    printf 'Error: %s is not UID:DIR.\n' "$pair" >&2
    exit 1
  }
  if [[ $(id -u) == 0 ]]; then
    chown "${BASH_REMATCH[1]}:${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}"
  fi
  chmod 700 "${BASH_REMATCH[2]}"
done
printf 'Credentials ready.\n'
