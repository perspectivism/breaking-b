#!/usr/bin/env bash
# Tests the release scripts that run without Docker or GitHub (Spec 2
# CI-04, CI-10, ING-15): the mapping pack's layout, checksum and repeatable
# bytes; the wait for the released commit's host test, against a fake gh;
# the registry probe that keeps reruns from republishing, and the rerun's
# reuse of an image only with this workflow's attestation, against a fake
# docker, and of a chart only with that attestation and the release's
# image; the check that a release's commit is on main; the image's digest
# in the release notes; and image.sh's
# argument checks. scripts/test-deploy.sh covers
# bundle-deploy.sh; the host test builds a real image with image.sh.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d "${TMPDIR:-/tmp}/bb-release.XXXXXX")"
trap 'rm -rf -- "$work"' EXIT
failed=0 total=0
check() { # NAME COMMAND...
  local name="$1"
  shift
  total=$((total + 1))
  if "$@" >"$work/out" 2>&1; then echo "ok   $name"; else echo "FAIL $name"; sed 's/^/     /' "$work/out"; failed=$((failed + 1)); fi
}

# --- mapping-pack.sh ---------------------------------------------------
mkdir "$work/pack1" "$work/pack2"
pack_layout() {
  local version listed expected
  version=$("$root/scripts/build/mapping-pack.sh" "$work/pack1")
  [ "$version" = "$(sed -n 's/^version: *//p' "$root/data/mapping-pack/pack.yaml")" ] || return 1
  listed=$(unzip -Z1 "$work/pack1/mapping-pack.zip" | tr '\n' ' ')
  expected="pack.yaml $(cd "$root/data" && find sources -maxdepth 1 -name '*.yaml' | LC_ALL=C sort | tr '\n' ' ')"
  [ "$listed" = "$expected" ] || { echo "listed: $listed"; echo "expected: $expected"; return 1; }
  (cd "$work/pack1" && sha256sum -c mapping-pack.zip.sha256)
}
check "the pack holds pack.yaml and every source definition, with a checksum that verifies (ING-15)" pack_layout

pack_repeatable() {
  "$root/scripts/build/mapping-pack.sh" "$work/pack2" >/dev/null
  cmp "$work/pack1/mapping-pack.zip" "$work/pack2/mapping-pack.zip"
}
check "rebuilding the pack from the same files gives the same bytes, so a rerun release changes nothing (CI-04)" pack_repeatable

# --- release-notes.sh --------------------------------------------------
notes_digest() {
  local first second notes="$root/scripts/build/release-notes.sh"
  first=sha256:$(printf 'a%.0s' {1..64}) second=sha256:$(printf 'b%.0s' {1..64})
  printf '## 1.2.0\r\n\r\n* a change\r\n' | "$notes" ghcr.io/example/breaking-b "$first" >"$work/notes1" &&
    "$notes" ghcr.io/example/breaking-b "$second" <"$work/notes1" >"$work/notes2" &&
    "$notes" ghcr.io/example/breaking-b "$second" <"$work/notes2" >"$work/notes3" && cmp "$work/notes3" "$work/notes2" || return 1
  grep -qx '\* a change' "$work/notes2" && grep -qx "$second" "$work/notes2" && ! grep -q "$first" "$work/notes2" || return 1
  ! "$notes" ghcr.io/example/breaking-b "" <"$work/notes1"
}
check "the release notes name the image's digest once, also after a rerun (SEC-13)" notes_digest

