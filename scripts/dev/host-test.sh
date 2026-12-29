#!/usr/bin/env bash
# =====================================================================
# Breaking B host test (Spec 2 K8S-03). Runs on the host, where Docker
# is, and in CI; never in the dev container.
#
# Usage:
#   scripts/dev/host-test.sh [--commit REV] [--previous VERSION]
#     --commit REV        the candidate (default HEAD); uncommitted
#                         changes are never tested
#     --previous VERSION  a published release (for example 1.0.0) to
#                         install first, then upgrade to the candidate
#                         and roll back (DB-05); without it, the first
#                         release's path: install only
#
# From a temporary git worktree of the candidate, with the synthetic
# configuration (docs/deployment/helm.md#host-test):
#   1. Renders everything it will apply, from the same files and values:
#      the effective Compose configuration (never printed; it must
#      publish no ports), the kind configuration, the test manifests, and
#      the packaged chart for install and for upgrade; then runs
#      scripts/guards/check-host-config.sh on them.
#   2. Compose: builds the image from the worktree, tagged with the
#      candidate commit, starts the stack under its own project name with
#      throwaway volumes and no published ports, and runs
#      scripts/dev/smoke.sh as a container on the project's network; the
#      worktree build must report a local build (LIC-07).
#   3. Image: rebuilds the image from an exported snapshot of the
#      candidate (scripts/build/image.sh) and checks its build metadata
#      and Open Container Initiative (OCI) labels (LIC-07, K8S-04).
#   4. kind: a cluster named after the candidate and the run, with a temporary
#      kubeconfig passed explicitly to kind, helm and kubectl; a test
#      namespace enforcing Restricted Pod Security (hook pods included);
#      a disposable PostgreSQL; helm install of the packaged chart, whose
#      hook runs the migrations; the smoke test; the About check that the
#      snapshot image names the candidate commit; the rate-limit test
#      across pods while the api scales from two to three (SCL-11).
#      With --previous: the previous release first, then upgrade, smoke,
#      rollback with the migrated database kept, smoke.
# Before step 1 it lists the host-run files changed since the commit of
# the last run (all of them the first time) and, in a terminal, asks
# whether you reviewed them. Names carry the commit and a random suffix,
# so two runs never share a cluster, project or image.
# A failed step first prints its containers or pods, events and last log
# lines. Afterwards, also after a failure or an interrupt, it removes the
# cluster, the kubeconfig, the Compose project with its volumes, the
# test images and the worktree: only those this run created. A cleanup
# that fails fails the run. Your running stack, its volumes and your
# Kubernetes configuration are never touched.
#
# Writes .tmp/host-test-result.json: candidate commit, tool versions,
# timings and pass or fail per step; no credentials. What the steps print,
# a failed step's diagnosis included, is also in .tmp/host-test.log until
# the next run.
# Needs docker (with Compose 2.24 or later), kind, kubectl, helm, jq,
# yq and git (scripts/dev/install-host-tools.sh pins kind, kubectl, helm
# and yq). Exit 0 when every step passed, 1 otherwise, 2 on usage.
# =====================================================================
set -euo pipefail

usage() { sed -n '/^# Usage:/,/^# From a temporary/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//' >&2; exit 2; }
# shellcheck source=scripts/lib/common.sh
source "$(dirname "${BASH_SOURCE[0]}")/../lib/common.sh"
# A heading in color only on a terminal; the log and pipes get plain text.
say() { if [[ -t 1 ]]; then bb_step "$*" 2>&1; else printf '\n== %s\n' "$*"; fi; }
note() { if [[ -t 1 ]]; then printf '\n  %s%s%s\n' "$1" "$2" "$BB_OFF"; else printf '%s\n' "$2"; fi; }
die() { printf '%shost-test:%s %s\n' "$BB_BAD" "$BB_OFF" "$*" >&2; exit 1; }

