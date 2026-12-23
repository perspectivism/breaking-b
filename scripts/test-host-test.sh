#!/usr/bin/env bash
# =====================================================================
# Tests for scripts/dev/host-test.sh with a fake Docker, kind, Helm and
# kubectl on PATH (Spec 2 K8S-03): which names a run uses, and that its
# cleanup removes only what that run created. Each test runs against a
# temporary clone, so the repository's own .tmp is never written.
# Every name here is SYNTHETIC.
#
# Usage: scripts/test-host-test.sh
# Exit 1 when a test fails.
# =====================================================================
# shellcheck disable=SC2016,SC2329 # fakes written as text; tests run through check
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
SCRIPT=$ROOT/scripts/dev/host-test.sh
WORK=$(mktemp -d)
trap 'git -C "$WORK/repo" worktree prune >/dev/null 2>&1 || true; rm -rf "$WORK"' EXIT
FAILED=0

# The fakes log their arguments; files in $FAKE make them fail or answer.
mkdir -p "$WORK/bin"
cat >"$WORK/bin/docker" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$FAKE/docker.log"
case "$*" in
  "compose version"*) echo 2.30.0 ;;
  "version "*) echo 28.0.0 ;;
  "image inspect "*) [[ -f $FAKE/image-exists ]] ;;
  "compose ls "*) cat "$FAKE/projects" 2>/dev/null || true ;;
  *" config --format json") echo '{"services": {"app": {}}}' ;;
  *" up --build "*) [[ ! -f $FAKE/up-fails ]] ;;
  *" down "*) [[ ! -f $FAKE/down-fails ]] ;;
  *) ;;
esac
EOF
cat >"$WORK/bin/helm" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$FAKE/helm.log"
case "$1" in
  package) args="$*"; dest=${args##*--destination }; dest=${dest%% *}; : >"$dest/breaking-b-0.0.0.tgz" ;;
  *) ;;
esac
EOF
printf '#!/usr/bin/env bash\nprintf "%%s\\n" "$*" >>"$FAKE/kind.log"\n' >"$WORK/bin/kind"
printf '#!/usr/bin/env bash\nprintf "%%s\\n" "$*" >>"$FAKE/kubectl.log"\n' >"$WORK/bin/kubectl"
chmod +x "$WORK"/bin/*

# A clone of the committed repository, so worktrees and results stay in it.
git clone -q "$ROOT" "$WORK/repo"

world() {
  FAKE=$(mktemp -d "$WORK/case.XXXXXX")
  export FAKE
  rm -rf "$WORK/repo/.tmp"
}

run() { (cd "$WORK/repo" && CI=1 TMPDIR=$FAKE PATH="$WORK/bin:$PATH" "$SCRIPT") >"$FAKE/out" 2>&1 </dev/null; }

check() {
  if "$2"; then
    printf 'ok   %s\n' "$1"
  else
    printf 'FAIL %s\n' "$1"
    sed 's/^/     /' "$FAKE/out"
    FAILED=1
  fi
}

# --- Tests ---------------------------------------------------------

world
touch "$FAKE/image-exists"
t1() {
  ! run && grep -q "image breaking-b:host-test-[0-9a-f]\{12\}-[0-9a-f]\{6\} already exists" "$FAKE/out" &&
    ! grep -q "^image rm \| down \| up " "$FAKE/docker.log" && ! grep -qs "^delete cluster" "$FAKE/kind.log"
}
check "an image name already in use stops the run, and cleanup removes nothing it did not create (K8S-03)" t1

world
touch "$FAKE/up-fails" "$FAKE/down-fails"
t2() {
  ! run && grep -q "could not remove Compose project breaking-b-host-test-" "$FAKE/out" &&
    grep -q " down --volumes " "$FAKE/docker.log" && ! grep -qs "^delete cluster" "$FAKE/kind.log" &&
    [[ $(jq -r .result "$WORK/repo/.tmp/host-test-result.json") == fail ]] &&
    grep -q "^== Compose containers" "$WORK/repo/.tmp/host-test.log" &&
    grep -q "^host-test: step failed: Compose: build, start and smoke test" "$WORK/repo/.tmp/host-test.log"
}
check "a run removes the Compose project it started, reports a removal that fails, and never deletes a cluster it did not create; its log keeps the diagnosis" t2

world
run || true
first=$(grep -o -- "-p breaking-b-host-test-[0-9a-f-]*" "$FAKE/docker.log" | head -n1)
world
run || true
second=$(grep -o -- "-p breaking-b-host-test-[0-9a-f-]*" "$FAKE/docker.log" | head -n1)
t3() { [[ -n $first && -n $second && $first != "$second" ]]; }
check "two runs of the same commit use different project, cluster and image names" t3

world
mkdir -p "$WORK/repo/.tmp"
jq -n --arg c "$(git -C "$WORK/repo" rev-parse HEAD~1)" '{commit: $c, result: "pass"}' >"$WORK/repo/.tmp/host-test-result.json"
t4() { run || true; grep -q "Host-run files changed since the last run ($(git -C "$WORK/repo" rev-parse --short=12 HEAD~1))" "$FAKE/out"; }
check "a later run lists the host-run files changed since the last run's commit" t4

# The upgrade step alone, with a kubectl that answers as the previous release's pods would.
upgrade_from() {
  (
    set -e
    eval "$(sed -n '/^pods_without_pause() {/,/^}/p; /^install_candidate() {/,/^}/p' "$SCRIPT")"
    k() { if [[ $1 == get ]]; then cat "$FAKE/pods.json"; else echo "kubectl $*"; fi; }
    h() { echo "helm $1"; }
    sleep() { echo "sleep $*"; }
    # shellcheck disable=SC2034 # read by the function under test
    previous=0.1.0 release=r work=$FAKE tree=$FAKE tag=t
    install_candidate
  ) >"$FAKE/out" 2>&1
}

world
echo '{"items":[{"metadata":{"name":"a"},"spec":{"containers":[{"name":"api"}]}},{"metadata":{"name":"b"},"spec":{"containers":[{"name":"api"}]}}]}' >"$FAKE/pods.json"
t5() {
  upgrade_from && [[ $(grep -v "^host-test:" "$FAKE/out") == $'helm upgrade\nkubectl wait --for=delete pod/a pod/b --timeout=60s\nsleep 10' ]]
}
check "an upgrade from a release whose pods stop at once waits until they are gone" t5

world
echo '{"items":[{"metadata":{"name":"a"},"spec":{"containers":[{"name":"api","lifecycle":{"preStop":{"sleep":{"seconds":10}}}}]}}]}' >"$FAKE/pods.json"
t6() { upgrade_from && [[ $(cat "$FAKE/out") == "helm upgrade" ]]; }
check "an upgrade from a release whose pods pause before stopping waits for nothing" t6

exit "$FAILED"
