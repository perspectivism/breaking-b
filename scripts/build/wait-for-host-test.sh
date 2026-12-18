#!/usr/bin/env bash
# Waits until CI passed for a commit (Spec 2 CI-10): the release workflow
# publishes nothing for a commit unless every job of ci.yml's run on its push
# to main passed or was skipped, and the "Host test (Compose and kind)" job
# passed, with the path PREVIOUS calls for: once a release exists, the
# upgrade from that very release and the rollback (DB-05), else the first
# release's. A
# release is tagged on the commit that merged its release pull request, and
# CI starts on that push at the same time, so this polls until the run
# finishes, or stops at the first job that fails.
#
# Usage: scripts/build/wait-for-host-test.sh COMMIT MINUTES PREVIOUS
#   MINUTES   how long to wait
#   PREVIOUS  the release before this one (X.Y.Z), or none
#             (scripts/build/previous-release.sh)
# Needs gh with GH_TOKEN and GITHUB_REPOSITORY (set on a runner).
# Exit 0 when CI passed, 1 when a job failed or was cancelled, the host
# test did not pass or did not run the path PREVIOUS calls for, or the run
# did not finish in time; 2 on a usage error.
set -euo pipefail

readonly JOB="Host test (Compose and kind)"
# The host test job's two steps (ci.yml); exactly one of them runs, the
# second named after the release it upgraded from.
readonly FIRST="Host test: first release (K8S-03)"
commit="${1:-}" minutes="${2:-}" previous="${3:-}"
[[ $commit =~ ^[0-9a-f]{40}$ && $minutes =~ ^[0-9]+$ && $previous =~ ^(none|[0-9]+\.[0-9]+\.[0-9]+)$ && -n ${GITHUB_REPOSITORY:-} ]] ||
  { echo "usage: wait-for-host-test.sh COMMIT MINUTES PREVIOUS, with GITHUB_REPOSITORY set" >&2; exit 2; }
required=$FIRST
[ "$previous" = none ] || required="Host test: upgrade from $previous and roll back (K8S-03, DB-05)"
poll="${WAIT_POLL_SECONDS:-60}"
deadline=$((SECONDS + minutes * 60))

# The jobs of the newest ci.yml run on a push of the commit to main, one
# "<status> <conclusion> <name>" line each, then a "step <conclusion> <name>"
# line for each step of the host test job; or nothing when there is no such
# run yet.
state() {
  local run
  run=$(gh api "repos/$GITHUB_REPOSITORY/actions/workflows/ci.yml/runs?head_sha=$commit&event=push&branch=main&per_page=1" \
    --jq '.workflow_runs[0].id // empty')
  [ -n "$run" ] || return 0
  gh api "repos/$GITHUB_REPOSITORY/actions/runs/$run/jobs?per_page=100" --paginate \
    --jq ".jobs[] | \"\(.status) \(.conclusion // \"none\") \(.name)\",
      (select(.name == \"$JOB\") | .steps[]? | \"step \(.conclusion // \"none\") \(.name)\")"
}

# "passed", "failed: <why>" or "waiting: <what>" for the jobs on stdin.
verdict() {
  local status conclusion name host="" pending="" path=""
  while read -r status conclusion name; do
    [ -n "$name" ] || continue
    if [ "$status" = step ]; then
      [ "$name" != "$required" ] || path=$conclusion
      continue
    fi
    if [ "$status" = completed ]; then
      case "$conclusion" in
        success | skipped) ;;
        *) echo "failed: the job \"$name\" ended $conclusion"; return ;;
      esac
    else
      pending="${pending:-$status \"$name\"}"
    fi
    [ "$name" != "$JOB" ] || host="$status $conclusion"
  done
  if [ -n "$pending" ]; then echo "waiting: $pending"
  elif [ "$host" = "completed success" ] && [ "$path" = success ]; then echo passed
  elif [ "$host" = "completed success" ]; then echo "failed: the host test did not pass the step \"$required\""
  # GitHub may list a job that waits on another only once it is queued.
  elif [ -z "$host" ]; then echo "waiting: no \"$JOB\" job listed yet"
  else echo "failed: the job \"$JOB\" ended ${host#completed }"
  fi
}

while :; do
  # A failed API call is retried until the deadline, not taken as a result.
  if jobs=$(state); then
    if [ -n "$jobs" ]; then current=$(verdict <<<"$jobs"); else current="waiting: no CI run yet"; fi
  else
    current="waiting: no answer from GitHub (retrying)"
  fi
  case "$current" in
    passed)
      echo "wait-for-host-test: CI passed for $commit, the host test included"
      exit 0 ;;
    failed:*)
      echo "wait-for-host-test: CI for $commit ${current#failed: }; nothing is published." >&2
      exit 1 ;;
  esac
  if [ "$SECONDS" -ge "$deadline" ]; then
    echo "wait-for-host-test: CI did not pass for $commit within $minutes minutes (${current#waiting: }). Rerun publishing with workflow_dispatch once it passes." >&2
    exit 1
  fi
  echo "wait-for-host-test: ${current#waiting: } for $commit; checking again in ${poll}s"
  sleep "$poll"
done
