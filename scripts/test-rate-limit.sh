#!/usr/bin/env bash
# =====================================================================
# One identity's rate limit holds in aggregate across application
# processes, during scale-out and burst traffic (SCL-11, API-03, TST-09).
#
# Usage: scripts/dev/with-test-db.sh scripts/test-rate-limit.sh
#
# In one command with the disposable database: migrates it, starts two
# API processes (built by "dotnet build") with a limit of 30 requests a
# minute per person, and checks each with scripts/dev/smoke.sh. Then,
# within one minute: 15 requests over the two processes (all accepted),
# a third process started (scale-out), and 40 requests over all three,
# of which exactly 15 must be accepted and the rest refused with 429.
# Tolerance: none within one window, since every process adds to one
# counter row in PostgreSQL. The window is the clock minute, so a run
# that crosses a minute boundary is repeated, at most three times.
# =====================================================================
set -euo pipefail
cd "$(dirname "$0")/.."

: "${TEST_DATABASE_CONNECTION_STRING:?run under scripts/dev/with-test-db.sh}"
api=src/BreakingB.Api/bin/Debug/net10.0/BreakingB.Api.dll
worker=src/BreakingB.Worker/bin/Debug/net10.0/BreakingB.Worker.dll
for dll in "$api" "$worker"; do
  [ -f "$dll" ] || { echo "test-rate-limit: $dll is missing; run dotnet build first." >&2; exit 1; }
done

limit=30
work="$(mktemp -d "${TMPDIR:-/tmp}/bb-ratelimit.XXXXXX")"
pids=()
# shellcheck disable=SC2329  # run by the EXIT trap below
cleanup() {
  local pid
  for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
  for pid in "${pids[@]}"; do wait "$pid" 2>/dev/null || true; done
  rm -rf -- "${work:?}"
}
trap cleanup EXIT

export ConnectionStrings__Database="$TEST_DATABASE_CONNECTION_STRING"
dotnet "$worker" migrate >"$work/migrate.log" 2>&1 || { echo "test-rate-limit: migrate failed:" >&2; sed 's/^/  | /' "$work/migrate.log" >&2; exit 1; }

# start N: one API process on a loopback port the system gives it, so none is taken already.
urls=()
start() {
  ASPNETCORE_ENVIRONMENT=Development Authentication__Mode=Development ASPNETCORE_URLS="http://127.0.0.1:0" \
    RateLimits__PersonPerMinute="$limit" dotnet "$api" >"$work/api-$1.log" 2>&1 &
  pids+=("$!")
}
# ready N: waits for process N; its URL, which its log names, goes to urls[N].
ready() {
  local url
  for _ in $(seq 120); do
    url="$(sed -n 's/.*Now listening on: \(http:[^"]*\)".*/\1/p' "$work/api-$1.log" | head -1)"
    if [ -n "$url" ] && curl -fsS -o /dev/null "$url/health/ready" 2>/dev/null; then
      urls[$1]="$url"
      return 0
    fi
    kill -0 "${pids[$1 - 1]}" 2>/dev/null || break
    sleep 0.5
  done
  echo "test-rate-limit: process $1 did not start:" >&2
  tail -n 20 "$work/api-$1.log" >&2
  return 1
}

start 1
start 2
for n in 1 2; do
  ready "$n"
  if ! scripts/dev/smoke.sh check "${urls[$n]}" >"$work/smoke-$n.log" 2>&1; then
    echo "test-rate-limit: smoke check failed on ${urls[$n]}:" >&2
    cat "$work/smoke-$n.log" >&2
    exit 1
  fi
done
echo "ok - smoke check on two processes"

half=$((limit / 2))
for attempt in 1 2 3; do
  identity="$(cat /proc/sys/kernel/random/uuid)"
  rc=0
  # Empty until phase 2 runs, so an attempt that stops after phase 1 can be read and repeated.
  : >"$work/phase2.log"
  scripts/dev/smoke.sh rate-limit "$identity" "$half" "$half" fresh "${urls[1]}" "${urls[2]}" >"$work/phase1.log" 2>&1 || rc=$?
  if [ "$rc" -eq 0 ]; then
    start 3
    ready 3
    # Still phase 1's minute, or the result is open (exit 3) and the attempt repeats.
    window="$(sed -n 's/^minute //p' "$work/phase1.log" | head -1)"
    scripts/dev/smoke.sh rate-limit "$identity" $((limit + 10)) $((limit - half)) "$window" "${urls[@]:1:3}" >"$work/phase2.log" 2>&1 || rc=$?
  fi
  first="$(sed -n 's/^minute //p' "$work/phase1.log" | head -1)"
  last="$(sed -n 's/^minute //p' "$work/phase2.log" | tail -1)"
  if [ "$rc" -eq 0 ] && [ "$first" = "$last" ]; then
    cat "$work/phase1.log" "$work/phase2.log"
    echo "ok - limit of $limit held across processes during scale-out (attempt $attempt)"
    exit 0
  fi
  if [ "$rc" -ne 3 ] && [ "$rc" -ne 0 ]; then
    cat "$work/phase1.log" "$work/phase2.log" >&2
    echo "not ok - rate limit across processes" >&2
    exit 1
  fi
  echo "# attempt $attempt crossed a minute boundary; repeating, with the third process started again"
  if [ "${#pids[@]}" -eq 3 ]; then
    kill "${pids[2]}" 2>/dev/null || true
    wait "${pids[2]}" 2>/dev/null || true
    pids=("${pids[@]:0:2}")
    unset 'urls[3]'
  fi
done
echo "not ok - every attempt crossed a minute boundary" >&2
exit 1
