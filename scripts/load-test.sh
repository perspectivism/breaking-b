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
# and the job finishes within 5 minutes of queuing.
#
# Then it measures scaling (SCL-06), recorded and not judged: eight such
# files with 1, 2 and 4 warm workers, and one-line prices a second
# (tests/load/throughput.js) from one and from two API processes.
#
# Every API and worker process is held to one processor; the first worker
# shares the API process's. The chart's pods only request processor time and
# have no such limit. PostgreSQL and k6 are not held. Needs four processor
# cores.
#
# Writes .tmp/load-test-result.json: commit, seed, the bundle and releases
# priced with, and the figures; nothing about the machine. A run on one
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
for tool in curl dotnet jq k6 lscpu node psql taskset; do command -v "$tool" >/dev/null || { echo "load-test: $tool not found." >&2; exit 1; }; done

# One processor of each core, so no two held processes share a core; k6 gets the cores left over.
mapfile -t cpus < <(lscpu -p=CPU,CORE | grep -v '^#' | sort -t, -k2,2n -k1,1n | awk -F, '!seen[$2]++ { print $1 }')
[ "${#cpus[@]}" -ge 4 ] || { echo "load-test: needs four processor cores." >&2; exit 1; }
spare="$(lscpu -p=CPU,CORE | grep -v '^#' | sort -t, -k2,2n -k1,1n | awk -F, '!seen[$2]++ { n++ } n > 4 { print $1 }' | paste -sd, -)"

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

# start_api LOG CPU: one API process on that CPU, on a port the system gives it, which its log names; sets $base.
start_api() {
  ASPNETCORE_ENVIRONMENT=Development Authentication__Mode=Development ASPNETCORE_URLS="http://127.0.0.1:0" \
    taskset -c "$2" dotnet "$work/api/BreakingB.Api.dll" >"$work/$1" 2>&1 &
  pids+=("$!")
  base=""
  for _ in $(seq 240); do
    base="$(sed -n 's/.*Now listening on: \(http:[^"]*\)".*/\1/p' "$work/$1" | head -1)"
    [ -n "$base" ] && return
    kill -0 "$!" 2>/dev/null || break
    sleep 0.5
  done
  echo "load-test: the API did not start:" >&2
  tail -n 20 "$work/$1" >&2
  exit 1
}
start_api api.log "${cpus[0]}"
scripts/dev/smoke.sh check "$base" >"$work/smoke.log" 2>&1 || { cat "$work/smoke.log" >&2; exit 1; }

log "loading public CMS data (ingest check)"
started=$(date +%s)
dotnet "$work/worker/BreakingB.Worker.dll" ingest check >"$work/ingest.log" 2>&1 || { tail -40 "$work/ingest.log" >&2; exit 1; }
load_seconds=$(($(date +%s) - started))
log "data loaded in $load_seconds s"

# The API reloads its data when a release is published; wait until it prices with the newest bundle.
newest="$(psql -X -A -t -q -c 'SELECT max(id) FROM release.bundle')"
# reach URL: waits until the API at URL prices with the newest bundle.
reach() {
  for _ in $(seq 150); do
    curl -fsS "$1/api/v1/datasets" >"$work/datasets.json" 2>/dev/null || true
    [ "$(jq -r .bundleId "$work/datasets.json")" = "$newest" ] && return
    sleep 2
  done
  echo "load-test: the API did not reach bundle $newest." >&2
  exit 1
}
reach "$base"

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
# start_worker CPU: one worker on that CPU.
start_worker() {
  taskset -c "$1" dotnet "$work/worker/BreakingB.Worker.dll" jobs run >>"$work/worker.log" 2>&1 &
  workers+=("$!")
  pids+=("$!")
}
# stop_workers: ends those running.
stop_workers() {
  local pid
  for pid in "${workers[@]}"; do kill "$pid" 2>/dev/null || true; done
  for pid in "${workers[@]}"; do wait "$pid" 2>/dev/null || true; done
  workers=()
}
workers=()
start_worker "${cpus[1]}"
finish "$job"
job_state="$(jq -r .state "$work/job.json")"
job_seconds="$(seconds queuedAt finishedAt)"
log "job $job_state after $job_seconds s from queued"

k6_rc=0
wait "$k6_pid" || k6_rc=$?
cat "$work/k6.log"