# --- wait-for-host-test.sh ---------------------------------------------
mkdir "$work/bin"
cat >"$work/bin/gh" <<'FAKE'
#!/usr/bin/env bash
# A fake gh: ci.yml's runs?head_sha answers from $GH_RUN, jobs from $GH_JOBS
# (one line per call, the last one repeating, of "<status> <conclusion>
# <name>" jobs separated by ";"; a line "error" fails that call). The other
# workflows answer success, or as the newest "<file>=<answers>" in
# $GH_OTHERS says, the answers separated by "," and the last one repeating.
case "$1 $2" in
  "api repos/"*"/git/ref/heads/main") [ "${GH_MAIN:-}" != error ] || exit 1; printf 'c%.0s' {1..40}; echo ;;
  "api repos/"*"/compare/"*)
    [[ $2 == *"...$(printf 'c%.0s' {1..40})" ]] || { echo "compared with $2, not main's SHA" >&2; exit 9; }
    echo "${GH_COMPARE:-ahead}"; [ "${GH_COMPARE:-}" != error ] || exit 1 ;;
  "attestation verify")
    [[ $3 =~ ^oci://.+@sha256:[0-9a-f]{64}$ && " $* " == *" --signer-workflow example/breaking-b/.github/workflows/release.yml "* &&
      " $* " == *" --source-ref refs/heads/main "* ]] || { echo "unexpected verification: $*" >&2; exit 9; }
    [ "${GH_ATTESTED:-yes}" = yes ] || { echo "no attestation" >&2; exit 1; } ;;
  *"/actions/workflows/ci.yml/runs?head_sha="*"&event=push&branch=main&"*) [ -z "${GH_RUN:-}" ] || echo "$GH_RUN" ;;
  *"/actions/workflows/"*"/runs?head_sha="*"&event=push&branch=main&"*)
    file=${2#*/actions/workflows/}; file=${file%%/*}; answers=success
    for o in ${GH_OTHERS:-}; do [ "${o%%=*}" != "$file" ] || answers=${o#*=}; done
    n=$(cat "$GH_STATE/calls-$file" 2>/dev/null || echo 0); echo $((n + 1)) >"$GH_STATE/calls-$file"
    IFS=, read -ra answer <<<"$answers"; [ "$n" -lt "${#answer[@]}" ] || n=$((${#answer[@]} - 1))
    [ "${answer[n]}" != error ] || { echo "HTTP 502" >&2; exit 1; }
    echo "${answer[n]}" ;;
  *"/jobs?"*)
    n=$(cat "$GH_STATE/calls" 2>/dev/null || echo 0); echo $((n + 1)) >"$GH_STATE/calls"
    line=$(sed -n "$((n + 1))p" "$GH_JOBS"); [ -n "$line" ] || line=$(tail -n 1 "$GH_JOBS")
    [ "$line" != error ] || { echo "HTTP 502" >&2; exit 1; }
    tr ';' '\n' <<<"$line" ;;
  *) echo "unexpected gh call: $*" >&2; exit 9 ;;
esac
FAKE
chmod +x "$work/bin/gh"
commit=$(printf 'a%.0s' {1..40})
# wait_for RUN MINUTES JOB_LINE...: the script against the fake gh, whose
# workflow run is RUN (empty: none yet) and whose job states are the lines.
wait_for() {
  local run="$1" minutes="$2"
  shift 2
  printf '%s\n' "$@" >"$work/jobs"
  rm -f "$work"/calls*
  PATH="$work/bin:$PATH" GH_RUN="$run" GH_JOBS="$work/jobs" GH_STATE="$work" GITHUB_REPOSITORY=example/breaking-b \
    WAIT_POLL_SECONDS=0 "$root/scripts/build/wait-for-host-test.sh" "$commit" "$minutes" "${PREVIOUS:-none}"
}
refused() { ! "$@"; }
# refused_because WHY COMMAND...: the command fails, saying WHY.
refused_because() { local why=$1; shift; ! "$@" 2>"$work/why" && grep -q "$why" "$work/why"; }
build="completed success Build, test and lint" host="Host test (Compose and kind)"
first="step success Host test: first release (K8S-03)"
upgrade="step success Host test: upgrade from 1.0.0 and roll back (K8S-03, DB-05)"
skipped_upgrade="step skipped Host test: upgrade from  and roll back (K8S-03, DB-05)"
check "publishing waits while CI runs, then goes ahead when every job passed (CI-10)" \
  wait_for 17 1 "queued none $host" "$build;in_progress none $host" "$build;completed success $host;$first"
check "an API error while waiting is retried, not taken as a result (CI-10)" \
  wait_for 17 1 "in_progress none $host" error "$build;completed success $host;$first"
check "a failed host test stops publishing (CI-10)" \
  refused wait_for 17 1 "in_progress none $host" "$build;completed failure $host"
check "a cancelled host test stops publishing (CI-10)" refused wait_for 17 1 "$build;completed cancelled $host"
check "a failed build stops publishing, without waiting for the host test (CI-10)" \
  refused wait_for 17 1 "completed failure Build, test and lint;in_progress none $host"
check "a skipped host test stops publishing (CI-10)" refused wait_for 17 1 "$build;completed skipped $host"
check "a run that never lists the host test stops publishing at the deadline (CI-10)" refused wait_for 17 0 "$build"
check "a host test listed only after the build passed is waited for (CI-10)" \
  wait_for 17 1 "$build" "$build;queued none $host" "$build;completed success $host;$first"
check "no CI run for the commit within the wait stops publishing (CI-10)" \
  refused wait_for "" 0 "$build;completed success $host;$first"
check "a commit that is not a full SHA is a usage error" \
  refused env GITHUB_REPOSITORY=example/breaking-b "$root/scripts/build/wait-for-host-test.sh" main
check "the previous release is a required argument (CI-10)" \
  refused env GITHUB_REPOSITORY=example/breaking-b "$root/scripts/build/wait-for-host-test.sh" "$commit" 1
# The other workflows a release needs.
passing="$build;completed success $host;$first"
with_others() { local others=$1; shift; GH_OTHERS=$others "$@"; }
for file in accuracy.yml docs.yml guards.yml; do
  for ended in failure cancelled skipped; do
    check "a run of $file that ended $ended stops publishing (CI-10)" \
      refused_because "the workflow $file ended $ended" with_others "$file=$ended" wait_for 17 1 "$passing"
  done
  check "publishing waits for $file to start, run and pass, past an API error (CI-10)" \
    with_others "$file=missing,running,error,success" wait_for 17 1 "$passing"
  check "no run of $file within the wait stops publishing (CI-10)" \
    refused_because "no $file run yet" with_others "$file=missing" wait_for 17 0 "$passing"
done
# wait_after_release: wait_for, when release 1.0.0 came before.
wait_after_release() { PREVIOUS=1.0.0 wait_for "$@"; }
check "once a release exists, a host test that passed only the first release's path stops publishing (CI-10, DB-05)" \
  refused_because "did not pass the step \"Host test: upgrade" wait_after_release 17 0 "$build;completed success $host;$first;$skipped_upgrade"
check "once a release exists, publishing goes ahead when the host test upgraded from it and rolled back (CI-10, DB-05)" \
  wait_after_release 17 1 "$build;completed success $host;$upgrade"
check "a host test that upgraded from another release than the one before this stops publishing (CI-10, DB-05)" \
  refused_because "did not pass the step \"Host test: upgrade from 1.0.0" \
  wait_after_release 17 0 "$build;completed success $host;step success Host test: upgrade from 0.9.0 and roll back (K8S-03, DB-05)"
check "the first release needs the first release's path to have passed (CI-10)" \
  refused_because "did not pass the step \"Host test: first release" wait_for 17 0 "$build;completed success $host;$skipped_upgrade"

# --- previous-release.sh ------------------------------------------------
repo="$work/tags"
git init -q "$repo"
tagged() { git -C "$repo" -c user.name=Test -c user.email=test@example.com commit -q --allow-empty -m "$1" && git -C "$repo" tag "$1"; }
tagged v1.0.0
tagged v1.9.0
tagged v1.10.0
git -C "$repo" -c user.name=Test -c user.email=test@example.com commit -q --allow-empty -m next
tagged v2.0.0-rc.1
prev() { (cd "$repo" && "$root/scripts/build/previous-release.sh" "$@"); }
check "the previous release of a commit is the newest release tag in its history, by version (K8S-03)" \
  test "$(prev --merged HEAD)" = 1.10.0
check "a release commit's own tag is not its previous release (K8S-03)" \
  test "$(prev --merged v1.10.0)" = 1.9.0
check "the first release has no previous release" test -z "$(prev --merged v1.0.0)"
check "the release before a tag is the newest older release, ignoring other tags (CI-10)" \
  test "$(printf 'v1.10.0\nv1.9.0\nv2.0.0-rc.1\nv1.0.0\n' | prev --before v1.11.0)" = 1.10.0
check "the first tag has no release before it" test -z "$(printf 'v1.0.0\n' | prev --before v1.0.0)"

# --- registry-digest.sh -----------------------------------------------
cat >"$work/bin/docker" <<'FAKE'
#!/usr/bin/env bash
# A fake docker: buildx imagetools inspect answers per $REGISTRY_ANSWER;
# image inspect gives the revision label $IMAGE_REVISION; pull and tag pass.
case "$1" in
  pull | tag) exit 0 ;;
  image) echo "${IMAGE_REVISION:-}"; exit 0 ;;
esac
# "moved" answers with one digest, then with another.
if [ "$REGISTRY_ANSWER" = moved ]; then
  if [ -e "$DOCKER_STATE/probed" ]; then REGISTRY_ANSWER=exists-other; else touch "$DOCKER_STATE/probed"; REGISTRY_ANSWER=exists; fi
fi
case "$REGISTRY_ANSWER" in
  exists) printf '{"mediaType":"application/vnd.oci.image.index.v1+json","digest":"sha256:%064d","size":1}\n' 0 ;;
  exists-other) printf '{"mediaType":"application/vnd.oci.image.index.v1+json","digest":"sha256:%064d","size":1}\n' 1 ;;
  missing) echo "ERROR: ghcr.io/example/breaking-b:1.0.0: not found" >&2; exit 1 ;;
  *) echo "ERROR: failed to authorize: 403 Forbidden" >&2; exit 1 ;;
