#!/usr/bin/env bash
# =====================================================================
# Tests for deploy/scripts/deploy.sh, teardown.sh and db-connect.sh with
# a fake Azure CLI, kubectl, kubelogin, psql, dig and curl on PATH (Spec 2
# DEP-01 to DEP-08, TDN-01 to TDN-03, DB-09, SEC-14; B12: validated with
# fakes, no Azure calls). The deployment scenarios DS-01 to DS-25 run
# against Azure in P2; these cover what the scripts decide on their own.
# Every identifier, name, address and answer here is SYNTHETIC.
#
# Usage: scripts/test-deploy.sh [PART...]
#   PART  preflight, names, settings, assets, teardown, ownership or
#         connect; several run at the same time, and without one, all do
# BB_TEST_BASH=PATH runs the scripts under test with that bash instead,
# such as Homebrew's on macOS.
# Exit 1 when a test fails.
# =====================================================================
# shellcheck disable=SC2016,SC2329 # fakes written as text; tests run through check
set -euo pipefail

# BB_TEST_PART_SECONDS (default 300) limits each part: one still running
# then is stopped, with the test it was in, so a wait that never ends
# shows where it is instead of running into the CI job's limit.
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
PARTS=(preflight names settings assets teardown ownership connect)
for each in "$@"; do
  [[ " ${PARTS[*]} " == *" $each "* ]] || { echo "No part $each." >&2; exit 2; }
done
PART=${1:-}
if (($# != 1)); then
  logs=$(mktemp -d)
  trap 'rm -rf -- "${logs:?}"' EXIT
  limit=${BB_TEST_PART_SECONDS:-300}
  # stop_tree PID: stop PID and every process under it, listed first so
  # that none starts another in between.
  tree() { local child; echo "$1"; for child in $(pgrep -P "$1" || true); do tree "$child"; done; }
  stop_tree() { local all; mapfile -t all < <(tree "$1"); kill "${all[@]}" 2>/dev/null || true; }
  failed=0 pids=() watchers=()
  parts=("$@")
  (($#)) || parts=("${PARTS[@]}")
  for each in "${parts[@]}"; do
    BB_TEST_CURRENT=$logs/$each.current "$BASH" "${BASH_SOURCE[0]}" "$each" >"$logs/$each" 2>&1 &
    pid=$!
    pids+=("$pid")
    (sleep "$limit" && touch "$logs/$each.stopped" && stop_tree "$pid") &
    watchers+=("$!")
  done
  for i in "${!parts[@]}"; do
    each=${parts[$i]} status=0
    wait "${pids[$i]}" || status=$?
    stop_tree "${watchers[$i]}"
    cat "$logs/$each"
    if [[ -e $logs/$each.stopped ]]; then
      echo "FAIL part $each: stopped after $limit seconds, in: $(cat "$logs/$each.current" 2>/dev/null || echo setup)"
    elif ((status)) && ! grep -q "^FAIL " "$logs/$each"; then
      echo "FAIL part $each"
    fi
    ((status == 0)) || failed=1
  done
  exit "$failed"
fi
part() { [[ $PART == "$1" ]]; }
DEPLOY=$ROOT/deploy/scripts/deploy.sh
TEARDOWN=$ROOT/deploy/scripts/teardown.sh
CONNECT=$ROOT/deploy/scripts/db-connect.sh
WORK=$(mktemp -d)
trap 'rm -rf -- "${WORK:?}"' EXIT
FAILED=0

readonly SUB=00000000-0000-0000-0000-000000000000
readonly ME=00000000-0000-0000-0000-00000000000a
readonly ALICE=00000000-0000-0000-0000-00000000000b
readonly TEAM=00000000-0000-0000-0000-00000000000c
readonly TWIN1=00000000-0000-0000-0000-00000000000d
readonly TWIN2=00000000-0000-0000-0000-00000000000e
readonly PIPELINE=00000000-0000-0000-0000-00000000000f
readonly OTHER_SUB=00000000-0000-0000-0000-000000000099
DIGEST=sha256:$(printf '0%.0s' {1..64})
readonly DIGEST
readonly RG_ID=/subscriptions/$SUB/resourceGroups/rg-synthetic
export SUB RG_ID ME PIPELINE

# A synthetic compiled template: deploy.sh reads only the size presets.
jq -n '{variables: {presets: {
  small: {tier: "Free", systemVmSize: "Standard_Synthetic4_v6", vmSize: "Standard_Synthetic2_v6", userMin: 1, userMax: 3, dbSku: "Standard_SyntheticDb", dbTier: "Burstable", dbGiB: 32},
  standard: {tier: "Standard", systemVmSize: "Standard_Synthetic4_v6", vmSize: "Standard_Synthetic4_v6", userMin: 2, userMax: 5, dbSku: "Standard_SyntheticDb", dbTier: "GeneralPurpose", dbGiB: 64},
  large: {tier: "Standard", systemVmSize: "Standard_Synthetic4_v6", vmSize: "Standard_Synthetic4_v6", userMin: 4, userMax: 9, dbSku: "Standard_SyntheticDb", dbTier: "GeneralPurpose", dbGiB: 128}}}}' \
  >"$WORK/main.json"
export BB_TEMPLATE_FILE=$WORK/main.json

mkdir -p "$WORK/bin"
# BB_TEST_BASH: run the scripts under test, and the fakes, with that bash,
# such as Homebrew's on macOS; the tests themselves keep this one.
if [[ -n ${BB_TEST_BASH-} ]]; then
  [[ -x $BB_TEST_BASH ]] || { echo "BB_TEST_BASH is not a program: $BB_TEST_BASH" >&2; exit 2; }
  ln -s "$BB_TEST_BASH" "$WORK/bin/bash"
fi
cat >"$WORK/bin/az" <<'EOF'
#!/usr/bin/env bash
args="$*"
printf '%s\n' "$args" >>"$FAKE/az.log"
# The real CLI refuses --tag with --resource-type or a resource group
# (azure-cli 2.94.0, resource/custom.py, _list_resources_odata_filter_builder).
if [[ $1 == resource && $2 == list && " $args " == *" --tag "* && " $args " =~ \ (--resource-type|-g|--resource-group)\  ]]; then
  echo "ERROR: you cannot use '--tag' with '--resource-type'" >&2; exit 2
fi
# How az rest reports a thing that does not exist, as against one it could not read.
missing() { echo 'ERROR: Not Found({"error":{"code":"Request_ResourceNotFound","message":"Synthetic: no such resource"}})' >&2; exit 1; }
denied() { echo 'ERROR: Forbidden({"error":{"code":"Authorization_RequestDenied","message":"Synthetic: not allowed"}})' >&2; exit 1; }
# What only a role on the subscription may read, and what only one in the directory may.
case "$*" in
  "provider show "* | "vm list-"* | "rest --method post https://management.azure.com/"* | "rest --method post --url https://management.azure.com/"* | \
    "keyvault list-deleted "*"--query "* | "cognitiveservices "*" list-deleted --query "* | "cognitiveservices model list "* | "cognitiveservices usage list "*)
    [[ ! -f $FAKE/sub-denied ]] || denied ;;
  "ad user "* | "ad group "* | *"memberOf/microsoft.graph.directoryRole"*) [[ ! -f $FAKE/directory-denied ]] || denied ;;
  "ad sp show "*) [[ ! -f $FAKE/principal-denied ]] || { echo "ERROR: Insufficient privileges to complete the operation." >&2; exit 1; } ;;
esac
# An action, which the Reader role does not include.
case "$*" in
  *"/Microsoft.DBforPostgreSQL/checkNameAvailability"*) [[ ! -f $FAKE/actions-denied ]] || denied ;;
  "ad user "* | "ad group "*) [[ ! -f $FAKE/signed-out ]] || { echo "ERROR: AADSTS700082: The refresh token has expired. (synthetic)" >&2; exit 1; } ;;
esac
case "$*" in
  "version -o json") jq -n --arg v "$(cat "$FAKE/az-version")" '{"azure-cli": $v}' ;;
  "account show") echo '{}' ;;
  "account show --query id -o tsv") cat "$FAKE/subscription" 2>/dev/null || echo "$SUB" ;;
  "account show --query name -o tsv") echo "Synthetic subscription" ;;
  "account show --query user.type -o tsv") cat "$FAKE/user-type" 2>/dev/null || echo user ;;
  "ad sp show --id "*) echo "$PIPELINE" ;;
  "account show --query user.name -o tsv") echo jane@example.com ;;
  "account list "*) echo "$SUB" ;;
  "account set --subscription "*) echo "${args##*--subscription }" >"$FAKE/subscription" ;;
  "account get-access-token "*) echo synthetic-token ;;
  "bicep version") [[ ! -f $FAKE/no-bicep ]] || exit 1; echo "Bicep CLI version 0.49.2 (synthetic)" ;;
  "ad signed-in-user show --query id -o tsv") echo "$ME" ;;
  "ad user show --id "*) id=${args#ad user show --id }; id=${id% --query*}; jq -e --arg id "$id" 'first(.[] | select(.objectId == $id or .name == $id) | {objectId, name}) // empty' "$FAKE/users.json" || exit 3 ;;
  "ad group show --group "*) id=${args#ad group show --group }; id=${id% --query*}; jq -e --arg id "$id" 'first(.[] | select(.objectId == $id) | {objectId, name}) // empty' "$FAKE/groups.json" || exit 3 ;;
  "ad user list --filter displayName eq '"*) n=${args#ad user list --filter displayName eq \'}; n=${n%\' --query*}; n=${n//\'\'/\'}; jq --arg n "$n" '[.[] | select(.displayName == $n) | {objectId, name, type: "User"}]' "$FAKE/users.json" ;;
  "ad group list --filter displayName eq '"*) n=${args#ad group list --filter displayName eq \'}; n=${n%\' --query*}; n=${n//\'\'/\'}; jq --arg n "$n" '[.[] | select(.name == $n) | {objectId, name, type: "Group"}]' "$FAKE/groups.json" ;;
  "ad app delete --id "*) sed "/^${5#app-}\$/d" "$FAKE/apps" >"$FAKE/apps.new" && mv "$FAKE/apps.new" "$FAKE/apps" ;;
  "provider show -n "*" --query registrationState -o json") grep -qx "$4" "$FAKE/unregistered" 2>/dev/null && echo '"NotRegistered"' || echo '"Registered"' ;;
  "provider show -n "*) echo '["East US 2"]' ;;
  # Without --all the real CLI leaves out a size the subscription may not use.
  "vm list-skus "*) if [[ $* == *" --all "* ]]; then cat "$FAKE/sku.json"; else jq 'map(select(all(.restrictions[]; .type != "Location")))' "$FAKE/sku.json"; fi ;;
  "vm list-usage "*) cat "$FAKE/vm-usage.json" ;;
  "postgres flexible-server list-skus "*) echo '[{"supportedServerEditions": [{"supportedServerSkus": [{"name": "Standard_SyntheticDb"}]}], "supportedServerVersions": [{"name": "18"}]}]' |
    jq --argjson features "$(cat "$FAKE/pg-features.json" 2>/dev/null || echo '[{"name": "OfferRestricted", "status": "Disabled"}, {"name": "ZoneRedundantHa", "status": "Enabled"}]')" '.[0].supportedFeatures = $features' ;;
  "resource show --api-version 2025-08-01 --query {gib"*) [[ ! -f $FAKE/server-denied ]] || denied; cat "$FAKE/server.json" 2>/dev/null || exit 3 ;;
  *"/servicePrincipals/"*"/appRoleAssignedTo"*)
    if [[ $1 == rest && $3 == get ]]; then
      [[ ! -f $FAKE/graph-down ]] || exit 1
      jq '{value: .}' "$FAKE/assigned.json"
    elif [[ -f $FAKE/premium ]]; then
      body=${args##*--body }; body=${body%% -o none}
      jq --argjson b "$body" '. + [$b]' "$FAKE/assigned.json" >"$FAKE/assigned.next" && mv "$FAKE/assigned.next" "$FAKE/assigned.json"
    else
      echo 'Bad Request({"error":{"message":"Synthetic: this tenant cannot assign groups"}})' >&2; exit 1
    fi ;;
  "rest --method post "*)
    name=$(grep -Eo '"(name|subdomainName)":"[^"]*"' <<<"$*" | cut -d'"' -f4)
    grep -qx "$name" "$FAKE/taken" 2>/dev/null && echo false || echo true ;;
  *"/providers/Microsoft.Authorization/permissions"*) scope=${args#*https://management.azure.com}; scope=${scope%%/providers/Microsoft.Authorization*}
    jq --arg s "$scope" '.[$s] // empty' "$FAKE/scoped-permissions.json" 2>/dev/null | grep . || cat "$FAKE/permissions.json" ;;
  *"/oauth2PermissionGrants"*) [[ ! -f $FAKE/graph-down ]] || exit 1; cat "$FAKE/consent.json" ;;
  *"/servicePrincipals/api-principal/appRoleAssignments"*) [[ ! -f $FAKE/graph-down ]] || exit 1; cat "$FAKE/graph-roles.json" ;;
  "rest --method "*"/dnszones/"*"/A/"*) name=${args#*/A/}; name=${name%%\?*}
    zone=${args#*/dnszones/}; zone=$(tr '[:upper:]' '[:lower:]' <<<"${zone%%/*}")
    [[ ! -f $FAKE/zone-denied ]] || denied
    if [[ $3 == get ]]; then
      jq -e --arg n "$name" --arg z "$zone" 'first(.[] | select(.name == $n and (.zone // $z) == $z and (.type | endswith("/A"))) | {properties: {metadata, ARecords: [(.ips // [])[] | {ipv4Address: .}]}})' "$FAKE/records.json" 2>/dev/null || missing
    else
      body=${args##*--body }; body=${body%% -o none}
      [[ -f $FAKE/records.json ]] || echo '[]' >"$FAKE/records.json"
      jq -c --arg n "$name" --arg z "$zone" --argjson b "$body" 'map(select((.name == $n and (.zone // $z) == $z and (.type | endswith("/A"))) | not))
        + [{name: $n, zone: $z, type: "Microsoft.Network/dnszones/A", ips: [$b.properties.ARecords[].ipv4Address], metadata: $b.properties.metadata}]' "$FAKE/records.json" >"$FAKE/rr" && mv "$FAKE/rr" "$FAKE/records.json"
    fi ;;
  *"memberOf/microsoft.graph.directoryRole"*) cat "$FAKE/roles.json" ;;
  *"authorizationPolicy"*) echo true ;;
  *"/v1.0/organization?"*) cat "$FAKE/domains.json" 2>/dev/null || exit 1 ;;
  *"applications(uniqueName="*) app=$(grep -Eo "uniqueName='[^']*'" <<<"$*" | cut -d"'" -f2)
    [[ ! -f $FAKE/graph-denied ]] || denied
    grep -qx "$app" "$FAKE/apps" 2>/dev/null || missing
    jq -n --arg n "$app" --argjson tags "$(cat "$FAKE/app-tags.json" 2>/dev/null || jq -nc --arg s "$RG_ID" '["breaking-b-deployment=breakingbsyn", "breaking-b-scope=" + ($s | ascii_downcase)]')" \
      '{id: ("app-" + $n), appId: ("client-" + $n), displayName: $n, tags: $tags}' ;;
  *"/v1.0/applications/app-"*) app=${args#*/applications/app-}
    [[ ! -f $FAKE/graph-denied ]] || denied
    grep -qx "${app%%\?*}" "$FAKE/apps" 2>/dev/null || missing
    echo '{"id": "synthetic"}' ;;
  *"/directory/deletedItems/microsoft.graph.application?"*) cat "$FAKE/deleted-apps" 2>/dev/null || echo '{"value": []}' ;;
  *"/Microsoft.Consumption/budgets?"*) [[ ! -f $FAKE/budgets-denied ]] || denied
    cat "$FAKE/budgets.json" 2>/dev/null || echo '{"value": []}' ;;
  "rest --method delete "*"/microsoft.consumption/budgets/"*) id=${args#*https://management.azure.com}; id=${id%%\?*}; echo "$id" >>"$FAKE/deleted"
    jq --arg id "$id" '.value |= map(select((.id | ascii_downcase) != $id))' "$FAKE/budgets.json" >"$FAKE/b" && mv "$FAKE/b" "$FAKE/budgets.json" ;;
  "rest --method delete "*) echo "$*" >>"$FAKE/purged" ;;
  "keyvault list-deleted "*"--query "*) echo '[]' ;;
  "keyvault list-deleted "*) cat "$FAKE/deleted-vaults" 2>/dev/null || echo '[]' ;;
  "keyvault certificate show "*) exit 3 ;;
  "keyvault certificate import "*)
    if [[ -f $FAKE/vault-forbidden-once ]]; then rm "$FAKE/vault-forbidden-once"; echo "ERROR: (Forbidden) Caller is not authorized to perform action on resource. (synthetic)" >&2; exit 1; fi
    if [[ -f $FAKE/import-error ]]; then cat "$FAKE/import-error" >&2; exit 1; fi ;;
  "keyvault purge "* | "cognitiveservices account purge "*) ;;
  "cognitiveservices account list-deleted --query "*) echo '[]' ;;
  "cognitiveservices account list-deleted "*) cat "$FAKE/deleted-accounts" 2>/dev/null || echo '[]' ;;
  "cognitiveservices model list "*) cat "$FAKE/models.json" ;;
  "cognitiveservices usage list "*) cat "$FAKE/ai-usage.json" ;;
  "group exists -n rg-synthetic") cat "$FAKE/group-exists" ;;
  "group exists -n rg-synthetic-nodes") [[ ! -f $FAKE/nodes-denied ]] || denied
    [[ -f $FAKE/nodes-gone ]] && echo false || echo true ;;
  "group exists -n "*) echo false ;;
  "group show -n rg-synthetic --query location -o tsv") echo eastus2 ;;
  "group show -n rg-synthetic --query tags."*) cat "$FAKE/created-by" 2>/dev/null || true ;;
  "group create "*) echo true >"$FAKE/group-exists" ;;
  "group delete "*) touch "$FAKE/nodes-gone"; echo false >"$FAKE/group-exists"; echo '[]' >"$FAKE/resources.json" ;;
  "deployment group create "*) file=${args##*--parameters @}; cp "${file%% *}" "$FAKE/params.json"
    # What a deployment leaves in the group: its Key Vault first, then, unless it fails, its cluster.
    name=$(jq -r .parameters.name.value "$FAKE/params.json"); id=$(jq -r .parameters.deploymentId.value "$FAKE/params.json")
    add() { jq -c --arg id "$RG_ID/providers/$1" --arg d "$id" 'map(select(.id != $id)) + [{id: $id, tagged: true, deployment: $d}]' "$FAKE/resources.json" 2>/dev/null >"$FAKE/r" ||
      jq -nc --arg id "$RG_ID/providers/$1" --arg d "$id" '[{id: $id, tagged: true, deployment: $d}]' >"$FAKE/r"; mv "$FAKE/r" "$FAKE/resources.json"; }
    add "Microsoft.KeyVault/vaults/kv-$name"
    add "Microsoft.ManagedIdentity/userAssignedIdentities/id-$name-gateway"
    # A failed run replaces the record of the one before it, and has no outputs.
    [[ ! -f $FAKE/deploy-fails ]] || { echo null >"$FAKE/deployed"; echo "Synthetic: the deployment failed" >&2; exit 1; }
    add "Microsoft.ContainerService/managedClusters/aks-$name"
    jq --slurpfile p "$FAKE/params.json" '.attention.value = $p[0].parameters.attention.value' "$FAKE/outputs.json" >"$FAKE/deployed" ;;
  "deployment group what-if "*) ;;
  "deployment group show "*"--query name -o json") [[ ! -f $FAKE/record-denied ]] || denied; [[ -f $FAKE/deployed ]] || exit 3; echo '"deployed"' ;;
  "deployment group show "*"--query {outputs: properties.outputs, parameters: properties.parameters} -o json")
    jq --slurpfile p "$FAKE/params.json" '{outputs: ., parameters: $p[0].parameters}' "$FAKE/deployed" ;;
  "deployment group show "*"--query properties.outputs.owned.value.directoryObjects -o json") jq .owned.value.directoryObjects "$FAKE/deployed" ;;
  "deployment group list "*) cat "$FAKE/deployments.json" 2>/dev/null || echo '[]' ;;
  "deployment group show "*"--query properties.outputs -o json") cat "$FAKE/deployed" 2>/dev/null || exit 3 ;;
  "deployment group show "*"--query properties.provisioningState -o tsv") cat "$FAKE/deployment-state" 2>/dev/null || echo Failed ;;
  "deployment group show "*"--query properties.parameters -o json") jq .parameters "$FAKE/params.json" ;;
  "aks show "*"--query id -o tsv") echo "$RG_ID/providers/Microsoft.ContainerService/managedClusters/aks-synthetic" ;;
  "aks show --ids "*"--query nodeResourceGroup -o json") echo '"rg-synthetic-nodes"' ;;
  "aks show "*"authorizedIpRanges"*) [[ -f $FAKE/ranges-unreadable && -f $FAKE/pod.yaml ]] && exit 1; cat "$FAKE/ranges.json" ;;
  "aks show "*"provisioningState"*) echo Succeeded ;;
  "aks show "*"--query powerState.code -o tsv") cat "$FAKE/power" 2>/dev/null || echo Running ;;
  "aks show "*"agentPoolProfiles[].{name: name, vmSize: vmSize, count: count, zones: availabilityZones}"*)
    [[ ! -f $FAKE/cluster-denied ]] || denied
    { cat "$FAKE/pools.json" 2>/dev/null ||
      jq -c '(if .parameters.zoneRedundant.value then ["1", "2", "3"] else null end) as $zones
        | [{name: "system", vmSize: "Standard_Synthetic4_v6", count: 2, zones: $zones}, {name: "user", vmSize: (if .parameters.size.value | IN("standard", "large") then "Standard_Synthetic4_v6" else "Standard_Synthetic2_v6" end), count: 1, zones: $zones}]' "$FAKE/params.json"; } |
      jq -c --arg power "$(cat "$FAKE/power" 2>/dev/null || echo Running)" '{power: $power, pools: .}' ;;
  "aks update "*) value=${args##*--api-server-authorized-ip-ranges }; value=${value%% *}
    jq -Rc 'split(",")' <<<"$value" >"$FAKE/ranges.json"; echo "$value" >>"$FAKE/range-history"
    if [[ -f $FAKE/update-fails-once ]]; then rm "$FAKE/update-fails-once"; exit 1; fi ;;
  "aks get-credentials "*) ;;
  "role assignment list --scope "*"--assignee "*) ;;
  "role assignment list --scope "*) cat "$FAKE/namespace-assignments.json" 2>/dev/null || echo '[]' ;;
  "role assignment create "*) ;;
  "role assignment delete "*) echo "${args#*--ids }" | cut -d' ' -f1 >>"$FAKE/roles-deleted"; [[ ! -f $FAKE/role-delete-fails ]] ;;
  "rest --method get --url https://management.azure.com/"*"/roleAssignments/"*) id=${args#*https://management.azure.com}; id=${id%%\?*}
    if [[ ! -f $FAKE/role-delete-fails ]] && grep -qxF "$id" "$FAKE/roles-deleted" 2>/dev/null; then missing; fi
    echo '{"id": "synthetic"}' ;;
  "resource show --ids "*"/fluxConfigurations/"*) echo Compliant ;;
  "resource list --resource-type Microsoft.ContainerService/managedClusters -o json") cat "$FAKE/clusters.json" ;;
  "resource list -g rg-synthetic -o json") jq -c 'map(select(.id | ascii_downcase | contains("/resourcegroups/rg-synthetic/"))) | map({id, name: (.id | split("/") | last),
      tags: (if .tagged then {"breaking-b-deployment": (.deployment // "breakingbsyn")} else {} end)})' "$FAKE/resources.json" 2>/dev/null || echo '[]' ;;
  "resource list --tag "*) jq -c '[.[] | select(.tagged)] | map(.id)' "$FAKE/resources.json" | {
      if [[ $* == *"-o tsv"* ]]; then jq -r '.[]'; else cat; fi; } ;;
  "resource list -g rg-synthetic --query [].id -o json") jq -c 'map(.id)' "$FAKE/resources.json" ;;
  "resource delete --ids "*) id=$4; echo "$id" >>"$FAKE/deleted"
    [[ $id != *managedclusters* ]] || touch "$FAKE/nodes-gone"
    jq -c --arg id "$id" 'map(select((.id | ascii_downcase) != ($id | ascii_downcase)))' "$FAKE/resources.json" >"$FAKE/r" && mv "$FAKE/r" "$FAKE/resources.json" ;;
  "resource show --ids "*"/dnszones/"*"--query name -o tsv") n=${args#*/dnszones/}; echo "${n%% *}" ;;
  "resource show --api-version "*"isConfigPendingRestart"*) cat "$FAKE/pending" 2>/dev/null || echo false ;;
  "postgres flexible-server restart "*) ;;
  "network dns record-set a delete "*) n=${args#*-n }; n=${n%% *}; jq -c --arg n "$n" 'map(select(.name != $n or (.type | endswith("/A") | not)))' "$FAKE/records.json" >"$FAKE/rr" && mv "$FAKE/rr" "$FAKE/records.json" ;;
  "network dns record-set a list "*) [[ ! -f $FAKE/zone-denied ]] || denied
    zone=${args#*-z }; zone=${zone%% *}
    [[ ! -f $FAKE/zone-denied-$zone ]] || denied
    jq --arg z "$zone" '[.[] | select((.zone // $z) == $z and (.type | endswith("/A"))) | {name, metadata, aRecords: [(.ips // [])[] | {ipv4Address: .}]}]' "$FAKE/records.json" 2>/dev/null || echo '[]' ;;
  "network dns record-set list "*) cat "$FAKE/records.json" 2>/dev/null || echo '[]' ;;
  "network dns record-set a show "*) n=${args#*-n }; n=${n%% *}
    jq -e --arg n "$n" 'first(.[] | select(.name == $n and (.type | endswith("/A"))) | {aRecords: [(.ips // [])[] | {ipv4Address: .}]})' "$FAKE/records.json" 2>/dev/null || exit 3 ;;
  "network dns record-set a remove-record "*) n=${args#*-n }; n=${n%% *}; ip=${args#*-a }; ip=${ip%% *}; zone=${args#*-z }; zone=${zone%% *}
    jq -c --arg n "$n" --arg ip "$ip" --arg z "$zone" 'map(if .name == $n and (.zone // $z) == $z and (.type | endswith("/A")) then .ips -= [$ip] else . end)
      | map(select((.name == $n and (.type | endswith("/A")) and (.ips | length) == 0) | not))' "$FAKE/records.json" >"$FAKE/rr" && mv "$FAKE/rr" "$FAKE/records.json" ;;
  "network public-ip list "*) [[ ! -f $FAKE/gateway-denied ]] || denied
    [[ ! -f $FAKE/no-address ]] || { echo '[]'; exit; }
    jq -n '[{ipAddress: "203.0.113.10", tags: {"k8s-azure-service": "breaking-b/breaking-b-approuting-istio"}}]' ;;
  *) echo "fake az: unexpected call: $*" >&2; exit 9 ;;
