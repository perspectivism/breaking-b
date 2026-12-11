#!/usr/bin/env bash
# Tests deploy/compose/credentials.sh (Spec 2 LOC-03): first start,
# restart, a missing credentials volume beside an existing database, and
# a reset. Runs as an ordinary user, so ownership is not changed here;
# the host test runs the real stack.
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
SCRIPT=$ROOT/deploy/compose/credentials.sh
WORK=$(mktemp -d)
trap 'rm -r -- "$WORK"' EXIT
failures=0

fail() {
  printf 'FAIL: %s\n' "$1" >&2
  failures=$((failures + 1))
}

fresh() {
  rm -rf -- "${WORK:?}/data" "${WORK:?}/secrets" "${WORK:?}/archive"
  mkdir -p "$WORK/data" "$WORK/archive"
  for v in api bootstrap ingest reader worker; do mkdir -p "$WORK/secrets/$v"; done
}

run() { "$SCRIPT" "$WORK/data" "$WORK/secrets" "1654:$WORK/archive" >"$WORK/out" 2>"$WORK/err"; }

# First start: every password generated, 43 characters, never printed.
fresh
if run; then
  for v in api bootstrap ingest reader worker; do
    [[ $(wc -c <"$WORK/secrets/$v/password") == 43 ]] || fail "first start: $v is not 43 characters"
    if grep -qF -- "$(cat "$WORK/secrets/$v/password")" "$WORK/out" "$WORK/err"; then fail "first start: $v printed"; fi
  done
  [[ $(stat -c %a "$WORK/secrets/bootstrap/password") == 440 ]] || fail "first start: bootstrap mode"
  [[ $(stat -c %a "$WORK/secrets/api/password") == 400 ]] || fail "first start: api mode"
  [[ $(stat -c %a "$WORK/archive") == 700 ]] || fail "first start: archive mode"
  [[ $(sort -u "$WORK"/secrets/*/password | wc -l) == 5 ]] || fail "first start: passwords repeat"
else
  fail "first start exited $?"
fi

# Restart, with the database now created: nothing changes.
mkdir -p "$WORK/data/18/docker" && printf '18\n' >"$WORK/data/18/docker/PG_VERSION"
before=$(cat "$WORK"/secrets/*/password)
if run; then
  [[ $(cat "$WORK"/secrets/*/password) == "$before" ]] || fail "restart: a password changed"
  if grep -q Generated "$WORK/out"; then fail "restart: generated again"; fi
else
  fail "restart exited $?"
fi

# Reset of one unit: only its password is new.
api=$(cat "$WORK/secrets/api/password")
worker=$(cat "$WORK/secrets/worker/password")
rm "$WORK/secrets/api/password"
if run; then
  [[ $(cat "$WORK/secrets/api/password") != "$api" ]] || fail "reset: api kept its password"
  [[ $(cat "$WORK/secrets/worker/password") == "$worker" ]] || fail "reset: worker changed"
else
  fail "reset exited $?"
fi

# A missing credentials volume beside an existing database stops the start.
rm "$WORK/secrets/bootstrap/password"
if run; then
  fail "missing volume: started"
else
  grep -q "credentials volume is missing" "$WORK/err" || fail "missing volume: no recovery instructions"
  [[ ! -e $WORK/secrets/bootstrap/password ]] || fail "missing volume: generated a bootstrap password"
fi

# A volume named without its user stops the start.
fresh
if "$SCRIPT" "$WORK/data" "$WORK/secrets" "$WORK/archive" >/dev/null 2>&1; then fail "no uid: started"; fi

# A credential directory that is not mounted stops the start.
fresh
rmdir "$WORK/secrets/reader"
if run; then fail "unmounted: started"; fi

if ((failures)); then
  printf '%d compose credential test(s) failed.\n' "$failures" >&2
  exit 1
fi
printf 'Compose credential tests passed.\n'