esac
FAKE
chmod +x "$work/bin/docker"
probe() { # ANSWER EXPECTED_EXIT
  local rc=0
  PATH="$work/bin:$PATH" REGISTRY_ANSWER="$1" "$root/scripts/build/registry-digest.sh" ghcr.io/example/breaking-b:1.0.0 || rc=$?
  [ "$rc" -eq "$2" ]
}
check "a published version is found, with its digest, so a rerun reuses it (CI-04)" probe exists 0
check "a version the registry says it lacks is built and published" probe missing 3
check "any other registry error stops the run instead of republishing (CI-04)" probe denied 1

# --- reuse-image.sh ---------------------------------------------------
reuse() { # ANSWER ATTESTED REVISION EXPECTED_EXIT
  local rc=0
  PATH="$work/bin:$PATH" REGISTRY_ANSWER="$1" GH_ATTESTED="$2" IMAGE_REVISION="$3" GITHUB_REPOSITORY=example/breaking-b \
    "$root/scripts/build/reuse-image.sh" ghcr.io/example/breaking-b 1.0.0 "$commit" || rc=$?
  [ "$rc" -eq "$4" ]
}
check "a rerun reuses an image this workflow attested, built from the release's commit (CI-04, SEC-13)" reuse exists yes "$commit" 0
check "an image without this workflow's attestation is never reused or attested again (SEC-13)" reuse exists no "$commit" 1
check "an image built from another commit is never reused" reuse exists yes "$(printf 'b%.0s' {1..40})" 1
check "a version not in the registry is built" reuse missing yes "$commit" 3
check "a registry error stops the run" reuse denied yes "$commit" 1

