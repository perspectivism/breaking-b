#!/usr/bin/env bash
# =====================================================================
# Breaking B: open psql on a deployment's database (Spec 2 DB-09,
# SEC-14, ADR 0014). The database has no public address, so this opens a
# temporary tunnel: it allows your address to the cluster's API server,
# starts a relay pod that reaches only the database, forwards a local
# port to it, and signs you in with your Microsoft Entra token. On exit,
# also after a failure or Ctrl+C, it removes the pod and your address.
#
# Usage:
#   db-connect.sh [options] [-- psql arguments]
#
# Options (each also BREAKINGB_<NAME> in the environment or the config
# file):
#   --config FILE              settings file (default deploy.env, if present)
#   --subscription ID          SUBSCRIPTION
#   --resource-group NAME      RESOURCE_GROUP
#   --deployment-id ID         DEPLOYMENT_ID (found from the tags when the
#                              subscription holds only one deployment)
#   --user NAME                DB_USER: the database login, your sign-in
#                              name or the name of a group you are in
#                              (default your sign-in name)
#   --address IP               DB_ADDRESS: your public IPv4 address (default:
#                              looked up as Microsoft's AKS documentation
#                              shows, through OpenDNS)
#   --local-port N             DB_LOCAL_PORT (default 15432)
#   --help
#
# You need Contributor on the cluster (to change its allowed addresses),
# the Azure Kubernetes Service RBAC Writer role on its breaking-b
# namespace (deploy.sh gives it to the person deploying), and a database
# login from the deployment's readers list, which is read-only.
#
# Requires bash 5 or later, the Azure CLI, jq, kubectl, kubelogin (az aks
# install-cli installs both) and psql 16 or later. Exit 1 on a failure, 2 on
# a usage error.
# =====================================================================
set -euo pipefail

HERE=$(cd "$(dirname "${BASH_SOURCE[0]:-.}")" && pwd)
# shellcheck source=scripts/lib/common.sh
[[ $(type -t bb_value) == function ]] || source "$HERE/../../scripts/lib/common.sh"
# Before anything else, so that the bash macOS ships says what to install.
bb_bash_ok "$BASH_VERSION"

readonly NAMESPACE=breaking-b
readonly RELEASE=breaking-b
# The address list's placeholder when no other address is allowed: an
# empty list would open the API server to everyone (ADR 0014).
readonly PLACEHOLDER=0.0.0.0/32
# A bundled release asset carries its help in BB_USAGE, since piped it has no file to read.
usage() {
  if [[ -n ${BB_USAGE-} ]]; then printf '%s\n' "$BB_USAGE"; else sed -n '/^# Usage:/,/^# =====/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; fi >&2
  exit 2
}

PSQL_ARGS=()
[[ -f deploy.env ]] && BB_CONFIG=deploy.env
while (($#)); do
  case $1 in
    --config) BB_CONFIG=${2:?}; [[ -f $BB_CONFIG ]] || bb_die "No config file $BB_CONFIG."; shift ;;
    --subscription) bb_flag SUBSCRIPTION "${2:?}"; shift ;;
    --resource-group) bb_flag RESOURCE_GROUP "${2:?}"; shift ;;
    --deployment-id) bb_flag DEPLOYMENT_ID "${2:?}"; shift ;;
    --user) bb_flag DB_USER "${2:?}"; shift ;;
    --address) bb_flag DB_ADDRESS "${2:?}"; shift ;;
    --local-port) bb_flag DB_LOCAL_PORT "${2:?}"; shift ;;
    --help | -h) usage ;;
    --) shift; PSQL_ARGS=("$@"); break ;;
    *) bb_info "Unknown option: $1"; usage ;;
  esac
  shift
done

bb_shell_ok
bb_require_tools az jq kubectl kubelogin psql
PSQL_VERSION=$(psql --version | grep -Eo '[0-9]+(\.[0-9]+)?' | head -n1)
bb_version_at_least "$PSQL_VERSION" 16 ||
  bb_die "psql $PSQL_VERSION is too old: certificate checks against the system's trusted roots (sslrootcert=system) need 16 or later."
az account show >/dev/null 2>&1 || bb_die "Sign in to Azure first, then run this again:
  az login"
SUBSCRIPTION=$(bb_optional SUBSCRIPTION)
[[ -z $SUBSCRIPTION ]] || bb_use_subscription "$SUBSCRIPTION"