rev=HEAD
previous=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    --commit) [ "$#" -ge 2 ] || usage; rev="$2"; shift 2 ;;
    --previous) [ "$#" -ge 2 ] || usage; previous="$2"; shift 2 ;;
    -h | --help) usage ;;
    *) usage ;;
  esac
done
[[ -z "$previous" || "$previous" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "--previous takes a version such as 1.0.0."

for tool in docker kind kubectl helm jq yq git; do
  command -v "$tool" >/dev/null 2>&1 || die "$tool not found on PATH (scripts/dev/install-host-tools.sh)."
done
docker compose version >/dev/null 2>&1 || die "Docker Compose v2 not found."
[ -f /.dockerenv ] && [ -z "${CI:-}" ] && die "this looks like a container; run it on the host."

repo="$(git rev-parse --show-toplevel)"
commit="$(git -C "$repo" rev-parse --verify "$rev^{commit}")" || die "no commit $rev."
short="${commit:0:12}"
[ -z "$(git -C "$repo" status --porcelain --untracked-files=no)" ] \
  || note "$BB_CAUTION" "host-test: note: uncommitted changes are not tested; the candidate is $short."

# The host-run files: what runs on the host, outside every container
# (K8S-03, AGENTS.md).
host_paths=(.devcontainer Dockerfile Dockerfile.dockerignore compose.yaml deploy/compose scripts/build/image.sh scripts/dev scripts/guards/check-host-config.sh scripts/lib/common.sh)
last="$(jq -r '.commit // empty' "$repo/.tmp/host-test-result.json" 2>/dev/null || true)"
if [ -n "$last" ] && git -C "$repo" cat-file -e "$last^{commit}" 2>/dev/null; then
  say "Host-run files changed since the last run (${last:0:12})"
  printf 'Full diff:\n  %s\n\n' "git diff ${last:0:12} $short -- ${host_paths[*]}"
  git -C "$repo" diff --stat "$last" "$commit" -- "${host_paths[@]}"
else
  say "First run: every host-run file"
  git -C "$repo" ls-tree -r --name-only "$commit" -- "${host_paths[@]}"
fi
if [ -t 0 ] && [ -z "${CI:-}" ]; then
  printf '\n%s%s%s\n%s' "$BB_BOLD" "Have you reviewed these?" "$BB_OFF" "Type ${BB_KEY}y$BB_OFF for yes, or press ${BB_KEY}[Enter]$BB_OFF for no: " >&2
  read -r answer
  [ "$answer" = y ] || [ "$answer" = yes ] || die "not reviewed; nothing was run."
fi

run_id="$short-$(od -An -N3 -tx1 /dev/urandom | tr -d ' \n')"
tag="host-test-$run_id"
project="breaking-b-host-test-$run_id"
cluster="bb-host-test-$run_id"
namespace=breaking-b-test
release=breaking-b
# The repository that publishes the releases: in CI the one running it, so
# a fork tests against its own previous release.
repository="${GITHUB_REPOSITORY:-perspectivism/breaking-b}"
oci_chart="oci://ghcr.io/${repository%%/*}/charts/breaking-b"
oci_chart="${oci_chart,,}"

work="$(mktemp -d "${TMPDIR:-/tmp}/bb-host-test.XXXXXX")"
chmod 700 "$work"
tree="$work/tree"
kubeconfig="$work/kubeconfig"
# Every Kubernetes tool gets the temporary kubeconfig, explicitly and through
# the environment, so none falls back to ~/.kube/config.
export KUBECONFIG="$kubeconfig"
export HOST_TEST_TAG="$tag"
compose_files=(-f "$tree/compose.yaml" -f "$tree/scripts/dev/host-test/compose.host-test.yaml")
started_at="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
mkdir -p "$repo/.tmp"
log="$repo/.tmp/host-test.log"
printf 'host-test of %s, started %s\n' "$commit" "$started_at" >"$log"
steps_file="$work/steps.jsonl"
: >"$steps_file"
failed=0
previous_values=(-f "$work/values-previous.yaml" -f "$tree/scripts/dev/host-test/values.yaml"
  --set "image.repository=ghcr.io/${repository,,}" --set "image.tag=$previous" --set image.pullPolicy=IfNotPresent)

# Steps run in subshells, so what a run has created is marked with files:
# cleanup removes only what is marked.
acquire() { : >"$work/acquired-$1"; }
acquired() { [ -f "$work/acquired-$1" ]; }

k() { kubectl --kubeconfig "$kubeconfig" -n "$namespace" "$@"; }
h() { helm --kubeconfig "$kubeconfig" -n "$namespace" "$@"; }
# The worktree has no .env, so AI is off; variables that would add files or
# profiles from your shell are dropped.
dc() { env -u COMPOSE_FILE -u COMPOSE_PROFILES -u COMPOSE_PROJECT_NAME docker compose -p "$project" --project-directory "$tree" "${compose_files[@]}" "$@"; }

# step NAME COMMAND...: runs it in a subshell with errexit on (bash ignores
# errexit in a command tested with ||), records pass or fail and seconds; the
# first failure ends the run (cleanup still runs). Steps change no variable
# of this shell.
step_number=0
step() {
  local name="$1" start rc seconds
  shift
  step_number=$((step_number + 1))
  say "$step_number. $name"
  printf '\n== %s\n' "$name" >>"$log"
  start="$(date +%s)"
  set +e
  (
    set -e
    "$@"
  ) 2>&1 | tee -a "$log"
  rc="${PIPESTATUS[0]}"
  set -e
  seconds=$(($(date +%s) - start))
  jq -cn --arg name "$name" --arg result "$([ "$rc" -eq 0 ] && echo pass || echo fail)" \
    --argjson seconds "$seconds" '{name: $name, result: $result, seconds: $seconds}' >>"$steps_file"
  if [ "$rc" -ne 0 ]; then
    failed=1
    ( set +e; diagnose "$1" ) 2>&1 | tee -a "$log" >&2 || true
    echo "host-test: step failed: $name" >>"$log"
    printf '%shost-test: step failed:%s %s\n' "$BB_BAD" "$BB_OFF" "$name" >&2
    exit 1
  fi
  [[ ! -t 1 ]] || printf '  %s%s%s %s, %d seconds\n' "$BB_GOOD" "$BB_TICK" "$BB_OFF" "$name" "$seconds"
}

# What a failed step leaves behind, printed before cleanup removes it: the
# containers or pods, their state and their last log lines. The synthetic
# configuration holds no real data; passwords are read from files and never
# logged.
diagnose() {
  case "$1" in
    compose_test)
      say "Compose containers"
      dc --profile host-test ps --all
      say "Compose logs (last 60 lines a container)"
      dc --profile host-test logs --no-color --tail 60
      ;;
    database | install_previous | install_candidate | smoke | about | rate_limit | rollback)
      say "Pods and jobs in $namespace"
      k get pods,jobs -o wide
      say "Recent events in $namespace"
      k get events --sort-by=.lastTimestamp | tail -n 40
      say "Logs (last 40 lines a container)"
      k logs --all-containers --prefix --tail 40 -l "app.kubernetes.io/instance=$release"
      ;;
  esac
}