esac
EOF
cat >"$WORK/bin/kubectl" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$FAKE/kubectl.log"
case "$*" in
  *" get deployment breaking-b-api "*)
    n=$(($(cat "$FAKE/get-tries" 2>/dev/null || echo 0) + 1)); echo "$n" >"$FAKE/get-tries"
    if ((n <= $(cat "$FAKE/get-fails" 2>/dev/null || echo 0))); then echo "Unable to connect to the server: i/o timeout" >&2; exit 1; fi
    echo "ghcr.io/synthetic/breaking-b@sha256:synthetic" ;;
  *" apply -f -") cat >"$FAKE/pod.yaml" ;;
  *" wait "*) [[ ! -f $FAKE/pod-fails ]] ;;
  *" port-forward "*) echo "$$" >"$FAKE/forward.pid"; echo "Forwarding from 127.0.0.1:15432 -> 5432"
    # kubectl stops on an interrupt, though a shell starts its background programs ignoring one.
    exec perl -e '$SIG{INT} = "DEFAULT"; sleep 30' ;;
  *) ;;
esac
EOF
cat >"$WORK/bin/psql" <<'EOF'
#!/usr/bin/env bash
[[ $1 == --version ]] && { echo "psql (PostgreSQL) 17.2"; exit 0; }
printf '%s\n' "$@" >"$FAKE/psql.args"
[[ -n ${PGPASSWORD:-} ]] && echo "password from token: yes" >>"$FAKE/psql.args"
if [[ -f $FAKE/interrupt ]]; then
  # Ctrl+C: the terminal signals psql's whole process group; psql cancels the query and goes on.
  trap 'echo cancelled >>"$FAKE/psql.args"' INT
  kill -INT -- "-$(ps -o pgid= -p $$ | tr -d ' ')"
  sleep 0.2
  kill -0 "$(cat "$FAKE/forward.pid")" && echo "tunnel still open" >>"$FAKE/psql.args"
fi
exit 0
EOF
printf '#!/usr/bin/env bash\nprintf "%%s\\n" "$*" >>"$FAKE/kubelogin.log"\n' >"$WORK/bin/kubelogin"
printf '#!/usr/bin/env bash\necho 203.0.113.7\n' >"$WORK/bin/dig"
printf '#!/usr/bin/env bash\nexit 7\n' >"$WORK/bin/curl"
# Not through the link to the bash under test: its mode is not ours to change.
for fake in "$WORK"/bin/*; do [[ -L $fake ]] || chmod +x "$fake"; done

# A fresh fake world: a new resource group, quota and permission enough,
# names free, and a tenant without Microsoft Entra ID P1 or P2.
world() {
  FAKE=$(mktemp -d "$WORK/case.XXXXXX")
  export FAKE HOME=$FAKE
  echo 2.94.0 >"$FAKE/az-version"
  echo false >"$FAKE/group-exists"
  jq -n '[{name: "Standard_Synthetic2_v6", family: "standardSyntheticFamily", restrictions: [], locationInfo: [{zones: ["1","2","3"]}], capabilities: [{name: "vCPUs", value: "2"}, {name: "MemoryGB", value: "8"}]},
    {name: "Standard_Synthetic4_v6", family: "standardSyntheticFamily", restrictions: [], locationInfo: [{zones: ["1","2","3"]}], capabilities: [{name: "vCPUs", value: "4"}, {name: "MemoryGB", value: "16"}]}]' >"$FAKE/sku.json"
  jq -n '[{name: {value: "standardSyntheticFamily", localizedValue: "Standard Synthetic Family vCPUs"}, currentValue: 0, limit: 100}, {name: {value: "cores", localizedValue: "Total Regional vCPUs"}, currentValue: 0, limit: 100}]' >"$FAKE/vm-usage.json"
  echo '{"value": [{"actions": ["*"], "notActions": []}]}' >"$FAKE/permissions.json"
  echo '["Application Administrator"]' >"$FAKE/roles.json"
  echo '["contoso.onmicrosoft.com", "Example.com"]' >"$FAKE/domains.json"
  echo '[]' >"$FAKE/assigned.json"
  echo '{"value": [{"consentType": "AllPrincipals", "scope": "app.access"}, {"consentType": "AllPrincipals", "scope": "email offline_access openid profile"}]}' >"$FAKE/consent.json"
  echo '{"value": [{"appRoleId": "9a5d68dd-52b0-4cc2-bd40-abcf44ac3a30"}]}' >"$FAKE/graph-roles.json"
  jq -n --arg a "$ALICE" '[{objectId: $a, name: "alice@example.com", displayName: "Alice Synthetic"}]' >"$FAKE/users.json"
  jq -n --arg t "$TEAM" --arg t1 "$TWIN1" --arg t2 "$TWIN2" \
    '[{objectId: $t, name: "Synthetic team"}, {objectId: $t1, name: "Synthetic twins"}, {objectId: $t2, name: "Synthetic twins"}]' >"$FAKE/groups.json"
  jq -n '[("gpt-6-luna", "gpt-6-sol", "text-embedding-3-small") as $m
    | {model: {name: $m, version: "1", format: "OpenAI", isDefaultVersion: true, skus: [{name: "DataZoneStandard", usageName: ("OpenAI.DataZoneStandard." + $m)}]}}]' >"$FAKE/models.json"
  jq -n '[("gpt-6-luna", "gpt-6-sol", "text-embedding-3-small") as $m | {name: {value: ("OpenAI.DataZoneStandard." + $m)}, currentValue: 0, limit: 100}]' >"$FAKE/ai-usage.json"
  jq -n --arg rg "$RG_ID" '{
    size: {value: "small"}, clusterName: {value: "aks-synthetic"}, nodeResourceGroup: {value: "rg-synthetic-nodes"},
    keyVault: {value: "kv-synthetic"}, mcpClientId: {value: "mcp-client-synthetic"}, databaseHost: {value: "psql-synthetic.postgres.database.azure.com"}, databaseName: {value: "breakingb"},
    attention: {value: []}, identities: {value: [{unit: "api", principalId: "api-principal"}, {unit: "gateway", principalId: "gateway-principal"}]}, appRoles: {value: {principalId: "sp-synthetic", Admin: "role-admin", User: "role-user"}},
    grafanaPrincipalId: {value: "sp-grafana"},
    urls: {value: {app: "https://bb.example.com/", api: "https://bb.example.com/api/v1", mcp: "https://bb.example.com/mcp", grafana: "https://bb-grafana.example.com/"}},
    owned: {value: {resources: [($rg + "/providers/Microsoft.ContainerService/managedClusters/aks-synthetic"),
      ($rg + "/providers/Microsoft.DBforPostgreSQL/flexibleServers/psql-synthetic")], directoryObjects: [],
      roleAssignments: ["/subscriptions/synthetic-dns/providers/Microsoft.Authorization/roleAssignments/dns"]}}}' >"$FAKE/outputs.json"
  CONFIG=$FAKE/deploy.env
  : >"$CONFIG"
}

deploy() { (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --config "$CONFIG" --resource-group rg-synthetic \
  --hostname bb.example.com --release v1.2.3 --image-digest "$DIGEST" "$@") >"$FAKE/out" 2>&1; }
param() { jq -c --arg k "$1" '.parameters[$k].value' "$FAKE/params.json"; }
created() { grep -cE "^(group|deployment group|role assignment) create " "$FAKE/az.log" || true; }

pass() { printf 'ok   %s\n' "$1"; }
fail() { printf 'FAIL %s\n' "$1"; sed 's/^/     /' "$FAKE/out"; FAILED=1; }
check() {
  printf '%s\n' "$1" >"${BB_TEST_CURRENT:-/dev/null}"
  if "${@:2}"; then pass "$1"; else fail "$1"; fi
}
lower() { tr '[:upper:]' '[:lower:]' <<<"$1"; }

mkdir "$WORK/bundle"
RELEASE_COMMIT=$(printf 'c%.0s' {1..40})
CHART_DIGEST=sha256:$(printf 'a%.0s' {1..64})
readonly CHART_DIGEST
"$ROOT/scripts/build/bundle-deploy.sh" --release v9.8.7 --commit "$RELEASE_COMMIT" --digest "$DIGEST" --chart-digest "$CHART_DIGEST" --repository synthetic-owner/breaking-b.fork \
  --template "$WORK/main.json" --out "$WORK/bundle" >/dev/null

# An app registration with this deployment's name, from another subscription.
other_app() {
  printf 'breaking-b-breakingbsyn\nbreaking-b-breakingbsyn-mcp\n' >"$FAKE/apps"
  jq -nc --arg s "$OTHER_SUB" '["breaking-b-deployment=breakingbsyn", "breaking-b-scope=/subscriptions/" + $s + "/resourcegroups/rg-synthetic"]' >"$FAKE/app-tags.json"
}

# subscription_budget KEY GROUP: one budget of this name on the subscription, counting GROUP and its nodes.
subscription_budget() {
  jq -n --arg s "/subscriptions/$SUB" --arg key "$1" --arg group "$2" '{value: [{id: ($s + "/providers/Microsoft.Consumption/budgets/budget-breakingbsyn"), name: "budget-breakingbsyn",
    properties: {timePeriod: {startDate: "2026-03-01T00:00:00Z"}, filter: {dimensions: {name: "ResourceGroupName", operator: "In", values: [$group, "rg-synthetic-nodes"]}}, notifications: {($key): {}}}}]}' >"$FAKE/budgets.json"
}

# no_subscription_rights: allowed everything in the resource group, and to create groups, but no budget on the subscription.
no_subscription_rights() {
  jq -n --arg s "/subscriptions/$SUB" '{($s): {value: [{actions: ["Microsoft.Resources/*", "Microsoft.ContainerService/*", "Microsoft.Authorization/*"], notActions: []}]}}' >"$FAKE/scoped-permissions.json"
}

# budgets OURS: one budget of this name in the group.
budgets() {
  jq -n --arg rg "$RG_ID" --arg key "$1" '{value: [{id: ($rg + "/providers/Microsoft.Consumption/budgets/budget-breakingbsyn"), name: "budget-breakingbsyn", properties: {notifications: {($key): {}}}}]}' >"$FAKE/budgets.json"
}

owned_world() {
  world
  echo true >"$FAKE/group-exists"
  deploy --yes --name breakingbsyn >/dev/null
  printf 'breaking-b-breakingbsyn\nbreaking-b-breakingbsyn-mcp\n' >"$FAKE/apps"
  jq -n --arg rg "$RG_ID" '[
    {id: ($rg + "/providers/Microsoft.ContainerService/managedClusters/aks-synthetic"), tagged: true},
    {id: ($rg + "/providers/Microsoft.DBforPostgreSQL/flexibleServers/psql-synthetic"), tagged: true},
    {id: ($rg + "/providers/Microsoft.KeyVault/vaults/kv-breakingbsyn"), tagged: true}]' >"$FAKE/resources.json"
  rm -f "$FAKE/az.log"
}
teardown() { (cd "$FAKE" && BB_NODE_GROUP_WAITS=1 BB_NODE_GROUP_SLEEP=0 PATH="$WORK/bin:$PATH" "$TEARDOWN" --resource-group rg-synthetic --deployment-id breakingbsyn "$@") >"$FAKE/out" 2>&1; }
zone=/subscriptions/synthetic-dns/resourceGroups/rg-dns/providers/Microsoft.Network/dnszones/example.com

# --- deploy.sh -----------------------------------------------------
if part preflight; then

world
t1() {
  deploy --yes --name breakingbsyn &&
    grep -q "^group create -n rg-synthetic -l eastus2 --tags app=breaking-b breaking-b-deployment=breakingbsyn breaking-b-created-by=breakingbsyn " "$FAKE/az.log" &&
    [[ $(param createdResourceGroup) == true && $(param size) == '"small"' && $(param aiEnabled) == false ]] &&
    [[ $(param admins) == "[{\"objectId\":\"$ME\",\"type\":\"User\"}]" && $(param grantConsent) == true ]] &&
    [[ $(param budgetAmount) == 600 && $(param budgetEmails) == '["jane@example.com"]' ]] &&
    grep -q "^role assignment create --scope .*/managedClusters/aks-synthetic/namespaces/breaking-b --assignee-object-id $ME .*--role Azure Kubernetes Service RBAC Writer --description breaking-b-deployment=breakingbsyn" "$FAKE/az.log" &&
    grep -q "Resource group: rg-synthetic" "$FAKE/out" && grep -q "teardown.sh --resource-group rg-synthetic --deployment-id breakingbsyn" "$FAKE/out" &&
    grep -q "Name prefix: breakingbsyn (deploy.sh --name" "$FAKE/out" &&
    for section in "1. Addresses" "2. Sign-in" "3. First data load" "4. Next step" "5. Deployment" "6. Cost and control" "7. Database access" "8. Needs attention"; do
      grep -q "^$section" "$FAKE/out" || return 1
    done &&
    grep -q "point bb.example.com and bb-grafana.example.com to 203.0.113.10 (an A record each)" "$FAKE/out" &&
    grep -q "Import the certificate for bb.example.com and bb-grafana.example.com" "$FAKE/out" &&
    grep -q "^   API: .*https://bb.example.com/api/v1 (how to use it: Administration > Status" "$FAKE/out" && ! grep -qi "openapi\|health/ready" "$FAKE/out" &&
    grep -q "^3. First data load" "$FAKE/breaking-b-breakingbsyn.txt"
}
check "--yes deploys with defaults: tags the new group, makes the deployer Admin, prints and saves every summary section (DEP-06, DS-01, DS-04)" t1