found=$(bb_find_deployment)
read -r GROUP ID <<<"$found"
NAME_OF_DEPLOYMENT=$(bb_deployment_name "$GROUP" "$ID")
[[ -n $NAME_OF_DEPLOYMENT ]] || bb_die "No deployment $ID in $GROUP."
OUTPUTS=$(bb_outputs "$GROUP" "$NAME_OF_DEPLOYMENT") || exit 1
CLUSTER=$(jq -r .clusterName.value <<<"$OUTPUTS")
DB_HOST=$(jq -r .databaseHost.value <<<"$OUTPUTS")
DB_NAME=$(jq -r .databaseName.value <<<"$OUTPUTS")
USER_NAME=$(bb_optional DB_USER)
USER_NAME=${USER_NAME:-$(az account show --query user.name -o tsv)}
LOCAL_PORT=$(bb_optional DB_LOCAL_PORT)
LOCAL_PORT=${LOCAL_PORT:-15432}
if ! [[ $LOCAL_PORT =~ ^[0-9]{4,5}$ ]] || ((LOCAL_PORT < 1024 || LOCAL_PORT > 65535)); then
  bb_die "The local port is a number from 1024 to 65535."
fi

ADDRESS=$(bb_optional DB_ADDRESS)
if [[ -z $ADDRESS ]]; then
  bb_require dig "Install dig, or pass your public address with --address."
  ADDRESS=$(dig +short myip.opendns.com @resolver1.opendns.com | tail -n1)
fi
[[ $ADDRESS =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]] || bb_die "Not an IPv4 address: $ADDRESS. Pass yours with --address."
CIDR=$ADDRESS/32

WORK=$(mktemp -d)
POD=""
FORWARD=""
ADDED=0

ranges() { az aks show -g "$GROUP" -n "$CLUSTER" --query 'apiServerAccessProfile.authorizedIpRanges' -o json | jq -c '. // []'; }
set_ranges() {
  BB_WAITING="Updating the addresses the cluster allows" az aks update -g "$GROUP" -n "$CLUSTER" --api-server-authorized-ip-ranges "$(jq -r 'join(",")' <<<"$1")" -o none
}