node_image() {
  local image
  image="$(git -C "$repo" show "$commit:scripts/dev/host-test/kind.yaml" 2>/dev/null | yq '.nodes[0].image' 2>/dev/null)" || image=""
  [ -n "$image" ] && [ "$image" != null ] && echo "$image" || echo unknown
}

versions() {
  jq -n \
    --arg docker "$(docker version --format '{{.Server.Version}}' 2>/dev/null || echo unknown)" \
    --arg compose "$(docker compose version --short 2>/dev/null || echo unknown)" \
    --arg kind "$(kind version 2>/dev/null | awk '{print $2}' || echo unknown)" \
    --arg kubectl "$(kubectl version --client -o json 2>/dev/null | jq -r .clientVersion.gitVersion || echo unknown)" \
    --arg helm "$(helm version --short 2>/dev/null || echo unknown)" \
    --arg node "$(node_image)" \
    '{docker: $docker, compose: $compose, kind: $kind, kubectl: $kubectl, helm: $helm, kindNode: $node}'
}

write_result() {
  mkdir -p "$repo/.tmp"
  jq -n --arg commit "$commit" --arg started "$started_at" --arg finished "$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
    --arg previous "$previous" --argjson tools "$(versions)" --slurpfile steps "$steps_file" \
    --arg result "$([ "$failed" -eq 0 ] && echo pass || echo fail)" \
    '{commit: $commit, result: $result, started: $started, finished: $finished,
      previousRelease: (if $previous == "" then null else $previous end), tools: $tools, steps: $steps}' \
    >"$repo/.tmp/host-test-result.json"
}

