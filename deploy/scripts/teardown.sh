#!/usr/bin/env bash
# =====================================================================
# Breaking B: remove a deployment from Azure (Spec 2 TDN-01 to TDN-03,
# INF-02). Deletes only what the deployment owns, found by its tags and
# its recorded outputs; a resource group it did not create is kept, and
# so is anything in it that the deployment does not own.
#
# Usage:
#   teardown.sh [options]
#
# Options (each also BREAKINGB_<NAME> in the environment or the config
# file):
#   --config FILE              settings file (default deploy.env, if present)
#   --subscription ID          SUBSCRIPTION
#   --resource-group NAME      RESOURCE_GROUP
#   --deployment-id ID         DEPLOYMENT_ID (found from the tags when the
#                              subscription holds only one deployment)
#   --purge                    also purge the soft-deleted Key Vault and
#                              Foundry resource and the deleted app
#                              registrations, after a second confirmation
#   --yes                      ask nothing, except the purge's own
#                              confirmation (type purge)
#   --help
#
# Requires bash 5 or later, the Azure CLI and jq, from a terminal of your own (Linux,
# macOS or Windows Subsystem for Linux) or Azure Cloud Shell. Exit 1 on a
# failure, 2 on a usage error.
# =====================================================================
set -euo pipefail

HERE=$(cd "$(dirname "${BASH_SOURCE[0]:-.}")" && pwd)
# shellcheck source=scripts/lib/common.sh
[[ $(type -t bb_value) == function ]] || source "$HERE/../../scripts/lib/common.sh"
# Before anything else, so that the bash macOS ships says what to install.
bb_bash_ok "$BASH_VERSION"

readonly NAMESPACE=breaking-b
# A bundled release asset carries its help in BB_USAGE, since piped it has no file to read.
usage() {
  if [[ -n ${BB_USAGE-} ]]; then printf '%s\n' "$BB_USAGE"; else sed -n '/^# Usage:/,/^# =====/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; fi >&2
  exit 2
}

PURGE=0
[[ -f deploy.env ]] && BB_CONFIG=deploy.env
while (($#)); do
  case $1 in
    --config) BB_CONFIG=${2:?}; [[ -f $BB_CONFIG ]] || bb_die "No config file $BB_CONFIG."; shift ;;
    --subscription) bb_flag SUBSCRIPTION "${2:?}"; shift ;;
    --resource-group) bb_flag RESOURCE_GROUP "${2:?}"; shift ;;
    --deployment-id) bb_flag DEPLOYMENT_ID "${2:?}"; shift ;;
    --purge) PURGE=1 ;;
    --yes) BB_YES=1 ;;
    --help | -h) usage ;;
    *) bb_info "Unknown option: $1"; usage ;;
  esac
  shift
done

bb_shell_ok
bb_require_tools az jq
az account show >/dev/null 2>&1 || bb_die "Sign in to Azure first, then run this again:
  az login"
SUBSCRIPTION=$(bb_optional SUBSCRIPTION)
[[ -z $SUBSCRIPTION ]] || bb_use_subscription "$SUBSCRIPTION"

GROUP=$(bb_optional RESOURCE_GROUP)
ID=$(bb_optional DEPLOYMENT_ID)
if [[ -z $GROUP || -z $ID ]]; then
  found=$(bb_find_deployment)
  read -r GROUP ID <<<"$found"
fi
bb_id_ok "$ID" || bb_die "Not a deployment ID: $ID"
lower() { tr '[:upper:]' '[:lower:]' <<<"$1"; }
SCOPE=/subscriptions/$(az account show --query id -o tsv)/resourceGroups/$GROUP
# What could not be deleted or read, reported at the end (TDN-03): something
# that could not be read is never taken as gone.
FAILED=()

