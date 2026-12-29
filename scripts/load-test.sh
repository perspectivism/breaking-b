#!/usr/bin/env bash
# =====================================================================
# The SCL-10 load test on one machine (docs/specification/testing.md#load-tests).
#
# Usage: scripts/dev/with-test-db.sh scripts/load-test.sh [--seed N]
#
# In one command with the disposable database (TST-09): publishes the API
# and the worker in Release, migrates, finishes first-run setup (CPT
# content: none), loads the public CMS data with "ingest check" (the
# downloads take a while), starts one API process with development
# sign-in, and runs tests/load/reference.js with k6 (25 users, 2 minutes
# of warm-up, 10 measured). When measuring starts it submits the
# 10,000-line CSV from tests/load/make-csv.mjs with no worker running,
# then starts one worker and times the job from queued to complete
# (the server's own times). Passes when k6's thresholds hold (server time
# at the 95th percentile: one line under 200 ms, search under 300 ms)
# and the job finishes within 5 minutes of queuing. After k6 it runs the
# same file again with a worker held to one CPU, for throughput per
# processor (SCL-06); that run is recorded, not judged.
#
# Writes .tmp/load-test-result.json: commit, seed, machine, the bundle and
# releases priced with, k6's measured figures and both jobs' times. A run on one
# machine is a result for that machine only (SCL-06).
# =====================================================================
set -euo pipefail
cd "$(dirname "$0")/.."

seed=20261211
while [ "$#" -gt 0 ]; do
  case "$1" in
    --seed) seed="$2"; shift 2 ;;
    *) sed -n '/^# Usage:/,/^# In one/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//' >&2; exit 2 ;;
  esac
done
: "${TEST_DATABASE_CONNECTION_STRING:?run under scripts/dev/with-test-db.sh}"
for tool in curl dotnet jq k6 node psql; do command -v "$tool" >/dev/null || { echo "load-test: $tool not found." >&2; exit 1; }; done

work="$(mktemp -d "${TMPDIR:-/tmp}/bb-load.XXXXXX")"
pids=()
# shellcheck disable=SC2329  # run by the EXIT trap below
cleanup() {
  local pid
  for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
  for pid in "${pids[@]}"; do wait "$pid" 2>/dev/null || true; done
  rm -rf -- "${work:?}"
}
trap cleanup EXIT
# shellcheck source=scripts/lib/common.sh
source scripts/lib/common.sh
log() {
  if [ -t 1 ]; then
    printf '%s%s%s %s%s%s\n' "$BB_LABEL" "$(date -u +%H:%M:%S)" "$BB_OFF" "$BB_BOLD" "$*" "$BB_OFF"
  else
    printf '%s load-test: %s\n' "$(date -u +%H:%M:%S)" "$*"
  fi
}

log "publishing in Release"
dotnet publish src/BreakingB.Api -c Release -o "$work/api" -v q -nologo >/dev/null
dotnet publish src/BreakingB.Worker -c Release -o "$work/worker" -v q -nologo >/dev/null

export ConnectionStrings__Database="$TEST_DATABASE_CONNECTION_STRING"
export Archive__Directory="$work/archive"
mkdir -p "$Archive__Directory"
dotnet "$work/worker/BreakingB.Worker.dll" migrate >"$work/migrate.log" 2>&1

# On a port the system gives it, which its log names.
ASPNETCORE_ENVIRONMENT=Development Authentication__Mode=Development ASPNETCORE_URLS="http://127.0.0.1:0" \
  dotnet "$work/api/BreakingB.Api.dll" >"$work/api.log" 2>&1 &
pids+=("$!")
base=""
for _ in $(seq 120); do
  base="$(sed -n 's/.*Now listening on: \(http:[^"]*\)".*/\1/p' "$work/api.log" | head -1)"
  [ -n "$base" ] && break
  kill -0 "$!" 2>/dev/null || break
  sleep 0.5
done
[ -n "$base" ] || { echo "load-test: the API did not start:" >&2; tail -n 20 "$work/api.log" >&2; exit 1; }
scripts/dev/smoke.sh check "$base" >"$work/smoke.log" 2>&1 || { cat "$work/smoke.log" >&2; exit 1; }

log "loading public CMS data (ingest check)"
started=$(date +%s)
dotnet "$work/worker/BreakingB.Worker.dll" ingest check >"$work/ingest.log" 2>&1 || { tail -40 "$work/ingest.log" >&2; exit 1; }
load_seconds=$(($(date +%s) - started))
log "data loaded in $load_seconds s"

# The API reloads its data when a release is published; wait until it prices with the newest bundle.
newest="$(psql -X -A -t -q -c 'SELECT max(id) FROM release.bundle')"
for _ in $(seq 60); do
  curl -fsS "$base/api/v1/datasets" >"$work/datasets.json"
  [ "$(jq -r .bundleId "$work/datasets.json")" = "$newest" ] && break
  sleep 2
done
[ "$(jq -r .bundleId "$work/datasets.json")" = "$newest" ] || { echo "load-test: the API did not reach bundle $newest." >&2; exit 1; }

# Every committed request must price, or the run would measure refusals.
log "checking that every committed request prices"
# Each request signs in as its own person, so the per-person rate limit does not refuse the burst.
bad=0
n=0
while IFS= read -r body; do
  n=$((n + 1))
  code="$(curl -sS -o "$work/answer.json" -w '%{http_code}' -H 'Content-Type: application/json' \
    -H "X-Development-Identity: 00000000-0000-4000-9000-$(printf '%012d' "$n")" --data "$body" "$base/api/v1/price")"
  if [ "$code" != 200 ]; then
    bad=$((bad + 1))
    echo "  $code $(jq -c '[.lines[] | .code, ((.modifiers // []) | join("+")), .location.state] | join(" ")' <<<"$body"): $(jq -r '.detail // .title // empty' "$work/answer.json")" >&2
  fi