world
t1d() { deploy --yes --name breakingbsyn && [[ $(param hostnameVerified) == true ]] && grep -q "client ID for MCP clients: mcp-client-synthetic" "$FAKE/out" && ! grep -q "not on a domain verified" "$FAKE/out"; }
t1g() { [[ $(param mcpClientCallbacks | jq -r '.[0]') == http://127.0.0.1/callback/$(printf %s https://bb.example.com/mcp | node -e 'process.stdout.write(require("crypto").createHash("sha256").update(require("fs").readFileSync(0)).digest("base64url").slice(0, 12))') ]]; }
check "a hostname under a domain verified in the tenant gets the https identifier MCP sign-in needs, and the summary the client ID (ADR 0011, MCP-05)" t1d
check "the address Codex signs in at for this deployment is registered (ADR 0011, MCP-06)" t1g

world
echo '["contoso.onmicrosoft.com"]' >"$FAKE/domains.json"
t1e() { deploy --yes --name breakingbsyn && [[ $(param hostnameVerified) == false ]] && grep -q "bb.example.com is not on a domain verified in this Entra tenant" "$FAKE/out"; }
check "a hostname on an unverified domain deploys, with a warning that MCP clients cannot sign in interactively (ADR 0011)" t1e

world
rm "$FAKE/domains.json"
t1f() {
  deploy --yes --name breakingbsyn && [[ $(param hostnameVerified) == false ]] && grep -q "Could not read this tenant's verified domains, so whether bb.example.com is on one is not known" "$FAKE/out" &&
    ! grep -q "is not on a domain verified" "$FAKE/out" || return 1
  # An update takes the sign-in from nobody for a read that failed, unless the hostname is another.
  echo '["example.com"]' >"$FAKE/domains.json"
  deploy --yes --name breakingbsyn && [[ $(param hostnameVerified) == true ]] || return 1
  rm "$FAKE/domains.json"
  deploy --yes --name breakingbsyn && [[ $(param hostnameVerified) == true ]] && grep -q "MCP clients keep their sign-in" "$FAKE/out" || return 1
  deploy --yes --name breakingbsyn --hostname new.example.com && [[ $(param hostnameVerified) == false ]]
}
check "when the verified domains cannot be read, a new hostname is treated as unverified and an update keeps its sign-in (ADR 0011)" t1f

world
t2() {
  printf 'BREAKINGB_SIZE=large\nBREAKINGB_LOCATION=eastus2\n' >"$CONFIG"
  BREAKINGB_SIZE=standard deploy --yes --name breakingbsyn && [[ $(param size) == '"standard"' ]] || return 1
  BREAKINGB_SIZE=standard deploy --yes --name breakingbsyo --size small && [[ $(param size) == '"small"' ]] || return 1
  deploy --yes --name breakingbsyp && [[ $(param size) == '"large"' ]]
}
check "flags win over environment variables, which win over the config file (DEP-03, DS-03)" t2

world
t3() { ! deploy --yes --name breakingbsyn --no-deployer-admin && [[ $(created) == 0 ]] && grep -q "nobody would be an Admin" "$FAKE/out"; }
check "--no-deployer-admin without other Admins refuses before anything is created (IAM-04, DS-10)" t3

world
jq '.[0].currentValue = 98' "$FAKE/vm-usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/vm-usage.json"
# Small starts two 4-vCPU system nodes and one 2-vCPU app node: 10 vCPUs.
t4() { ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "too little vCPU quota in eastus2 for the small size. Nothing was changed" "$FAKE/out" &&
  grep -qF -e "- Standard Synthetic Family vCPUs: 120. It needs 10 to start, and 2 are free." "$FAKE/out" && grep -q "Ask for more quota, which costs nothing: Azure portal > Quotas > Compute" "$FAKE/out" &&
  grep -q "Or choose another --location\.$" "$FAKE/out" && ! grep -q -- "--node-generation" "$FAKE/out"; }
check "too little vCPU quota stops before anything is created, saying how to fix it (DEP-04, DS-05)" t4

world
jq 'map(if .name.value == "standardSyntheticFamily" then .name.value = "standardOtherNameFamily" else . end)' "$FAKE/vm-usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/vm-usage.json"
t4n() { deploy --yes --name breakingbsyn && [[ $(created) != 0 ]] && [[ $(param attention) == *"Could not check your quota for the Standard_Synthetic2_v6 machines in eastus2: Azure's list of quotas has none named standardSyntheticFamily."* ]]; }
check "a quota Azure lists under another name is not read as zero (DEP-04)" t4n

# Azure offers the same sizes in each generation, each with a quota of its own.
generations() {
  jq 'map(., (. as $size | ("v5", "v7") as $g | $size | .name |= sub("v6$"; $g) | .family = "standardSynthetic\($g)Family"))' "$FAKE/sku.json" >"$FAKE/s" && mv "$FAKE/s" "$FAKE/sku.json"
  # Azure's quotas spell a family in another case, here v7's.
  jq --argjson v5 "$1" --argjson v7 "$2" '.[0].limit = 0 | . + [{name: {value: "standardSyntheticv5Family", localizedValue: "Standard Synthetic v5 Family vCPUs"}, currentValue: 0, limit: $v5},
    {name: {value: "StandardSYNTHETICv7Family", localizedValue: "Standard Synthetic v7 Family vCPUs"}, currentValue: 0, limit: $v7}]' "$FAKE/vm-usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/vm-usage.json"
}
world
t4g() {
  generations 10 10
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "It can run on v7 machines there" "$FAKE/out" &&
    grep -qF -e "- Standard Synthetic Family vCPUs: 22. It needs 10 to start, and 0 are free." "$FAKE/out" &&
    next=$(sed -n 's/^  \(.*deploy.sh .*\)/\1/p' "$FAKE/out") && [[ $next == *" --node-generation v7" ]] &&
    (cd "$FAKE" && PATH="$WORK/bin:$PATH" bash -c "$next") >"$FAKE/out" 2>&1 && [[ $(param nodeGeneration) == '"v7"' ]] && grep -q "Standard_Synthetic4_v7" "$FAKE/out"
}
check "without quota for its machines, it names a generation that has room and the command that uses it (DEP-04)" t4g

world
t4h() { generations 9 9; ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && ! grep -q -- "--node-generation" "$FAKE/out" && grep -q "Ask for more quota" "$FAKE/out"; }
check "a generation with too little quota to start is not offered (DEP-04)" t4h

world
t4i() {
  generations 50 50
  jq 'map(select(.name | endswith("v6") | not))' "$FAKE/sku.json" >"$FAKE/s" && mv "$FAKE/s" "$FAKE/sku.json"
  ! deploy --yes --name breakingbsyn && grep -q "Standard_Synthetic4_v6 is not offered in eastus2. Nothing was changed" "$FAKE/out" && grep -q "It can run on v7 machines there" "$FAKE/out" && ! grep -q "more quota" "$FAKE/out"
}
check "where the region has no such machines, a generation it has is offered (DEP-04)" t4i

world
t4j() {
  generations 50 50
  deploy --yes --name breakingbsyn --node-generation v5 && [[ $(param nodeGeneration) == '"v5"' ]] || return 1
  # An update keeps its machines, and refuses others.
  echo '[{"name": "system", "vmSize": "Standard_Synthetic4_v5", "count": 2}, {"name": "user", "vmSize": "Standard_Synthetic2_v5", "count": 1}]' >"$FAKE/pools.json"
  deploy --yes --name breakingbsyn && [[ $(param nodeGeneration) == '"v5"' ]] || return 1
  ! deploy --yes --name breakingbsyn --node-generation v7 && grep -q "The cluster runs on v5 machines.*Use --node-generation v5" "$FAKE/out"
}
check "an update keeps the machines the cluster was made with (DEP-04)" t4j

world
jq '.[0].currentValue = 84' "$FAKE/vm-usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/vm-usage.json"
# Its maximum is three system nodes and three app nodes: 18 vCPUs.
t5() { deploy --yes --name breakingbsyn && [[ $(param attention) == *"Autoscaling can reach 18 vCPUs, and 16 of Standard Synthetic Family vCPUs in eastus2 are free, so it stops below its maximum. To cover it, raise Standard Synthetic Family vCPUs to 106 in Azure portal > Quotas > Compute."* ]]; }
check "quota for the start but not the autoscaling maximum deploys and records the shortfall for the summary" t5

world
jq '.[0].currentValue = 88' "$FAKE/vm-usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/vm-usage.json"
# An automatic upgrade adds a node first: 4 vCPUs more than the 10 in use, of which 2 are free.
t5n() { deploy --yes --name breakingbsyn && [[ $(param attention) == *"need room for one more node (4 vCPUs), and only 2 of Standard Synthetic Family vCPUs in eastus2 stay free, so upgrades will fail and autoscaling cannot add nodes. In Azure portal > Quotas > Compute, raise Standard Synthetic Family vCPUs to at least 102, or 110 to cover autoscaling too."* ]]; }
check "quota without room for the node an automatic upgrade adds is said, with how much to request (DEP-04)" t5n

world
jq '(.[] | select(.name == "Standard_Synthetic2_v6") | .restrictions) = [{type: "Location", reasonCode: "NotAvailableForSubscription"}]' "$FAKE/sku.json" >"$FAKE/s" && mv "$FAKE/s" "$FAKE/sku.json"
t5r() { ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "Standard_Synthetic2_v6 is restricted for this subscription in eastus2" "$FAKE/out"; }
check "a node size the subscription may not use says so, not that the region lacks it (DEP-04)" t5r

world
t5p() {
  echo '[{"name": "OfferRestricted", "status": "Enabled"}]' >"$FAKE/pg-features.json"
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "Azure does not let this subscription create PostgreSQL servers in eastus2. Choose another --location" "$FAKE/out" || return 1
  echo '[{"name": "OfferRestricted", "status": "Disabled"}, {"name": "ZoneRedundantHa", "status": "Disabled"}]' >"$FAKE/pg-features.json"
  ! deploy --yes --name breakingbsyn --size standard --zone-redundant on && [[ $(created) == 0 ]] && grep -q "Azure does not offer a zone-redundant database in eastus2 now" "$FAKE/out" || return 1
  # A server that already stands is updated whatever the region allows now.
  deploy --yes --name breakingbsyn --size standard || return 1
  echo '{"gib": 64, "ha": "ZoneRedundant"}' >"$FAKE/server.json"
  echo '[{"name": "system", "vmSize": "Standard_Synthetic4_v6", "count": 2, "zones": ["1"]}, {"name": "user", "vmSize": "Standard_Synthetic4_v6", "count": 2, "zones": ["1"]}]' >"$FAKE/pools.json"
  echo '[{"name": "OfferRestricted", "status": "Enabled"}, {"name": "ZoneRedundantHa", "status": "Disabled"}]' >"$FAKE/pg-features.json"
  deploy --yes --name breakingbsyn --zone-redundant on
}
check "a region where the subscription may not create the database, or not a zone-redundant one, stops before anything is created (DEP-04, INF-01)" t5p

world
t5d() {
  deploy --yes --name breakingbsyn --size standard && [[ $(param databaseStorageGiB) == 0 ]] && grep -q "PostgreSQL 18 Standard_SyntheticDb, 64 GiB" "$FAKE/out" || return 1
  echo '{"gib": 256, "ha": "Disabled"}' >"$FAKE/server.json"
  deploy --yes --name breakingbsyn --size large && [[ $(param databaseStorageGiB) == 256 ]] &&
    grep -q "256 GiB (its disk now; Azure cannot make it smaller)" "$FAKE/out" || return 1
  touch "$FAKE/server-denied"
  ! deploy --yes --name breakingbsyn && [[ $(grep -c "^deployment group create " "$FAKE/az.log") == 2 ]] && grep -q "Could not read the database server psql-breakingbsyn; nothing was changed" "$FAKE/out"
}
check "an update never asks for a smaller database disk than the server has, which Azure refuses (DEP-02, INF-01)" t5d

world
jq 'map(select(.name != "Standard_Synthetic4_v6"))' "$FAKE/sku.json" >"$FAKE/s" && mv "$FAKE/s" "$FAKE/sku.json"
t5b() { ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "Standard_Synthetic4_v6 is not offered in eastus2" "$FAKE/out"; }
check "the system pool's size is checked in the region too, before anything is created (DEP-04, INF-01)" t5b

world
t5c() {
  deploy --yes --name breakingbsyn || return 1
  echo '[{"name": "system", "vmSize": "Standard_Synthetic2_v6", "count": 1}, {"name": "user", "vmSize": "Standard_Synthetic2_v6", "count": 1}]' >"$FAKE/pools.json"
  ! deploy --yes --name breakingbsyn && [[ $(grep -c "^deployment group create " "$FAKE/az.log") == 1 ]] &&
    grep -q "The cluster's system node pool runs Standard_Synthetic2_v6; this release needs Standard_Synthetic4_v6.*--name system --node-vm-size Standard_Synthetic4_v6" "$FAKE/out"
}
check "an update stops before deploying when the cluster's system pool has another size, and gives the command that changes it (INF-01)" t5c

world
echo kv-breakingbsyn >"$FAKE/taken"
t6() { ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "Choose another --name, or purge" "$FAKE/out"; }
check "a taken name the operator chose is reported before anything is created (INF-03, DS-06)" t6

world
t7() { deploy --yes && [[ $(jq -r '.parameters.name.value' "$FAKE/params.json") =~ ^breakingb[a-z0-9]{5}$ ]]; }
check "the default name is breakingb with a random suffix (DEP-02)" t7

world
t7b() {
  deploy --yes --name breakingbsyn --size standard --ai on --defender on --budget 700 || return 1
  first=$(jq -c '.parameters.aiDeployments.value' "$FAKE/params.json")
  # An update with only the group and name keeps every setting; a flag still changes one.
  deploy --yes --name breakingbsyn && grep -q "Updating: the defaults are the settings of breaking-b-breakingbsyn" "$FAKE/out" &&
    [[ $(param size) == '"standard"' && $(param aiEnabled) == true && $(param defender) == true && $(param budgetAmount) == 700 ]] &&
    [[ $(param aiDeployments) == "$first" ]] || return 1
  deploy --yes --name breakingbsyn --size large && [[ $(param size) == '"large"' && $(param defender) == true ]] &&
    [[ $(param aiDeployments | jq -c '[.[] | select(.role != "embeddings").capacity] | unique') == "[100]" && $(param budgetAmount) != 700 ]]
}
check "an update starts from the deployment's last settings, and a flag still changes one (DEP-02)" t7b

world
echo '{"value": [{"actions": ["*/read"], "notActions": []}]}' >"$FAKE/permissions.json"
t8() { ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "You may not create resource groups" "$FAKE/out"; }
check "missing permission stops before anything is created and names what is needed (DEP-04, DS-07)" t8

world
t9() {
  deploy --yes --name breakingbsyn --users "alice@example.com,Synthetic team" &&
    [[ $(param users) == "[{\"objectId\":\"$ALICE\",\"type\":\"User\"},{\"objectId\":\"$TEAM\",\"type\":\"Group\"}]" ]] &&
    grep -q "Group $TEAM was not given the User role. Group assignment requires Entra ID P1 or P2; assign users individually or upgrade. Microsoft Graph: .*cannot assign groups" "$FAKE/out" &&
    grep -q -- "- Group $TEAM does not hold the User role. Group assignment requires Entra ID P1 or P2" "$FAKE/out" &&
    grep -q "Users: 1 of those named assigned" "$FAKE/out" &&
    grep -q "Users to add:   alice@example.com, Synthetic team" "$FAKE/out" &&
    grep -q "deploy.sh adds access and never removes it" "$FAKE/out" &&
    grep -q "To add or remove people:" "$FAKE/out" &&
    ! grep -q subscribedSkus "$FAKE/az.log"
}
check "a group whose assignment fails, as without Entra ID P1 or P2, is reported with IAM-05's message, without license detection; the rest deploys (IAM-02, IAM-05, DS-08, DS-09)" t9

world
touch "$FAKE/premium"
t10() {
  deploy --yes --name breakingbsyn --admins "Synthetic team" &&
    [[ $(jq -c . "$FAKE/assigned.json") == "[{\"principalId\":\"$TEAM\",\"resourceId\":\"sp-synthetic\",\"appRoleId\":\"role-admin\"}]" ]] &&
    ! grep -q "does not hold" "$FAKE/out" &&
    jq -n '[{resourceGroup: "rg-synthetic", tags: {app: "breaking-b", "breaking-b-deployment": "breakingbsyn"}}, {resourceGroup: "rg-other", tags: {app: "other", "breaking-b-deployment": "other"}}]' >"$FAKE/clusters.json" &&
    (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --show-endpoints) >"$FAKE/out" 2>&1 &&
    ! grep -q "does not hold" "$FAKE/out" && [[ $(grep -c "appRoleAssignedTo.*--body" "$FAKE/az.log") == 1 ]]
}
check "a group is given its role after the deployment, once (IAM-05)" t10

world
touch "$FAKE/deploy-fails"
t10g() {
  ! deploy --yes && name=$(jq -r .parameters.name.value "$FAKE/params.json") &&
    grep -q "To retry, run deploy.sh again with --name $name and the same other settings" "$FAKE/out" &&
    grep -q "^Name prefix: *$name (--name" "$FAKE/out"
}
check "a failed deployment names the generated --name to retry with, so a retry updates it instead of creating a second one (DEP-05, DEP-06)" t10g

world
t10e() {
  deploy --yes --name breakingbsyn --readers "Synthetic team" &&
    [[ $(param readers) == "[{\"name\":\"Synthetic team\",\"objectId\":\"$TEAM\",\"objectType\":\"group\"}]" ]] &&
    ! grep -q "Group $TEAM" "$FAKE/out"
}
check "a database reader group is kept whatever the tenant's license: its login is not an app role (DB-09)" t10e

world
touch "$FAKE/graph-down"
t10f() {
  deploy --yes --name breakingbsyn --admins "Synthetic team" &&
    ! grep -q "appRoleAssignedTo.*--body" "$FAKE/az.log" &&
    grep -q -- "- Could not read whether group $TEAM holds the Admin role" "$FAKE/out" && grep -q "Admins: 1 of those named assigned" "$FAKE/out"
}
check "when the role assignments cannot be read, each group is listed as unchecked, not silently passed (IAM-05)" t10f

world
t10b() { deploy --yes --name breakingbsyn --users "Alice Synthetic,$TEAM" && [[ $(param users) == "[{\"objectId\":\"$ALICE\",\"type\":\"User\"},{\"objectId\":\"$TEAM\",\"type\":\"Group\"}]" ]]; }
check "a display name that one user has, and a group's object ID, are accepted (IAM-05)" t10b

world
t10c() { ! deploy --yes --name breakingbsyn --admins "Synthetic twins" && [[ $(created) == 0 ]] && grep -q "Synthetic twins names 2 users or groups" "$FAKE/out" && grep -q "Group Synthetic twins $TWIN1" "$FAKE/out" && grep -q "Group Synthetic twins $TWIN2" "$FAKE/out"; }
check "a display name that several groups share stops the script and lists them (IAM-05)" t10c

world
echo servicePrincipal >"$FAKE/user-type"
touch "$FAKE/premium"
t10h() {
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "never made an Admin. Name the Admins with --admins" "$FAKE/out" || return 1
  deploy --yes --name breakingbsyn --admins "Synthetic team" && [[ $(param admins) == "[{\"objectId\":\"$TEAM\",\"type\":\"Group\"}]" ]] &&
    ! grep -q "$PIPELINE\",\"type\":\"ServicePrincipal" "$FAKE/params.json" &&
    ! grep -q "RBAC Writer" "$FAKE/az.log"
}
check "a service principal deploying is never made an Admin, needs someone named who can sign in, and gets no namespace role (IAM-04, IAM-08)" t10h

world
echo servicePrincipal >"$FAKE/user-type"
t10i() {
  ! deploy --yes --name breakingbsyn --admins "Synthetic team" && grep -q "Nobody holds the Admin role" "$FAKE/out" &&
    grep -q "^1. Addresses" "$FAKE/out"
}
check "a deployment whose only Admin group could not be given the role ends with an error, after the summary (IAM-04, IAM-05)" t10i

world
t10r() {
  touch "$FAKE/directory-denied"
  ! deploy --yes --name breakingbsyn --users "Synthetic team" && [[ $(created) == 0 ]] && grep -q "You may not look up Synthetic team in this tenant (in the User list). .*Directory Readers role" "$FAKE/out" || return 1
  ! deploy --yes --name breakingbsyn --users "alice@example.com" && ! grep -q "No user or group" "$FAKE/out" && grep -q "You may not look up alice@example.com" "$FAKE/out" || return 1
  rm "$FAKE/directory-denied"
  touch "$FAKE/signed-out"
  ! deploy --yes --name breakingbsyn --users "alice@example.com" && ! grep -q "No user or group" "$FAKE/out" &&
    grep -q "AADSTS700082" "$FAKE/out" && grep -q "Could not look up alice@example.com in this tenant (in the User list); nothing was changed" "$FAKE/out" || return 1
  ! deploy --yes --name breakingbsyn --users "Alice Synthetic" && grep -q "AADSTS700082" "$FAKE/out" || return 1
  rm "$FAKE/signed-out"
  touch "$FAKE/directory-denied"
  echo servicePrincipal >"$FAKE/user-type"
  ! deploy --yes --name breakingbsyn --admins "$TEAM" && [[ $(created) == 0 ]] && grep -q "Could not read which directory roles you hold.*Directory Readers role" "$FAKE/out" || return 1
  touch "$FAKE/principal-denied"
  ! deploy --yes --name breakingbsyn --admins "$TEAM" && [[ $(created) == 0 ]] && grep -q "Could not read the service principal you are signed in with.*Directory Readers role" "$FAKE/out"
}
check "a directory that refuses to be read is said to be that, with the role it takes, not a person who is missing (IAM-05)" t10r
world
t10d() { ! deploy --yes --name breakingbsyn --users "Nobody synthetic" && [[ $(created) == 0 ]] && grep -q "No user or group Nobody synthetic in this tenant (in the User list)" "$FAKE/out"; }
check "a name nobody has stops the script (IAM-05)" t10d

world
echo 2.70.0 >"$FAKE/az-version"
t11() { ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "Azure CLI 2.70.0 is older than 2.73.0" "$FAKE/out" && grep -qx "  az upgrade" "$FAKE/out"; }
check "an old Azure CLI stops the run with the upgrade command (DEP-04)" t11

world
echo Microsoft.KubernetesConfiguration >"$FAKE/unregistered"
t12() { ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "az provider register --wait --namespace Microsoft.KubernetesConfiguration" "$FAKE/out"; }
check "an unregistered resource provider stops the run with the command to register it (DEP-04)" t12

world
echo '["Application Developer"]' >"$FAKE/roles.json"
echo '{"value": []}' >"$FAKE/consent.json"
t13() { deploy --yes --name breakingbsyn && [[ $(param grantConsent) == false ]] && grep -q "Sign-in consent is not granted for your organization, and nobody can sign in until it is" "$FAKE/out" && ! grep -q "consent at first sign-in" "$FAKE/out"; }
check "without a role that may grant consent, consent is skipped and listed as blocking sign-in until an administrator grants it (IAM-03)" t13

world
echo '["Application Developer"]' >"$FAKE/roles.json"
t13b() {
  deploy --yes --name breakingbsyn && [[ $(param grantConsent) == false ]] && ! grep -q "^   - .*consent" "$FAKE/out" || return 1
  touch "$FAKE/graph-down"
  deploy --yes --name breakingbsyn && grep -q "^   - The last run did not grant sign-in consent .* could not be read" "$FAKE/out"
}
check "consent an administrator or an earlier run granted is not asked for again, and consent that cannot be read is not called missing (IAM-03, DEP-06)" t13b

world
t13c() {
  deploy --yes --name breakingbsyn && ! grep -q "who holds its roles" "$FAKE/out" || return 1
  echo '{"value": [{"appRoleId": "another-role"}]}' >"$FAKE/graph-roles.json"
  deploy --yes --name breakingbsyn && grep -q "Optional: Breaking B may not read who holds its roles, .*neither the No Admin alert nor its banner can appear" "$FAKE/out"
}
check "the summary says when the No Admin alert cannot work for lack of its Microsoft Graph permission (IAM-06, DEP-06)" t13c

world
t13d() {
  deploy --yes --name breakingbsyn && [[ $(param budgetCoversNodes) == true && $(param budgetStartDate) == null ]] && grep -q 'budget alert at .600 a month, nodes included, by email to jane@example.com' "$FAKE/out" &&
    grep -q '^   Budget alert: .600 a month, by email to jane@example.com' "$FAKE/out" || return 1
  subscription_budget actual80_breakingbsyn RG-synthetic
  deploy --yes --name breakingbsyn && [[ $(param budgetStartDate) == '"2026-03-01"' ]] || return 1
  # The same deployment ID in another resource group of the subscription.
  subscription_budget actual80_breakingbsyn rg-other
  : >"$FAKE/az.log"
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "The subscription's budget budget-breakingbsyn does not belong to deployment breakingbsyn in rg-synthetic" "$FAKE/out"
}
check "the budget alert counts the cluster's nodes, keeps its start date on an update, and never replaces another deployment's (INF-01, INF-02, OBS-05)" t13d

world
no_subscription_rights
t13e() {
  deploy --yes --name breakingbsyn && [[ $(param budgetCoversNodes) == false && $(param budgetAmount) == 100 ]] && grep -q "a month, without the nodes" "$FAKE/out" &&
    grep -q "^   - The budget alert counts only what is in rg-synthetic, not the cluster's nodes.*It is set at .100 a month for what it counts" "$FAKE/out"
}
check "someone who may not create budgets on the subscription still deploys, and is told that the alert misses the nodes (INF-01, DEP-04)" t13e

world
jq -n --arg z "$zone" '{($z): {value: [{actions: ["*/read"], notActions: []}]}}' >"$FAKE/scoped-permissions.json"
t13f() {
  ! deploy --yes --name breakingbsyn --dns-zone "$zone" && [[ $(created) == 0 ]] && grep -q "You may not write records in the DNS zone example.com" "$FAKE/out"
}
check "a DNS zone the deployer may not write in stops the run before anything is created (DEP-04)" t13f

# The tool checks and the shell check, from the library alone: a PATH with
# only what bb_system needs, so every tool asked for is missing.
mkdir -p "$WORK/bare"
for tool in uname grep; do ln -sf "$(command -v "$tool")" "$WORK/bare/$tool"; done
# lib CODE PATH: run CODE after sourcing the library, with that PATH and the
# bash under test.
lib() { env PATH="$2" "${BB_TEST_BASH:-$BASH}" -c "source \"\$0/scripts/lib/common.sh\" && $1" "$ROOT"; }
t40() {
  ! lib "bb_require_tools az jq curl" "$WORK/bare" 2>"$FAKE/out" &&
    grep -q "^Error: Install what is missing, then run this again:$" "$FAKE/out" &&
    grep -q "^  az: " "$FAKE/out" && grep -q "^  jq: " "$FAKE/out" && grep -q "^  curl: " "$FAKE/out" &&
    lib "bb_require_tools az jq" "$WORK/bin:$PATH" 2>>"$FAKE/out"
}
check "a missing tool stops the run with every missing tool named at once, each with how to install it (DEP-04)" t40

# macOS's tr goes on after its reader has left, where the broken pipe signal
# is ignored, as in a GitHub runner's shell: a name drawn from an endless
# stream then never comes. This tr does the same.
mkdir -p "$WORK/bsd"
cat >"$WORK/bsd/tr" <<'EOF'
#!/usr/bin/env perl
use strict; use warnings;
$SIG{PIPE} = 'IGNORE'; alarm 20; $| = 1;
my %kept = map { $_ => 1 } ('a' .. 'z', 0 .. 9);
while (read(STDIN, my $read, 4096)) { no warnings; print join '', grep { $kept{$_} } split //, $read; }
EOF
chmod +x "$WORK/bsd/tr"
t40b() {
  local one two
  one=$(lib "bb_random 6" "$WORK/bsd:$PATH") && two=$(lib "bb_random 6" "$WORK/bsd:$PATH") &&
    [[ $one =~ ^[a-z0-9]{6}$ && $two =~ ^[a-z0-9]{6}$ && $one != "$two" ]] &&
    ! grep -n "</dev/urandom" "$DEPLOY" "$CONNECT" "$TEARDOWN" "$ROOT/scripts/lib/common.sh" >"$FAKE/out"
}
check "a random name never waits for an endless stream, which macOS's tr does not leave (DEP-01)" t40b

t41() {
  local first second expected
  while read -r first second expected; do
    if lib "bb_version_at_least $first $second" "$PATH"; then
      [[ $expected == yes ]] || { echo "$first >= $second: yes, expected no" >"$FAKE/out"; return 1; }
    else
      [[ $expected == no ]] || { echo "$first >= $second: no, expected yes" >"$FAKE/out"; return 1; }
    fi
  done <<'VERSIONS'
2.73.0 2.73.0 yes
2.94.1 2.73.0 yes
2.100.0 2.73.0 yes
2.9.0 2.73.0 no
0.36.10 0.36.9 yes
0.36.1 0.36.10 no
1.0 1.0.1 no
1.0.1 1.0 yes
3.0.0 2.99.99 yes
2.73.0-beta 2.73.0 yes
VERSIONS
}
check "versions compare part by part as numbers, without sort -V, which macOS's sort may lack (DEP-04)" t41

mkdir -p "$WORK/msys"
printf '#!/bin/sh\necho MINGW64_NT-10.0-26100\n' >"$WORK/msys/uname"
chmod +x "$WORK/msys/uname"
t42() {
  ! lib bb_shell_ok "$WORK/msys:$PATH" 2>"$FAKE/out" &&
    grep -q "Run this from Windows Subsystem for Linux (WSL) or Azure Cloud Shell" "$FAKE/out" &&
    lib bb_shell_ok "$PATH"
}
check "Git Bash, which turns Azure resource IDs into Windows paths, is refused with a pointer to WSL (DEP-04)" t42

mkdir -p "$WORK/darwin"
printf '#!/bin/sh\necho Darwin\n' >"$WORK/darwin/uname"
chmod +x "$WORK/darwin/uname"
t42b() {
  ! lib "bb_bash_ok 3.2.57" "$WORK/darwin:$PATH" 2>"$FAKE/out" &&
    grep -q "^Error: This needs bash 5 or later, and this is bash 3.2.57. Install it (brew install bash, then open a new terminal), then run this again.$" "$FAKE/out" &&
    ! lib "bb_bash_ok 4.4.23" "$PATH" 2>/dev/null &&
    lib "bb_bash_ok 5.0.17" "$PATH" && lib "bb_bash_ok 10.0.0" "$PATH"
}
check "a bash older than 5, such as macOS's 3.2, is refused with how to install a current one (DEP-04, ADR 0061)" t42b

world
touch "$FAKE/no-bicep"
t43() {
  deploy --yes --name breakingbsyn && ! grep -q "Bicep" "$FAKE/out" &&
    ! (cd "$FAKE" && env -u BB_TEMPLATE_FILE PATH="$WORK/bin:$PATH" "$DEPLOY" --config "$CONFIG" --resource-group rg-synthetic --hostname bb.example.com --yes --name breakingbsyn) >"$FAKE/out" 2>&1 &&
    grep -q "Bicep is not installed in the Azure CLI" "$FAKE/out" && grep -qx "  az bicep install" "$FAKE/out"
}
check "a built template, as a release's deploy.sh carries, needs no Bicep; a checkout, which builds main.bicep, does (DEP-04)" t43

world
t44() {
  # A relative path with a space: the printed command names it in full, quoted.
  echo "SYNTHETIC, not a certificate" >"$FAKE/my cert.pem" &&
    deploy --yes --name breakingbsyn --certificate-file "my cert.pem" &&
    grep -q "^keyvault certificate import --vault-name kv-synthetic -n breaking-b -f my cert.pem" "$FAKE/az.log" &&
    grep -qF "  deploy.sh --after-deployment --subscription $SUB --resource-group rg-synthetic --deployment-id breakingbsyn --certificate-file $(printf %q "$(cd "$FAKE" && pwd)/my cert.pem")" "$FAKE/out" &&
    ! grep -q "Cloud Shell ends a session" "$FAKE/out" || return 1
  world
  ACC_LOCATION=westus2 deploy --yes --name breakingbsyn &&
    grep -q "Cloud Shell ends a session after 20 minutes without typing" "$FAKE/out" &&
    grep -qF "  deploy.sh --after-deployment --subscription $SUB --resource-group rg-synthetic --deployment-id breakingbsyn" "$FAKE/out"
}
check "before the long deployment, the run prints how to finish if the terminal closes, and in Cloud Shell warns of its 20-minute limit (DEP-05)" t44

# certificate_text KIND: the marks of a certificate file, without its content; SYNTHETIC.
certificate_text() { local kind; for kind in "$@"; do printf -- '-----%s %s-----\nSYNTHETIC\n' BEGIN "$kind"; done; }
world
t44c() {
  local file=$FAKE/bb.txt
  refused() { ! deploy --yes --name breakingbsyn --certificate-file "$file" && [[ $(created) == 0 ]] && grep -qF -- "$1" "$FAKE/out"; }
  certificate_text CERTIFICATE >"$file" && refused "holds no private key. Put the certificate, its chain and the private key in one file" || return 1
  certificate_text CERTIFICATE "RSA PRIVATE KEY" >"$file" && refused "Convert the key with openssl pkcs8 -topk8 -nocrypt" || return 1
  certificate_text "PRIVATE KEY" >"$file" && refused "holds no certificate" || return 1
  certificate_text CERTIFICATE "PRIVATE KEY" >"$file" && deploy --yes --name breakingbsyn --certificate-file "$file"
}
check "a certificate file without its private key, or with one the Key Vault does not take, stops before anything is created (DEP-04)" t44c

world
t44p() {
  echo "SYNTHETIC, not a certificate" >"$FAKE/bb.pfx"
  echo "ERROR: (BadParameter) The specified content can not be read. (synthetic)" >"$FAKE/import-error"
  deploy --yes --name breakingbsyn --certificate-file "$FAKE/bb.pfx" &&
    [[ $(grep -c "^keyvault certificate import " "$FAKE/az.log") == 1 ]] &&
    grep -q "Azure did not take the certificate file .*(BadParameter)" "$FAKE/out" && grep -q -- "--password '<password>'" "$FAKE/out" || return 1
  # Access that is not in force yet is waited for.
  world
  mkdir "$FAKE/quick" && printf '#!/usr/bin/env bash\n' >"$FAKE/quick/sleep" && chmod +x "$FAKE/quick/sleep"
  echo "SYNTHETIC, not a certificate" >"$FAKE/bb.pfx" && touch "$FAKE/vault-forbidden-once"
  (cd "$FAKE" && PATH="$FAKE/quick:$WORK/bin:$PATH" "$DEPLOY" --config "$CONFIG" --resource-group rg-synthetic --hostname bb.example.com \
    --release v1.2.3 --image-digest "$DIGEST" --yes --name breakingbsyn --certificate-file "$FAKE/bb.pfx") >"$FAKE/out" 2>&1 &&
    [[ $(grep -c "^keyvault certificate import " "$FAKE/az.log") == 2 ]] && ! grep -q "did not take" "$FAKE/out"
}
check "a certificate file Azure refuses says why at once; access not in force yet is waited for (DEP-05)" t44p

world
t45() {
  # No cluster yet: the printed command names the group and the ID, so the
  # deployment's record is read without looking for its cluster.
  echo '[]' >"$FAKE/clusters.json" && echo '{}' >"$FAKE/deployed" && echo Running >"$FAKE/deployment-state" &&
    ! (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --after-deployment --resource-group rg-synthetic --deployment-id breakingbsyn) >"$FAKE/out" 2>&1 &&
    grep -q "is still running (Running). Wait until the Deployments page of rg-synthetic" "$FAKE/out" || return 1
  # An unreadable certificate stops before any step, not after six attempts.
  ! (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --after-deployment --resource-group rg-synthetic --deployment-id breakingbsyn --certificate-file "$FAKE/missing.pem") >"$FAKE/out" 2>&1 &&
    grep -q "Cannot read the certificate file $FAKE/missing.pem" "$FAKE/out"
}
check "finishing a run while Azure is still deploying, before its cluster exists, says to wait, not to deploy again; an unreadable certificate stops it at once (DEP-05)" t45

fi
if part names; then

world
t13g() {
  deploy --yes --name breakingbsyn --dns-zone "$zone" && ! grep -q "roleAssignments" <(grep dnszones "$FAKE/az.log") &&
    jq -e 'map({name, ips, metadata}) == [("bb", "bb-grafana") | {name: ., ips: ["203.0.113.10"], metadata: {breakingbdeployment: "breakingbsyn"}}]' "$FAKE/records.json" >/dev/null &&
    ! grep -qE "A record|At your DNS provider" <(sed -n '/^8. Needs attention/,$p' "$FAKE/out") || return 1
  # The gateway's address changed: its own record follows; one that points elsewhere and is not its own stays.
  jq 'map(if .name == "bb" then .ips = ["198.51.100.5"] else {name, type, ips: ["198.51.100.6"]} end)' "$FAKE/records.json" >"$FAKE/rr" && mv "$FAKE/rr" "$FAKE/records.json"
  deploy --yes --name breakingbsyn && jq -e '(map({(.name): .ips[0]}) | add) == {bb: "203.0.113.10", "bb-grafana": "198.51.100.6"}' "$FAKE/records.json" >/dev/null &&
    grep -q "The A record for bb-grafana.example.com in the DNS zone example.com holds 198.51.100.6, which this deployment did not write" "$FAKE/out"
}
check "with a DNS zone, deploy.sh writes both names' records itself, gives nothing access to the zone, and leaves another's record alone (ADR 0087, SEC-04)" t13g

# AKS makes the node resource group, so whoever deploys may have no access to it.
world
t13m() {
  touch "$FAKE/gateway-denied"
  BB_ADDRESS_SLEEP=0 deploy --yes --name breakingbsyn --dns-zone "$zone" && [[ ! -f $FAKE/records.json ]] &&
    grep -q "No DNS record was written: the gateway's public address could not be read. Reading it takes the Reader role on the cluster's node resource group, rg-synthetic-nodes" "$FAKE/out" &&
    grep -q "With that role, run deploy.sh again to write the DNS records" "$FAKE/out" && ! grep -q "has no public address yet" "$FAKE/out" || return 1
  BB_ADDRESS_SLEEP=0 deploy --yes --name breakingbsyn --dns-zone none &&
    grep -q "the address to point bb.example.com and bb-grafana.example.com to is not shown here.*With that role, run deploy.sh --show-endpoints again" "$FAKE/out"
}
check "a gateway address that cannot be read is said to be that, with the access it takes, not an address that is still to come (DEP-06)" t13m

world
t13n() {
  deploy --yes --name breakingbsyn --dns-zone "$zone" || return 1
  jq -n '[{resourceGroup: "rg-synthetic", tags: {app: "breaking-b", "breaking-b-deployment": "breakingbsyn"}}]' >"$FAKE/clusters.json"
  jq 'map(if .name == "bb" then .ips = ["198.51.100.5"] else . end)' "$FAKE/records.json" >"$FAKE/rr" && mv "$FAKE/rr" "$FAKE/records.json"
  (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --show-endpoints) >"$FAKE/out" 2>&1 &&
    grep -q "The A record for bb.example.com in the DNS zone example.com holds 198.51.100.5, the gateway's address before. Run deploy.sh again to change it to 203.0.113.10" "$FAKE/out" &&
    ! grep -q "did not write" "$FAKE/out"
}
check "a record of this deployment's own that holds an earlier address is not called another's (DEP-06)" t13n

world
t13o() {
  local mixed=${zone%/*}/Example.COM
  deploy --yes --name breakingbsyn --dns-zone "$mixed" && jq -e 'map(.name) == ["bb", "bb-grafana"]' "$FAKE/records.json" >/dev/null || return 1
  # Kept names in a zone no longer given: the records are still needed.
  deploy --yes --name breakingbsyn --dns-zone none &&
    [[ $(param attention) == *"The A record for bb.example.com in the DNS zone Example.COM, if there is one, is still needed."* && $(param attention) != *"delete it"* ]] || return 1
  [[ $(param earlierDnsZones) == "[\"$mixed\"]" ]] || return 1
  # Taken up again, it is the zone in use and no earlier one.
  deploy --yes --name breakingbsyn --dns-zone "$zone" && [[ $(param earlierDnsZones) == '[]' ]]
}
check "a DNS zone named in capitals is the same zone, and one given up keeps the records its names still need (INF-02, TDN-02)" t13o

world
t13p() {
  deploy --yes --name breakingbsyn --hostname app.bb.io && [[ $(param grafanaHostname) == '"app-grafana.bb.io"' ]] || return 1
  # A second level that registrars sell from: beside the app's name, the domain could be anyone's.
  local host
  for host in example.uk.com bb.gv.at bb.info.pl bb.co.uk; do
    (world; deploy --yes --name breakingbsyn --hostname "$host" && [[ $(param grafanaHostname) == "\"grafana.$host\"" ]]) || return 1
  done
  # The Azure DNS zone says where the domain ends.
  (world; deploy --yes --name breakingbsyn --hostname bb.info.pl --dns-zone "${zone%/*}/info.pl" && [[ $(param grafanaHostname) == '"bb-grafana.info.pl"' ]]) &&
    (world; deploy --yes --name breakingbsyn --hostname bb.example.pl --dns-zone "${zone%/*}/bb.example.pl" && [[ $(param grafanaHostname) == '"grafana.bb.example.pl"' ]]) || return 1
  deploy --yes --name breakingbsyn --grafana-hostname none && [[ $(param attention) == *"Its app registration, Breaking B (breakingbsyn) Grafana, stays with its list of people until teardown.sh removes it."* ]] || return 1
  deploy --yes --name breakingbsyn && [[ $(param attention) != *"Grafana leaves the cluster"* ]]
}
check "a short domain in a country's zone has room for Grafana beside the app, and leaving Grafana out says what stays (ADR 0087)" t13p

world
t13h() {
  deploy --yes --name breakingbsyn && [[ $(param grafanaHostname) == '"bb-grafana.example.com"' ]] || return 1
  deploy --yes --name breakingbsyn --grafana-hostname none && [[ $(param grafanaHostname) == '""' ]] || return 1
  # An update keeps the choice.
  deploy --yes --name breakingbsyn && [[ $(param grafanaHostname) == '""' ]] || return 1
  deploy --yes --name breakingbsyn --grafana-hostname Dash.example.com && [[ $(param grafanaHostname) == '"dash.example.com"' ]] || return 1
  ! deploy --yes --name breakingbsyn --grafana-hostname bb.example.com && grep -q "Grafana needs an address of its own" "$FAKE/out" || return 1
  # A name with no room beside it.
  world
  deploy --yes --name breakingbsyn --hostname example.co.uk && [[ $(param grafanaHostname) == '"grafana.example.co.uk"' ]]
}
check "Grafana gets a name of its own beside the app's, another, or none, and an update keeps it (ADR 0087, OBS-04)" t13h

world
t13i() {
  deploy --yes --name breakingbsyn && [[ $(param systemNodeCount) == 0 && $(param userNodeCount) == 0 ]] || return 1
  echo '[{"name": "system", "vmSize": "Standard_Synthetic4_v6", "count": 3}, {"name": "user", "vmSize": "Standard_Synthetic2_v6", "count": 2}]' >"$FAKE/pools.json"
  deploy --yes --name breakingbsyn && [[ $(param systemNodeCount) == 3 && $(param userNodeCount) == 2 ]] || return 1
  : >"$FAKE/az.log"
  ! deploy --yes --name breakingbsyn --size standard && [[ $(created) == 0 ]] &&
    grep -q "The app's nodes are Standard_Synthetic2_v6, and the standard size needs Standard_Synthetic4_v6.*Use --size small, or change the machines first.*--name user --node-vm-size Standard_Synthetic4_v6" "$FAKE/out"
}
check "an update keeps each pool's nodes, and a size that needs other machines stops it and gives the command (DEP-04, INF-05)" t13i

world
t13j() {
  deploy --yes --name breakingbone --deployment-id first-one || return 1
  jq -s '[.[0] | {properties: {timestamp: "2026-01-01", parameters: .parameters}}]' "$FAKE/params.json" >"$FAKE/deployments.json"
  # Without --name, the one there is updated, under its own ID.
  deploy --yes && [[ $(param name) == '"breakingbone"' && $(param deploymentId) == '"first-one"' ]] || return 1
  deploy --yes --name breakingbtwo && [[ $(param deploymentId) == '"breakingbtwo"' ]] || return 1
  jq --slurpfile p "$FAKE/params.json" '. + [{properties: {timestamp: "2026-01-02", parameters: $p[0].parameters}}]' "$FAKE/deployments.json" >"$FAKE/d" && mv "$FAKE/d" "$FAKE/deployments.json"
  : >"$FAKE/az.log"
  ! deploy --yes && [[ $(created) == 0 ]] && grep -q "rg-synthetic holds several deployments: breakingbtwo, breakingbone. Say which one" "$FAKE/out"
}
check "run again without --name, deploy.sh updates the deployment already there instead of making a second (DEP-02, INF-02)" t13j

# A run that stopped before its first resource left a group that only its deployment ID may remove.
world
t13q() {
  echo true >"$FAKE/group-exists"
  echo breakingbone >"$FAKE/created-by"
  deploy --yes && [[ $(param name) == '"breakingbone"' && $(param createdResourceGroup) == true ]] || return 1
  world
  echo true >"$FAKE/group-exists"
  echo None >"$FAKE/created-by"
  deploy --yes && [[ $(param name) != '"None"' && $(param createdResourceGroup) == false ]] || return 1
  # An ID that is no name keeps the group; the names built from one are new.
  world
  echo true >"$FAKE/group-exists"
  echo first-one >"$FAKE/created-by"
  deploy --yes && [[ $(param deploymentId) == '"first-one"' && $(param name) == '"breakingb'* && $(param createdResourceGroup) == true ]] || return 1
  # A teardown kept the group: its maker finished once, or something else is in it now.
  world
  echo true >"$FAKE/group-exists"
  echo breakingbone >"$FAKE/created-by"
  jq -n '[{properties: {timestamp: "2026-01-01", provisioningState: "Succeeded", parameters: {releaseTag: {value: "v1.2.2"}, deploymentId: {value: "breakingbone"}, name: {value: "breakingbone"}, size: {value: "large"}}}}]' >"$FAKE/deployments.json"
  deploy --yes && [[ $(param name) != '"breakingbone"' && $(param size) == '"small"' && $(param createdResourceGroup) == false ]] || return 1
  world
  echo true >"$FAKE/group-exists"
  echo breakingbone >"$FAKE/created-by"
  jq -n --arg rg "$RG_ID" '[{id: ($rg + "/providers/Microsoft.Storage/storageAccounts/theirs"), tagged: false}]' >"$FAKE/resources.json"
  deploy --yes && [[ $(param name) != '"breakingbone"' && $(param createdResourceGroup) == false ]]
}
check "run again without --name, deploy.sh goes on with the deployment that made an empty group and never finished, and with no other (DEP-02, INF-02)" t13q

world
t13r() {
  ! deploy --yes --name breakingbsyn --app-memory 6 && [[ $(created) == 0 ]] && grep -q "A pod can have 5 GiB of memory on the small size's nodes: .* Give an --app-memory of 5 or less, or deploy with --size standard" "$FAKE/out" || return 1
  ! deploy --yes --name breakingbsyn --size standard --app-memory 12 && grep -q "The app's memory is 2 to 11" "$FAKE/out" || return 1
  # The same where Azure does not say how large the nodes are.
  touch "$FAKE/sub-denied"
  ! deploy --yes --name breakingbsyn --app-memory 6 && grep -q "A pod can have 5 GiB of memory on the small size's nodes" "$FAKE/out" || return 1
  rm "$FAKE/sub-denied"
  deploy --yes --name breakingbsyn --size standard || return 1
  : >"$FAKE/az.log"
  ! deploy --yes --name breakingbsyn --zone-redundant on && [[ $(created) == 0 ]] && grep -q "The cluster's nodes are not spread over zones" "$FAKE/out" || return 1
  echo Stopped >"$FAKE/power"
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "The cluster aks-breakingbsyn is stopped.*az aks start -g rg-synthetic -n aks-breakingbsyn" "$FAKE/out"
}
check "more memory than a pod can have, zones for a cluster without them, and a stopped cluster each stop the run before anything changes (DEP-04)" t13r

world
t13s() {
  deploy --yes --name breakingbsyn --size standard --zone-redundant on || return 1
  : >"$FAKE/az.log"
  ! deploy --yes --name breakingbsyn --zone-redundant off && [[ $(created) == 0 ]] && grep -q "The cluster's nodes are spread over zones.*Leave --zone-redundant on" "$FAKE/out" || return 1
  ! deploy --yes --name breakingbsyn --size small && grep -q "and the small size needs" "$FAKE/out" && ! grep -q "Leave --zone-redundant on" "$FAKE/out" || return 1
  touch "$FAKE/cluster-denied"
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "Could not read the cluster aks-breakingbsyn; nothing was changed" "$FAKE/out"
}
check "taking zones from a cluster that has them, and a cluster that cannot be read, stop the run before anything changes (DEP-04)" t13s

world
t13t() {
  # Azure refuses what is read on the subscription to someone whose roles are on the resource group alone.
  touch "$FAKE/sub-denied"
  deploy --yes --name breakingbsyn &&
    grep -q "Could not check the resource providers and what eastus2 offers; the node sizes and your vCPU quota in eastus2. Checking takes the Reader role on the subscription" "$FAKE/out" &&
    grep -q "Could not check whether the names built from breakingbsyn are free. The check takes Contributor on the subscription" "$FAKE/out" &&
    ! grep -qE "A name built from|not registered|not offered|has only" "$FAKE/out" || return 1
  # With the roles the guide asks for, Reader among them, only the check that is an action is refused.
  world
  deploy --yes --name breakingbsyn && ! grep -q "Could not check" "$FAKE/out" || return 1
  world
  touch "$FAKE/actions-denied"
  deploy --yes --name breakingbsyn && grep -q "Could not check whether the names built from breakingbsyn are free" "$FAKE/out" && ! grep -q "Checking takes the Reader role" "$FAKE/out" || return 1
  world
  touch "$FAKE/sub-denied"
  ! deploy --yes --name breakingbsyn --ai on && [[ $(created) == 0 ]] && grep -q "Could not read the AI models and quota your subscription has in eastus2. That takes the Reader role on the subscription" "$FAKE/out"
}
check "what the subscription does not let the deployer read is said to be unchecked, not taken, missing or used up (DEP-04)" t13t

world
t13u() {
  deploy --yes --name breakingbsyn || return 1
  jq -n '[{resourceGroup: "rg-synthetic", tags: {app: "breaking-b", "breaking-b-deployment": "breakingbsyn"}}]' >"$FAKE/clusters.json"
  echo Stopped >"$FAKE/power"
  (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --show-endpoints) >"$FAKE/out" 2>&1 &&
    grep -q "The cluster is stopped, so nothing answers at these addresses. Start it: az aks start -g rg-synthetic -n aks-synthetic" "$FAKE/out" &&
    ! grep -q "HTTPS is not answering yet" "$FAKE/out" || return 1
  world
  touch "$FAKE/no-address"
  BB_ADDRESS_WAITS=1 BB_ADDRESS_SLEEP=0 deploy --yes --name breakingbsyn --dns-zone "$zone" &&
    grep -q "write the DNS records with: deploy.sh --after-deployment --subscription $SUB --resource-group rg-synthetic --deployment-id breakingbsyn" "$FAKE/out"
}
check "the summary says that a stopped cluster is stopped, and how to write the DNS records once there is an address (DEP-06)" t13u

world
t13k() {
  command -v openssl >/dev/null || return 0
  local names=$1; shift
  openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj /CN=synthetic -addext "subjectAltName=$names" -keyout "$FAKE/k" -out "$FAKE/c" 2>/dev/null
  cat "$FAKE/c" "$FAKE/k" >"$FAKE/cert.pem"
  openssl pkcs12 -export -in "$FAKE/c" -inkey "$FAKE/k" -passout pass: -out "$FAKE/cert.pfx" 2>/dev/null
  : >"$FAKE/az.log"
  deploy --yes --name breakingbsyn --certificate-file "$FAKE/cert.$KIND" "$@"
}
t13l() {
  for KIND in pem pfx; do
    world
    t13k "DNS:example.com, DNS:*.example.com" || return 1
    ! t13k "DNS:bb.example.com" && [[ $(created) == 0 ]] && grep -q "is for bb.example.com, not for bb-grafana.example.com. Grafana has an address of its own" "$FAKE/out" || return 1
    ! t13k "DNS:*.other.example" && [[ $(created) == 0 ]] && grep -q "is for \*.other.example, not for bb.example.com" "$FAKE/out" || return 1
    t13k "DNS:bb.example.com" --grafana-hostname none || return 1
  done
}
check "a certificate that is not for both names stops the run before anything is created (DEP-04, ADR 0087)" t13l

fi
if part settings; then
world
t14() {
  deploy --yes --name breakingbsyn --ai on --daily-requests 40 &&
    [[ $(param aiEnabled) == true && $(param aiDeployments | jq length) == 3 ]] &&
    [[ $(param aiDeployments | jq -r '.[] | select(.role == "embeddings") | .deployment') == embeddings-text-embedding-3-small ]] &&
    [[ $(param aiLimits) == '"{\"dailyRequests\":40}"' ]]
}
check "AI on deploys one checked model a role and passes first-install limits (AI-11, ADM-11)" t14

world
jq '.[0].currentValue = 95' "$FAKE/ai-usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/ai-usage.json"
t15() { ! deploy --yes --name breakingbsyn --ai on && [[ $(created) == 0 ]] && grep -q "gpt-6-luna needs 30 thousand tokens a minute, but your subscription has only 5 thousand of its .* quota left in eastus2. You can also choose another --location or request more quota" "$FAKE/out"; }
check "too little model quota stops the run before anything is created (DEP-04, DS-05)" t15

world
t15b() {
  jq 'map(.limit = 1000)' "$FAKE/ai-usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/ai-usage.json"
  search() { param aiDeployments | jq -c 'map(select(.role == "embeddings").capacity)'; }
  chat() { param aiDeployments | jq -c 'map(select(.role != "embeddings").capacity)'; }
  deploy --yes --name breakingbsyn --size large --ai on && [[ $(chat) == "[100,100]" && $(search) == "[500]" ]] || return 1
  deploy --yes --name breakingbsyn --ai-embeddings-capacity 700 && [[ $(chat) == "[100,100]" && $(search) == "[700]" ]] || return 1
  # Kept by an update.
  deploy --yes --name breakingbsyn --size standard && [[ $(chat) == "[60,60]" && $(search) == "[700]" ]] || return 1
  deploy --yes --name breakingbsyo --size small && [[ $(chat) == "[30,30]" ]]
}
check "each size's default AI capacity is its preset's, and search by meaning has its own (SCL-13)" t15b

world
# 100 free: one role of 60 fits, a second role on the same model does not.
t15c() {
  ! deploy --yes --name breakingbsyn --size standard --ai on --proposals-model gpt-6-luna && [[ $(created) == 0 ]] &&
    grep -q "proposals: gpt-6-luna needs 60 thousand tokens a minute, but your subscription has only 40 thousand of .* You can also lower --ai-capacity, choose another --location or request more" "$FAKE/out"
}
check "roles on one model share its quota (DEP-04)" t15c

world
# No quota for either default, but for a third model with room for both.
t15m() {
  jq '. + [{model: {name: "synthetic-mini", version: "2", format: "OpenAI", isDefaultVersion: true, skus: [{name: "DataZoneStandard", usageName: "synthetic-mini"}]}}]' "$FAKE/models.json" >"$FAKE/m" && mv "$FAKE/m" "$FAKE/models.json"
  jq 'map(if .name.value | contains("gpt-6") then .limit = 0 else . end) + [{name: {value: "synthetic-mini"}, currentValue: 0, limit: 60}]' "$FAKE/ai-usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/ai-usage.json"
  ! deploy --yes --name breakingbsyn --ai on && [[ $(created) == 0 ]] && grep -q "explanations: gpt-6-luna cannot be used" "$FAKE/out" && grep -q "proposals: gpt-6-sol cannot be used" "$FAKE/out" &&
    next=$(sed -n 's/^  \(.*deploy.sh .*\)/\1/p' "$FAKE/out") && [[ $next == *" --explanations-model synthetic-mini --proposals-model synthetic-mini" ]] &&
    (cd "$FAKE" && PATH="$WORK/bin:$PATH" bash -c "$next") >"$FAKE/out" 2>&1 && [[ $(param aiDeployments | jq -c 'map(select(.model == "synthetic-mini").capacity)') == "[30,30]" ]]
}
check "models without quota stop the run before anything is created, with those that can be used and the whole command to run next (DEP-04, AI-11)" t15m

world
t15d() {
  deploy --yes --name breakingbsyn && [[ $(param defender) == false && $(param auditLogs) == false ]] &&
    grep -q "^Defender: *off " "$FAKE/out" && grep -q "^Audit logs: *off" "$FAKE/out" && ! grep -q "flexible-server restart" "$FAKE/az.log"
}
check "Defender and audit logs are off by default (SEC-15)" t15d

world
echo true >"$FAKE/pending"
t15e() {
  deploy --yes --name breakingbsyn --defender on --audit-logs on && [[ $(param defender) == true && $(param auditLogs) == true ]] &&
    grep -q "^postgres flexible-server restart -g rg-synthetic -n psql-breakingbsyn" "$FAKE/az.log"
}
check "Defender and audit logs turn on by flag, and the server restarts once for audit logging (SEC-15)" t15e

world
t15o() {
  deploy --yes --name breakingbsyn --audit-logs on && echo true >"$FAKE/pending" && rm "$FAKE/az.log" &&
    deploy --yes --name breakingbsyn --audit-logs off && [[ $(param auditLogs) == false ]] &&
    grep -q "^postgres flexible-server restart -g rg-synthetic -n psql-breakingbsyn" "$FAKE/az.log"
}
check "turning audit logs off restarts the server too, so the preload setting set back takes effect (SEC-15)" t15o

world
t15w() {
  deploy --yes --name breakingbsyn && [[ $(param updateWindow) == '"Sunday-07:00"' ]] && grep -q "Sundays from 07:00 UTC.*the database's in the first" "$FAKE/out" &&
    deploy --yes --name breakingbsyn --update-window saturday-22:30 && [[ $(param updateWindow) == '"Saturday-22:30"' ]] &&
    deploy --yes --name breakingbsyn && [[ $(param updateWindow) == '"Saturday-22:30"' ]] &&
    ! deploy --yes --name breakingbsyn --update-window 22:30 && grep -q "a day and a time in UTC, such as Sunday-07:00" "$FAKE/out"
}
check "Azure's automatic upgrades keep to a weekly window, which an update keeps (DEP-02, INF-01)" t15w

world
t15f() {
  deploy --yes --name breakingbsyn --ai on && [[ $(param attention) != *"Prompt Shields"* ]] && grep -q "Prompt Shields.*typed in a prompt or hidden in a document" "$FAKE/out"
}
check "with AI on, the plan says that Prompt Shields blocks attacks in prompts and documents, and nothing is left to do for it (SEC-02)" t15f

world
t15g() {
  deploy --yes --name breakingbsyn && grep -q "Release: v1.2.3 (Flux: Compliant)" "$FAKE/out" && grep -q "Region: eastus2" "$FAKE/out"
}
check "the summary names the release Flux runs and the deployment's own region (DEP-06)" t15g

world
t15h() {
  # 100 vCPUs, all in use, 10 of them by this deployment's two 4-vCPU and one 2-vCPU nodes.
  deploy --yes --name breakingbsyn || return 1
  jq '.[0].currentValue = 100 | .[1].currentValue = 100' "$FAKE/vm-usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/vm-usage.json"
  deploy --yes --name breakingbsyn && grep -q "Updating the existing deployment breakingbsyn" "$FAKE/out"
}
check "an update counts the nodes the deployment already runs as free quota for it (DEP-04)" t15h

world
touch "$FAKE/deploy-fails"
t15i() {
  ! deploy --yes --name breakingbsyn || return 1
  rm "$FAKE/deploy-fails"
  echo kv-breakingbsyn >"$FAKE/taken"
  deploy --yes --name breakingbsyn && grep -q "Updating the existing deployment breakingbsyn" "$FAKE/out"
}
check "a retry after a deployment that stopped before its cluster updates it instead of refusing its own names (DEP-04, INF-03)" t15i

world
echo true >"$FAKE/group-exists"
jq -n --arg rg "$RG_ID" '[{id: ($rg + "/providers/Microsoft.Network/virtualNetworks/vnet-breakingbsyn"), tagged: false}]' >"$FAKE/resources.json"
t15j() {
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "have names this deployment uses but do not belong to deployment breakingbsyn" "$FAKE/out" &&
    grep -q "virtualNetworks/vnet-breakingbsyn" "$FAKE/out"
}
check "a resource with one of the deployment's names that is not its own stops the run before anything changes (INF-02)" t15j

world
t15k() {
  ! (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --config "$CONFIG" --resource-group rg-synthetic --hostname bb.example.com \
    --release v1.2.3 --yes --name breakingbsyn) >"$FAKE/out" 2>&1 && [[ $(created) == 0 ]] && grep -q "Image digest of v1.2.3 .*no default" "$FAKE/out" || return 1
  deploy --yes --name breakingbsyn && rm "$FAKE/az.log" &&
    (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --config "$CONFIG" --resource-group rg-synthetic --release v1.2.3 --yes --name breakingbsyn) >"$FAKE/out" 2>&1 &&
    [[ $(param imageDigest) == "\"$DIGEST\"" ]]
}
check "a release's image digest is never taken from another release; an update of the same release keeps its own (SEC-13)" t15k

world
t15l() {
  ! deploy --yes --name breakingbsyn --readers "$(printf 'alice@example.com,%.0s' {1..21})" && [[ $(created) == 0 ]] &&
    grep -q "At most 20 database readers; 21 were given" "$FAKE/out"
}
check "more database readers than the chart takes stop the run before anything is created (DB-09)" t15l

world
t15m() {
  deploy --yes --name breakingbsyn --subscription "$OTHER_SUB" &&
    grep -q "^account set --subscription $OTHER_SUB" "$FAKE/az.log" &&
    [[ $(cat "$FAKE/subscription") == "$SUB" ]]
}
check "the Azure CLI's subscription is set back to the caller's when the run ends" t15m

world
t15o() {
  deploy --yes --name breakingbsyn --dns-zone "$zone" --api-server-cidrs 192.0.2.0/24 || return 1
  deploy --yes --name breakingbsyn && [[ $(param dnsZoneResourceId) == "\"$zone\"" && $(param apiServerAllowedCidrs) == '["192.0.2.0/24"]' ]] || return 1
  deploy --yes --name breakingbsyn --dns-zone none --api-server-cidrs NONE &&
    [[ $(param dnsZoneResourceId) == '""' && $(param apiServerAllowedCidrs) == '[]' ]]
}
check "an update keeps the DNS zone and the API server's addresses, and none clears each (DEP-02, SEC-12)" t15o

world
t15p() {
  deploy --yes --name breakingbsyn || return 1
  touch "$FAKE/deploy-fails"
  ! deploy --yes --name breakingbsyn || return 1
  jq -n '[{resourceGroup: "rg-synthetic", tags: {app: "breaking-b", "breaking-b-deployment": "breakingbsyn"}}]' >"$FAKE/clusters.json"
  ! (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --show-endpoints) >"$FAKE/out" 2>&1 &&
    grep -q "The last run of the deployment breaking-b-breakingbsyn in rg-synthetic did not finish" "$FAKE/out" && ! grep -q "1. Addresses" "$FAKE/out"
}
check "--show-endpoints says that the last run failed instead of printing a summary without addresses (DEP-07)" t15p

world
t15n() {
  mkdir "$FAKE/keep" && touch "$FAKE/keep/file" &&
    BB_BUNDLE_DIR=$FAKE/keep deploy --yes --name breakingbsyn && [[ -f $FAKE/keep/file ]]
}
check "a checkout's deploy.sh removes only the directory it created, whatever BB_BUNDLE_DIR says" t15n

world
t16() {
  deploy --yes --name breakingbsyn && rm "$FAKE/az.log" &&
    jq -n '[{resourceGroup: "rg-synthetic", tags: {app: "breaking-b", "breaking-b-deployment": "breakingbsyn"}}, {resourceGroup: "rg-other", tags: {app: "other", "breaking-b-deployment": "other"}}]' >"$FAKE/clusters.json" &&
    (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --show-endpoints) >"$FAKE/out" 2>&1 &&
    grep -q "^1. Addresses" "$FAKE/out" && grep -q "Deployment ID: breakingbsyn" "$FAKE/out" &&
    grep -q "Resource group: rg-synthetic" "$FAKE/out" && grep -q "teardown.sh --resource-group rg-synthetic --deployment-id breakingbsyn" "$FAKE/out" &&
    ! grep -q " create " "$FAKE/az.log"
}
check "--show-endpoints reproduces the summary from the deployment outputs and tags, creating nothing (DEP-07, DS-11)" t16

world
echo true >"$FAKE/group-exists"
t17() { deploy --name breakingbsyn --yes --what-if && [[ $(created) == 0 ]] && grep -q "^deployment group what-if " "$FAKE/az.log"; }
check "--what-if previews and creates nothing" t17

t18() {
  "$DEPLOY" --help 2>"$FAKE/help"; [[ $? == 2 ]] &&
    grep -q -- "--show-endpoints" "$FAKE/help" && grep -q "^Requires" "$FAKE/help" && ! grep -q '^#' "$FAKE/help"
}
check "--help prints the usage the flags reference is generated from (DEP-08)" t18

t19() {
  for size in small standard large; do
    want=$(grep "^cost()" "$DEPLOY" | grep -Eo "$size\) echo [0-9]+" | grep -Eo '[0-9]+$')
    column=$(($(printf 'small\nstandard\nlarge\n' | grep -n "^$size$" | cut -d: -f1) + 2))
    total=$(grep -E '^\| \*\*Total\*\*' "$ROOT/docs/specification/costs.md" | tr -d ',*' | awk -F'|' -v col="$column" '{print $col}' | grep -Eo '[0-9]+')
    [[ -n $want && $want == "$total" ]] || return 1
  done
}
check "the cost deploy.sh prints for each size matches the Costs page (DEP-05)" t19

t19b() {
  local pool min max
  pool=$(awk "/name: 'system'/{p=1} p&&/^      }/{exit} p" "$ROOT/deploy/bicep/modules/cluster.bicep")
  min=$(grep -Eo 'minCount: [0-9]+' <<<"$pool" | grep -Eo '[0-9]+')
  max=$(grep -Eo 'maxCount: [0-9]+' <<<"$pool" | grep -Eo '[0-9]+')
  [[ -n $min && $min -ge 2 ]] && grep -q "^readonly SYSTEM_MIN_NODES=$min SYSTEM_MAX_NODES=$max$" "$DEPLOY"
}
check "deploy.sh's system pool size matches the template's, at least the two nodes AKS requires (INF-01, DEP-04)" t19b

world
t27() {
  deploy --yes --name breakingbsyn --parameters-only "$FAKE/azd.parameters.json" &&
    grep -q "^group create " "$FAKE/az.log" && ! grep -q "^deployment group create " "$FAKE/az.log" &&
    [[ $(jq -r '.parameters.deploymentId.value' "$FAKE/azd.parameters.json") == breakingbsyn ]] || return 1
  # azd deploys; the hook then runs the steps after the deployment.
  cp "$FAKE/azd.parameters.json" "$FAKE/params.json" && cp "$FAKE/outputs.json" "$FAKE/deployed" &&
    jq -n '[{resourceGroup: "rg-synthetic", tags: {app: "breaking-b", "breaking-b-deployment": "breakingbsyn"}}, {resourceGroup: "rg-other", tags: {app: "other", "breaking-b-deployment": "other"}}]' >"$FAKE/clusters.json" &&
    (cd "$FAKE" && PATH="$WORK/bin:$PATH" "$DEPLOY" --after-deployment --resource-group rg-synthetic --deployment-id breakingbsyn) >"$FAKE/out" 2>&1 &&
    grep -q "^role assignment create --scope .*/namespaces/breaking-b " "$FAKE/az.log" && grep -q "^1. Addresses" "$FAKE/out"
}
check "the Azure Developer CLI hooks: preflight writes the parameters without deploying, and the steps after the deployment print the summary" t27

t28() {
  local key usage
  usage=$(sed -n '/^# Usage:/,/^# Requires/p' "$DEPLOY")
  while IFS= read -r key; do
    grep -qw -- "$key" <<<"$usage" || { echo "not in deploy.sh --help: $key" >"$FAKE/out"; return 1; }
  done < <(grep -Eo '^# BREAKINGB_[A-Z_]+' "$ROOT/deploy.env.example" | cut -c13-)
}
check "every setting in deploy.env.example is one deploy.sh documents (DEP-03)" t28

fi
if part assets; then
# The release assets (CI-04, DEP-01): bundled, then run piped through bash
# from a directory with no repository, with the test's own template and
# model file out of the environment, and no Bicep: the release carries its
# template built (DEP-04).
world
t29() {
  mkdir "$FAKE/tmp" && touch "$FAKE/no-bicep"
  (cd "$FAKE" && cat "$WORK/bundle/deploy.sh" | env -u BB_TEMPLATE_FILE -u BB_MODELS_FILE PATH="$WORK/bin:$PATH" TMPDIR="$FAKE/tmp" \
    bash -s -- --config "$CONFIG" --resource-group rg-synthetic --hostname bb.example.com --yes --name breakingbsyn) >"$FAKE/out" 2>&1 &&
    [[ $(param releaseTag) == '"v9.8.7"' && $(param imageDigest) == "\"$DIGEST\"" && $(param releaseCommit) == "\"$RELEASE_COMMIT\"" ]] &&
    [[ $(param repository) == '"synthetic-owner/breaking-b.fork"' && $(param chartDigest) == "\"$CHART_DIGEST\"" ]] &&
    grep -q "^deployment group create " "$FAKE/az.log" && ! grep -q "Bicep" "$FAKE/out" &&
    [[ -z $(ls -A "$FAKE/tmp") ]]
}
check "the bundled deploy.sh runs piped without Bicep, installs the release, commit, digests and publishing repository stamped into it, and removes its files (CI-04, DEP-01, DEP-04, SEC-13)" t29

world
t29d() {
  (cd "$FAKE" && cat "$WORK/bundle/deploy.sh" | env -u BB_TEMPLATE_FILE -u BB_MODELS_FILE PATH="$WORK/bin:$PATH" \
    bash -s -- --config "$CONFIG" --resource-group rg-synthetic --hostname bb.example.com --yes --name breakingbsyn \
    --release v9.8.6 --image-digest "$DIGEST") >"$FAKE/out" 2>&1 &&
    [[ $(param releaseTag) == '"v9.8.6"' && $(param releaseCommit) == '""' && $(param chartDigest) == '""' ]]
}
check "another release than the stamped one is read at its tag, never at the stamped commit or with the stamped chart (SEC-13)" t29d

world
t29i() {
  (cd "$FAKE" && cat "$WORK/bundle/deploy.sh" | env -u BB_TEMPLATE_FILE -u BB_MODELS_FILE PATH="$WORK/bin:$PATH" \
    bash -s -- --config "$CONFIG" --resource-group rg-synthetic --hostname bb.example.com --yes --name breakingbsyn) >"$FAKE/out" 2>&1 || return 1
  # The same release from a checkout keeps the chart it was deployed with; the same tag of another repository does not.
  deploy --yes --name breakingbsyn --release v9.8.7 && [[ $(param chartDigest) == "\"$CHART_DIGEST\"" ]] &&
    [[ $(param releaseCommit) == "\"$RELEASE_COMMIT\"" ]] &&
    deploy --yes --name breakingbsyn --release v9.8.7 --repository another/breaking-b && [[ $(param chartDigest) == '""' && $(param releaseCommit) == '""' ]]
}
check "an update to the release already installed keeps its chart's digest, for the repository it came from only (SEC-13)" t29i

world
t29e() {
  mkdir "$FAKE/tmp"
  ! (cd "$FAKE" && cat "$WORK/bundle/deploy.sh" | env -u BB_TEMPLATE_FILE -u BB_MODELS_FILE PATH="$WORK/bin:$PATH" TMPDIR="$FAKE/tmp" \
    bash -s -- --config "$CONFIG" --resource-group rg-synthetic --hostname bb.example.com --yes --name breakingbsyn \
    --release not-a-tag) >"$FAKE/out" 2>&1 &&
    grep -q "Not a release tag" "$FAKE/out" && [[ -z $(ls -A "$FAKE/tmp") ]]
}
check "the bundled deploy.sh removes its files when it stops early too" t29e

world
t29f() {
  local script
  for script in deploy teardown db-connect; do
    (cd "$FAKE" && cat "$WORK/bundle/$script.sh" | PATH="$WORK/bin:$PATH" bash -s -- --help) >"$FAKE/out" 2>&1
    [[ $? == 2 ]] && grep -qx "Usage:" "$FAKE/out" && grep -q "^  $script.sh " "$FAKE/out" || return 1
  done
}
check "each bundled asset, piped, prints its own help, and db-connect.sh is one of them (DEP-01, DB-09)" t29f

t29b() {
  ! "$ROOT/scripts/build/bundle-deploy.sh" --release 9.8.7 --commit "$RELEASE_COMMIT" --digest "$DIGEST" --chart-digest "$CHART_DIGEST" --repository a/b --template "$WORK/main.json" --out "$WORK/bundle" 2>"$FAKE/out" &&
    ! "$ROOT/scripts/build/bundle-deploy.sh" --release v9.8.7 --commit "$RELEASE_COMMIT" --digest sha256:0 --chart-digest "$CHART_DIGEST" --repository a/b --template "$WORK/main.json" --out "$WORK/bundle" 2>>"$FAKE/out" &&
    ! "$ROOT/scripts/build/bundle-deploy.sh" --release v9.8.7 --commit "$RELEASE_COMMIT" --digest "$DIGEST" --repository a/b --template "$WORK/main.json" --out "$WORK/bundle" 2>>"$FAKE/out" &&
    grep -q -- "--chart-digest takes sha256:" "$FAKE/out" &&
    ! "$ROOT/scripts/build/bundle-deploy.sh" --release v9.8.7 --commit "$RELEASE_COMMIT" --digest "$DIGEST" --chart-digest "$CHART_DIGEST" --template "$WORK/main.json" --out "$WORK/bundle" 2>>"$FAKE/out" &&
    ! grep -n "source \"\$HERE" "$WORK/bundle/deploy.sh" "$WORK/bundle/teardown.sh" "$WORK/bundle/db-connect.sh" | grep -v "type -t bb_value" >>"$FAKE/out"
}
check "the bundler refuses a release that is not a tag, a digest that is not one or no repository, and the assets source no repository file" t29b

world
t29g() {
  deploy --yes --name breakingbsyn && [[ $(param repository) == '"perspectivism/breaking-b"' ]] &&
    deploy --yes --name breakingbsyn --repository synthetic-owner/breaking-b && [[ $(param repository) == '"synthetic-owner/breaking-b"' ]] &&
    ! deploy --yes --name breakingbsyn --repository 'not a repository' && grep -q "The repository is OWNER/NAME" "$FAKE/out"
}
check "a checkout deploys the default repository's release unless --repository names another, and refuses one that is not OWNER/NAME (CI-04)" t29g

world
jq '.variables.presets[].systemVmSize = "[variables(\u0027systemVmSize\u0027)]"' "$WORK/main.json" >"$WORK/expression.json"
t29h() {
  ! "$ROOT/scripts/build/bundle-deploy.sh" --release v9.8.7 --commit "$RELEASE_COMMIT" --digest "$DIGEST" --chart-digest "$CHART_DIGEST" --repository a/b --template "$WORK/expression.json" --out "$WORK/bundle" 2>"$FAKE/out" &&
    grep -q "its small preset is missing or not literal values" "$FAKE/out" &&
    ! BB_TEMPLATE_FILE=$WORK/expression.json deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "The template's small preset is missing or is not literal values" "$FAKE/out"
}
check "a template whose size presets hold expressions is refused by the bundler, and by deploy.sh before anything is created (CI-04, DEP-04)" t29h

world
t30() {
  other_app
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "app registration breaking-b-breakingbsyn already exists in this tenant and does not belong to deployment breakingbsyn in rg-synthetic" "$FAKE/out" || return 1
  rm "$FAKE/app-tags.json"
  deploy --yes --name breakingbsyn
}
check "deploy changes nothing when another subscription's deployment has the app registration's name, and updates its own (INF-02)" t30

world
t30b() { touch "$FAKE/graph-denied"; ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "Could not look up the app registration" "$FAKE/out"; }
check "deploy changes nothing when it cannot tell whether the app registration's name is taken (INF-02)" t30b

world
t30c() {
  echo true >"$FAKE/group-exists"
  jq -n --arg rg "$RG_ID" '{value: [{id: ($rg + "/providers/Microsoft.Consumption/budgets/budget-breakingbsyn"), name: "budget-breakingbsyn", properties: {notifications: {actual_GreaterThan_80_Percent: {}}}}]}' >"$FAKE/budgets.json"
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "The budget budget-breakingbsyn in rg-synthetic does not belong to deployment breakingbsyn" "$FAKE/out" || return 1
  touch "$FAKE/budgets-denied"
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "Could not read the budgets in rg-synthetic" "$FAKE/out" || return 1
  rm "$FAKE/budgets-denied"
  jq '.value[0].properties.notifications = {actual80_breakingbsyn: {}, forecast100_breakingbsyn: {}}' "$FAKE/budgets.json" >"$FAKE/b" && mv "$FAKE/b" "$FAKE/budgets.json"
  deploy --yes --name breakingbsyn
}
check "deploy never overwrites a budget of its name that another made, and updates its own (INF-02)" t30c

world
t30d() {
  deploy --yes --name breakingbsyn --size large || return 1
  touch "$FAKE/record-denied"
  : >"$FAKE/az.log"
  ! deploy --yes --name breakingbsyn && [[ $(created) == 0 ]] && grep -q "Could not read the deployments in rg-synthetic" "$FAKE/out"
}
check "an update whose earlier settings cannot be read stops instead of going back to the defaults (DEP-02)" t30d

fi

# --- teardown.sh ---------------------------------------------------
if part teardown; then


owned_world
echo breakingbsyn >"$FAKE/created-by"
t20() {
  echo breakingbsyn >"$FAKE/answers"
  BB_TTY=$FAKE/answers teardown &&
    grep -q "the resource group rg-synthetic, which this deployment created" "$FAKE/out" &&
    grep -q "database and all its backups are deleted permanently" "$FAKE/out" &&
    grep -q "Export settings" "$FAKE/out" &&
    grep -q "^group delete -n rg-synthetic --yes" "$FAKE/az.log" &&
    [[ $(grep -c "^ad app delete " "$FAKE/az.log") == 2 ]] &&
    grep -q "^role assignment delete --ids /subscriptions/synthetic-dns/" "$FAKE/az.log" &&
    grep -q "Nothing left" "$FAKE/out"
}
check "teardown lists, warns, deletes the group it created, the app registrations and outside role assignments, then finds nothing left (TDN-01 to TDN-03, DS-21)" t20

owned_world
echo breakingbsyn >"$FAKE/created-by"
t20z() {
  echo breakingbsyn >"$FAKE/answers"
  ACC_LOCATION=westus2 BB_TTY=$FAKE/answers teardown &&
    grep -q "To finish, and to check what is left, run:$" "$FAKE/out" && grep -qxF "  teardown.sh --subscription $SUB --resource-group rg-synthetic --deployment-id breakingbsyn" "$FAKE/out" &&
    grep -q "Cloud Shell ends a session after 20 minutes without typing" "$FAKE/out"
}
check "before deleting, teardown prints how to finish if the terminal closes, and in Cloud Shell warns of its 20-minute limit (TDN-01)" t20z

owned_world
echo breakingbsyn >"$FAKE/created-by"
t29c() {
  echo breakingbsyn >"$FAKE/answers"
  (cd "$FAKE" && cat "$WORK/bundle/teardown.sh" | BB_TTY=$FAKE/answers PATH="$WORK/bin:$PATH" \
    bash -s -- --resource-group rg-synthetic --deployment-id breakingbsyn) >"$FAKE/out" 2>&1 &&
    grep -q "^group delete -n rg-synthetic --yes" "$FAKE/az.log" && grep -q "Nothing left" "$FAKE/out"
}
check "the bundled teardown.sh runs piped and removes the deployment (CI-04, TDN-01)" t29c

owned_world
echo breakingbsyn >"$FAKE/created-by"
deploy --yes --name breakingbsyn --dns-zone "$zone" >/dev/null
jq '. + [{name: "bb-staging", type: "Microsoft.Network/dnszones/A", ips: ["203.0.113.10"]}]' "$FAKE/records.json" >"$FAKE/rr" && mv "$FAKE/rr" "$FAKE/records.json"
rm -f "$FAKE/az.log"
t20b() {
  teardown --yes &&
    grep -q "the gateway's address 203.0.113.10 in the A record bb.example.com in the DNS zone example.com" "$FAKE/out" &&
    grep -q "^network dns record-set a remove-record -n bb -a 203.0.113.10 --subscription synthetic-dns -g rg-dns -z example.com" "$FAKE/az.log" &&
    ! grep -q "another DNS provider" "$FAKE/out" &&
    grep -q "^network dns record-set a remove-record -n bb-grafana -a 203.0.113.10 " "$FAKE/az.log" &&
    grep -q "Nothing left" "$FAKE/out" && jq -e 'map(.name) == ["bb-staging"]' "$FAKE/records.json" >/dev/null
}
check "teardown removes the gateway's address from both A records in the operator's DNS zone and leaves another host's (TDN-02, TDN-03)" t20b

# The records of names and zones given up since still hold the gateway's address.
t20r() {
  owned_world
  echo breakingbsyn >"$FAKE/created-by"
  deploy --yes --name breakingbsyn --dns-zone "$zone" && deploy --yes --name breakingbsyn --dns-zone none || return 1
  teardown --yes && grep -q "Nothing left" "$FAKE/out" && [[ $(jq length "$FAKE/records.json") == 0 ]] || return 1
  owned_world
  echo breakingbsyn >"$FAKE/created-by"
  deploy --yes --name breakingbsyn --dns-zone "$zone" && deploy --yes --name breakingbsyn --hostname new.example.com --grafana-hostname none || return 1
  teardown --yes && grep -q "Nothing left" "$FAKE/out" && [[ $(jq length "$FAKE/records.json") == 0 ]] || return 1
  # A record deploy.sh wrote that holds another address by now is kept, and named at the end.
  owned_world
  echo breakingbsyn >"$FAKE/created-by"
  deploy --yes --name breakingbsyn --dns-zone "$zone" || return 1
  jq 'map(.ips = ["198.51.100.7"])' "$FAKE/records.json" >"$FAKE/rr" && mv "$FAKE/rr" "$FAKE/records.json"
  teardown --yes && [[ $(jq length "$FAKE/records.json") == 2 ]] &&
    grep -q "These address records were written by deploy.sh and do not hold this deployment's address, so they were kept: 198.51.100.7 (bb.example.com)" "$FAKE/out" || return 1
  # A zone given up that cannot be read any more does not hold the teardown up, and is reported.
  owned_world
  echo breakingbsyn >"$FAKE/created-by"
  deploy --yes --name breakingbsyn --dns-zone "$zone" && deploy --yes --name breakingbsyn --dns-zone none || return 1
  touch "$FAKE/zone-denied-example.com"
  ! teardown --yes && grep -q "^group delete " "$FAKE/az.log" &&
    grep -q "A records in the DNS zone example.com (could not be read). An earlier run wrote records there: delete those whose metadata has breakingbdeployment=breakingbsyn" "$FAKE/out"
}
check "teardown also finds the records of a name or a DNS zone given up since (TDN-02, TDN-03)" t20r

t20s() {
  owned_world
  echo breakingbsyn >"$FAKE/created-by"
  teardown --yes && grep -q "address records at another DNS provider. If you made any for bb.example.com and bb-grafana.example.com, delete them now" "$FAKE/out"
}
check "teardown names the hosts whose records are at another DNS provider (TDN-02)" t20s

# The node resource group is one Azure makes: a role on the deployment's own does not reach it.
t20t() {
  owned_world
  echo breakingbsyn >"$FAKE/created-by"
  touch "$FAKE/nodes-denied"
  ! teardown --yes && grep -q "^group delete -n rg-synthetic --yes" "$FAKE/az.log" &&
    grep -q "node resource group rg-synthetic-nodes (could not be read; reading it takes the Reader role on the subscription)" "$FAKE/out" &&
    [[ $(grep -c "^group exists -n rg-synthetic-nodes" "$FAKE/az.log") == 3 ]]
}
check "a node resource group that cannot be read holds up neither the deletion nor the wait, and is reported (TDN-03)" t20t

owned_world
echo breakingbsyn >"$FAKE/created-by"
deploy --yes --name breakingbsyn --dns-zone "$zone" >/dev/null
jq -n '[{name: "bb", type: "Microsoft.Network/dnszones/A", ips: ["198.51.100.5"]}]' >"$FAKE/records.json"
rm -f "$FAKE/az.log"
t20c() {
  teardown --yes && grep -q "The A record bb.example.com in the DNS zone example.com is kept: it holds no address of this deployment's gateway" "$FAKE/out" &&
    ! grep -qE "record-set a remove-record|record-set a delete" "$FAKE/az.log" && jq -e '.[0].ips == ["198.51.100.5"]' "$FAKE/records.json" >/dev/null
}
check "teardown keeps an A record that points somewhere else now, such as a replacement service (TDN-02)" t20c

owned_world
deploy --yes --name breakingbsyn --dns-zone "$zone" >/dev/null
jq -n '[{name: "bb", type: "Microsoft.Network/dnszones/A", ips: ["203.0.113.10"]}]' >"$FAKE/records.json"
rm -f "$FAKE/az.log"
t20m() {
  touch "$FAKE/gateway-denied"
  ! teardown --yes && grep -q "Could not read the gateway's address in rg-synthetic-nodes" "$FAKE/out" && ! grep -q " delete " "$FAKE/az.log" || return 1
  rm "$FAKE/gateway-denied"
  touch "$FAKE/zone-denied"
  ! teardown --yes && grep -q "Could not read the A records in the DNS zone example.com" "$FAKE/out" && ! grep -q " delete " "$FAKE/az.log" || return 1
  rm "$FAKE/zone-denied"
  # The deployment stopped before recording its outputs: the node group comes from the cluster.
  echo '{}' >"$FAKE/deployed"
  teardown --yes && grep -q "^network dns record-set a remove-record -n bb -a 203.0.113.10 " "$FAKE/az.log"
}
check "teardown deletes nothing while the gateway's address or its DNS record cannot be read, and finds the address from the cluster when nothing recorded it (TDN-02)" t20m

owned_world
deploy --yes --name breakingbsyn --dns-zone "$zone" >/dev/null
t20n() {
  jq -n '[{name: "bb", type: "Microsoft.Network/dnszones/A", ips: ["203.0.113.10"]}]' >"$FAKE/records.json"
  touch "$FAKE/nodes-gone"
  ! teardown --yes && grep -q "A records in the DNS zone example.com: 203.0.113.10 (bb.example.com). The cluster is gone" "$FAKE/out" &&
    ! grep -q "record-set a remove-record" "$FAKE/az.log" && ! grep -q "Nothing left" "$FAKE/out"
}
check "a record whose address can no longer be told from the gateway's, the cluster being gone, is reported as left (TDN-03)" t20n

owned_world
echo breakingbsyn >"$FAKE/created-by"
touch "$FAKE/role-delete-fails"
t20d() {
  ! teardown --yes && grep -q "Still present, or not known to be gone:" "$FAKE/out" && grep -q "role assignment /subscriptions/synthetic-dns/" "$FAKE/out"
}
check "a role assignment teardown could not delete is reported as still present, and teardown fails (TDN-03)" t20d

world
echo true >"$FAKE/group-exists"
other_app
jq -n '[{id: "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-live/providers/Microsoft.ContainerService/managedClusters/aks-breakingbsyn", tagged: true}]' >"$FAKE/resources.json"
t20e() {
  teardown --yes && grep -q "are kept: breaking-b-breakingbsyn .*, of /subscriptions/$OTHER_SUB/resourcegroups/rg-synthetic" "$FAKE/out" &&
    ! grep -qE "^ad app delete |^resource delete " "$FAKE/az.log"
}
check "teardown keeps app registrations and resources of a deployment with the same ID in another subscription or group, recorded or not (INF-02, TDN-01)" t20e

fi
if part ownership; then
owned_world
t20h() {
  # Recorded, but since taken over by another deployment; then neither tagged nor recorded.
  other_app
  jq '.owned.value.directoryObjects = ["app-breaking-b-breakingbsyn"]' "$FAKE/deployed" >"$FAKE/d" && mv "$FAKE/d" "$FAKE/deployed"
  teardown --yes && ! grep -q "^ad app delete " "$FAKE/az.log" || return 1
  owned_world
  echo '[]' >"$FAKE/app-tags.json"
  teardown --yes && grep -q "with no resource group named" "$FAKE/out" && ! grep -q "^ad app delete " "$FAKE/az.log" || return 1
  owned_world
  echo '[]' >"$FAKE/app-tags.json"
  jq '.owned.value.directoryObjects = ["app-breaking-b-breakingbsyn"]' "$FAKE/deployed" >"$FAKE/d" && mv "$FAKE/d" "$FAKE/deployed"
  teardown --yes && [[ $(grep "^ad app delete " "$FAKE/az.log") == "ad app delete --id app-breaking-b-breakingbsyn" ]]
}
check "an app registration tagged for another deployment is kept even when recorded; an untagged one goes only when recorded (INF-02)" t20h

owned_world
t20i() {
  touch "$FAKE/graph-denied"
  ! teardown --yes && grep -q "app registration breaking-b-breakingbsyn (could not be read)" "$FAKE/out" && ! grep -q "Nothing left" "$FAKE/out" || return 1
  echo '[]' >"$FAKE/resources.json"
  ! teardown --yes && grep -q "app registration breaking-b-breakingbsyn (could not be read)" "$FAKE/out" && ! grep -q "Nothing left" "$FAKE/out"
}
check "an app registration that cannot be read is reported, never taken as gone, with or without resources left (TDN-03)" t20i

owned_world
t20j() {
  echo '[]' >"$FAKE/resources.json"
  rm "$FAKE/apps"
  touch "$FAKE/nodes-gone"
  teardown --yes && grep -q "^role assignment delete --ids /subscriptions/synthetic-dns/" "$FAKE/az.log" && grep -q "Nothing left" "$FAKE/out"
}
check "a later teardown removes a role assignment an earlier one left, though no resource is left (TDN-03)" t20j

owned_world
t20k() {
  touch "$FAKE/record-denied"
  ! teardown --yes && grep -q "Could not read the deployment record in rg-synthetic" "$FAKE/out" && ! grep -q " delete " "$FAKE/az.log"
}
check "teardown deletes nothing when the deployment record cannot be read (TDN-01)" t20k

owned_world
t20l() {
  echo breakingbsyn >"$FAKE/created-by"
  budgets someone_elses
  jq --arg rg "$RG_ID" '.owned.value.resources += [$rg + "/providers/Microsoft.Consumption/budgets/budget-breakingbsyn"]' "$FAKE/deployed" >"$FAKE/d" && mv "$FAKE/d" "$FAKE/deployed"
  teardown --yes && grep -qi "kept: .*/budgets/budget-breakingbsyn" "$FAKE/out" && ! grep -qi "budgets/" "$FAKE/deleted" && ! grep -q "^group delete" "$FAKE/az.log" || return 1
  owned_world
  budgets actual80_breakingbsyn
  teardown --yes && grep -qi "budgets/budget-breakingbsyn" "$FAKE/deleted"
}
check "teardown deletes the budget whose notifications name the deployment, recorded or not, and keeps another with its name and the group (INF-02)" t20l

owned_world
jq 'map(if (.id | test("flexibleServers")) then .tagged = false else . end)' "$FAKE/resources.json" >"$FAKE/r" && mv "$FAKE/r" "$FAKE/resources.json"
t20f() {
  teardown --yes && grep -q "kept: .*flexibleservers/psql-synthetic" "$FAKE/out" && ! grep -qi "flexibleservers/psql-synthetic" "$FAKE/deleted"
}
check "a recorded resource that no longer carries the deployment's tag is kept, not deleted (INF-02)" t20f

world
zone2=/subscriptions/synthetic-dns/resourceGroups/rg-dns/providers/Microsoft.Network/dnszones/example.org
t20g() {
  deploy --yes --name breakingbsyn --dns-zone "$zone" || return 1
  ! deploy --yes --name breakingbsyn --dns-zone "$zone2" --hostname bb.example.org && grep -q "bb-grafana.example.com is not in the DNS zone example.org" "$FAKE/out" || return 1
  deploy --yes --name breakingbsyn --dns-zone "$zone2" --hostname bb.example.org --grafana-hostname g.example.org || return 1
  for name in bb bb-grafana; do
    [[ $(param attention) == *"The A record for $name.example.com in the DNS zone example.com pointed at this deployment before; delete it"* ]] || return 1
  done
  [[ $(param earlierDnsZones) == "[\"$zone\"]" ]] || return 1
  deploy --yes --name breakingbsyn --hostname bb.example.org && [[ $(param attention) != *"pointed at this deployment before"* ]]
}
check "moving to another DNS zone names the old records to delete (INF-02, TDN-02)" t20g

# A run by someone who may not make budgets on the subscription, then one by someone who may.
t20u() {
  world
  no_subscription_rights
  deploy --yes --name breakingbsyn && [[ $(param budgetCoversNodes) == false && $(param budgetAmount) == 100 ]] || return 1
  rm "$FAKE/scoped-permissions.json"
  budgets actual80_breakingbsyn
  # The amount follows what the alert now counts.
  deploy --yes --name breakingbsyn && [[ $(param budgetCoversNodes) == true && $(param budgetAmount) == 600 && $(param subscriptionBudgetMade) == true ]] && [[ $(jq '.value | length' "$FAKE/budgets.json") == 0 ]] || return 1
  no_subscription_rights
  deploy --yes --name breakingbsyn && [[ $(param attention) == *"The budget an earlier run made on the subscription counts the nodes and stays"* ]]
}
check "the budget on the subscription takes the place of the group's, so that no alert comes twice (INF-02)" t20u

owned_world
t20p() {
  echo breakingbsyn >"$FAKE/created-by"
  subscription_budget actual80_breakingbsyn rg-synthetic
  teardown --yes && grep -q "the budget alert /subscriptions/$SUB/providers/microsoft.consumption/budgets/budget-breakingbsyn" "$FAKE/out" &&
    grep -qx "/subscriptions/$SUB/providers/microsoft.consumption/budgets/budget-breakingbsyn" "$FAKE/deleted" && grep -q "Nothing left" "$FAKE/out" || return 1
  owned_world
  subscription_budget actual80_breakingbsyn rg-other
  teardown --yes && ! grep -q budgets "$FAKE/deleted" || return 1
  # Who may not read the subscription's budgets made none, unless the record says one was made.
  owned_world
  touch "$FAKE/budgets-denied"
  echo breakingbsyn >"$FAKE/created-by"
  ! teardown --yes && grep -q "the budget alert on the subscription (could not be read)" "$FAKE/out" || return 1
  owned_world
  touch "$FAKE/budgets-denied"
  echo breakingbsyn >"$FAKE/created-by"
  jq '.parameters.budgetCoversNodes.value = false | .parameters.subscriptionBudgetMade.value = false' "$FAKE/params.json" >"$FAKE/p" && mv "$FAKE/p" "$FAKE/params.json"
  teardown --yes && grep -q "Nothing left" "$FAKE/out" || return 1
  # Another run made one, though the last could not.
  owned_world
  touch "$FAKE/budgets-denied"
  echo breakingbsyn >"$FAKE/created-by"
  jq '.parameters.budgetCoversNodes.value = false | .parameters.subscriptionBudgetMade.value = true' "$FAKE/params.json" >"$FAKE/p" && mv "$FAKE/p" "$FAKE/params.json"
  ! teardown --yes && grep -q "the budget alert on the subscription (could not be read)" "$FAKE/out"
}
check "teardown deletes the subscription's budget for this deployment and group, keeps another group's, and reports one it cannot read (INF-02, TDN-03)" t20p

owned_world
t21() {
  echo wrong >"$FAKE/answers"
  ! BB_TTY=$FAKE/answers teardown && ! grep -q " delete " "$FAKE/az.log" && grep -q "Nothing was deleted" "$FAKE/out"
}
check "teardown deletes nothing unless the deployment ID is typed back (TDN-01)" t21

owned_world
jq --arg rg "$RG_ID" '. + [{id: ($rg + "/providers/Microsoft.Storage/storageAccounts/unrelated"), tagged: false}]' "$FAKE/resources.json" >"$FAKE/r" && mv "$FAKE/r" "$FAKE/resources.json"
t22() {
  teardown --yes &&
    grep -qi "kept: .*/storageAccounts/unrelated" "$FAKE/out" &&
    ! grep -q "^group delete" "$FAKE/az.log" &&
    ! grep -qi "unrelated" "$FAKE/deleted" &&
    grep -qi "managedclusters/aks-synthetic" "$FAKE/deleted" && grep -qi "flexibleservers/psql-synthetic" "$FAKE/deleted"
}
check "in a reused group with an unrelated resource, teardown deletes only what the deployment owns and keeps the group (INF-02, TDN-02, DS-24)" t22

# deleted_vault SUBSCRIPTION GROUP: a soft-deleted vault tagged with the ID, from that group.
deleted_vault() {
  jq -n --arg s "$1" --arg g "$2" '[{name: "kv-breakingbsyn", properties: {location: "eastus2", tags: {"breaking-b-deployment": "breakingbsyn"},
    vaultId: ("/subscriptions/" + $s + "/resourceGroups/" + $g + "/providers/Microsoft.KeyVault/vaults/kv-breakingbsyn")}}]' >"$FAKE/deleted-vaults"
}
owned_world
echo breakingbsyn >"$FAKE/created-by"
deleted_vault "$SUB" rg-synthetic
t23() {
  echo nope >"$FAKE/answers"
  BB_TTY=$FAKE/answers teardown --yes --purge && ! grep -q "^keyvault purge" "$FAKE/az.log" && grep -q "Not purged" "$FAKE/out" || return 1
  owned_world
  echo breakingbsyn >"$FAKE/created-by"
  deleted_vault "$SUB" rg-synthetic
  echo purge >"$FAKE/answers"
  BB_TTY=$FAKE/answers teardown --yes --purge && grep -q "^keyvault purge --name kv-breakingbsyn --location eastus2" "$FAKE/az.log"
}
check "purging soft-deleted resources needs its own confirmation, even with --yes (TDN-02, DS-23)" t23

world
echo false >"$FAKE/group-exists"
echo "[]" >"$FAKE/resources.json"
deleted_vault "$SUB" rg-synthetic
# Only the first is this deployment's; the second has its name in another group.
jq -n --arg s "$(tr '[:upper:]' '[:lower:]' <<<"$RG_ID")" '{value: [
  {id: "app-old", uniqueName: "breaking-b-breakingbsyn", tags: ["breaking-b-deployment=breakingbsyn", "breaking-b-scope=" + $s]},
  {id: "app-other", uniqueName: "breaking-b-breakingbsyn-mcp", tags: ["breaking-b-deployment=breakingbsyn", "breaking-b-scope=" + $s + "-other"]}]}' >"$FAKE/deleted-apps"
