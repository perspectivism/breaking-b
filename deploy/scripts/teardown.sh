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
[[ -z $SUBSCRIPTION ]] || az account set --subscription "$SUBSCRIPTION"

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

# Only resources in the group: Azure copies the tags onto the node resource
# group's resources, which go with the cluster.
TAGGED=$(az resource list --tag "breaking-b-deployment=$ID" --query '[].id' -o json |
  jq -c --arg group "/resourcegroups/$(tr '[:upper:]' '[:lower:]' <<<"$GROUP")/" 'map(select(ascii_downcase | contains($group)))')
OWNED=$( (out owned | jq '.resources // []'; echo "$TAGGED") | jq -sc 'add | map(ascii_downcase) | unique')
ROLE_ASSIGNMENTS=$(out owned | jq -c '.roleAssignments // []')
[[ -n $ROLE_ASSIGNMENTS ]] || ROLE_ASSIGNMENTS='[]'

# The applications, by their unique names, so they are found even without outputs.
APPS='[]'
for unique in "breaking-b-$ID" "breaking-b-$ID-mcp"; do
  app=$(az rest --method get --url "https://graph.microsoft.com/v1.0/applications(uniqueName='$unique')?\$select=id,appId,displayName" -o json 2>/dev/null || true)
  [[ -n $app ]] && APPS=$(jq -c --argjson a "$app" '. + [$a]' <<<"$APPS")
done

# Anything in the group that the deployment does not own, child resources
# of owned ones aside.
FOREIGN='[]'
CREATED=false
if [[ $GROUP_EXISTS == true ]]; then
  FOREIGN=$(az resource list -g "$GROUP" --query '[].id' -o json |
    jq -c --argjson owned "$OWNED" 'map(select(ascii_downcase as $id
      | ($owned | index($id) | not) and (all($owned[]; ($id | startswith(. + "/")) | not))))')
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
  # The ones deleted in this run, and any deleted before it, by their unique names.
  apps=$({
    jq -r '.[].id' <<<"$APPS"
    az rest --method get --url "https://graph.microsoft.com/v1.0/directory/deletedItems/microsoft.graph.application?\$select=id,uniqueName&\$top=999" \
      --query "value[?uniqueName=='breaking-b-$ID' || uniqueName=='breaking-b-$ID-mcp'].id" -o tsv 2>/dev/null || true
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
    az rest --method delete --url "https://graph.microsoft.com/v1.0/directory/deletedItems/$app" -o none 2>/dev/null || true
  done
}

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
  [[ -z $RECORD ]] || echo "  - the A record $HOST in the DNS zone $ZONE, which the gateway published"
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
# The deployer's namespace access, from deploy.sh; found by its description.
if [[ -n $CLUSTER_ID ]]; then
  az role assignment list --scope "$CLUSTER_ID/namespaces/$NAMESPACE" -o json 2>/dev/null |
    jq -r --arg d "breaking-b-deployment=$ID" '.[] | select(.description == $d) | .id' |
    while IFS= read -r assignment; do az role assignment delete --ids "$assignment" -o none || true; done
fi
# Role assignments outside the group (the DNS zone's) are not removed with it,
# nor is the record: left behind, it would point at an address Azure may give
# to someone else.
jq -r '.[]' <<<"$ROLE_ASSIGNMENTS" | while IFS= read -r assignment; do
  az role assignment delete --ids "$assignment" -o none 2>/dev/null || true
done
if [[ -n $RECORD ]]; then
  bb_info "Deleting the A record $HOST"
  dns a delete -n "$RECORD" --yes -o none 2>/dev/null || true
fi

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
fi

jq -r '.[].id' <<<"$APPS" | while IFS= read -r app; do
  bb_info "Deleting app registration $app"
  az ad app delete --id "$app" || true
done

if [[ -n $NODE_GROUP ]]; then
  for _ in $(seq 40); do
    [[ $(az group exists -n "$NODE_GROUP") == false ]] && break
    sleep 15
  done
  [[ $(az group exists -n "$NODE_GROUP") == false ]] || bb_warn "The node resource group $NODE_GROUP still exists; Azure removes it with the cluster. Check again later."
fi

if ((PURGE)); then
  purge
fi
# ---------------------------------------------------------------------
# Recheck (TDN-03).
# ---------------------------------------------------------------------
bb_step "4. Recheck"
left=$(az resource list --tag "breaking-b-deployment=$ID" --query '[].id' -o tsv)
for unique in "breaking-b-$ID" "breaking-b-$ID-mcp"; do
  az rest --method get --url "https://graph.microsoft.com/v1.0/applications(uniqueName='$unique')?\$select=id" -o none 2>/dev/null &&
    left+=$'\n'"app registration $unique"
done
if [[ $CREATED == true && $(az group exists -n "$GROUP") == true && $(jq length <<<"$FOREIGN") == 0 ]]; then
  left+=$'\n'"resource group $GROUP"
fi
if [[ -n $RECORD ]]; then
  records=$(dns list --query "[?name=='$RECORD' || contains(name, '$RECORD')].{name: name, type: type}" -o json 2>/dev/null || echo '[]')
  # Only this name's A record is ours; a longer name that contains it is another host's.
  jq -e --arg r "$RECORD" 'any(.name == $r and (.type | endswith("/A")))' <<<"$records" >/dev/null && left+=$'\n'"A record $HOST in the DNS zone $ZONE"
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