# ---------------------------------------------------------------------
# What the deployment owns (INF-02): its recorded outputs, and resources
# tagged with its ID, for a deployment that stopped before recording them.
# ---------------------------------------------------------------------
bb_title "Teardown" "Deletes one deployment from Azure. Nothing is deleted until you have seen the list and typed the deployment ID."
bb_step "1. What deployment $ID owns"
GROUP_EXISTS=$(az group exists -n "$GROUP") || bb_die "Could not look up the resource group $GROUP; nothing was deleted. See the message above."
OUTPUTS='{}'
PARAMS='{}'
if [[ $GROUP_EXISTS == true ]]; then
  # Without its record the deployment's role assignments, DNS record and
  # apps would be missed, so failing to read it stops here.
  NO_RECORD="Could not read the deployment record in $GROUP, which says what deployment $ID owns; nothing was deleted."
  NAME_OF_DEPLOYMENT=$(bb_deployment_name "$GROUP" "$ID") || bb_die "$NO_RECORD"
  if [[ -n $NAME_OF_DEPLOYMENT ]]; then
    RECORD_JSON=$(bb_az_read deployment group show -g "$GROUP" -n "$NAME_OF_DEPLOYMENT" --query '{outputs: properties.outputs, parameters: properties.parameters}') || bb_die "$NO_RECORD"
    OUTPUTS=$(jq -c '.outputs // {}' <<<"${RECORD_JSON:-"{}"}")
    PARAMS=$(jq -c '.parameters // {}' <<<"${RECORD_JSON:-"{}"}")
  fi
fi
out() { jq -c --arg k "$1" '.[$k].value // empty' <<<"$OUTPUTS"; }