# shellcheck disable=SC2329  # run by the EXIT trap below
cleanup() {
  local rc=$?
  [ "$rc" -eq 0 ] || failed=1
  trap - EXIT INT TERM
  say "Cleaning up"
  if acquired compose && ! dc --profile host-test down --volumes --remove-orphans --timeout 30 >/dev/null 2>&1; then
    echo "host-test: could not remove Compose project $project." >&2
    failed=1
  fi
  if acquired cluster && ! kind delete cluster --name "$cluster" --kubeconfig "$kubeconfig" >/dev/null 2>&1; then
    echo "host-test: could not delete kind cluster $cluster." >&2
    failed=1
  fi
  if acquired image && docker image inspect "breaking-b:$tag" >/dev/null 2>&1 && ! docker image rm "breaking-b:$tag" >/dev/null 2>&1; then
    echo "host-test: could not remove image breaking-b:$tag." >&2
    failed=1
  fi
  if [ -d "$tree" ] && ! git -C "$repo" worktree remove --force "$tree" >/dev/null 2>&1; then
    echo "host-test: could not remove worktree $tree." >&2
    failed=1
  fi
  write_result || echo "host-test: could not write .tmp/host-test-result.json." >&2
  rm -rf -- "${work:?}"
  if [ "$failed" -eq 0 ]; then
    note "$BB_GOOD" "host-test: passed $commit"
  else
    printf '%shost-test: FAILED %s%s (.tmp/host-test-result.json, .tmp/host-test.log)\n' "$BB_BAD" "$commit" "$BB_OFF" >&2
  fi
  exit "$([ "$failed" -eq 0 ] && echo 0 || echo 1)"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# ---------------------------------------------------------------------
# 1. Worktree and renderings
# ---------------------------------------------------------------------
worktree() {
  git -C "$repo" worktree add --detach "$tree" "$commit" >/dev/null
}

render() {
  local chart="$tree/deploy/helm/breaking-b" values=() version upgrade
  # The Compose files' env_file paths first: rendering reads those files,
  # and the rendered configuration no longer names them.
  (cd "$tree" && scripts/guards/check-host-config.sh --repo-root "$tree" \
    --compose-source "$tree/compose.yaml" --compose-source "$tree/scripts/dev/host-test/compose.host-test.yaml")
  # The effective Compose configuration, every profile; never printed.
  dc --profile '*' config --format json >"$work/compose.json"
  if ! jq -e '[.services[] | (.ports // []) | length] | add == 0' "$work/compose.json" >/dev/null; then
    echo "host-test: the test Compose project would publish ports." >&2
    return 1
  fi
  helm package "$chart" --destination "$work" --version "0.0.0-$tag" >/dev/null
  values=(-f "$chart/tests/values-kind.yaml" -f "$tree/scripts/dev/host-test/values.yaml" --set "image.tag=$tag")
  version="$(yq '.nodes[0].image' "$tree/scripts/dev/host-test/kind.yaml" | sed -E 's/^[^:]*:v([0-9.]+).*/\1/')"
  for upgrade in false true; do
    helm template "$release" "$work"/breaking-b-*.tgz -n "$namespace" --is-upgrade="$upgrade" \
      --kube-version "$version" "${values[@]}" >"$work/chart-upgrade-$upgrade.yaml"
  done
  manifests=(--manifests "$tree/scripts/dev/host-test/manifests.yaml"
    --manifests "$work/chart-upgrade-false.yaml" --manifests "$work/chart-upgrade-true.yaml")
  # The previous release's chart, pulled once: the file checked here is the
  # file installed later.
  if [ -n "$previous" ]; then
    git -C "$repo" show "v$previous:deploy/helm/breaking-b/tests/values-kind.yaml" >"$work/values-previous.yaml" \
      || { echo "host-test: no tag v$previous with a kind values file." >&2; return 1; }
    mkdir -p "$work/previous"
    helm pull "$oci_chart" --version "$previous" --destination "$work/previous" >/dev/null
    helm template "$release" "$work"/previous/breaking-b-*.tgz -n "$namespace" \
      --kube-version "$version" "${previous_values[@]}" >"$work/chart-previous.yaml"
    manifests+=(--manifests "$work/chart-previous.yaml")
  fi
  (cd "$tree" && scripts/guards/check-host-config.sh --repo-root "$tree" \
    --compose-json "$work/compose.json" \
    --kind "$tree/scripts/dev/host-test/kind.yaml" "${manifests[@]}")
}

# ---------------------------------------------------------------------
# 2. Compose
# ---------------------------------------------------------------------
compose_test() {
  # The synthetic configuration: everything but ingestion, which would
  # download from CMS, and the address printer, which has nothing to show.
  # Names are this run's own; one already in use stops the run before it
  # creates anything.
  if docker image inspect "breaking-b:$tag" >/dev/null 2>&1; then
    echo "host-test: image breaking-b:$tag already exists." >&2
    return 1
  fi
  if [ -n "$(docker compose ls --all --quiet --filter "name=$project")" ]; then
    echo "host-test: Compose project $project already exists." >&2
    return 1
  fi
  acquire compose
  acquire image
  dc up --build --detach app jobs prometheus grafana
  dc --profile host-test run --rm smoke
  dc --profile host-test run --rm smoke sh /smoke/smoke.sh build http://app:8080 local
}

# ---------------------------------------------------------------------
# 3. Image
# ---------------------------------------------------------------------
# The image's build-metadata.json, read without running the image.
image_metadata() {
  local id
  id="$(docker create "breaking-b:$tag")"
  docker cp "$id:/app/build-metadata.json" - | tar -xO
  docker rm "$id" >/dev/null
}

image_label() {
  docker image inspect --format "{{ index .Config.Labels \"org.opencontainers.image.$1\" }}" "breaking-b:$tag"
}

# LIC-07 and K8S-04: the worktree image is a local build; the image built
# from "git archive" of the candidate names it, in the file and the labels.
snapshot_image() {
  image_metadata | jq -e '.commit == null and .repository == null' >/dev/null \
    || { echo "host-test: the worktree image names a commit." >&2; return 1; }
  [ -z "$(image_label revision)" ] || { echo "host-test: the worktree image has a revision label." >&2; return 1; }
  (cd "$tree" && scripts/build/image.sh --tag "breaking-b:$tag" --commit "$commit")
  image_metadata | jq -e --arg c "$commit" '.commit == $c' >/dev/null \
    || { echo "host-test: the snapshot image does not name $short." >&2; return 1; }
  [ "$(image_label revision)" = "$commit" ] || { echo "host-test: wrong revision label." >&2; return 1; }
  [ "$(image_label licenses)" = AGPL-3.0-only ] || { echo "host-test: wrong licenses label." >&2; return 1; }
  [ -n "$(image_label version)" ] || { echo "host-test: no version label." >&2; return 1; }
  echo "host-test: the snapshot image names $short in its metadata and labels"
}

compose_down() {
  dc --profile host-test down --volumes --remove-orphans --timeout 30
  rm -f -- "$work/acquired-compose"
}

# ---------------------------------------------------------------------
# 4. kind
# ---------------------------------------------------------------------
cluster() {
  if kind get clusters 2>/dev/null | grep -qxF "$cluster"; then
    echo "host-test: kind cluster $cluster already exists." >&2
    return 1
  fi
  acquire cluster
  kind create cluster --name "$cluster" --kubeconfig "$kubeconfig" \
    --config "$tree/scripts/dev/host-test/kind.yaml" --wait 180s
  kind load docker-image "breaking-b:$tag" --name "$cluster"
  kubectl --kubeconfig "$kubeconfig" create namespace "$namespace"
  kubectl --kubeconfig "$kubeconfig" label namespace "$namespace" \
    pod-security.kubernetes.io/enforce=restricted pod-security.kubernetes.io/enforce-version=latest \
    pod-security.kubernetes.io/warn=restricted pod-security.kubernetes.io/warn-version=latest
}

database() {
  local unit
  # Passwords only in files under the private work directory, never printed.
  mkdir -m 700 "$work/passwords"
  for unit in migrate api worker ingest scaler; do
    (umask 077 && head -c 32 /dev/urandom | od -An -tx1 | tr -d ' \n' >"$work/passwords/$unit")
  done
  k create secret generic breaking-b-database \
    --from-file=migrate="$work/passwords/migrate" --from-file=api="$work/passwords/api" \
    --from-file=worker="$work/passwords/worker" --from-file=ingest="$work/passwords/ingest" \
    --from-file=scaler="$work/passwords/scaler" >/dev/null
  rm -rf -- "${work:?}/passwords"
  k create configmap host-test-smoke --from-file=smoke.sh="$tree/scripts/dev/smoke.sh" >/dev/null
  k apply -f "$tree/scripts/dev/host-test/manifests.yaml"
  k rollout status deployment/host-test-postgres --timeout=180s
  k wait --for=condition=Ready pod/host-test-client --timeout=180s
}

install_previous() {
  h install "$release" "$work"/previous/breaking-b-*.tgz "${previous_values[@]}" --wait --timeout 15m
}

# The api pods that stop the moment they are told to (releases up to 0.1.0):
# they have no pause before stopping, so for a moment the Service still sends
# requests to a pod that is gone, and those hang.
pods_without_pause() {
  k get pods -l "app.kubernetes.io/name=breaking-b,app.kubernetes.io/component=api" -o json |
    jq -r '.items[] | select(any(.spec.containers[]; .lifecycle.preStop != null) | not) | "pod/" + .metadata.name'
}

# No chart can add the pause to a pod that already runs, so the smoke test
# waits until those pods are gone and the Service has had the pause's 10
# seconds to notice. An upgrade from a release with the pause waits for
# nothing: there the smoke test shows that no request is lost.
install_candidate() {
  local verb=install names="" old=()
  if [ -n "$previous" ]; then
    verb=upgrade
    names="$(pods_without_pause)"
  fi
  h "$verb" "$release" "$work"/breaking-b-*.tgz \
    -f "$tree/deploy/helm/breaking-b/tests/values-kind.yaml" -f "$tree/scripts/dev/host-test/values.yaml" \
    --set "image.tag=$tag" --wait --timeout 15m
  if [ -n "$names" ]; then
    mapfile -t old <<<"$names"
    echo "host-test: $previous stops its pods without a pause; waiting until they are gone"
    k wait --for=delete "${old[@]}" --timeout=60s
    sleep 10
  fi
}

smoke() {
  k exec host-test-client -- sh /smoke/smoke.sh check "http://$release-api"
}

about() {
  k exec host-test-client -- sh /smoke/smoke.sh build "http://$release-api" "$commit"
}

# Running pods only, and not those being deleted: after a scale-down, a removed
# pod stays Running for its grace period.
api_urls() {
  k get pods -l "app.kubernetes.io/name=breaking-b,app.kubernetes.io/component=api" \
    --field-selector=status.phase=Running -o json |
    jq -r '.items[] | select(.metadata.deletionTimestamp == null) | "http://\(.status.podIP):8080"'
}

# The default limit is 120 requests a minute per person. Within one minute:
# 60 over the two api pods, all accepted; scale out to three; 130 over the
# three, of which exactly 60 accepted. Tolerance: none, since every pod adds
# to one counter row in PostgreSQL. Repeated, at most three times, when the
# run does not finish inside one minute (the limit's window).
rate_limit() {
  local attempt identity rc first last urls
  for attempt in 1 2 3; do
    k scale deployment "$release-api" --replicas=2 >/dev/null
    k rollout status deployment "$release-api" --timeout=180s >/dev/null
    identity="$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n' | sed -E 's/(.{8})(.{4})(.{4})(.{4})(.{12})/\1-\2-\3-\4-\5/')"
    read -r -a urls <<<"$(api_urls | tr '\n' ' ')"
    [ "${#urls[@]}" -eq 2 ] || { echo "host-test: expected two api pods, found ${#urls[@]}." >&2; return 1; }
    rc=0
    # Empty until phase 2 runs, so an attempt that stops after phase 1 can be read and repeated.
    : >"$work/phase2.log"
    k exec host-test-client -- sh /smoke/smoke.sh rate-limit "$identity" 60 60 fresh "${urls[@]}" | tee "$work/phase1.log" || rc=$?
    if [ "$rc" -eq 0 ]; then
      k scale deployment "$release-api" --replicas=3 >/dev/null
      k rollout status deployment "$release-api" --timeout=50s >/dev/null || rc=3
    fi
    if [ "$rc" -eq 0 ]; then
      read -r -a urls <<<"$(api_urls | tr '\n' ' ')"
      [ "${#urls[@]}" -eq 3 ] || { echo "host-test: expected three api pods, found ${#urls[@]}." >&2; return 1; }
      # Still phase 1's minute, or the result is open (exit 3) and the attempt repeats.
      first="$(sed -n 's/^minute //p' "$work/phase1.log" | head -1)"
      k exec host-test-client -- sh /smoke/smoke.sh rate-limit "$identity" 130 60 "$first" "${urls[@]}" | tee "$work/phase2.log" || rc=$?
    fi
    first="$(sed -n 's/^minute //p' "$work/phase1.log" | head -1)"
    last="$(sed -n 's/^minute //p' "$work/phase2.log" | tail -1)"
    if [ "$rc" -eq 0 ] && [ "$first" = "$last" ]; then
      echo "host-test: the limit held across pods during scale-out (attempt $attempt)"
      return 0
    fi
    [ "$rc" -eq 0 ] || [ "$rc" -eq 3 ] || return 1
    echo "host-test: attempt $attempt did not finish within one minute; repeating"
  done
  echo "host-test: no attempt finished within one minute (scale-out too slow, or each crossed a minute boundary)." >&2
  return 1
}

# Forced, because the rate limit test scaled the api with kubectl: Helm applies
# on the server, which refuses a field another client set last, here the
# replica count (docs/deployment/upgrade.md, Troubleshooting).
rollback() {
  h rollback "$release" 1 --force-conflicts --wait --timeout 15m
}

step "Worktree of $short" worktree
step "Render and check host-run configuration" render
step "Compose: build, start and smoke test" compose_test
step "Compose: remove the test project" compose_down
step "Image: build from an exported snapshot (LIC-07, K8S-04)" snapshot_image
step "kind: cluster $cluster" cluster
step "kind: disposable PostgreSQL and smoke client" database
if [ -n "$previous" ]; then
  step "Helm: install previous release $previous" install_previous
  step "Helm: smoke test on $previous" smoke
  step "Helm: upgrade to the candidate" install_candidate
else
  step "Helm: install the candidate" install_candidate
fi
step "Helm: smoke test" smoke
step "Helm: About names the candidate commit (LIC-07)" about
step "Helm: rate limit across pods (SCL-11)" rate_limit
if [ -n "$previous" ]; then
  step "Helm: roll back to $previous, database kept" rollback
  step "Helm: smoke test after rollback (DB-05)" smoke
fi