# Removes only what this run added; the list is reread first, since another
# operator may have changed it meanwhile. An update this run started counts
# as added even if it was interrupted before Azure answered. A failure here
# is reported, and the local files go anyway.
# shellcheck disable=SC2329 # invoked by the EXIT trap
cleanup() {
  local status=$? now remove="Remove it: az aks update -g $GROUP -n $CLUSTER --api-server-authorized-ip-ranges <the others>"
  trap - EXIT INT TERM
  [[ -z $FORWARD ]] || kill -- "-$FORWARD" 2>/dev/null || true
  if [[ -n $POD ]]; then
    kubectl --kubeconfig "$WORK/kubeconfig" -n "$NAMESPACE" delete pod "$POD" --wait=false >/dev/null 2>&1 ||
      bb_warn "Could not delete the relay pod $POD; it stops by itself within 8 hours."
  fi
  if ((ADDED)); then
    if ! now=$(ranges 2>/dev/null); then
      bb_warn "Could not read the cluster's allowed addresses, so $CIDR may still be allowed. $remove"
    elif jq -e --arg cidr "$CIDR" 'index($cidr)' <<<"$now" >/dev/null; then
      now=$(jq -c --arg cidr "$CIDR" 'map(select(. != $cidr))' <<<"$now")
      [[ $(jq length <<<"$now") -gt 0 ]] || now="[\"$PLACEHOLDER\"]"
      set_ranges "$now" 2>/dev/null || bb_warn "Could not remove $CIDR from the cluster's allowed addresses. $remove"
    elif [[ $(az aks show -g "$GROUP" -n "$CLUSTER" --query provisioningState -o tsv 2>/dev/null) != Succeeded ]]; then
      bb_warn "The cluster is still being updated, and the update may yet allow $CIDR. Check later: az aks show -g $GROUP -n $CLUSTER --query apiServerAccessProfile.authorizedIpRanges. $remove"
    fi
  fi
  rm -rf -- "${WORK:?}"
  bb_restore_subscription
  bb_cursor
  exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT TERM

bb_title "Database access" "Opens psql on the deployment's database through the cluster, as yourself."
bb_step "1. Allowing $CIDR to the cluster's API server (a few minutes)"
current=$(ranges)
if ! jq -e --arg cidr "$CIDR" 'index($cidr)' <<<"$current" >/dev/null; then
  for _ in 1 2 3; do
    wanted=$(jq -c --arg cidr "$CIDR" --arg p "$PLACEHOLDER" 'map(select(. != $p)) + [$cidr]' <<<"$current")
    ADDED=1
    set_ranges "$wanted"
    current=$(ranges)
    jq -e --arg cidr "$CIDR" 'index($cidr)' <<<"$current" >/dev/null && break
    bb_info "Another change replaced the list; trying again."
  done
  jq -e --arg cidr "$CIDR" 'index($cidr)' <<<"$current" >/dev/null || bb_die "Could not add $CIDR to the allowed addresses."
fi

bb_step "2. Relay pod"
az aks get-credentials -g "$GROUP" -n "$CLUSTER" --file "$WORK/kubeconfig" -o none
kubelogin convert-kubeconfig -l azurecli --kubeconfig "$WORK/kubeconfig"
k() { kubectl --kubeconfig "$WORK/kubeconfig" -n "$NAMESPACE" "$@"; }
# A new allowed address can take up to two minutes to reach the API
# server (AKS authorized IP ranges), so the first read is retried every
# 10 seconds for a little over that.
tries=13
for ((try = 1; ; try++)); do
  IMAGE=$(k get deployment "$RELEASE-api" -o jsonpath='{.spec.template.spec.containers[0].image}' 2>"$WORK/get.err") && break
  ((try < tries)) || bb_die "Could not reach the cluster's API server from $CIDR: $(tail -n1 "$WORK/get.err")"
  bb_spin "Waiting for the cluster to allow $CIDR" sleep "${BB_PROPAGATION_SLEEP:-10}"
done
POD=$RELEASE-db-tunnel-$(bb_random 6)
# The network policy for this component lets it reach only the database.
k apply -f - >/dev/null <<EOF
apiVersion: v1
kind: Pod
metadata:
  name: $POD
  labels:
    app.kubernetes.io/name: breaking-b
    app.kubernetes.io/instance: $RELEASE
    app.kubernetes.io/component: db-tunnel
spec:
  automountServiceAccountToken: false
  activeDeadlineSeconds: 28800
  restartPolicy: Never
  securityContext:
    runAsNonRoot: true
    runAsUser: 1654
    runAsGroup: 1654
    seccompProfile: { type: RuntimeDefault }
  containers:
    - name: relay
      image: $IMAGE
      command: [dotnet, BreakingB.Worker.dll, db, tunnel, $DB_HOST, "5432"]
      resources:
        requests: { cpu: 10m, memory: 64Mi }
        limits: { memory: 128Mi }
      securityContext:
        allowPrivilegeEscalation: false
        readOnlyRootFilesystem: true
        capabilities: { drop: [ALL] }
      volumeMounts:
        - { name: tmp, mountPath: /tmp }
  volumes:
    - name: tmp
      emptyDir: { sizeLimit: 64Mi }
EOF
bb_spin "Starting the relay pod" k wait --for=condition=Ready "pod/$POD" --timeout=180s >/dev/null ||
  bb_die "The relay pod did not start. See: kubectl -n $NAMESPACE describe pod $POD"

bb_step "3. Tunnel"
# In a process group of its own (set -m): Ctrl+C in psql cancels a query, and
# would otherwise reach the port forward too and end the session.
set -m
k port-forward "pod/$POD" "$LOCAL_PORT:5432" --address 127.0.0.1 >"$WORK/forward.log" 2>&1 &
FORWARD=$!
set +m
for _ in $(seq 30); do
  grep -q 'Forwarding from' "$WORK/forward.log" && break
  kill -0 "$FORWARD" 2>/dev/null || bb_die "The port forward stopped: $(cat "$WORK/forward.log")"
  sleep 1
done

# A sign-in name can be a group's display name, with spaces or quotes: quote it as a
# libpq connection value, escaping backslashes and single quotes.
conninfo_value() {
  local value=${1//\\/\\\\}
  value=${value//\'/\\\'}
  printf "'%s'" "$value"
}

bb_step "4. psql as $USER_NAME (Ctrl+D to leave)"
# The token is the password; it is never printed. psql checks the server's
# certificate and its real name while connecting to the tunnel (SEC-14).
PGPASSWORD=$(az account get-access-token --resource-type oss-rdbms --query accessToken -o tsv)
export PGPASSWORD
bb_cursor
set +e
# From here Ctrl+C is psql's: caught and ignored here, not ignored by psql.
trap : INT
psql "host=$DB_HOST hostaddr=127.0.0.1 port=$LOCAL_PORT dbname=$DB_NAME user=$(conninfo_value "$USER_NAME") sslmode=verify-full sslrootcert=system" \
  ${PSQL_ARGS[@]+"${PSQL_ARGS[@]}"}
exit $?