t23b() {
  echo purge >"$FAKE/answers"
  BB_TTY=$FAKE/answers teardown --purge && grep -q "Nothing left" "$FAKE/out" &&
    grep -q "^keyvault purge --name kv-breakingbsyn --location eastus2" "$FAKE/az.log" && grep -q "deletedItems/app-old" "$FAKE/purged" && ! grep -q "app-other" "$FAKE/purged" &&
    grep -q "Key Vault kv-breakingbsyn, which was $RG_ID/providers/Microsoft.KeyVault/vaults/kv-breakingbsyn" "$FAKE/out"
}
check "a later teardown --purge finds what an earlier teardown left soft-deleted, by the deployment tag (TDN-02, DS-23)" t23b

world
echo false >"$FAKE/group-exists"
echo "[]" >"$FAKE/resources.json"
deleted_vault "$SUB" rg-other
jq -n --arg s "$SUB" '[{name: "ai-breakingbsyn", location: "eastus2", tags: {"breaking-b-deployment": "breakingbsyn"},
  id: ("/subscriptions/" + $s + "/providers/Microsoft.CognitiveServices/locations/eastus2/resourceGroups/rg-other/deletedAccounts/ai-breakingbsyn")}]' >"$FAKE/deleted-accounts"
t23c() {
  echo purge >"$FAKE/answers"
  BB_TTY=$FAKE/answers teardown --purge && grep -q "Nothing to purge" "$FAKE/out" && ! grep -q " purge " "$FAKE/az.log" || return 1
  sed 's/rg-other/rg-synthetic/' "$FAKE/deleted-accounts" >"$FAKE/deleted-accounts.new" && mv "$FAKE/deleted-accounts.new" "$FAKE/deleted-accounts"
  BB_TTY=$FAKE/answers teardown --purge && grep -q "^cognitiveservices account purge -g rg-synthetic -n ai-breakingbsyn -l eastus2" "$FAKE/az.log" && ! grep -q "^keyvault purge" "$FAKE/az.log"
}
check "--purge leaves a Key Vault and a Foundry resource another group's deployment with the same ID left soft-deleted (INF-02, TDN-02)" t23c

