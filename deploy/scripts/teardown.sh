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
# Requires the Azure CLI and jq. Exit 1 on a failure, 2 on a usage error.
# =====================================================================
set -euo pipefail

HERE=$(cd "$(dirname "${BASH_SOURCE[0]:-.}")" && pwd)
# shellcheck source=scripts/lib/common.sh
[[ $(type -t bb_value) == function ]] || source "$HERE/../../scripts/lib/common.sh"

readonly NAMESPACE=breaking-b
# A bundled release asset carries its help in BB_USAGE, since piped it has no file to read.
usage() {
  if [[ -n ${BB_USAGE-} ]]; then printf '%s\n' "$BB_USAGE"; else sed -n '/^# Usage:/,/^# Requires/p' "$0" | sed 's/^# \{0,1\}//'; fi >&2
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

bb_require az "Install the Azure CLI, or use Azure Cloud Shell."
bb_require jq "Install jq."
az account show >/dev/null 2>&1 || bb_die "Sign in to Azure first: az login"
SUBSCRIPTION=$(bb_optional SUBSCRIPTION)
[[ -z $SUBSCRIPTION ]] || bb_use_subscription "$SUBSCRIPTION"

GROUP=$(bb_optional RESOURCE_GROUP)
ID=$(bb_optional DEPLOYMENT_ID)
if [[ -z $GROUP || -z $ID ]]; then
  found=$(bb_find_deployment)
  read -r GROUP ID <<<"$found"
fi

# ---------------------------------------------------------------------
# What the deployment owns (INF-02): its recorded outputs, and resources
# tagged with its ID, for a deployment that stopped before recording them.
# ---------------------------------------------------------------------
bb_step "1. What deployment $ID owns"
GROUP_EXISTS=$(az group exists -n "$GROUP")
OUTPUTS='{}'
PARAMS='{}'
if [[ $GROUP_EXISTS == true ]]; then
  NAME_OF_DEPLOYMENT=$(bb_deployment_name "$GROUP" "$ID")
  if [[ -n $NAME_OF_DEPLOYMENT ]]; then
    OUTPUTS=$(az deployment group show -g "$GROUP" -n "$NAME_OF_DEPLOYMENT" --query properties.outputs -o json 2>/dev/null || echo '{}')
    PARAMS=$(az deployment group show -g "$GROUP" -n "$NAME_OF_DEPLOYMENT" --query properties.parameters -o json 2>/dev/null || echo '{}')
  fi
fi
out() { jq -c --arg k "$1" '.[$k].value // empty' <<<"$OUTPUTS"; }

# The gateway's record in the operator's DNS zone, outside the group: the
# managed external-dns does not delete what it published (Microsoft Learn,
# app-routing-gateway-api-dns-tls, Limitations; retrieved 2026-12-11).
ZONE_ID=$(jq -r '.dnsZoneResourceId.value // empty' <<<"$PARAMS")
HOST=$(jq -r '.hostname.value // empty' <<<"$PARAMS")
RECORD=""
if [[ -n $ZONE_ID && -n $HOST ]]; then
  ZONE_SUB=$(sed -E 's#^/subscriptions/([^/]+)/.*#\1#' <<<"$ZONE_ID")
  ZONE_GROUP=$(sed -E 's#.*/resource[gG]roups/([^/]+)/.*#\1#' <<<"$ZONE_ID")
  ZONE=${ZONE_ID##*/}
  if [[ $HOST == "$ZONE" ]]; then
    RECORD=@
  elif [[ $HOST == *".$ZONE" ]]; then
    RECORD=${HOST%".$ZONE"}
  fi
fi
dns() { az network dns record-set "$@" --subscription "$ZONE_SUB" -g "$ZONE_GROUP" -z "$ZONE"; }

# Resources tagged with the ID, in the group and elsewhere: Azure copies the
# tags onto the node resource group's resources, which go with the cluster.
GROUP_PATH="/resourcegroups/$(tr '[:upper:]' '[:lower:]' <<<"$GROUP")/"
ALL_TAGGED=$(az resource list --tag "breaking-b-deployment=$ID" --query '[].id' -o json) ||
  bb_die "Could not list the resources tagged with deployment $ID; nothing was deleted."
TAGGED=$(jq -c --arg group "$GROUP_PATH" 'map(select(ascii_downcase | contains($group)))' <<<"$ALL_TAGGED")
# Tagged resources in another group, the node resource group aside: the ID
# is in use there, so this group may be the wrong one (INF-02).
ELSEWHERE=$(jq -c --arg group "$GROUP_PATH" --arg nodes "/resourcegroups/$(tr '[:upper:]' '[:lower:]' <<<"$(out nodeResourceGroup | jq -r '. // empty' 2>/dev/null || true)")/" \
  'map(select(ascii_downcase | (contains($group) or contains($nodes)) | not))' <<<"$ALL_TAGGED")

# What the group holds now, with tags. A recorded resource is deleted only
# while it still carries this deployment's tag: one deleted since and made
# again under the same name by something else is not this deployment's
# (INF-02). A budget carries no tags and is not listed; it goes by record.
LISTED='[]'
[[ $GROUP_EXISTS != true ]] || LISTED=$(az resource list -g "$GROUP" -o json | jq -c 'map({id: (.id | ascii_downcase), tag: .tags["breaking-b-deployment"]})') ||
  bb_die "Could not list the resources in $GROUP; nothing was deleted."
OWNED=$( (out owned | jq '.resources // []'; echo "$TAGGED") | jq -sc 'add | map(ascii_downcase) | unique' |
  jq -c --argjson listed "$LISTED" --arg id "$ID" 'map(. as $r | ($listed | map(select(.id == $r)) | first) as $live
    | select(if $live == null then ($r | test("/providers/microsoft.consumption/budgets/")) else $live.tag == $id end))')
ROLE_ASSIGNMENTS=$(out owned | jq -c '.roleAssignments // []')
[[ -n $ROLE_ASSIGNMENTS ]] || ROLE_ASSIGNMENTS='[]'

# The applications, by their unique names, so they are found even without
# outputs; deleted only with evidence that they are this deployment's
# (INF-02): the deployment record lists their object IDs, or, with no
# record, nothing in another resource group carries the ID.
RECORDED_DIRECTORY=$(out owned | jq -c '.directoryObjects // []')
[[ -n $RECORDED_DIRECTORY ]] || RECORDED_DIRECTORY='[]'
APPS='[]'
KEPT_APPS='[]'
for unique in "breaking-b-$ID" "breaking-b-$ID-mcp"; do
  app=$(az rest --method get --url "https://graph.microsoft.com/v1.0/applications(uniqueName='$unique')?\$select=id,appId,displayName" -o json 2>/dev/null || true)
  [[ -n $app ]] || continue
  if [[ $RECORDED_DIRECTORY != '[]' ]] && jq -e --argjson a "$app" 'index($a.id)' <<<"$RECORDED_DIRECTORY" >/dev/null; then
    APPS=$(jq -c --argjson a "$app" '. + [$a]' <<<"$APPS")
  elif [[ $RECORDED_DIRECTORY == '[]' && $ELSEWHERE == '[]' ]]; then
    APPS=$(jq -c --argjson a "$app" '. + [$a]' <<<"$APPS")
  else
    KEPT_APPS=$(jq -c --argjson a "$app" '. + [$a]' <<<"$KEPT_APPS")
  fi
done

# Anything in the group that the deployment does not own, child resources
# of owned ones aside.
FOREIGN='[]'
CREATED=false
if [[ $GROUP_EXISTS == true ]]; then
  FOREIGN=$(jq -c --argjson owned "$OWNED" 'map(.id | select(. as $id
      | ($owned | index($id) | not) and (all($owned[]; ($id | startswith(. + "/")) | not))))' <<<"$LISTED")
  [[ $(az group show -n "$GROUP" --query 'tags."breaking-b-created-by"' -o tsv) == "$ID" ]] && CREATED=true
fi
NODE_GROUP=$(out nodeResourceGroup | jq -r '. // empty' 2>/dev/null || true)
CLUSTER_ID=$(jq -r 'map(select(test("/managedclusters/[^/]+$"))) | first // empty' <<<"$OWNED")

# ---------------------------------------------------------------------
# Optional purge, with its own confirmation (TDN-02, DS-23). Soft-deleted
# vaults and Foundry resources keep their tags, so they are found by the
# deployment ID even after the group and its deployment record are gone.
# ---------------------------------------------------------------------
purge() {
  bb_step "3. Purge"
  local vaults accounts apps answer name location app
  vaults=$(az keyvault list-deleted --resource-type vault --query "[?properties.tags.\"breaking-b-deployment\"=='$ID'].[name, properties.location]" -o tsv)
  accounts=$(az cognitiveservices account list-deleted --query "[?tags.\"breaking-b-deployment\"=='$ID'].[name, location]" -o tsv)
  # The ones deleted in this run, and any deleted before it, by their unique
  # names, with the same evidence as deleting them: the record's object IDs,
  # or no record and the ID in use nowhere else.
  apps=$({
    jq -r '.[].id' <<<"$APPS"
    if [[ $RECORDED_DIRECTORY != '[]' || $ELSEWHERE == '[]' ]]; then
      az rest --method get --url "https://graph.microsoft.com/v1.0/directory/deletedItems/microsoft.graph.application?\$select=id,uniqueName&\$top=999" \
        --query "value[?uniqueName=='breaking-b-$ID' || uniqueName=='breaking-b-$ID-mcp'].id" -o tsv 2>/dev/null |
        { if [[ $RECORDED_DIRECTORY == '[]' ]]; then cat; else grep -Fxf <(jq -r '.[]' <<<"$RECORDED_DIRECTORY") || true; fi; } || true
    fi
  } | sed '/^$/d' | sort -u)
  if [[ -z $vaults && -z $accounts && -z $apps ]]; then
    bb_info "Nothing to purge: deployment $ID has no soft-deleted Key Vault, Foundry resource or app registration."
    return
  fi
  {
    echo "Purging removes these for good, and their names become free again:"
    [[ -z $vaults ]] || cut -f1 <<<"$vaults" | sed 's/^/  - Key Vault /'
    [[ -z $accounts ]] || cut -f1 <<<"$accounts" | sed 's/^/  - Foundry resource /'
    [[ -z $apps ]] || awk '{ print "  - app registration " $0 }' <<<"$apps"
  } >&2
  answer=$(bb_tty_read "Type purge to continue: ")
  if [[ $answer != purge ]]; then
    bb_info "Not purged."
    return
  fi
  while IFS=$'\t' read -r name location; do
    [[ -z $name ]] || az keyvault purge --name "$name" --location "$location" -o none
  done <<<"$vaults"
  while IFS=$'\t' read -r name location; do
    [[ -z $name ]] || az cognitiveservices account purge -g "$GROUP" -n "$name" -l "$location" -o none
  done <<<"$accounts"
  for app in $apps; do
    az rest --method delete --url "https://graph.microsoft.com/v1.0/directory/deletedItems/$app" -o none ||
      FAILED+=("purge of app registration $app")
  done
}

if [[ $KEPT_APPS != '[]' ]]; then
  bb_warn "Deployment $ID's ID is also on resources outside $GROUP, and nothing records these app registrations as this deployment's, so they are kept: $(jq -r 'map("\(.displayName) (\(.appId))") | join(", ")' <<<"$KEPT_APPS"). Check --resource-group; resources elsewhere: $(jq -r 'join(", ")' <<<"$ELSEWHERE")"
fi

# The gateway's addresses, read while its node resource group still exists:
# only those are removed from the A record, which may also hold addresses
# someone else added, or point somewhere else entirely (TDN-02).
GATEWAY_IPS='[]'
if [[ -n $RECORD && -n $NODE_GROUP ]]; then
  GATEWAY_IPS=$(az network public-ip list -g "$NODE_GROUP" -o json 2>/dev/null |
    jq -c --arg svc "$NAMESPACE/$NAMESPACE-approuting-istio" \
      '[.[] | select((.tags["k8s-azure-service"] // "") | split(",") | index($svc)) | .ipAddress | select(. != null)]' 2>/dev/null || echo '[]')
fi
RECORD_IPS='[]'
if [[ -n $RECORD ]]; then
  RECORD_IPS=$(dns a show -n "$RECORD" -o json 2>/dev/null | jq -c '[(.aRecords // .ARecords // [])[] | .ipv4Address]' 2>/dev/null || echo '[]')
fi
OUR_IPS=$(jq -c --argjson g "$GATEWAY_IPS" 'map(select(. as $ip | $g | index($ip)))' <<<"$RECORD_IPS")

if [[ $(jq length <<<"$OWNED") == 0 && $(jq length <<<"$APPS") == 0 ]]; then
  bb_info "Nothing left: no resource or app registration belongs to deployment $ID."
  if ((PURGE)); then
    purge
  fi
  exit 0
fi

{
  echo "Deployment $ID in resource group $GROUP will be deleted:"
  if [[ $CREATED == true && $(jq length <<<"$FOREIGN") == 0 ]]; then
    echo "  - the resource group $GROUP, which this deployment created, with everything in it"
  else
    jq -r '.[] | "  - " + .' <<<"$OWNED"
    if [[ $GROUP_EXISTS == true ]]; then
      echo "  The resource group $GROUP is kept: $([[ $CREATED == true ]] && echo "it holds resources this deployment does not own:" || echo "this deployment did not create it.")"
      jq -r '.[] | "    kept: " + .' <<<"$FOREIGN"
    fi
  fi
  [[ -z $NODE_GROUP ]] || echo "  - the cluster's node resource group $NODE_GROUP, which Azure removes with the cluster"
  jq -r '.[] | "  - app registration \(.displayName) (\(.appId)) and its service principal, federated credentials and consent"' <<<"$APPS"
  jq -r '.[] | "  - role assignment " + .' <<<"$ROLE_ASSIGNMENTS"
  if [[ -n $RECORD ]]; then
    if [[ $OUR_IPS != '[]' ]]; then
      echo "  - the gateway's address $(jq -r 'join(", ")' <<<"$OUR_IPS") in the A record $HOST in the DNS zone $ZONE"
    else
      echo "  The A record $HOST in the DNS zone $ZONE is kept: it holds no address of this deployment's gateway$([[ $GATEWAY_IPS == '[]' ]] && echo " (which could not be read)")."
    fi
  fi
  echo "  - your role assignment on the cluster's $NAMESPACE namespace"
  echo "No GitHub OpenID Connect federated credentials were created by deploy.sh; none are deleted."
} >&2

APP_URL=$(out urls | jq -r '.app // empty' 2>/dev/null || true)
bb_info ""
bb_info "Warning: the database and all its backups are deleted permanently. Nothing can restore them."
if [[ -n $APP_URL ]]; then
  bb_info "To keep your settings, export them first: sign in as an Admin at ${APP_URL}admin/settings and choose Export settings."
fi
if [[ $BB_YES != 1 ]]; then
  answer=$(bb_tty_read "Type the deployment ID ($ID) to delete it: ")
  [[ $answer == "$ID" ]] || bb_die "Nothing was deleted."
fi

# ---------------------------------------------------------------------
# Deletion (TDN-02).
# ---------------------------------------------------------------------
bb_step "2. Deleting"
# Everything that could not be deleted, reported at the end (TDN-03).
FAILED=()
# The deployer's namespace access, from deploy.sh; found by its description.
if [[ -n $CLUSTER_ID ]]; then
  while IFS= read -r assignment; do
    [[ -z $assignment ]] || az role assignment delete --ids "$assignment" -o none || FAILED+=("role assignment $assignment")
  done < <(az role assignment list --scope "$CLUSTER_ID/namespaces/$NAMESPACE" -o json 2>/dev/null |
    jq -r --arg d "breaking-b-deployment=$ID" '.[] | select(.description == $d) | .id' || true)
fi
# Role assignments outside the group (the DNS zone's) are not removed with it,
# nor is the record: left behind, it would point at an address Azure may give
# to someone else. Only the gateway's own addresses are removed; the record
# set goes once it holds none.
while IFS= read -r assignment; do
  [[ -z $assignment ]] || az role assignment delete --ids "$assignment" -o none || FAILED+=("role assignment $assignment")
done < <(jq -r '.[]' <<<"$ROLE_ASSIGNMENTS")
while IFS= read -r ip; do
  [[ -n $ip ]] || continue
  bb_info "Removing $ip from the A record $HOST"
  dns a remove-record -n "$RECORD" -a "$ip" -o none || FAILED+=("address $ip in the A record $HOST in the DNS zone $ZONE")
done < <(jq -r '.[]' <<<"$OUR_IPS")

if [[ $CREATED == true && $(jq length <<<"$FOREIGN") == 0 ]]; then
  bb_info "Deleting the resource group $GROUP (about 15 minutes)."
  az group delete -n "$GROUP" --yes -o none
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
      az resource delete --ids "$resource" -o none 2>/dev/null || left=$(jq -c --arg r "$resource" '. + [$r]' <<<"$left")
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
  for _ in $(seq "${BB_NODE_GROUP_WAITS:-40}"); do
    [[ $(az group exists -n "$NODE_GROUP") == false ]] && break
    sleep 15
  done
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
left=$(printf '%s\n' ${FAILED[@]+"${FAILED[@]}"})
left+=$'\n'$(az resource list --tag "breaking-b-deployment=$ID" --query '[].id' -o tsv 2>/dev/null || echo "resources tagged with $ID (could not be listed)")
for unique in "breaking-b-$ID" "breaking-b-$ID-mcp"; do
  az rest --method get --url "https://graph.microsoft.com/v1.0/applications(uniqueName='$unique')?\$select=id" -o none 2>/dev/null &&
    left+=$'\n'"app registration $unique"
done
if [[ $CREATED == true && $(az group exists -n "$GROUP") == true && $(jq length <<<"$FOREIGN") == 0 ]]; then
  left+=$'\n'"resource group $GROUP"
fi
if [[ -n $NODE_GROUP && $(az group exists -n "$NODE_GROUP" 2>/dev/null || echo true) != false ]]; then
  left+=$'\n'"node resource group $NODE_GROUP (Azure removes it with the cluster; run teardown.sh again later to check)"
fi
while IFS= read -r assignment; do
  [[ -z $assignment ]] && continue
  az rest --method get --url "https://management.azure.com$assignment?api-version=2022-04-01" -o none 2>/dev/null &&
    left+=$'\n'"role assignment $assignment"
done < <(jq -r '.[]' <<<"$ROLE_ASSIGNMENTS")
if [[ -n $RECORD ]]; then
  if ! records=$(dns list --query "[?name=='$RECORD' || contains(name, '$RECORD')].{name: name, type: type}" -o json); then
    left+=$'\n'"the DNS zone $ZONE (could not be read)"
    records='[]'
  fi
  now=$(dns a show -n "$RECORD" -o json 2>/dev/null | jq -c '[(.aRecords // .ARecords // [])[] | .ipv4Address]' 2>/dev/null || echo '[]')
  still=$(jq -r --argjson ours "$OUR_IPS" 'map(select(. as $ip | $ours | index($ip))) | join(", ")' <<<"$now")
  [[ -z $still ]] || left+=$'\n'"address $still in the A record $HOST in the DNS zone $ZONE"
  others=$(jq -r '.[] | select(.type | endswith("/A") | not) | "\(.type | split("/") | last) \(.name)"' <<<"$records")
  [[ -z $others ]] || bb_warn "Other records for $HOST remain in the DNS zone $ZONE, such as external-dns's ownership records; delete them if nothing else uses them: $(tr '\n' ' ' <<<"$others")"
fi
left=$(sed '/^$/d' <<<"$left")
if [[ -z $left ]]; then
  bb_info "Nothing left: no resource or app registration of deployment $ID remains."
  ((PURGE)) || bb_info "The Key Vault and Foundry resource stay soft-deleted for their retention period; teardown.sh --purge removes them now."
else
  bb_warn "Still present:"
  printf '  %s\n' "$left" >&2
  exit 1
fi
