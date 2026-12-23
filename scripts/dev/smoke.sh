#!/bin/sh
# =====================================================================
# Smoke and rate-limit client for a running Breaking B (K8S-03, SCL-11).
#
# Usage:
#   smoke.sh check URL
#       Waits until URL answers ready, finishes first-run setup when it
#       is not done (CPT content: none), then checks the OpenAPI
#       document, the dataset list, a synthetic pricing request and a
#       request of the wrong shape.
#   smoke.sh rate-limit IDENTITY REQUESTS ACCEPTED WAIT URL...
#       Sends REQUESTS requests as IDENTITY, spread in turn over the
#       URLs, eight at a time, each on a new connection. Passes when
#       exactly ACCEPTED are answered and the rest refused with 429, and
#       every URL answered. WAIT is "fresh" to start in the first five
#       seconds of a minute, "now", or a minute HH:MM (UTC) the run must
#       fall in, to continue an earlier run's window. Prints "minute
#       HH:MM" before and after; exits 3 when the run is not within one
#       minute (or not within HH:MM), which leaves the result open: the
#       limit's window is the minute.
#   smoke.sh build URL COMMIT
#       Checks the build metadata GET /api/about reports (LIC-07):
#       COMMIT is a full commit SHA for an image built from an exported
#       snapshot of it, or "local" for any other build.
#
# The synthetic configuration (docs/deployment/helm.md#host-test) loads
# no data, so pricing answers 422 still_loading with every amount
# null: the request still passes sign-in, the rate limit, the engine and
# the problem-details contract (API-03, RES-04). Runs under POSIX sh with
# curl 7.75 or later, in the pinned curl image or on a workstation.
# Development sign-in only: the identity and role headers it sends have
# no effect anywhere else (IAM-07).
# Exit 0 on a pass, 1 on a failure, 2 on a usage error, 3 when open.
# =====================================================================
# "check && check || fail" means fail when either check fails.
# shellcheck disable=SC2015
set -eu

usage() { sed -n '/^# Usage:/,/^# The synthetic/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//' >&2; exit 2; }
fail() { printf 'smoke: FAILED: %s\n' "$*" >&2; exit 1; }
ok() { printf 'smoke: ok: %s\n' "$*"; }

work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

# status METHOD URL [BODY] [HEADER]: prints the HTTP status; the body is in $work/body.
status() {
  if [ "$#" -ge 4 ]; then
    curl -sS --connect-timeout 10 -o "$work/body" -w '%{http_code}' -X "$1" -H 'Content-Type: application/json' -H "$4" --data "$3" "$2"
  elif [ "$#" -eq 3 ]; then
    curl -sS --connect-timeout 10 -o "$work/body" -w '%{http_code}' -X "$1" -H 'Content-Type: application/json' --data "$3" "$2"
  else
    curl -sS --connect-timeout 10 -o "$work/body" -w '%{http_code}' -X "$1" "$2"
  fi
}
has() { grep -q -- "$1" "$work/body"; }

check() {
  base="${1%/}"
  i=0
  until curl -fsS --connect-timeout 10 -o /dev/null "$base/health/ready" 2>/dev/null; do
    i=$((i + 1))
    [ "$i" -lt 150 ] || fail "$base did not answer ready within 300 seconds"
    sleep 2
  done
  ok "ready"

  [ "$(status GET "$base/openapi/v1.json")" = 200 ] && has '"openapi"' || fail "OpenAPI document"
  ok "OpenAPI document"

  admin='X-Development-Roles: Admin,User'
  [ "$(curl -sS --connect-timeout 10 -o "$work/body" -w '%{http_code}' -H "$admin" "$base/api/v1/admin/setup")" = 200 ] || fail "setup state"
  if has '"complete":false'; then
    [ "$(status POST "$base/api/v1/admin/setup" '{"cptMode":"none"}' "$admin")" = 200 ] && has '"complete":true' || fail "first-run setup"
    ok "first-run setup finished"
  else
    ok "first-run setup already finished"
  fi

  [ "$(status GET "$base/api/v1/datasets")" = 200 ] && has '"items"' || fail "dataset list"
  ok "dataset list"

  # A HCPCS Level II code (a cane) in a made-up ZIP code, built here so no file holds one.
  zip="$(printf '%05d' 10)"
  line="{\"lines\":[{\"id\":\"1\",\"code\":\"E0100\",\"dateOfService\":\"2026-05-01\",\"location\":{\"zip\":\"$zip\"}}]}"
  # With nothing listed yet every file is still to come; releases up to 0.1.0 say there is no data for the date.
  [ "$(status POST "$base/api/v1/price" "$line")" = 422 ] \
    && has '"type":"/problems/estimate-unavailable"' \
    && { has '"reason":"still_loading"' || has '"reason":"no_data_for_date"'; } \
    && has '"amounts":{"feeSchedule":null,"allowed":null,"medicarePayment":null,"patientResponsibility":null}' \
    || fail "synthetic pricing request"
  ok "synthetic pricing request: 422 without data"

  [ "$(status POST "$base/api/v1/price" '{"lines":[{"id":1}]}')" = 400 ] && has '"status":400' || fail "request of the wrong shape"
  ok "request of the wrong shape: 400"
}