fi

# --- db-connect.sh -------------------------------------------------
if part connect; then

connect_world() {
  world
  deploy --yes --name breakingbsyn >/dev/null
  jq -n '[{resourceGroup: "rg-synthetic", tags: {app: "breaking-b", "breaking-b-deployment": "breakingbsyn"}}, {resourceGroup: "rg-other", tags: {app: "other", "breaking-b-deployment": "other"}}]' >"$FAKE/clusters.json"
  echo '["0.0.0.0/32"]' >"$FAKE/ranges.json"
  rm -f "$FAKE/az.log"
}
connect() { mkdir -p "$FAKE/tmp"; (cd "$FAKE" && TMPDIR=$FAKE/tmp BB_PROPAGATION_SLEEP=0 PATH="$WORK/bin:$PATH" "$CONNECT" "$@") >"$FAKE/out" 2>&1; }

connect_world
t24() {
  connect -- -c "select 1" &&
    [[ $(head -n1 "$FAKE/range-history") == 203.0.113.7/32 ]] &&
    grep -qx "host=psql-synthetic.postgres.database.azure.com hostaddr=127.0.0.1 port=15432 dbname=breakingb user='jane@example.com' sslmode=verify-full sslrootcert=system" "$FAKE/psql.args" &&
    grep -qx "password from token: yes" "$FAKE/psql.args" &&
    ! grep -rq synthetic-token "$FAKE/out" &&
    grep -q "automountServiceAccountToken: false" "$FAKE/pod.yaml" &&
    grep -q "app.kubernetes.io/component: db-tunnel" "$FAKE/pod.yaml" &&
    grep -q "command: \[dotnet, BreakingB.Worker.dll, db, tunnel, psql-synthetic.postgres.database.azure.com, \"5432\"\]" "$FAKE/pod.yaml" &&
    grep -q " delete pod breaking-b-db-tunnel-" "$FAKE/kubectl.log" &&
    [[ $(cat "$FAKE/ranges.json") == '["0.0.0.0/32"]' ]]
}
check "db-connect replaces the placeholder with the caller's address, verifies the real hostname over the tunnel, uses the token unprinted, and restores everything (DB-09, SEC-14, DS-19)" t24

