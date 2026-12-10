#!/usr/bin/env bash
# =====================================================================
# Run a command against a disposable PostgreSQL with pgvector.
#
# Usage: scripts/dev/with-test-db.sh <command> [args...]
#
# Starts a fresh PostgreSQL in a temporary directory, listening only on
# 127.0.0.1 on a free port with Unix sockets disabled, with trust
# authentication on that loopback (no credential exists), creates the
# database and CREATE EXTENSION vector, runs the command, and removes
# the instance and its files afterwards, also when the command fails or
# is interrupted. Exits with the command's status.
#
# The command gets these environment variables:
#   - PGHOST, PGPORT, PGUSER, PGDATABASE: for psql and other libpq tools
#   - TEST_DATABASE_URL: postgresql://postgres@127.0.0.1:<port>/breakingb_test
#   - TEST_DATABASE_CONNECTION_STRING: the same in Npgsql (.NET) form
#
# Why in the same command: the Claude Code Bash sandbox gives each
# command its own network namespace, so a database started by one
# command, or the host Compose database, is unreachable from the next.
# For automated tests only; browser use goes through host Compose.
# Needs initdb, pg_ctl and psql on PATH (installed in the dev container).
# =====================================================================
set -euo pipefail

usage() { sed -n '/^# Usage:/,/^# Why in/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//' >&2; exit 2; }
[ "$#" -ge 1 ] || usage

for tool in initdb pg_ctl psql; do
  command -v "$tool" >/dev/null 2>&1 || { echo "with-test-db: $tool not found on PATH." >&2; exit 1; }
done

db_name="breakingb_test"
db_user="postgres"
work="$(mktemp -d "${TMPDIR:-/tmp}/bb-testdb.XXXXXX")"
data="$work/data"
log="$work/server.log"
started=0

# shellcheck disable=SC2329  # run by the EXIT trap below
cleanup() {
  if [ "$started" -eq 1 ]; then
    pg_ctl -D "$data" -m immediate -w stop >/dev/null 2>&1 || true
  fi
  rm -rf -- "${work:?}"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

show_log() { [ -f "$log" ] && sed 's/^/  | /' "$log" >&2; return 0; }

if ! initdb -D "$data" -U "$db_user" --auth=trust --encoding=UTF8 --locale=C.UTF-8 \
     --no-instructions >"$work/initdb.log" 2>&1; then
  echo "with-test-db: initdb failed:" >&2
  sed 's/^/  | /' "$work/initdb.log" >&2
  exit 1
fi

# Loopback only, no Unix sockets, and durability settings a throwaway
# instance does not need.
cat >>"$data/postgresql.conf" <<'EOF'

# with-test-db.sh: disposable test instance
listen_addresses = '127.0.0.1'
unix_socket_directories = ''
fsync = off
synchronous_commit = off
full_page_writes = off
# make check runs every test suite at once, each with its own connection
# pools; the default of 100 connections is not always enough.
max_connections = 300
EOF

# A free port: pick a random high port and let the server's own bind be
# the test; another process may take a port between a probe and the
# bind, so a failed start is retried on a new port.
port=""
for _ in 1 2 3 4 5 6 7 8 9 10; do
  candidate=$((20000 + RANDOM % 40000))
  : >"$log"
  if pg_ctl -D "$data" -l "$log" -w -t 60 -o "-p $candidate" start >/dev/null 2>&1; then
    port="$candidate"
    started=1
    break
  fi
  if ! grep -q 'could not bind' "$log"; then
    echo "with-test-db: PostgreSQL did not start:" >&2
    show_log
    exit 1
  fi
done
if [ -z "$port" ]; then
  echo "with-test-db: no free port found after 10 tries." >&2
  show_log
  exit 1
fi

export PGHOST=127.0.0.1 PGPORT="$port" PGUSER="$db_user"
if ! psql -X -q -v ON_ERROR_STOP=1 -d postgres -c "CREATE DATABASE $db_name" >/dev/null \
   || ! psql -X -q -v ON_ERROR_STOP=1 -d "$db_name" -c "CREATE EXTENSION vector" >/dev/null; then
  echo "with-test-db: could not create the database or the vector extension." >&2
  show_log
  exit 1
fi

export PGDATABASE="$db_name"
export TEST_DATABASE_URL="postgresql://$db_user@127.0.0.1:$port/$db_name"
export TEST_DATABASE_CONNECTION_STRING="Host=127.0.0.1;Port=$port;Username=$db_user;Database=$db_name"

status=0
"$@" || status=$?
exit "$status"