build() {
  base="${1%/}" expected="$2"
  [ "$(curl -sS --connect-timeout 10 -o "$work/body" -w '%{http_code}' -H 'X-Development-Identity: smoke' "$base/api/about")" = 200 ] \
    || fail "GET /api/about"
  if [ "$expected" = local ]; then
    has '"commit":null' && has '"localBuild":true' || fail "a local build must not name a commit"
    ok "build metadata: local build"
  else
    has "\"commit\":\"$expected\"" && has '"localBuild":false' || fail "the snapshot build must name commit $expected"
    ok "build metadata: commit $expected"
  fi
}

rate_limit() {
  [ "$#" -ge 5 ] || usage
  identity="$1" requests="$2" accepted="$3" wait="$4"
  shift 4
  case "$wait" in fresh | now | [0-2][0-9]:[0-5][0-9]) ;; *) usage ;; esac
  if [ "$wait" = fresh ]; then
    second="$(date -u +%S)"
    second="${second#0}"
    [ "$second" -le 5 ] || sleep $((61 - second))
  fi

  : >"$work/config"
  i=0
  while [ "$i" -lt "$requests" ]; do
    n=$((i % $# + 1))
    eval "base=\${$n}"
    printf 'url = "%s/api/v1/glossary?term=allowed&n=%s"\noutput = "/dev/null"\n' "${base%/}" "$i" >>"$work/config"
    i=$((i + 1))
  done

  before="$(date -u +%H:%M)"
  echo "minute $before"
  case "$wait" in
    *:*) [ "$before" = "$wait" ] || { echo "smoke: OPEN: the window of $wait has passed" >&2; exit 3; } ;;
  esac
  curl -sS --connect-timeout 10 --parallel --parallel-max 8 -H "X-Development-Identity: $identity" -H 'Connection: close' \
    -w '%{http_code} %{url}\n' -K "$work/config" >"$work/codes" || true
  after="$(date -u +%H:%M)"
  echo "minute $after"

  got="$(grep -c '^200 ' "$work/codes" || true)"
  refused="$(grep -c '^429 ' "$work/codes" || true)"
  other=$((requests - got - refused))
  echo "rate-limit: $requests sent, $got accepted, $refused refused, $other other; limit left $accepted"
  for base in "$@"; do
    answered="$(grep -cF " ${base%/}/api/" "$work/codes" || true)"
    echo "  ${base%/}: $answered answered"
    [ "$answered" -gt 0 ] || fail "${base%/} did not answer"
  done
  [ "$before" = "$after" ] || { echo "smoke: OPEN: the minute changed during the run" >&2; exit 3; }
  [ "$other" -eq 0 ] || fail "$other requests got neither 200 nor 429"
  [ "$got" -eq "$accepted" ] || fail "accepted $got, expected exactly $accepted"
  ok "rate limit held in aggregate"
}

[ "$#" -ge 1 ] || usage
command="$1"
shift
case "$command" in
  check) [ "$#" -eq 1 ] || usage; check "$1" ;;
  build) [ "$#" -eq 2 ] || usage; case "$2" in local) ;; *) printf '%s' "$2" | grep -Eqx '[0-9a-f]{40}' || usage ;; esac; build "$1" "$2" ;;
  rate-limit) rate_limit "$@" ;;
  *) usage ;;
esac