done < <(jq -c '(.oneLine[] | {lines: [.]}), (.tenLine[] | {lines: .})' tests/load/requests.json)
[ "$bad" -eq 0 ] || { echo "load-test: $bad committed requests do not price; fix tests/load/requests.json." >&2; exit 1; }

node tests/load/make-csv.mjs "$work/job.csv" 10000 "$seed"

log "k6: 2 minutes of warm-up, then 10 measured"
(cd tests/load && BASE_URL="$base" SEED="$seed" SUMMARY_FILE="$work/k6.json" k6 run --quiet reference.js) >"$work/k6.log" 2>&1 &
k6_pid=$!
pids+=("$k6_pid")
sleep 130

owner='X-Development-Identity: 00000000-0000-4000-8000-00000000f00d'
# submit KEY: queue the CSV as a job and print its ID.
submit() {
  curl -fsS -X POST "$base/api/v1/jobs?priceAll=true" -H 'Content-Type: text/csv' -H "$owner" \
    -H "Idempotency-Key: $1" --data-binary "@$work/job.csv" | jq -r .id
}
# finish JOB: wait for it to end; leaves its last state in $work/job.json.
finish() {
  for _ in $(seq 1200); do
    curl -fsS -H "$owner" "$base/api/v1/jobs/$1" >"$work/job.json"
    case "$(jq -r .state "$work/job.json")" in complete | failed | rejected) return ;; esac
    sleep 1
  done
}
# seconds FROM TO: whole seconds between two of the job's times.
seconds() {
  jq -r --arg from "$1" --arg to "$2" 'def t: sub("\\.[0-9]+"; "") | sub("\\+00:00$"; "Z") | fromdateiso8601;
    if .[$from] and .[$to] then (.[$to] | t) - (.[$from] | t) else null end' "$work/job.json"
}

log "submitting the 10,000-line job, no worker running"
job="$(submit "load-$seed")"
DOTNET_gcServer=1 dotnet "$work/worker/BreakingB.Worker.dll" jobs run >"$work/worker.log" 2>&1 &
worker_pid=$!
pids+=("$worker_pid")
finish "$job"
job_state="$(jq -r .state "$work/job.json")"
job_seconds="$(seconds queuedAt finishedAt)"
log "job $job_state after $job_seconds s from queued"

k6_rc=0
wait "$k6_pid" || k6_rc=$?
cat "$work/k6.log"

# Throughput for one processor (SCL-06), after k6 so nothing else is running: the same file again, with a worker
# held to one CPU. PostgreSQL is not held, so this is the worker's share, not a whole deployment's. Not judged.
kill "$worker_pid" 2>/dev/null || true
wait "$worker_pid" 2>/dev/null || true
log "the same job with the worker held to one CPU"
job="$(submit "load-$seed-one-cpu")"
DOTNET_gcServer=0 taskset -c 0 dotnet "$work/worker/BreakingB.Worker.dll" jobs run >"$work/worker-one-cpu.log" 2>&1 &
pids+=("$!")
finish "$job"
one_cpu_state="$(jq -r .state "$work/job.json")"
one_cpu_seconds="$(seconds startedAt finishedAt)"
log "job $one_cpu_state after $one_cpu_seconds s running"

mkdir -p .tmp
jq -n --arg commit "$(git rev-parse HEAD)" --arg dirty "$(git status --porcelain --untracked-files=no | wc -l)" \
  --argjson seed "$seed" --arg cpu "$(grep -m1 'model name' /proc/cpuinfo | cut -d: -f2- | sed 's/^ //')" \
  --argjson cpus "$(nproc)" --arg memory "$(free -g | awk '/^Mem:/ {print $2 " GiB"}')" \
  --argjson load "$load_seconds" --slurpfile datasets "$work/datasets.json" --slurpfile k6 "$work/k6.json" \
  --arg state "$job_state" --argjson jobSeconds "${job_seconds:-null}" --argjson k6rc "$k6_rc" \
  --arg oneCpuState "$one_cpu_state" --argjson oneCpuSeconds "${one_cpu_seconds:-null}" \
  '{commit: $commit, uncommittedFiles: ($dirty | tonumber), seed: $seed,
    machine: {cpu: $cpu, cpus: $cpus, memory: $memory, note: "one machine: API, worker, PostgreSQL and k6 together"},
    dataLoadSeconds: $load, bundle: $datasets[0].bundleId, releases: [$datasets[0].items[] | {dataset, releases: [.releases[].name]}],
    measured: ($k6[0].metrics | with_entries(select(.key | test("phase:measured") or . == "unexpected_answers")) | map_values(.values)),
    job: {lines: 10000, state: $state, secondsFromQueued: $jobSeconds},
    oneCpuJob: {lines: 10000, state: $oneCpuState, secondsRunning: $oneCpuSeconds,
      linesPerSecond: (if $oneCpuSeconds and $oneCpuSeconds > 0 then (10000 / $oneCpuSeconds | floor) else null end)},
    pass: ($k6rc == 0 and $state == "complete" and ($jobSeconds // 99999) <= 300)}' >.tmp/load-test-result.json
jq '{pass, job, oneCpuJob, dataLoadSeconds}' .tmp/load-test-result.json
[ "$(jq -r .pass .tmp/load-test-result.json)" = true ]