# The operator's DNS zones that deploy.sh wrote records in, outside the group:
# the one in use, and any given up since. In each, this deployment's records
# are those it marked with its ID and those of its present names.
ZONE_ID=$(jq -r '.dnsZoneResourceId.value // empty' <<<"$PARAMS")
ZONES=$(jq -r '[.dnsZoneResourceId.value // empty, .earlierDnsZones.value[]?] | map(select(. != "")) | unique_by(ascii_downcase)[]' <<<"$PARAMS")
NAMES=$(jq -c '[.hostname.value, .grafanaHostname.value | select(. != null and . != "")]' <<<"$PARAMS")
# dns ZONE_ID ARGS...: an az network dns record-set command in that zone.
dns() {
  local sub group
  sub=$(sed -E 's#^/subscriptions/([^/]+)/.*#\1#' <<<"$1")
  group=$(sed -E 's#.*/resource[gG]roups/([^/]+)/.*#\1#' <<<"$1")
  bb_az_read network dns record-set "${@:2}" --subscription "$sub" -g "$group" -z "$(lower "${1##*/}")"
}
# zone_ips ZONE_ID: the addresses in this deployment's A records there now, as
# [{zone, host, record, ip, marked}], marked when deploy.sh wrote the record;
# empty when they or the zone are gone. Fails when the zone could not be read.
zone_ips() {
  local sets
  sets=$(dns "$1" a list) || return 1
  jq -c --arg zone "$1" --arg name "$(lower "${1##*/}")" --arg id "$ID" --argjson names "$NAMES" '[.[] | .name as $record
    | (.metadata.breakingbdeployment? == $id) as $marked
    | (if $record == "@" then $name else $record + "." + $name end) as $host
    | select($marked or ($names | index($host)))
    | (.aRecords // .ARecords // [])[] | {zone: $zone, host: $host, record: $record, ip: .ipv4Address, marked: $marked}]' <<<"${sets:-[]}"
}
# as_text: such entries read from standard input, for people.
as_text() { jq -r 'map("\(.ip) (\(.host))") | join(", ")'; }
# group_state GROUP: whether a resource group exists, true or false; unknown
# when Azure would not say.
group_state() { az group exists -n "$1" 2>/dev/null || echo unknown; }

# Resources tagged with the ID in this group. Those elsewhere are the node
# resource group's, where Azure copies the tags and which go with the
# cluster, or another deployment's that uses the same ID.
GROUP_PATH="$(lower "$SCOPE")/"
TAGGED=$(az resource list --tag "breaking-b-deployment=$ID" --query '[].id' -o json |
  jq -c --arg group "$GROUP_PATH" 'map(select(ascii_downcase | startswith($group)))') ||
  bb_die "Could not list the resources tagged with deployment $ID; nothing was deleted."

# What the group holds now, with tags. A recorded resource is deleted only
# while it still carries this deployment's tag: one deleted since and made
# again under the same name by something else is not this deployment's
# (INF-02). A budget carries no tags and is not listed; its notifications
# name its deployment.
LISTED='[]'
[[ $GROUP_EXISTS != true ]] || LISTED=$(az resource list -g "$GROUP" -o json | jq -c 'map({id: (.id | ascii_downcase), tag: .tags["breaking-b-deployment"]})') ||
  bb_die "Could not list the resources in $GROUP; nothing was deleted."
BUDGETS='[]'
BUDGETS_READ=1
if [[ $GROUP_EXISTS == true ]]; then
  BUDGETS=$(bb_budgets "$SCOPE" "$ID") || { BUDGETS_READ=0; BUDGETS='[]'; }
fi
# The budget on the subscription, when it counts the cluster's nodes too.
# Someone who may not read the subscription's budgets could not have made one,
# so that matters only when the record says a run made one, or nothing does.
SUB_SCOPE=${SCOPE%/resourceGroups/*}
if SUB_BUDGETS=$(bb_budgets "$SUB_SCOPE" "$ID" "$GROUP" 2>/dev/null); then
  SUB_BUDGETS=$(jq -c 'map(select(.ours) | .id)' <<<"$SUB_BUDGETS")
else
  SUB_BUDGETS='[]'
  [[ $(jq -r '"\(.budgetCoversNodes.value) \(.subscriptionBudgetMade.value // false)"' <<<"$PARAMS") == "false false" ]] || FAILED+=("the budget alert on the subscription (could not be read)")
fi
OWNED=$( (out owned | jq '.resources // []'; echo "$TAGGED") | jq -sc 'add | map(ascii_downcase) | unique' |
  jq -c --argjson listed "$LISTED" --arg id "$ID" --argjson budgets "$BUDGETS" 'map(. as $r | ($listed | map(select(.id == $r)) | first) as $live
    | select($live.tag == $id)) + ($budgets | map(select(.ours) | .id))')
ROLE_ASSIGNMENTS=$(out owned | jq -c '.roleAssignments // []')
[[ -n $ROLE_ASSIGNMENTS ]] || ROLE_ASSIGNMENTS='[]'

# The applications, by their unique names, so they are found even without
# outputs. The same ID in another subscription or resource group of the
# tenant gives the same names, so they are deleted only with evidence that
# they are this deployment's (bb_app_owner, INF-02).
RECORDED_DIRECTORY=$(out owned | jq -c '.directoryObjects // []')
[[ -n $RECORDED_DIRECTORY ]] || RECORDED_DIRECTORY='[]'
APPS='[]'
KEPT_APPS='[]'
for unique in "breaking-b-$ID" "breaking-b-$ID-mcp" "breaking-b-$ID-grafana"; do
  if ! app=$(bb_az_read rest --method get --url "https://graph.microsoft.com/v1.0/applications(uniqueName='$unique')?\$select=id,appId,displayName,tags"); then
    FAILED+=("app registration $unique (could not be read)")
  elif [[ -z $app ]]; then
    continue
  elif [[ $(bb_app_owner "$app" "$SCOPE" "$ID" "$RECORDED_DIRECTORY") == ours ]]; then
    APPS=$(jq -c --argjson a "$app" '. + [$a]' <<<"$APPS")
  else
    KEPT_APPS=$(jq -c --argjson a "$app" '. + [$a]' <<<"$KEPT_APPS")
  fi
done

# Anything in the group that the deployment does not own, child resources
# of owned ones aside, and another's budgets.
FOREIGN='[]'
CREATED=false
if [[ $GROUP_EXISTS == true ]]; then
  FOREIGN=$(jq -c --argjson owned "$OWNED" --argjson budgets "$BUDGETS" 'map(.id | select(. as $id
      | ($owned | index($id) | not) and (all($owned[]; ($id | startswith(. + "/")) | not)))) + ($budgets | map(select(.ours | not) | .id))' <<<"$LISTED")
  [[ $(az group show -n "$GROUP" --query 'tags."breaking-b-created-by"' -o tsv) == "$ID" ]] && CREATED=true
fi
WHOLE_GROUP=0
[[ $CREATED != true || $FOREIGN != '[]' ]] || WHOLE_GROUP=1
CLUSTER_ID=$(jq -r 'map(select(test("/managedclusters/[^/]+$"))) | first // empty' <<<"$OWNED")
NODE_GROUP=$(out nodeResourceGroup | jq -r '. // empty' 2>/dev/null || true)
# A deployment that stopped before recording its outputs still has a cluster.
if [[ -z $NODE_GROUP && -n $CLUSTER_ID ]]; then
  NODE_GROUP=$(bb_az_read aks show --ids "$CLUSTER_ID" --query nodeResourceGroup | jq -r '. // empty') ||
    bb_die "Could not read the cluster $CLUSTER_ID; nothing was deleted."
fi
NODES_EXIST=false
if [[ -n $NODE_GROUP ]]; then
  NODES_EXIST=$(group_state "$NODE_GROUP")
fi
readonly NODES_ACCESS="reading it takes the Reader role on the subscription"

# ---------------------------------------------------------------------
# Optional purge, with its own confirmation (TDN-02, DS-23). Soft-deleted
# vaults and Foundry resources keep their tags and the resource group they
# were in, so they are found by both even after the group and its deployment
# record are gone; the same ID in another group is another deployment's.
# ---------------------------------------------------------------------
purge() {
  bb_step "3. Purge"
  local vaults="" accounts="" deleted="" apps answer name location original app
  # Each as name, region and the resource ID it had, tab-separated.
  vaults=$(bb_az_read keyvault list-deleted --resource-type vault |
    jq -r --arg id "$ID" --arg group "$GROUP_PATH" '.[]? | select(.properties.tags["breaking-b-deployment"] == $id and (.properties.vaultId // "" | ascii_downcase | startswith($group)))
      | [.name, .properties.location, .properties.vaultId] | @tsv') || FAILED+=("soft-deleted Key Vaults (could not be listed)")
  # A deleted Foundry resource's ID is /subscriptions/ID/providers/Microsoft.CognitiveServices/locations/REGION/resourceGroups/GROUP/deletedAccounts/NAME.
  accounts=$(bb_az_read cognitiveservices account list-deleted |
    jq -r --arg id "$ID" --arg group "/resourcegroups/$(lower "$GROUP")/" '.[]? | select(.tags["breaking-b-deployment"] == $id and (.id // "" | ascii_downcase | contains($group)))
      | [.name, .location, .id] | @tsv') || FAILED+=("soft-deleted Foundry resources (could not be listed)")
  # The ones deleted in this run, and any deleted before it, with the same
  # evidence as deleting them.
  if ! deleted=$(bb_az_read rest --method get --url "https://graph.microsoft.com/v1.0/directory/deletedItems/microsoft.graph.application?\$select=id,uniqueName,tags&\$top=999"); then
    FAILED+=("deleted app registrations (could not be listed)")
  fi
  apps=$({
    jq -r '.[].id' <<<"$APPS"
    jq -c --arg n "breaking-b-$ID" '.value[]? | select((.uniqueName | IN($n, $n + "-mcp", $n + "-grafana")) or ((.tags // []) | index("breaking-b-deployment=" + ($n | ltrimstr("breaking-b-")))))' <<<"${deleted:-"{}"}" |
      while IFS= read -r app; do
        [[ $(bb_app_owner "$app" "$SCOPE" "$ID" "$RECORDED_DIRECTORY") != ours ]] || jq -r .id <<<"$app"
      done
  } | sort -u)
  if [[ -z $vaults && -z $accounts && -z $apps ]]; then
    bb_info "Nothing to purge: deployment $ID has no soft-deleted Key Vault, Foundry resource or app registration."
    return
  fi
  {
    echo "Purging removes these for good, and their names become free again:"
    [[ -z $vaults ]] || awk -F'\t' '{ print "  - Key Vault " $1 ", which was " $3 }' <<<"$vaults"
    [[ -z $accounts ]] || awk -F'\t' '{ print "  - Foundry resource " $1 ", recorded as " $3 }' <<<"$accounts"
    [[ -z $apps ]] || awk '{ print "  - app registration " $0 }' <<<"$apps"
  } | bb_sheet >&2
  answer=$(bb_tty_read "Type purge to continue")
  if [[ $answer != purge ]]; then
    bb_info "Not purged."
    return
  fi
  while IFS=$'\t' read -r name location original; do
    [[ -z $name ]] || az keyvault purge --name "$name" --location "$location" -o none || FAILED+=("purge of Key Vault $name ($original)")
  done <<<"$vaults"
  while IFS=$'\t' read -r name location original; do
    [[ -z $name ]] || az cognitiveservices account purge -g "$GROUP" -n "$name" -l "$location" -o none || FAILED+=("purge of Foundry resource $name ($original)")
  done <<<"$accounts"
  for app in $apps; do
    az rest --method delete --url "https://graph.microsoft.com/v1.0/directory/deletedItems/$app" -o none ||
      FAILED+=("purge of app registration $app")
  done
}

if [[ $KEPT_APPS != '[]' ]]; then
  bb_warn "These app registrations have deployment $ID's names, but nothing shows they belong to it in $GROUP, so they are kept: $(jq -r 'map("\(.displayName) (\(.appId)), " + ([(.tags // [])[] | select(startswith("breaking-b-scope=")) | ltrimstr("breaking-b-scope=")] | if length > 0 then "of " + .[0] else "with no resource group named" end)) | join("; ")' <<<"$KEPT_APPS"). Check --subscription and --resource-group."
fi

# The gateway's addresses, read while its node resource group still exists:
# only those are removed from the A records, which may also hold addresses
# someone else added, or point somewhere else entirely (TDN-02). Once the node
# group is gone nobody can tell whose a remaining address is, so one that
# cannot be read while it exists stops here, before anything is deleted.
# A zone given up earlier may be out of reach for good, so one of those that
# cannot be read is reported instead.
GATEWAY_IPS='[]'
RECORD_IPS='[]'
UNREAD_ZONES=()
while IFS= read -r zone; do
  [[ -n $zone ]] || continue
  if found=$(zone_ips "$zone"); then
    RECORD_IPS=$(jq -c --argjson found "$found" '. + $found' <<<"$RECORD_IPS")
  elif [[ $zone == "$ZONE_ID" ]]; then
    bb_die "Could not read the A records in the DNS zone $(lower "${zone##*/}"), which may point at this deployment; nothing was deleted."
  else
    UNREAD_ZONES+=("$zone")
    FAILED+=("A records in the DNS zone $(lower "${zone##*/}") (could not be read). An earlier run wrote records there: delete those whose metadata has breakingbdeployment=$ID")
  fi
done <<<"$ZONES"
if [[ $RECORD_IPS != '[]' ]]; then
  if [[ $NODES_EXIST != false ]]; then
    PUBLIC_IPS=$(bb_az_read network public-ip list -g "$NODE_GROUP") ||
      bb_die "Could not read the gateway's address in $NODE_GROUP, so its DNS record could not be cleaned up afterwards; nothing was deleted. Reading it takes the Reader role on $NODE_GROUP, which AKS made."
    # Nothing at all: the group went since, or when nobody could say.
    [[ -n $PUBLIC_IPS ]] || NODES_EXIST=false
    GATEWAY_IPS=$(jq -c --arg svc "$NAMESPACE/$NAMESPACE-approuting-istio" \
      '[.[] | select((.tags["k8s-azure-service"] // "") | split(",") | index($svc)) | .ipAddress | select(. != null)]' <<<"${PUBLIC_IPS:-[]}")
  fi
  if [[ $NODES_EXIST == false ]]; then
    FAILED+=("A records in the DNS zone $(jq -r 'map(.zone | split("/") | last | ascii_downcase) | unique | join(", ")' <<<"$RECORD_IPS"): $(as_text <<<"$RECORD_IPS"). The cluster is gone, so whether that was its gateway's address cannot be told; delete them if nothing else uses them")
  fi
fi
# The names whose records, if any, are at another DNS provider.
ELSEWHERE=$(jq -r --arg zones "$ZONES" '($zones | split("\n") | map(select(. != "") | split("/") | last | ascii_downcase)) as $zones
  | map(select(. as $n | all($zones[]; . as $z | $n != $z and ($n | endswith("." + $z) | not)))) | join(" and ")' <<<"$NAMES")
OUR_IPS=$(jq -c --argjson g "$GATEWAY_IPS" 'map(select(.ip | IN($g[])))' <<<"$RECORD_IPS")
# Records deploy.sh wrote whose address is not the gateway's now: someone may
# have pointed them elsewhere, or the gateway got another address since.
STALE_IPS='[]'
[[ $NODES_EXIST == false ]] || STALE_IPS=$(jq -c --argjson g "$GATEWAY_IPS" 'map(select(.marked and (.ip | IN($g[]) | not)))' <<<"$RECORD_IPS")
# A recorded role assignment that is already gone needs nothing.
PRESENT_ASSIGNMENTS='[]'
while IFS= read -r assignment; do
  [[ -n $assignment ]] || continue
  if ! found=$(bb_az_read rest --method get --url "https://management.azure.com$assignment?api-version=2022-04-01"); then
    FAILED+=("role assignment $assignment (could not be read)")
  elif [[ -n $found ]]; then
    PRESENT_ASSIGNMENTS=$(jq -c --arg a "$assignment" '. + [$a]' <<<"$PRESENT_ASSIGNMENTS")
  fi
done < <(jq -r '.[]' <<<"$ROLE_ASSIGNMENTS")
ROLE_ASSIGNMENTS=$PRESENT_ASSIGNMENTS
if ((!BUDGETS_READ && !WHOLE_GROUP)); then
  FAILED+=("budgets in $GROUP (could not be read)")
fi

# report: what is left, and exit 1, or that nothing is (TDN-03).
report() {
  local left
  [[ -z $ELSEWHERE ]] ||
    bb_warn "teardown.sh cannot reach address records at another DNS provider. If you made any for $ELSEWHERE, delete them now: Azure may give the address to someone else, who could then answer under your name."
  [[ $STALE_IPS == '[]' ]] ||
    bb_warn "These address records were written by deploy.sh and do not hold this deployment's address, so they were kept: $(as_text <<<"$STALE_IPS"). If nothing else uses them, delete them now: Azure may give the address to someone else, who could then answer under your name."
  left=$(printf '%s\n' ${FAILED[@]+"${FAILED[@]}"} | sed '/^$/d' | awk '!seen[$0]++')
  if [[ -z $left ]]; then
    bb_done "Nothing left: no resource or app registration of deployment $ID remains."
    return
  fi
  bb_warn "Still present, or not known to be gone:"
  printf '%s\n' "$left" | sed 's/^/  - /' | bb_sheet >&2
  exit 1
}

if [[ $OWNED == '[]' && $APPS == '[]' && $SUB_BUDGETS == '[]' && $ROLE_ASSIGNMENTS == '[]' && $OUR_IPS == '[]' && $WHOLE_GROUP == 0 ]]; then
  bb_info "Nothing to delete: no resource or app registration was found for deployment $ID in $GROUP."
  [[ $NODES_EXIST != true ]] || FAILED+=("node resource group $NODE_GROUP (Azure removes it with the cluster; run teardown.sh again later to check)")
  [[ $NODES_EXIST != unknown ]] || FAILED+=("node resource group $NODE_GROUP (could not be read; $NODES_ACCESS)")
  if ((PURGE)); then
    purge
  fi
  report
  exit 0
fi

{
  echo "Deployment $ID in resource group $GROUP will be deleted:"
  if ((WHOLE_GROUP)); then
    echo "  - the resource group $GROUP, which this deployment created, with everything in it$( ((BUDGETS_READ)) || echo " (its budgets could not be read)")"
  else
    jq -r '.[] | "  - " + .' <<<"$OWNED"
    if [[ $GROUP_EXISTS == true ]]; then
      echo "  The resource group $GROUP is kept: $([[ $CREATED == true ]] && echo "it holds resources this deployment does not own:" || echo "this deployment did not create it.")"
      jq -r '.[] | "    kept: " + .' <<<"$FOREIGN"
    fi
  fi
  [[ -z $NODE_GROUP ]] || echo "  - the cluster's node resource group $NODE_GROUP, which Azure removes with the cluster"
  jq -r '.[] | "  - app registration \(.displayName) (\(.appId)) and its service principal, federated credentials and consent"' <<<"$APPS"
  jq -r '.[] | "  - the budget alert " + .' <<<"$SUB_BUDGETS"
  jq -r '.[] | "  - role assignment " + .' <<<"$ROLE_ASSIGNMENTS"
  while IFS=$'\t' read -r host zone ours; do
    [[ -n $host ]] || continue
    if [[ -n $ours ]]; then
      echo "  - the gateway's address $ours in the A record $host in the DNS zone $zone"
    else
      echo "  The A record $host in the DNS zone $zone is kept: $([[ $NODES_EXIST != false ]] && echo "it holds no address of this deployment's gateway" || echo "the cluster is gone, so its gateway's address is not known")."
    fi
  done < <(jq -r --argjson g "$GATEWAY_IPS" 'group_by([.zone, .host])[] | [.[0].host, (.[0].zone | split("/") | last | ascii_downcase), (map(.ip | select(IN($g[]))) | join(", "))] | @tsv' <<<"$RECORD_IPS")
  for zone in ${UNREAD_ZONES[@]+"${UNREAD_ZONES[@]}"}; do
    echo "  The DNS zone $(lower "${zone##*/}") could not be read. Records this deployment wrote there stay."
  done
  echo "  - your role assignment on the cluster's $NAMESPACE namespace"
  echo "No GitHub OpenID Connect federated credentials were created by deploy.sh; none are deleted."
} | bb_sheet >&2

APP_URL=$(out urls | jq -r '.app // empty' 2>/dev/null || true)
bb_info ""
bb_warn "The database and all its backups are deleted permanently. Nothing can restore them."
if [[ -n $APP_URL ]]; then
  bb_info "To keep your settings, export them first: sign in as an Admin at ${APP_URL}admin/settings and choose Export settings."
fi
if [[ $BB_YES != 1 ]]; then
  answer=$(bb_tty_read "Type the deployment ID ($ID) to delete it")
  [[ $answer == "$ID" ]] || bb_die "Nothing was deleted."
fi

# ---------------------------------------------------------------------
# Deletion (TDN-02).
# ---------------------------------------------------------------------
bb_step "2. Deleting"
# If the terminal closes from here on, Azure carries on deleting; a second
# run finds what is left by the deployment's tags and app names.
AGAIN=${SCOPE#/subscriptions/}
AGAIN="teardown.sh --subscription ${AGAIN%%/*} --resource-group $GROUP --deployment-id $ID$( ((!PURGE)) || echo " --purge")"
bb_info "If this terminal closes before the end, Azure carries on deleting. To finish, and to check what is left, run:
  $AGAIN"
bb_cloud_shell_note "Run the command above again later, from a terminal of your own if you can."
# The deployer's namespace access, from deploy.sh; found by its description.
if [[ -n $CLUSTER_ID ]]; then
  NAMESPACE_ROLES=$(bb_az_read role assignment list --scope "$CLUSTER_ID/namespaces/$NAMESPACE") ||
    FAILED+=("your role assignment on $CLUSTER_ID/namespaces/$NAMESPACE (could not be read)")
  while IFS= read -r assignment; do
    [[ -z $assignment ]] || az role assignment delete --ids "$assignment" -o none || FAILED+=("role assignment $assignment")
  done < <(jq -r --arg d "breaking-b-deployment=$ID" '.[] | select(.description == $d) | .id' <<<"${NAMESPACE_ROLES:-[]}")
fi
while IFS= read -r budget; do
  [[ -z $budget ]] || az rest --method delete --url "https://management.azure.com$budget?api-version=2024-08-01" -o none || FAILED+=("budget alert $budget")
done < <(jq -r '.[]' <<<"$SUB_BUDGETS")
# DNS records outside the group are not removed with it: left behind, they
# would point at an address Azure may give to someone else. Only the
# gateway's own addresses are removed; a record set goes once it holds none.
while IFS= read -r assignment; do
  [[ -z $assignment ]] || az role assignment delete --ids "$assignment" -o none || FAILED+=("role assignment $assignment")
done < <(jq -r '.[]' <<<"$ROLE_ASSIGNMENTS")
while IFS=$'\t' read -r zone host record ip; do
  [[ -n $ip ]] || continue
  bb_info "Removing $ip from the A record $host"
  dns "$zone" a remove-record -n "$record" -a "$ip" >/dev/null || FAILED+=("address $ip in the A record $host in the DNS zone $(lower "${zone##*/}")")
done < <(jq -r '.[] | [.zone, .host, .record, .ip] | @tsv' <<<"$OUR_IPS")

if ((WHOLE_GROUP)); then
  bb_info "Deleting the resource group $GROUP (about 15 minutes)."
  BB_WAITING="Deleting the resource group $GROUP" az group delete -n "$GROUP" --yes -o none || FAILED+=("resource group $GROUP")
else
  # Dependents first; a resource that still has dependents is retried.
  order='["/managedclusters/", "/flexibleservers/", "/accounts/", "/vaults/", "/storageaccounts/",
    "/budgets/", "/userassignedidentities/", "/virtualnetworklinks/", "/privatednszones/", "/virtualnetworks/"]'
  remaining=$(jq -c --argjson order "$order" 'sort_by(. as $id | ($order | map(. as $p | $id | contains($p)) | index(true)) // 99)' <<<"$OWNED")
  for pass in 1 2 3; do
    left='[]'
    while IFS= read -r resource; do
      [[ -n $resource ]] || continue
      bb_info "Deleting $resource"
      BB_WAITING="Deleting ${resource##*/}" az resource delete --ids "$resource" -o none 2>/dev/null || left=$(jq -c --arg r "$resource" '. + [$r]' <<<"$left")
    done < <(jq -r '.[]' <<<"$remaining")
    remaining=$left
    [[ $(jq length <<<"$remaining") == 0 ]] && break
    ((pass < 3)) && bb_info "Retrying $(jq length <<<"$remaining") that still had dependents."
  done
  while IFS= read -r resource; do
    [[ -z $resource ]] || FAILED+=("$resource")
  done < <(jq -r '.[]' <<<"$remaining")
fi

while IFS= read -r app; do
  [[ -n $app ]] || continue
  bb_info "Deleting app registration $app"
  az ad app delete --id "$app" || FAILED+=("app registration $app")
done < <(jq -r '.[].id' <<<"$APPS")

if [[ -n $NODE_GROUP ]]; then
  BB_WAITING_SINCE=$SECONDS BB_WAITING="Waiting for Azure to remove $NODE_GROUP"
  for _ in $(seq "${BB_NODE_GROUP_WAITS:-40}"); do
    # Once Azure stops answering, it does not start again: a role on the group goes with it.
    [[ $(group_state "$NODE_GROUP") == true ]] || break
    bb_spin "$BB_WAITING" sleep "${BB_NODE_GROUP_SLEEP:-15}"
  done
  unset BB_WAITING_SINCE BB_WAITING
fi

if ((PURGE)); then
  purge
fi
# ---------------------------------------------------------------------
# Recheck (TDN-03).
# ---------------------------------------------------------------------
bb_step "4. Recheck"
# What could not be deleted, then what a fresh look finds: tagged resources,
# the app registrations, the group, the node resource group, the role
# assignments outside the group and the gateway's addresses. Something that
# cannot be read counts as left, not as gone.
if REMAINING=$(az resource list --tag "breaking-b-deployment=$ID" --query '[].id' -o json); then
  while IFS= read -r resource; do
    [[ -z $resource ]] || FAILED+=("$resource")
  done < <(jq -r --arg group "$GROUP_PATH" --arg nodes "/resourcegroups/$(lower "$NODE_GROUP")/" \
    '.[] | select(ascii_downcase | startswith($group) or contains($nodes))' <<<"$REMAINING")
else
  FAILED+=("resources tagged with $ID (could not be listed)")
fi
while IFS= read -r app; do
  [[ -n $app ]] || continue
  found=$(bb_az_read rest --method get --url "https://graph.microsoft.com/v1.0/applications/$app?\$select=id") || found=unread
  [[ -z $found ]] || FAILED+=("app registration $app$([[ $found != unread ]] || echo " (could not be read)")")
done < <(jq -r '.[].id' <<<"$APPS")
if [[ $SUB_BUDGETS != '[]' ]]; then
  if found=$(bb_budgets "$SUB_SCOPE" "$ID" "$GROUP"); then
    while IFS= read -r budget; do
      [[ -z $budget ]] || FAILED+=("budget alert $budget")
    done < <(jq -r '.[] | select(.ours) | .id' <<<"$found")
  else
    FAILED+=("the budget alert on the subscription (could not be read)")
  fi
fi
if ((WHOLE_GROUP)); then
  case $(group_state "$GROUP") in
    true) FAILED+=("resource group $GROUP") ;;
    unknown) FAILED+=("resource group $GROUP (could not be read; $NODES_ACCESS)") ;;
  esac
fi
if [[ -n $NODE_GROUP ]]; then
  case $(group_state "$NODE_GROUP") in
    true) FAILED+=("node resource group $NODE_GROUP (Azure removes it with the cluster; run teardown.sh again later to check)") ;;
    unknown) FAILED+=("node resource group $NODE_GROUP (could not be read; $NODES_ACCESS)") ;;
  esac
fi
while IFS= read -r assignment; do
  [[ -n $assignment ]] || continue
  found=$(bb_az_read rest --method get --url "https://management.azure.com$assignment?api-version=2022-04-01") || found=unread
  [[ -z $found ]] || FAILED+=("role assignment $assignment")
done < <(jq -r '.[]' <<<"$ROLE_ASSIGNMENTS")
while IFS= read -r zone; do
  [[ -n $zone ]] || continue
  if now=$(zone_ips "$zone"); then
    still=$(jq -c --argjson ours "$OUR_IPS" 'map(select(IN($ours[])))' <<<"$now")
    [[ $still == '[]' ]] || FAILED+=("addresses in the DNS zone $(lower "${zone##*/}"): $(as_text <<<"$still")")
  else
    FAILED+=("the DNS zone $(lower "${zone##*/}") (could not be read)")
  fi
done < <(jq -r 'map(.zone) | unique[]' <<<"$OUR_IPS")
report
((PURGE)) || bb_info "The Key Vault and Foundry resource stay soft-deleted for their retention period; teardown.sh --purge removes them now."