connect_world
echo '["0.0.0.0/32","198.51.100.0/24"]' >"$FAKE/ranges.json"
echo '["198.51.100.0/24"]' >"$FAKE/ranges.json"
t25() { connect --address 192.0.2.9 && [[ $(cat "$FAKE/ranges.json") == '["198.51.100.0/24"]' ]] && grep -qx "198.51.100.0/24,192.0.2.9/32" "$FAKE/range-history"; }
check "db-connect keeps other allowed addresses and removes only its own" t25

connect_world
touch "$FAKE/pod-fails"
t26() {
  ! connect && grep -q "The relay pod did not start" "$FAKE/out" &&
    grep -q " delete pod breaking-b-db-tunnel-" "$FAKE/kubectl.log" && [[ $(cat "$FAKE/ranges.json") == '["0.0.0.0/32"]' ]]
}
check "db-connect cleans up the pod and the address after a failure too" t26

connect_world
touch "$FAKE/update-fails-once"
t26b() { ! connect && [[ $(cat "$FAKE/ranges.json") == '["0.0.0.0/32"]' ]]; }
check "an address update Azure applied but reported as failed is still removed (DB-09, SEC-12)" t26b

connect_world
touch "$FAKE/pod-fails" "$FAKE/ranges-unreadable"
t26c() {
  ! connect && grep -q "Could not read the cluster's allowed addresses, so 203.0.113.7/32 may still be allowed" "$FAKE/out" &&
    [[ -z $(ls -A "$FAKE/tmp") ]]
}
check "when the allowed addresses cannot be reread, db-connect says the address may remain and still removes its local files" t26c