# --- reuse-chart.sh ---------------------------------------------------
cat >"$work/bin/helm" <<'FAKE'
#!/usr/bin/env bash
# A fake helm: show values gives a chart pinning $CHART_PINS.
[ "$1 $2" = "show values" ] || { echo "unexpected helm call: $*" >&2; exit 9; }
printf 'image:\n  digest: %s\n' "$CHART_PINS"
FAKE
chmod +x "$work/bin/helm"
image_digest="sha256:$(printf 'e%.0s' {1..64})"
reuse_chart() { # ANSWER ATTESTED PINS EXPECTED_EXIT
  local rc=0
  rm -f "$work/probed"
  PATH="$work/bin:$PATH" REGISTRY_ANSWER="$1" GH_ATTESTED="$2" CHART_PINS="$3" DOCKER_STATE="$work" \
    GITHUB_REPOSITORY=example/breaking-b "$root/scripts/build/reuse-chart.sh" ghcr.io/example/charts/breaking-b 1.0.0 "$image_digest" || rc=$?
  [ "$rc" -eq "$4" ]
}
check "a rerun signs again only a chart this workflow attested, pinning the release's image (CI-04, SEC-13)" \
  reuse_chart exists yes "$image_digest" 0
check "a chart without this workflow's attestation is never signed again (SEC-13)" reuse_chart exists no "$image_digest" 1
check "a chart pinning another image is never signed again" reuse_chart exists yes "sha256:$(printf 'f%.0s' {1..64})" 1
check "a chart version not in the registry is published" reuse_chart missing yes "$image_digest" 3
check "a chart version that moves while it is checked is not signed" reuse_chart moved yes "$image_digest" 1
check "a registry error stops the run before signing" reuse_chart denied yes "$image_digest" 1

# --- on-main.sh --------------------------------------------------------
on_main() { # COMPARE_STATUS [MAIN_ANSWER]
  PATH="$work/bin:$PATH" GH_COMPARE="$1" GH_MAIN="${2:-}" GITHUB_REPOSITORY=example/breaking-b \
    "$root/scripts/build/on-main.sh" "$commit"
}
check "a release commit on main is published (CI-04)" on_main ahead
check "a release commit that is main's tip is published" on_main identical
check "a release commit on another branch is not published (SEC-13)" refused on_main diverged
check "a failed comparison is not published" refused on_main error
check "main is compared by its SHA, so a tag called main does not count (SEC-13)" on_main ahead
check "a branch main that cannot be read stops publishing" refused on_main ahead error

# --- image.sh ----------------------------------------------------------
check "image.sh needs a tag" refused "$root/scripts/build/image.sh"
check "image.sh refuses a source link that is not https (LIC-07)" \
  refused "$root/scripts/build/image.sh" --tag breaking-b:test --source http://example.com/x

echo "release scripts: $((total - failed))/$total passed"
[ "$failed" -eq 0 ]