# Scaling (SCL-06), after k6 so nothing else is running. One worker prices a file, so more workers finish the same
# eight files sooner only if they don't wait for each other. Each worker first prices files that are not counted, so
# starting up is not measured; the workers then pause while the eight are queued, and all go on at once.
# queue_files NAME COUNT: queues COUNT files, each as another person, since one may queue only ten an hour.
queue_files() {
  local file
  ids=()
  for file in $(seq "$2"); do
    people=$((people + 1))
    owner="X-Development-Identity: 00000000-0000-4000-b000-$(printf '%012d' "$people")"
    ids+=("$(submit "load-$seed-$1-$file")")
  done
}
# finish_files: waits for the files just queued and fails unless each was priced.
finish_files() {
  local left
  for _ in $(seq 1200); do
    left="$(psql -X -A -t -q -c "SELECT count(*) FILTER (WHERE state IN ('queued', 'running')), count(*) FILTER (WHERE state = 'complete') FROM job.job WHERE id = ANY ('{$(IFS=,; echo "${ids[*]}")}'::uuid[])")"
    [ "${left%%|*}" = 0 ] && break
    sleep 0.5
  done
  [ "$left" = "0|${#ids[@]}" ] || { echo "load-test: not every file was priced (unfinished|complete: $left)." >&2; exit 1; }
}
stop_workers
people=0
jobs_json="[]"
# Each round runs three times, in turn, and the median counts: one run alone can be off by what else the machine did.
for round in 1 2 3; do for count in 1 2 4; do
  log "round $round: eight 10,000-line files with $count worker(s)"
  for cpu in "${cpus[@]:0:count}"; do start_worker "$cpu"; done
  queue_files "$round-$count-warm" $((count * 3))
  finish_files
  kill -STOP "${workers[@]}"
  queue_files "$round-$count" 8
  kill -CONT "${workers[@]}"
  finish_files
  stop_workers
  took="$(psql -X -A -t -q -c "SELECT round(extract(epoch FROM max(finished_at) - min(started_at)), 1) FROM job.job WHERE id = ANY ('{$(IFS=,; echo "${ids[*]}")}'::uuid[])")"
  log "finished in $took s"
  jobs_json="$(jq -c --argjson workers "$count" --argjson seconds "$took" \
    '. + [{workers: $workers, seconds: $seconds}]' <<<"$jobs_json")"
done; done
jobs_json="$(jq -c 'group_by(.workers) | map((map(.seconds) | sort) as $all
  | {workers: .[0].workers, files: 8, lines: 80000, seconds: $all[1], linesPerSecond: (80000 / $all[1] | floor), runs: $all})' <<<"$jobs_json")"

first="$base"
log "starting a second API process"
start_api api-two.log "${cpus[1]}"
reach "$base"
for round in 1 2 3; do for bases in "$first" "$first,$base"; do
  processes="$(tr ',' '\n' <<<"$bases" | wc -l)"
  log "round $round: one-line prices a second from $processes API process(es)"
  (cd tests/load && BASE_URLS="$bases" SUMMARY_FILE="$work/throughput-$processes-$round.json" \
    ${spare:+taskset -c "$spare"} k6 run --quiet throughput.js) >"$work/throughput.log" 2>&1 || { tail -n 20 "$work/throughput.log" >&2; exit 1; }
done; done

mkdir -p .tmp
jq -n --arg commit "$(git rev-parse HEAD)" --arg dirty "$(git status --porcelain --untracked-files=no | wc -l)" \
  --argjson seed "$seed" \
  --argjson load "$load_seconds" --slurpfile datasets "$work/datasets.json" --slurpfile k6 "$work/k6.json" \
  --arg state "$job_state" --argjson jobSeconds "${job_seconds:-null}" --argjson k6rc "$k6_rc" \
  --argjson workers "$jobs_json" --argjson prices "$(jq -s -c 'map(if type == "array" then .[] else . end) | group_by(.processes)
    | map((map(.pricesPerSecond) | sort) as $all | {processes: .[0].processes, pricesPerSecond: $all[1], unexpected: (map(.unexpected) | add), runs: $all})' "$work"/throughput-?-?.json)" \
  '{commit: $commit, uncommittedFiles: ($dirty | tonumber), seed: $seed,
    note: "one machine: API, workers, PostgreSQL and k6 together; each API and worker process held to one processor",
    dataLoadSeconds: $load, bundle: $datasets[0].bundleId, releases: [$datasets[0].items[] | {dataset, releases: [.releases[].name]}],
    measured: ($k6[0].metrics | with_entries(select(.key | test("phase:measured") or . == "unexpected_answers")) | map_values(.values)),
    job: {lines: 10000, state: $state, secondsFromQueued: $jobSeconds},
    workerScaling: $workers, apiScaling: $prices,
    pass: ($k6rc == 0 and $state == "complete" and ($jobSeconds // 99999) <= 300)}' >.tmp/load-test-result.json
jq '{pass, job, workerScaling, apiScaling, dataLoadSeconds}' .tmp/load-test-result.json
[ "$(jq -r .pass .tmp/load-test-result.json)" = true ]