connect_world
touch "$FAKE/interrupt"
t26e() {
  mkdir -p "$FAKE/tmp"
  # perl: setsid, so that the interrupt reaches this run's process group, not the test's
  # (macOS has no setsid command); and the default interrupt handling back, since the parts
  # run in the background, where a shell ignores interrupts and its programs inherit that.
  (cd "$FAKE" && TMPDIR=$FAKE/tmp BB_PROPAGATION_SLEEP=0 PATH="$WORK/bin:$PATH" perl -MPOSIX -e 'POSIX::setsid(); $SIG{INT} = "DEFAULT"; exec @ARGV' "$CONNECT") >"$FAKE/out" 2>&1 &&
    grep -qx cancelled "$FAKE/psql.args" && grep -qx "tunnel still open" "$FAKE/psql.args" &&
    [[ $(cat "$FAKE/ranges.json") == '["0.0.0.0/32"]' ]] || return 1
  for _ in $(seq 50); do
    kill -0 "$(cat "$FAKE/forward.pid")" 2>/dev/null || return 0
    sleep 0.1
  done
  return 1
}
check "Ctrl+C in psql cancels the query and leaves the tunnel open; leaving psql ends the tunnel (DB-09)" t26e

connect_world
echo 3 >"$FAKE/get-fails"
t26d() { connect -- -c "select 1" && [[ $(cat "$FAKE/get-tries") == 4 ]]; }
check "db-connect retries the first cluster read while the new address propagates" t26d

fi

exit "$FAILED"
