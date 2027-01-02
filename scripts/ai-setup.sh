#!/usr/bin/env bash
# =====================================================================
# Breaking B: connect a local instance (Docker Compose, including the
# dev container) to your own Microsoft Foundry resource (Spec 2 AI-10,
# ADR 0029). Runs on your machine with your Azure CLI sign-in; nothing
# here holds or writes a key.
#
# Usage:
#   scripts/ai-setup.sh [options]     set up, or change, the connection
#   scripts/ai-setup.sh --sign-in     sign in to Foundry again, when the
#                                     sign-in has ended
#   scripts/ai-setup.sh --remove      delete only what this script made
#
# Options (each also BREAKINGB_<NAME> in the environment or the config
# file; flags win, then the environment, then the file, then a prompt):
#   --config FILE              settings file (default ai-setup.env)
#   --env-file FILE            Compose variables file (default .env)
#   --subscription ID          SUBSCRIPTION
#   --resource-group NAME      AI_RESOURCE_GROUP (default rg-breaking-b-ai)
#   --location REGION          AI_LOCATION (no default: pick a United
#                              States data zone region)
#   --resource NAME            AI_RESOURCE, the Foundry resource; an
#                              existing one is reused after you confirm
#   --runtime-object-id ID     AI_RUNTIME_OBJECT_ID: the account the API
#                              container signs in as; never the account
#                              running this script
#   --runtime-type TYPE        AI_RUNTIME_TYPE: User or ServicePrincipal
#   --sku NAME                 AI_SKU, the deployment type
#                              (default DataZoneStandard)
#   --capacity N               AI_CAPACITY, thousands of tokens per minute
#                              for each deployment (default 100, or what
#                              your quota has free)
#   --embeddings-capacity N    AI_EMBEDDINGS_CAPACITY, the same for search by
#                              meaning only (default 500, or what is free)
#   --<role>-model ID[@VER]    AI_MODEL_<ROLE>: deploy this model for the
#                              role (explanations, embeddings, proposals)
#   --<role>-deployment NAME   AI_DEPLOYMENT_<ROLE>: use your existing
#                              deployment instead
#   --client-id ID             AI_CLIENT_ID: a public client your tenant
#                              registered, if it blocks the default one
#   --tenant-id ID             AI_TENANT_ID; none clears either
#   --max-output-tokens N, --daily-answers N, --batch-requests N,
#   --daily-requests N, --batch-searches N, --daily-searches N
#                              AI_MAX_OUTPUT_TOKENS and so on: first-install
#                              AI usage limits: 100 to 100,000 tokens; 1 to
#                              100,000 AI requests a day; for web lookups, 1
#                              to 500 requests a batch, 1 to 100,000 a day; 1
#                              to 1,500 searches a batch, 1 to 300,000 a
#                              day; a batch no more than a day. An Admin's
#                              saved AI settings are kept. Never asked.
#   --device-code              sign in to Foundry with a code instead of a
#                              link, when the browser is on another computer
#   --skip-check               skip the sign-in and the model check
#   --yes                      ask nothing; use defaults
#   --sign-in                  only sign in to Foundry, and check
#   --remove                   delete what earlier runs created
#   --help
#
# Requires the Azure CLI and jq and, unless --skip-check, curl and Docker.
# Exit 1 on a failure, 2 on a usage error.
# =====================================================================
set -euo pipefail

# shellcheck source=scripts/lib/common.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/common.sh"

readonly TOOL=ai-setup
# Foundry User (formerly Azure AI User), pinned by ID (ADR 0029).
readonly FOUNDRY_USER_ROLE=53ca6127-db72-4b80-b1b0-d745d6d5456d
readonly COMPOSE_SERVICE=app
readonly WORKER=(dotnet BreakingB.Worker.dll)
readonly SIGN_IN_VOLUME=breaking-b_foundry-sign-in
# The Compose services that read the Foundry settings, and those that
# mount the sign-in volume (compose.yaml).
readonly AI_SERVICES=(app ingest jobs)
readonly SIGN_IN_SERVICES=(app credentials ingest)
# Every Foundry setting this script writes to the Compose variables file.
readonly FOUNDRY_KEYS=(BREAKINGB_FOUNDRY_CLIENT_ID BREAKINGB_FOUNDRY_DEPLOYMENT_TYPE BREAKINGB_FOUNDRY_EMBEDDINGS BREAKINGB_FOUNDRY_EMBEDDINGS_MODEL BREAKINGB_FOUNDRY_ENDPOINT
  BREAKINGB_FOUNDRY_EXPLANATIONS BREAKINGB_FOUNDRY_EXPLANATIONS_MODEL BREAKINGB_FOUNDRY_PROPOSALS BREAKINGB_FOUNDRY_PROPOSALS_MODEL
  BREAKINGB_FOUNDRY_REGION BREAKINGB_FOUNDRY_RUNTIME_OBJECT_ID BREAKINGB_FOUNDRY_TENANT_ID)
# The settings that say which resource and identity, as against which
# deployment a role uses.
readonly CONNECTION_KEYS=(BREAKINGB_FOUNDRY_CLIENT_ID BREAKINGB_FOUNDRY_ENDPOINT BREAKINGB_FOUNDRY_RUNTIME_OBJECT_ID BREAKINGB_FOUNDRY_TENANT_ID)

usage() { sed -n '/^# Usage:/,/^# Requires/p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }

ROOT=$(bb_root)
DEVICE_CODE=0
REMOVE=0
SIGN_IN=0
VERIFY=1
ENV_FILE=$ROOT/.env
BB_CONFIG=$ROOT/ai-setup.env
# Where Azure keeps the address Breaking B calls a Foundry resource at.
readonly ENDPOINT_OF='(.properties.endpoints["Azure OpenAI Legacy API - Latest moniker"] // .properties.endpoint)'
BB_ARGS=("$@")
while (($#)); do
  case $1 in
    --config) BB_CONFIG=${2:?}; shift ;;
    --env-file) ENV_FILE=${2:?}; shift ;;
    --subscription) bb_flag SUBSCRIPTION "${2:?}"; shift ;;
    --resource-group) bb_flag AI_RESOURCE_GROUP "${2:?}"; shift ;;
    --location) bb_flag AI_LOCATION "${2:?}"; shift ;;
    --resource) bb_flag AI_RESOURCE "${2:?}"; shift ;;
    --runtime-object-id) bb_flag AI_RUNTIME_OBJECT_ID "${2:?}"; shift ;;
    --runtime-type) bb_flag AI_RUNTIME_TYPE "${2:?}"; shift ;;
    --sku) bb_flag AI_SKU "${2:?}"; shift ;;
    --capacity) bb_flag AI_CAPACITY "${2:?}"; shift ;;
    --embeddings-capacity) bb_flag AI_EMBEDDINGS_CAPACITY "${2:?}"; shift ;;
    --explanations-model | --embeddings-model | --proposals-model)
      role=${1#--}; role=${role%-model}; bb_flag "AI_MODEL_$(tr '[:lower:]' '[:upper:]' <<<"$role")" "${2:?}"; shift ;;
    --explanations-deployment | --embeddings-deployment | --proposals-deployment)
      role=${1#--}; role=${role%-deployment}; bb_flag "AI_DEPLOYMENT_$(tr '[:lower:]' '[:upper:]' <<<"$role")" "${2:?}"; shift ;;
    --client-id) bb_flag AI_CLIENT_ID "${2:?}"; shift ;;
    --tenant-id) bb_flag AI_TENANT_ID "${2:?}"; shift ;;
    --max-output-tokens | --daily-answers | --batch-requests | --daily-requests | --batch-searches | --daily-searches)
      bb_flag "AI_$(tr '[:lower:]-' '[:upper:]_' <<<"${1#--}")" "${2:?}"; shift ;;
    --device-code) DEVICE_CODE=1 ;;
    --sign-in) SIGN_IN=1 ;;
    --skip-check) VERIFY=0 ;;
    --yes) BB_YES=1 ;;
    --remove) REMOVE=1 ;;
    --help | -h) usage ;;
    *) bb_info "Unknown option: $1"; usage ;;
  esac
  shift
done

((SIGN_IN)) || bb_require az "Install the Azure CLI: see Microsoft Learn, \"How to install the Azure CLI\"."
bb_require jq "Install jq."

# What this script created, one entry a line in the config file, so
# --remove deletes those and nothing else. Each entry names its
# subscription: group=SUB/GROUP, account=SUB/GROUP/NAME,
# guardrail=SUB/GROUP/NAME/GUARDRAIL,
# deployment=SUB/GROUP/NAME/DEPLOYMENT@CREATED, role-assignment=ID (DS-18).
# A deployment's name says nothing about who made it, and someone may delete
# it and make another with the same name, so its entry also holds when Azure
# says it was created (systemData.createdAt), which an update keeps.
created() {
  {
    bb_config_get "$BB_CONFIG" BREAKINGB_AI_CREATED
    echo
  } | tr ';' '\n' | sed '/^$/d'
}
record() {
  local list
  # A deployment made again replaces its entry, whose time no longer holds.
  list=$(created | awk -v prefix="${1%@*}@" -v one="$1" 'index(one, "deployment=") != 1 || index($0, prefix) != 1'; printf '%s\n' "$1")
  bb_config_set "$BB_CONFIG" BREAKINGB_AI_CREATED "$(printf '%s' "$list" | sort -u | paste -sd ';' -)"
}

# deployment_created SUB GROUP NAME DEPLOYMENT: when Azure says the model
# deployment was created; "unknown" when it does not say, nothing when there
# is no such deployment. Fails when it could not be read.
deployment_created() {
  local json
  json=$(bb_az_read cognitiveservices account deployment show --subscription "$1" -g "$2" -n "$3" --deployment-name "$4") || return 1
  [[ -z $json ]] || jq -r '.systemData.createdAt // "unknown"' <<<"$json"
}

# Compose reads the same variables file this script writes, and refuses one
# that is not there yet.
compose() {
  local file=()
  [[ ! -f $ENV_FILE ]] || file=(--env-file "$ENV_FILE")
  docker compose --project-directory "$ROOT" "${file[@]}" "$@"
}
# need_docker HINT KEPT: stop, saying KEPT, unless Docker is there and
# running. Asked before anything changes, never halfway.
need_docker() {
  local answer
  bb_require docker "$1 $2"
  answer=$(docker version --format '{{.Server.Version}}' 2>&1) || bb_die "Docker is not running, or this account may not use it. Start Docker, then run this again. $2
Docker's own message: $answer"
  docker compose version >/dev/null 2>&1 || bb_die "Docker Compose is not installed. Install it, then run this again. $2"
}
# answers: whether the app answers now, on the port Compose gave it.
answers() {
  local address
  address=$(compose port "$COMPOSE_SERVICE" 8080 2>/dev/null) || return 1
  [[ -n $address ]] && curl -fsS --max-time 5 -o /dev/null "http://$address/health/live" 2>/dev/null
}
# up_and_answering: starts the app and waits up to a minute for an answer,
# since a container also counts as started when the app in it then fails.
# shellcheck disable=SC2329 # bb_spin calls it
up_and_answering() {
  local tries=${BB_START_TRIES:-30}
  compose up -d "$COMPOSE_SERVICE" >/dev/null || return 1
  until answers; do
    ((--tries > 0)) || return 1
    sleep 2
  done
}
# start_app KEPT: starts Breaking B unless it already answers, and stops,
# saying KEPT, when it does not come up.
start_app() {
  bb_require curl "Install curl. $1"
  if ! answers && ! bb_spin "Starting Breaking B; the first time takes some minutes" up_and_answering; then
    bb_die "Breaking B did not start. $1 To see why, run:
  docker compose logs $COMPOSE_SERVICE"
  fi
  bb_done "Breaking B is running."
}
check() { bb_spin "Testing the connection to each model" compose exec -T "$COMPOSE_SERVICE" "${WORKER[@]}" ai check; }
# free_port: the first port from 8400 that nothing here answers on.
free_port() {
  local port
  for port in {8400..8409}; do
    if ! (exec 3<>"/dev/tcp/127.0.0.1/$port") 2>/dev/null; then echo "$port"; return; fi
  done
  return 1
}
# The operator's sign-in as the runtime identity. Microsoft's page comes
# back to a port of this computer, which a container of its own publishes
# only for as long as the sign-in takes (ADR 0029). Breaking B itself says
# what to do, right above the link: Docker prints lines of its own first.
sign_in() {
  local port
  bb_info "Getting the sign-in link."
  if ((DEVICE_CODE)); then
    compose exec "$COMPOSE_SERVICE" "${WORKER[@]}" ai sign-in && return
    sign_in_blocked
    return 1
  fi
  port=$(free_port) || { bb_warn "Ports 8400 to 8409 are all in use, and the browser must come back to one of them."; return 1; }
  compose run --rm --no-deps --publish "127.0.0.1:$port:8500" "$COMPOSE_SERVICE" "${WORKER[@]}" ai sign-in browser "$port" 8500 && return
  bb_info "To sign in with a code instead, run:
  scripts/ai-setup.sh --sign-in --device-code"
  sign_in_blocked
  return 1
}
sign_in_blocked() {
  bb_info "If Microsoft says your organization blocks this application, ask your IT department for the client ID of one it allows, then run:
  scripts/ai-setup.sh --client-id <that ID>"
}
running_services() { compose ps --status running --services 2>/dev/null || true; }
# among LIST...: those of LIST that are running.
among() {
  local running service
  running=$(running_services)
  for service in "$@"; do
    if grep -qxF "$service" <<<"$running"; then printf '%s\n' "$service"; fi
  done
}

# The guardrail every deployment this script makes gets (AI-08, SEC-02), as
# deploy.sh's template gives its own: Prompt Shields blocks attacks typed in a
# prompt and, which Foundry leaves off by default, attacks hidden in a
# document. The Azure CLI has no command for guardrails, and none that assigns
# one to a deployment, so both go through its REST command (Azure CLI 2.94.0;
# Microsoft Learn: accounts/raiPolicies and accounts/deployments, 2025-12-01,
# retrieved 2027-01-02).
readonly GUARDRAIL=breaking-b
# foundry_url PATH: the management address of PATH on a Foundry resource.
foundry_url() { echo "https://management.azure.com$1?api-version=2025-12-01"; }
# shields JSON: whether a guardrail blocks attacks hidden in documents.
shields() {
  jq -e '[.properties.contentFilters[]? | select((.name | ascii_downcase | gsub("[^a-z]"; "")) == "indirectattack" and .source == "Prompt")]
    | any(.enabled and .blocking)' <<<"$1" >/dev/null
}

# tool_tag JSON: the breakingb-tool tag of a resource or group.
tool_tag() { jq -r '.tags["breakingb-tool"] // empty' <<<"$1"; }

# remove_entry KIND VALUE: deletes one recorded entry, in the subscription
# it was created in. Fails when the entry should stay recorded: a failed
# deletion, something that could not be looked up or shown to be this
# script's, something that still holds what others made, or an entry without
# its subscription. Only what Azure says is gone, or is marked as no longer
# this script's, leaves the record, with a warning.
remove_entry() {
  local kind=$1 value=$2 sub group name deployment json recorded="" now
  if [[ $kind == role-assignment ]]; then
    az role assignment delete --ids "$value" >/dev/null
    return
  fi
  IFS=/ read -r sub group name deployment <<<"$value"
  if [[ ! $sub =~ ^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$ ]]; then
    bb_warn "$kind=$value does not name its subscription; delete it yourself in the Azure portal."
    return 1
  fi
  case $kind in
    deployment)
      [[ $deployment != *@* ]] || { recorded=${deployment#*@}; deployment=${deployment%%@*}; }
      if ! now=$(deployment_created "$sub" "$group" "$name" "$deployment"); then
        bb_warn "Could not look up the deployment $deployment on $name; it was kept."
        return 1
      fi
      if [[ -z $now ]]; then
        bb_warn "Deployment $deployment on $name was not found; nothing to delete."
        return 0
      fi
      if [[ $now == unknown || -z $recorded || $recorded == unknown ]]; then
        bb_warn "Nothing shows that the deployment $deployment on $name is the one this script created; it was kept. Delete it in the Foundry portal if nothing uses it."
        return 1
      fi
      if [[ $now != "$recorded" ]]; then
        bb_warn "The deployment $deployment on $name was created at $now, not by this script at $recorded; it was kept."
        return 0
      fi
      BB_WAITING="Deleting the deployment $deployment" az cognitiveservices account deployment delete --subscription "$sub" -g "$group" -n "$name" --deployment-name "$deployment" >/dev/null ;;
    guardrail)
      # Its name says whose it is, and Azure refuses to delete one a deployment uses.
      deployment="/subscriptions/$sub/resourceGroups/$group/providers/Microsoft.CognitiveServices/accounts/$name/raiPolicies/$deployment"
      if ! json=$(bb_az_read rest --method get --url "$(foundry_url "$deployment")"); then
        bb_warn "Could not look up the guardrail on $name; it was kept."
        return 1
      fi
      if [[ -z $json ]]; then
        bb_warn "The guardrail on $name was not found; nothing to delete."
        return 0
      fi
      if ! BB_WAITING="Deleting the guardrail" az rest --method delete --url "$(foundry_url "$deployment")" -o none; then
        bb_warn "Could not delete the guardrail on $name; it was kept. A deployment may still use it."
        return 1
      fi ;;
    account)
      if ! json=$(bb_az_read cognitiveservices account show --subscription "$sub" -g "$group" -n "$name"); then
        bb_warn "Could not look up the Foundry resource $name in $group; it was kept."
        return 1
      fi
      if [[ -z $json ]]; then
        bb_warn "Foundry resource $name in $group was not found; nothing to delete."
        return 0
      fi
      if [[ $(tool_tag "$json") != "$TOOL" ]]; then
        bb_warn "Foundry resource $name in $group no longer carries this script's tag; it was kept."
        return 0
      fi
      # Deleting it deletes its deployments too. This script's are gone by now.
      if ! json=$(bb_az_read cognitiveservices account deployment list --subscription "$sub" -g "$group" -n "$name"); then
        bb_warn "Could not list the deployments on $name; it was kept."
        return 1
      fi
      if [[ $(jq length <<<"${json:-[]}") != 0 ]]; then
        bb_warn "Foundry resource $name still has deployments: $(jq -r 'map(.name) | join(", ")' <<<"$json"); it was kept."
        return 1
      fi
      BB_WAITING="Deleting the Foundry resource $name" az cognitiveservices account delete --subscription "$sub" -g "$group" -n "$name" >/dev/null ;;
    group)
      if ! now=$(az group exists --subscription "$sub" -n "$group"); then
        bb_warn "Could not look up the resource group $group; it was kept."
        return 1
      fi
      if [[ $now != true ]]; then
        bb_warn "Resource group $group was not found; nothing to delete."
        return 0
      fi
      json=$(az group show --subscription "$sub" -n "$group" -o json) || return 1
      if [[ $(tool_tag "$json") != "$TOOL" ]]; then
        bb_warn "Resource group $group no longer carries this script's tag; it was kept."
      elif ! now=$(az resource list --subscription "$sub" -g "$group" --query 'length(@)' -o tsv); then
        bb_warn "Could not list what is in the resource group $group; it was kept."
        return 1
      elif [[ $now != 0 ]]; then
        bb_warn "Resource group $group still holds resources; it was kept."
        return 1
      else
        BB_WAITING="Deleting the resource group $group" az group delete --subscription "$sub" -n "$group" --yes >/dev/null
      fi ;;
    *)
      bb_warn "Unknown entry $kind=$value; it was kept."
      return 1 ;;
  esac
}

remove_all() {
  # Without Docker there is no sign-in to delete; with Docker stopped there
  # may be one, which must not stay behind.
  if type -P docker >/dev/null; then need_docker "" "Nothing was removed."; fi
  bb_step "Removing what ai-setup.sh created"
  local entries failed=0 left=()
  entries=$(created)
  if [[ -z $entries ]]; then
    bb_info "This config file records nothing created: $BB_CONFIG"
  else
    bb_info "$entries"
    bb_confirm "Delete these?" || bb_die "Nothing was removed."
    local kind value rank
    # Reverse order of creation: role assignment, deployments, guardrail, resource, group.
    for rank in role-assignment deployment guardrail account group; do
      while IFS='=' read -r kind value; do
        [[ $kind == "$rank" ]] || continue
        remove_entry "$kind" "$value" || left+=("$kind=$value")
      done <<<"$entries"
    done
    while IFS='=' read -r kind value; do
      [[ $kind == role-assignment || $kind == deployment || $kind == guardrail || $kind == account || $kind == group ]] || left+=("$kind=$value")
    done <<<"$entries"
    if ((${#left[@]})); then
      # What failed stays recorded, so --remove can try it again.
      bb_config_set "$BB_CONFIG" BREAKINGB_AI_CREATED "$(printf '%s\n' "${left[@]}" | paste -sd ';' -)"
      bb_warn "Not removed, still recorded in $BB_CONFIG: ${left[*]}"
      failed=1
    else
      bb_config_unset "$BB_CONFIG" BREAKINGB_AI_CREATED
    fi
  fi

  local key runtime
  runtime=$(bb_config_get "$ENV_FILE" BREAKINGB_FOUNDRY_RUNTIME_OBJECT_ID)
  for key in "${FOUNDRY_KEYS[@]}"; do
    bb_config_unset "$ENV_FILE" "$key"
  done

  if command -v docker >/dev/null 2>&1; then
    # The sign-in and its token cache go too (ADR 0029). Docker removes a
    # volume only when no container, running or stopped, uses it, so every
    # service that mounts it is removed first; those that were running,
    # and the others that read the Foundry settings, start again without AI.
    local restart=()
    mapfile -t restart < <(among "${AI_SERVICES[@]}")
    if grep -qx "$COMPOSE_SERVICE" <(printf '%s\n' "${restart[@]}"); then
      compose exec -T "$COMPOSE_SERVICE" "${WORKER[@]}" ai sign-out || true
    fi
    bb_spin "Stopping what uses the sign-in" compose rm --stop --force "${SIGN_IN_SERVICES[@]}" >/dev/null || failed=1
    if ! docker volume rm --force "$SIGN_IN_VOLUME" >/dev/null; then
      bb_warn "The sign-in volume $SIGN_IN_VOLUME is still in use; stop what uses it (docker ps --all --filter volume=$SIGN_IN_VOLUME) and run --remove again."
      failed=1
    fi
    if ((${#restart[@]})); then
      bb_spin "Restarting Breaking B without AI" compose up -d "${restart[@]}" >/dev/null || failed=1
    fi
  fi
  ((failed)) || bb_done "Removed. AI is not connected on this instance."
  # Someone else made the account, and ending its sessions takes an Entra
  # role this script does not ask for, so it only says so (ADR 0029).
  if [[ -n $runtime ]]; then
    bb_info ""
    bb_info "The account Breaking B used still exists. If you made it only for this, delete it in the Microsoft Entra admin center. If you keep it and think someone copied its sign-in, choose Revoke sessions there."
  fi
  ((!failed)) || bb_die "Partly removed: see the warnings above."
}

if ((REMOVE)); then
  remove_all
  exit 0
fi

if ((SIGN_IN)); then
  bb_title "Sign in to Foundry" "Signs this instance in again. Nothing in Azure changes."
  [[ -n $(bb_config_get "$ENV_FILE" BREAKINGB_FOUNDRY_ENDPOINT) ]] || bb_die "This instance is not connected to Foundry yet. Connect it first:
  scripts/ai-setup.sh"
  need_docker "Install Docker, which runs Breaking B." "Nobody was signed in."
  start_app "Nobody was signed in."
  sign_in || bb_die "Nobody is signed in to Foundry, so AI stays unavailable. Pricing works as usual."
  OUTPUT=$(check) || true
  bb_results "$OUTPUT"
  grep -q '^AI: available$' <<<"$OUTPUT" || exit 1
  bb_info ""
  bb_done "The connection works."
  exit 0
fi

bb_title "AI setup" "Connects this instance to Microsoft Foundry. Nothing is created in Azure until you have seen the plan and said yes."

# The sign-in and the check in step 7 need Breaking B, so a Docker or an app
# that does not start is found here, before Azure has anything to pay for.
if ((VERIFY)); then
  need_docker "Install Docker, which runs Breaking B, or pass --skip-check." "Nothing was created."
  start_app "Nothing was created."
fi

# 1. Azure sign-in, as the provisioning account.
bb_step "1. Azure sign-in"
az account show >/dev/null 2>&1 || bb_die "Sign in to Azure first, then run this again:
  az login --use-device-code"
CURRENT=$(az account show --query id -o tsv)
SUBSCRIPTION=$(bb_value SUBSCRIPTION "$CURRENT" "Subscription" "$(az account show --query name -o tsv), $CURRENT")
bb_use_subscription "$SUBSCRIPTION"
# A subscription that never used AI services answers with no quota at all.
[[ $(az provider show -n Microsoft.CognitiveServices --query registrationState -o tsv 2>/dev/null) == Registered ]] ||
  bb_die "Azure AI services are not switched on for this subscription. Switch them on, which creates nothing and costs nothing, then run this again:
  az provider register --wait --namespace Microsoft.CognitiveServices"
if [[ $(az account show --query user.type -o tsv) == servicePrincipal ]]; then
  PROVISIONER=$(az ad sp show --id "$(az account show --query user.name -o tsv)" --query id -o tsv)
else
  PROVISIONER=$(az ad signed-in-user show --query id -o tsv)
fi

bb_done "Signed in to Azure."

# 2. What will be created, and confirmation.
bb_step "2. Plan"
# What this instance uses now is what [Enter] keeps in a run again (AI-10):
# the resource its settings name, or the last one a run that stopped made.
in_use() { bb_config_get "$ENV_FILE" "BREAKINGB_FOUNDRY_$1"; }
USED_JSON=""
USED_ENDPOINT=$(in_use ENDPOINT)
if [[ -n $USED_ENDPOINT ]]; then
  USED_JSON=$(az cognitiveservices account list -o json) || bb_die "Could not look up your Foundry resources. Nothing was changed."
  USED_JSON=$(jq -c --arg endpoint "$USED_ENDPOINT" "[.[] | select($ENDPOINT_OF == \$endpoint)] | first // empty" <<<"$USED_JSON")
  if [[ -z $USED_JSON ]]; then
    used=${USED_ENDPOINT#*://}
    bb_warn "Breaking B uses the Foundry resource ${used%%.*} now, which this subscription does not have. To change that one, stop with Ctrl+C and choose its subscription with az account set. Going on sets up another."
  fi
else
  used=$(created | sed -n "s|^account=$SUBSCRIPTION/||p" | tail -n 1)
  if [[ -n $used ]]; then
    USED_JSON=$(bb_az_read cognitiveservices account show -g "${used%%/*}" -n "${used##*/}") ||
      bb_die "Could not look up the Foundry resource ${used##*/}. Nothing was changed."
  fi
fi
USED_GROUP="" USED_RESOURCE=""
if [[ -n $USED_JSON ]]; then
  IFS=/ read -r _ _ _ _ USED_GROUP _ _ _ USED_RESOURCE <<<"$(jq -r .id <<<"$USED_JSON")"
  bb_info "Breaking B already has the Foundry resource $USED_RESOURCE. What you do not change stays as it is."
fi
GROUP=$(bb_value AI_RESOURCE_GROUP "${USED_GROUP:-rg-breaking-b-ai}" "Resource group")
[[ $GROUP == "$USED_GROUP" ]] || USED_RESOURCE=""
RESOURCE=$(bb_value AI_RESOURCE "${USED_RESOURCE:-breakingb-ai-$(LC_ALL=C tr -dc 'a-z0-9' </dev/urandom | head -c 6)}" "Foundry resource name")
# KEEP: this run is about the resource in use. What earlier runs deployed on
# it already holds its quota, and a run again reuses it.
KEEP=0 HELD_JSON='[]'
if [[ -n $USED_RESOURCE && $RESOURCE == "$USED_RESOURCE" ]]; then
  KEEP=1
  HELD_JSON=$(bb_az_read cognitiveservices account deployment list -g "$GROUP" -n "$RESOURCE") ||
    bb_die "Could not look up the deployments on $RESOURCE. Nothing was changed."
  HELD_JSON=${HELD_JSON:-[]}
fi
RUNTIME=$(bb_value AI_RUNTIME_OBJECT_ID "$(in_use RUNTIME_OBJECT_ID)" "Object ID of the account Breaking B will use (a user made for it, not yourself)")
RUNTIME_TYPE=$(bb_value AI_RUNTIME_TYPE User "Type of the runtime identity, User or ServicePrincipal")
[[ $RUNTIME_TYPE == User || $RUNTIME_TYPE == ServicePrincipal ]] || bb_die "The runtime identity's type is User or ServicePrincipal."
lower() { tr '[:upper:]' '[:lower:]' <<<"$1"; }
[[ $(lower "$RUNTIME") != "$(lower "$PROVISIONER")" ]] ||
  bb_die "The runtime identity must not be the account running this script: it would give the instance all of this account's access (AI-10)."
USED_SKU=$(jq -r --arg n "$(in_use EXPLANATIONS)" '[.[] | select(.name == $n) | .sku.name] | first // empty' <<<"$HELD_JSON")
SKU=$(bb_value AI_SKU "${USED_SKU:-DataZoneStandard}" "Deployment type")
# The default gives way to a lower quota; a number the operator chose does not.
CAPACITY=$(bb_optional AI_CAPACITY)
if [[ -z $CAPACITY ]]; then
  shown="100 or what your quota allows"
  hint="press [Enter] for $shown, or type another"
  if [[ $HELD_JSON != '[]' ]]; then
    shown="what each one has"
    hint="press [Enter] to keep $shown, or type another"
  fi
  CAPACITY=$(bb_value AI_CAPACITY - "Capacity for each deployment, in thousands of tokens per minute" "$shown" "$hint")
  [[ $CAPACITY != - ]] || CAPACITY=""
fi
SEARCH_CAPACITY=$(bb_optional AI_EMBEDDINGS_CAPACITY)
[[ ${CAPACITY:-1} =~ ^[1-9][0-9]*$ && ${SEARCH_CAPACITY:-1} =~ ^[1-9][0-9]*$ ]] || bb_die "The capacity is a whole number of thousands of tokens per minute."

GROUP_EXISTS=$(az group exists -n "$GROUP")

# may_assign: whether this account may assign roles in the resource group
# (AI-10 step 5).
may_assign() { bb_may "/subscriptions/$SUBSCRIPTION/resourcegroups/$GROUP" Microsoft.Authorization/roleAssignments/write; }
readonly CANNOT_ASSIGN="Your account may not assign roles in the resource group, so it cannot give the runtime identity its role. Ask an Owner or User Access Administrator to run this script."
if [[ $GROUP_EXISTS == true ]]; then
  may_assign || bb_die "$CANNOT_ASSIGN Nothing was changed."
fi
ACCOUNT_JSON=""
if [[ $GROUP_EXISTS == true ]]; then
  ACCOUNT_JSON=$(bb_az_read cognitiveservices account show -g "$GROUP" -n "$RESOURCE") ||
    bb_die "Could not look up the Foundry resource $RESOURCE in $GROUP. Nothing was changed."
fi
if [[ -n $ACCOUNT_JSON ]]; then
  LOCATION=$(jq -r .location <<<"$ACCOUNT_JSON")
  ((KEEP)) || bb_confirm "Reuse the existing Foundry resource $RESOURCE in $LOCATION?" || bb_die "Choose another resource name."
  MODELS_JSON=$(az cognitiveservices account list-models -g "$GROUP" -n "$RESOURCE" -o json)
else
  LOCATION=$(bb_value AI_LOCATION "" "Region (a United States data zone region)")
  MODELS_JSON=$(az cognitiveservices model list -l "$LOCATION" -o json)
fi
USAGE_JSON=$(az cognitiveservices usage list -l "$LOCATION" -o json)

# What an existing resource has under the guardrail's name is changed only when
# an earlier run made it, as deployments are (DS-18).
if [[ -n $ACCOUNT_JSON ]]; then
  GUARDRAIL_JSON=$(bb_az_read rest --method get --url "$(foundry_url "$(jq -r .id <<<"$ACCOUNT_JSON")/raiPolicies/$GUARDRAIL")") ||
    bb_die "Could not look up the guardrails on $RESOURCE. Nothing was changed."
  if [[ -n $GUARDRAIL_JSON ]] && ! grep -qxF "guardrail=$SUBSCRIPTION/$GROUP/$RESOURCE/$GUARDRAIL" <(created); then
    bb_die "$RESOURCE already has a guardrail named $GUARDRAIL that this script did not create. Choose another --resource, or delete it in the Foundry portal: $RESOURCE > Guardrails. Nothing was changed."
  fi
fi

# Each role: an existing deployment the operator named, or a model to
# deploy, checked against the region's models and quota first (AI-11,
# DEP-04).
PLAN=()
if [[ -n $ACCOUNT_JSON ]] && ((!KEEP)); then
  HELD_JSON=$(bb_az_read cognitiveservices account deployment list -g "$GROUP" -n "$RESOURCE") ||
    bb_die "Could not look up the deployments on $RESOURCE. Nothing was changed."
fi
ROLES=()
while IFS= read -r role; do ROLES+=("$role"); done < <(bb_roles)
# Every answer first: roles on the same model share its quota.
declare -A EXISTING=() WANTED=() TAKEN=()
# held NAME: the capacity the deployment NAME has now, as the deployment type
# of this run; nothing when there is none.
held() { jq -r --arg n "$1" --arg sku "$SKU" '[.[] | select(.name == $n and .sku.name == $sku) | .sku.capacity] | first // empty' <<<"$HELD_JSON"; }
for role in "${ROLES[@]}"; do
  ROLE_KEY=$(tr '[:lower:]' '[:upper:]' <<<"$role")
  # What the role uses now: a deployment of this script, whose model can
  # change, or one the operator named.
  used="" used_model=""
  if ((KEEP)); then
    used=$(in_use "$ROLE_KEY")
    [[ -n $(held "$used") ]] || used=""
    if [[ -n $used ]] && created | grep -qF "deployment=$SUBSCRIPTION/$GROUP/$RESOURCE/$used@"; then
      used_model=$(in_use "${ROLE_KEY}_MODEL")
      used=""
    fi
  fi
  # Only a resource that was there before can hold a deployment to use, and a
  # model given for the role asks for a new one.
  if [[ -n $used && -z $(bb_optional "AI_MODEL_$ROLE_KEY") ]]; then
    existing=$(bb_value "AI_DEPLOYMENT_$ROLE_KEY" "$used" "Foundry deployment $(bb_role_use "$role")" "" \
      "press [Enter] to keep $used, type the name of another on $RESOURCE, or type - for a new one")
  elif [[ -n $ACCOUNT_JSON && -z $used_model && -z $(bb_optional "AI_MODEL_$ROLE_KEY") ]]; then
    existing=$(bb_value "AI_DEPLOYMENT_$ROLE_KEY" "-" "Foundry deployment $(bb_role_use "$role")" "a new deployment" \
      "press [Enter] for a new deployment, or type the name of one already on $RESOURCE")
  else
    existing=$(bb_optional "AI_DEPLOYMENT_$ROLE_KEY")
    existing=${existing:--}
  fi
  EXISTING[$role]=$existing
  [[ $existing != - ]] || WANTED[$role]=$(bb_value "AI_MODEL_$ROLE_KEY" "${used_model:-$(bb_model_default "$role" model)}" "Model $(bb_role_use "$role")")
done
# model_free ROLE FOUND: what the quota has left for ROLE (bb_model_settle).
# What a role's deployment holds from an earlier run is free for it.
# shellcheck disable=SC2329
model_free() {
  local model other free
  model=$(jq -r .name <<<"$2")
  free=$(bb_model_free "$2" "$USAGE_JSON" "$SKU")
  [[ -n $free ]] || return 0
  for other in "${ROLES[@]}"; do
    [[ $other == "$1" || ${WANTED[$other]:-} == "$model" || ${WANTED[$other]:-} == "$model@"* ]] || continue
    free=$((free + $(held "$other-$model" | grep . || echo 0)))
  done
  echo $((free - ${TAKEN[$model]:-0}))
}
BB_AI_MODELS=$MODELS_JSON BB_AI_SKU=$SKU BB_AI_REGION=$LOCATION
[[ -z $ACCOUNT_JSON ]] || BB_AI_FIXED=1
((!VERIFY)) || BB_AI_NOTE="The check at the end of setup tries the one you choose."
# Then a model for each role that can be deployed, with at least 10 thousand
# tokens a minute.
for role in "${ROLES[@]}"; do
  [[ -n ${WANTED[$role]:-} ]] || continue
  needs=${CAPACITY:-10}
  [[ $role != embeddings ]] || needs=${SEARCH_CAPACITY:-10}
  bb_model_settle "$role" "${WANTED[$role]}" "$needs"
  WANTED[$role]=$BB_MODEL
  TAKEN[${BB_MODEL%@*}]=$((${TAKEN[${BB_MODEL%@*}]:-0} + needs))
done
bb_models_settled
# Then what each gets: those on one model share what it has free.
TAKEN=()
# The operator's own deployments without protection from attacks in documents.
UNSHIELDED=()
for role in "${ROLES[@]}"; do
  ROLE_KEY=$(tr '[:lower:]' '[:upper:]' <<<"$role")
  existing=${EXISTING[$role]}
  if [[ $existing != - ]]; then
    [[ -n $ACCOUNT_JSON ]] || bb_die "An existing deployment needs an existing resource: $existing"
    az cognitiveservices account deployment show -g "$GROUP" -n "$RESOURCE" --deployment-name "$existing" >/dev/null 2>&1 ||
      bb_die "There is no deployment $existing on $RESOURCE."
    deployed=$(az cognitiveservices account deployment show -g "$GROUP" -n "$RESOURCE" --deployment-name "$existing" \
      --query properties.model.name -o tsv)
    # A deployment of the operator's own is left as it is.
    policy=$(az cognitiveservices account deployment show -g "$GROUP" -n "$RESOURCE" --deployment-name "$existing" -o json | jq -r '.properties.raiPolicyName // empty')
    policy=$([[ -z $policy ]] || bb_az_read rest --method get --url "$(foundry_url "$(jq -r .id <<<"$ACCOUNT_JSON")/raiPolicies/$policy")") || policy=""
    shields "${policy:-{\}}" || UNSHIELDED+=("$existing")
    printf -v "DEPLOYMENT_$ROLE_KEY" '%s' "$existing"
    printf -v "DEPLOYED_$ROLE_KEY" '%s' "$deployed"
    PLAN+=("$role|Use the existing deployment $existing ($deployed)|Status: compatible once the check in step 7 passes
Needs: $(bb_model_default "$role" needs)")
    continue
  fi
  wanted=${WANTED[$role]}
  model=${wanted%@*}
  version=""
  [[ $wanted == *@* ]] && version=${wanted#*@}
  found=$(bb_model_find "$MODELS_JSON" "$model" "$version")
  free=$(model_free "$role" "$found")
  # The roles of this run on the model that are still to come get an equal part.
  sharing=0 reached=0
  for other in "${ROLES[@]}"; do
    [[ $other != "$role" ]] || reached=1
    [[ ${WANTED[$other]:-} == "$model" || ${WANTED[$other]:-} == "$model@"* ]] || continue
    sharing=$((sharing + reached))
  done
  # What it has now stays, as long as each of the others can have 10.
  kept=""
  ((!KEEP)) || kept=$(held "$role-$model")
  capacity=$kept
  ((${kept:-0} > 0 && kept <= free - 10 * (sharing - 1))) || capacity=$(bb_capacity "$role" "$free" "$sharing")
  if [[ $role == embeddings ]]; then
    capacity=${SEARCH_CAPACITY:-$capacity}
  else
    capacity=${CAPACITY:-$capacity}
  fi
  TAKEN[$model]=$((${TAKEN[$model]:-0} + capacity))
  version=$(jq -r .version <<<"$found")
  format=$(jq -r .format <<<"$found")
  # Lifecycle, as the Models API names it: Deprecated, or a past
  # deprecation.inference date, is retired; Deprecating takes new
  # deployments only from subscriptions that deployed that version before.
  lifecycle=$(jq -r '.lifecycleStatus // empty' <<<"$found")
  retires=$(jq -r '.deprecation.inference // empty' <<<"$found")
  notice=""
  if [[ $lifecycle == Deprecating ]]; then
    notice=$'\n'"Deprecated: only a subscription that deployed this version before can deploy it${retires:+, and it retires on ${retires:0:10}}"
  fi
  # Model status (AI-12): the committed default keeps its status; an override
  # is compatible once the check in step 7 passes.
  # The name this run would deploy as: one that exists and that no earlier
  # run of this script created is not taken over (DS-18).
  if [[ -n $ACCOUNT_JSON ]]; then
    now=$(deployment_created "$SUBSCRIPTION" "$GROUP" "$RESOURCE" "$role-$model") ||
      bb_die "$role: could not look up the deployment $role-$model on $RESOURCE. Nothing was changed."
    if [[ -n $now ]] && { [[ $now == unknown ]] || ! grep -qxF "deployment=$SUBSCRIPTION/$GROUP/$RESOURCE/$role-$model@$now" <(created); }; then
      bb_die "$role: $RESOURCE already has a deployment named $role-$model that this script did not create. Use it with --$role-deployment $role-$model, or choose another model. Nothing was changed."
    fi
  fi
  if [[ $wanted == "$(bb_model_default "$role" model)" ]]; then
    status=$(bb_model_default "$role" status)
  else
    status="compatible once the check in step 7 passes"
  fi
  # Billing route (AI-11): Microsoft sells every Azure OpenAI model; the
  # catalog has no documented field for other models' route.
  if [[ $format == OpenAI ]]; then
    billing="sold by Azure"
  else
    billing="see the model card in the Foundry portal: sold by Azure, or a partner model through Azure Marketplace"
  fi
  printf -v "DEPLOYMENT_$ROLE_KEY" '%s' "$role-$model"
  printf -v "MODEL_$ROLE_KEY" '%s' "$model|$version|$format|$capacity"
  printf -v "DEPLOYED_$ROLE_KEY" '%s' "$model"
  verb=Deploy
  [[ -z $kept ]] || verb=Update
  [[ $kept != "$capacity" ]] || verb=Keep
  PLAN+=("$role|$verb $model as $role-$model|Version $version, $format, $SKU
$capacity thousand tokens per minute
Status: $status
Billing: $billing
Needs: $(bb_model_default "$role" needs)$notice")
done

# First-install usage limits (ADM-11), only those given.
LIMITS=$(bb_ai_limits)

bb_part "What this will create or change"
bb_row "Subscription" "$SUBSCRIPTION"
bb_row "Resource group" "$GROUP" "$([[ $GROUP_EXISTS == true ]] && echo existing || echo "new, tagged $(bb_tags "$TOOL" "$RESOURCE" | sed 's/ $//')")"
bb_row "Foundry" "$RESOURCE in $LOCATION" "$([[ -n $ACCOUNT_JSON ]] && echo existing || echo new)"
bb_row "Access" "Foundry User for $RUNTIME_TYPE $RUNTIME" "on $RESOURCE only"
bb_part "Models"
for entry in "${PLAN[@]}"; do
  IFS='|' read -r -d '' role value note <<<"$entry" || true
  bb_row "$role" "$value" "${note%$'\n'}"
done
if ((${#WANTED[@]})); then
  bb_row "Prompt Shields" "Block attacks typed in a prompt or hidden in a document" "guardrail $GUARDRAIL on $RESOURCE, for each model deployed here"
fi
if [[ $LIMITS != '{}' ]]; then
  bb_row "Usage limits" "$LIMITS" "first install; kept only if no Admin has saved AI settings"
fi
bb_part "Cost"
bb_info "Microsoft bills model calls per use, at the published rates for your region and deployment type. Breaking B's own limits apply once AI is turned on in Settings."
bb_info ""
bb_info "A partner model sold through Azure Marketplace needs its terms accepted by you in the Foundry portal first."
bb_confirm "Create or change these?" || bb_die "Nothing was changed."

# keys_off: the command that makes the Foundry resource accept Entra sign-in only.
keys_off() { echo "az resource update --ids $(jq -r .id <<<"$ACCOUNT_JSON") --set properties.disableLocalAuth=true"; }

# 3. The resource group and Foundry resource.
bb_step "3. Foundry resource"
read -r -a TAGS <<<"$(bb_tags "$TOOL" "$RESOURCE")"
if [[ $GROUP_EXISTS != true ]]; then
  BB_WAITING="Creating the resource group $GROUP" az group create -n "$GROUP" -l "$LOCATION" --tags "${TAGS[@]}" >/dev/null
  # The permissions can only be read once the group exists.
  if ! may_assign; then
    az group delete -n "$GROUP" --yes >/dev/null
    bb_die "$CANNOT_ASSIGN The empty resource group this run created was deleted."
  fi
  record "group=$SUBSCRIPTION/$GROUP"
fi
if [[ -z $ACCOUNT_JSON ]]; then
  BB_WAITING="Creating the Foundry resource $RESOURCE" az cognitiveservices account create -n "$RESOURCE" -g "$GROUP" -l "$LOCATION" --kind AIServices --sku S0 \
    --custom-domain "$RESOURCE" --tags "${TAGS[@]}" --yes >/dev/null
  record "account=$SUBSCRIPTION/$GROUP/$RESOURCE"
  # Breaking B signs in with Entra and never uses a key, so the resource
  # accepts none (SEC-11, ADR 0029; Microsoft Learn: disable-local-auth,
  # retrieved 2026-12-29).
  ACCOUNT_JSON=$(az cognitiveservices account show -g "$GROUP" -n "$RESOURCE" -o json)
  az resource update --ids "$(jq -r .id <<<"$ACCOUNT_JSON")" --set properties.disableLocalAuth=true -o none ||
    bb_warn "Could not turn off key access on $RESOURCE. Breaking B never uses a key; run: $(keys_off)"
elif [[ $(jq -r .properties.disableLocalAuth <<<"$ACCOUNT_JSON") != true ]]; then
  bb_warn "$RESOURCE also accepts access keys, which work for anyone who holds one. Breaking B never uses a key. If nothing else does, turn them off: $(keys_off)"
fi

bb_done "$RESOURCE in $GROUP is ready."

# 4. The guardrail, and a deployment with it for each role that needs one.
bb_step "4. Model deployments"
ACCOUNT_ID=$(jq -r .id <<<"$ACCOUNT_JSON")
if ((${#WANTED[@]})); then
  BB_WAITING="Turning on Prompt Shields" az rest --method put --url "$(foundry_url "$ACCOUNT_ID/raiPolicies/$GUARDRAIL")" \
    --headers Content-Type=application/json --body "$(jq -c '{properties: .}' "$(bb_root)/data/ai/guardrail.json")" -o none ||
    bb_die "Azure did not accept the guardrail that turns on Prompt Shields; see the message above. No model was deployed. If you changed data/ai/guardrail.json, compare it with docs/ai-features.md, Change what is blocked. Then run this script again."
  record "guardrail=$SUBSCRIPTION/$GROUP/$RESOURCE/$GUARDRAIL"
  # What Azure holds now, not what was sent.
  GUARDRAIL_JSON=$(bb_az_read rest --method get --url "$(foundry_url "$ACCOUNT_ID/raiPolicies/$GUARDRAIL")") || GUARDRAIL_JSON=""
  shields "${GUARDRAIL_JSON:-{\}}" ||
    bb_die "The guardrail $GUARDRAIL on $RESOURCE does not block attacks hidden in documents, so no model was deployed. Run this script again; if it stays so, look in the Foundry portal: $RESOURCE > Guardrails."
  bb_done "Prompt Shields is on: attacks typed in a prompt or hidden in a document are blocked."
fi
# deploy_model DEPLOYMENT MODEL VERSION FORMAT CAPACITY: makes or changes a
# deployment with the guardrail, and waits until Azure has finished.
deploy_model() {
  local json state="" until=$((SECONDS + 900))
  BB_WAITING_SINCE=$SECONDS
  az rest --method put --url "$(foundry_url "$ACCOUNT_ID/deployments/$1")" --headers Content-Type=application/json -o none \
    --body "$(jq -nc --arg m "$2" --arg v "$3" --arg f "$4" --argjson c "$5" --arg s "$SKU" --arg g "$GUARDRAIL" \
      '{sku: {name: $s, capacity: $c}, properties: {model: {format: $f, name: $m, version: $v}, raiPolicyName: $g}}')" || return 1
  while ((SECONDS < until)); do
    json=$(az cognitiveservices account deployment show -g "$GROUP" -n "$RESOURCE" --deployment-name "$1" -o json) || return 1
    state=$(jq -r '.properties.provisioningState // empty' <<<"$json")
    case $state in
      Succeeded)
        [[ $(jq -r '.properties.raiPolicyName // empty' <<<"$json") == "$GUARDRAIL" ]] && return 0
        bb_warn "$1 was deployed without the guardrail $GUARDRAIL."
        return 1 ;;
      Failed | Canceled | Deleting | Disabled) break ;;
    esac
    bb_spin "$BB_WAITING" sleep "${BB_DEPLOY_WAIT:-5}"
  done
  bb_warn "Azure says the deployment $1 is ${state:-in no known state}."
  return 1
}
for role in "${ROLES[@]}"; do
  ROLE_KEY=$(tr '[:lower:]' '[:upper:]' <<<"$role")
  spec_var="MODEL_$ROLE_KEY"
  [[ -n ${!spec_var:-} ]] || continue
  IFS='|' read -r model version format capacity <<<"${!spec_var}"
  deployment_var="DEPLOYMENT_$ROLE_KEY"
  made=1
  BB_WAITING="Deploying $model" deploy_model "${!deployment_var}" "$model" "$version" "$format" "$capacity" || made=0
  unset BB_WAITING_SINCE
  now=$(deployment_created "$SUBSCRIPTION" "$GROUP" "$RESOURCE" "${!deployment_var}") || now=unknown
  [[ $now != unknown ]] ||
    bb_warn "Azure did not say when ${!deployment_var} was created, so --remove will keep it; delete it in the Foundry portal when you no longer need it."
  [[ -z $now ]] || record "deployment=$SUBSCRIPTION/$GROUP/$RESOURCE/${!deployment_var}@$now"
  ((made)) || bb_die "$model was not deployed; see the message above. Run this script again to go on."
  bb_done "Deployed $model as ${!deployment_var}."
done

# 5. Only the model-calling role, for the runtime identity, on this resource.
bb_step "5. Runtime identity"
ASSIGNED=$(az role assignment list --assignee-object-id "$RUNTIME" --role "$FOUNDRY_USER_ROLE" --scope "$ACCOUNT_ID" --query '[0].id' -o tsv)
if [[ -z $ASSIGNED ]]; then
  ASSIGNED=$(BB_WAITING="Giving the runtime identity access" az role assignment create --assignee-object-id "$RUNTIME" --assignee-principal-type "$RUNTIME_TYPE" \
    --role "$FOUNDRY_USER_ROLE" --scope "$ACCOUNT_ID" --query id -o tsv)
  record "role-assignment=$ASSIGNED"
fi
bb_done "The runtime identity may use the models on $RESOURCE."
for deployment in ${UNSHIELDED[@]+"${UNSHIELDED[@]}"}; do
  bb_warn "Your own deployment $deployment does not block attacks hidden in documents, or its guardrail could not be read. This script leaves it as it is. Turn it on in the Foundry portal: $RESOURCE > Guardrails > Create guardrail > Document attack > User input > Block. Then assign it to $deployment."
done

# 6. The endpoint and deployment names for Compose; never a key.
bb_step "6. Compose settings"
ENDPOINT=$(jq -r "$ENDPOINT_OF" <<<"$ACCOUNT_JSON")
PREVIOUS=$(cat "$ENV_FILE" 2>/dev/null || true)
bb_config_set "$ENV_FILE" BREAKINGB_FOUNDRY_ENDPOINT "$ENDPOINT"
# Only for looking up what the models cost (ADR 0084).
bb_config_set "$ENV_FILE" BREAKINGB_FOUNDRY_REGION "$LOCATION"
bb_config_set "$ENV_FILE" BREAKINGB_FOUNDRY_DEPLOYMENT_TYPE "$SKU"
for role in "${ROLES[@]}"; do
  ROLE_KEY=$(tr '[:lower:]' '[:upper:]' <<<"$role")
  deployment_var="DEPLOYMENT_$ROLE_KEY"
  deployed_var="DEPLOYED_$ROLE_KEY"
  bb_config_set "$ENV_FILE" "BREAKINGB_FOUNDRY_$ROLE_KEY" "${!deployment_var}"
  bb_config_set "$ENV_FILE" "BREAKINGB_FOUNDRY_${ROLE_KEY}_MODEL" "${!deployed_var}"
done
# Never asked: only an organization that blocks the default application needs
# them, and the sign-in says so. They stay until another, or none, is given.
client=$(bb_optional AI_CLIENT_ID)
client=${client:-$(in_use CLIENT_ID)}
tenant=$(bb_optional AI_TENANT_ID)
tenant=${tenant:-$(in_use TENANT_ID)}
if [[ -z $client || $client == none ]]; then
  bb_config_unset "$ENV_FILE" BREAKINGB_FOUNDRY_CLIENT_ID
else
  bb_config_set "$ENV_FILE" BREAKINGB_FOUNDRY_CLIENT_ID "$client"
fi
if [[ -z $tenant || $tenant == none ]]; then
  bb_config_unset "$ENV_FILE" BREAKINGB_FOUNDRY_TENANT_ID
else
  bb_config_set "$ENV_FILE" BREAKINGB_FOUNDRY_TENANT_ID "$tenant"
fi
bb_config_set "$ENV_FILE" BREAKINGB_FOUNDRY_RUNTIME_OBJECT_ID "$RUNTIME"
bb_info ""
bb_done "Wrote the endpoint and deployment names to $ENV_FILE."

# 7. A real model call from the API container, as the runtime identity.
if ((!VERIFY)); then
  if [[ $LIMITS != '{}' ]]; then
    bb_info "Skipped the limits. To set them, run:
  docker compose exec $COMPOSE_SERVICE ${WORKER[*]} ai limits '$LIMITS'"
  fi
  bb_info "Skipped the check. To check the connection, run:
  docker compose exec $COMPOSE_SERVICE ${WORKER[*]} ai check"
  exit 0
fi
bb_step "7. Check"
# Every running service that reads the Foundry settings is recreated with
# them, so no unit keeps the previous ones (AI-10).
mapfile -t ACTIVATE < <(printf '%s\n' "$COMPOSE_SERVICE"; among "${AI_SERVICES[@]}" | grep -vxF "$COMPOSE_SERVICE")
bb_spin "Restarting Breaking B with the new settings" compose up -d "${ACTIVATE[@]}" >/dev/null
if [[ $LIMITS != '{}' ]]; then
  compose exec -T "$COMPOSE_SERVICE" "${WORKER[@]}" ai limits "$LIMITS"
fi
if ! OUTPUT=$(check); then
  if grep -q "Sign in to Foundry again" <<<"$OUTPUT"; then
    # A sign-in that fails goes on to the check, which says so, and to
    # putting the previous settings back.
    sign_in || true
    OUTPUT=$(check) || true
  fi
  # A new role can take minutes to work. Another account than the runtime
  # identity has no role to wait for.
  tries=20 BB_WAITING_SINCE=$SECONDS
  while ((tries-- > 0)) && grep -q "a new role can take" <<<"$OUTPUT" && ! grep -q "not the runtime identity" <<<"$OUTPUT"; do
    ((tries < 19)) || bb_info "Foundry does not accept the runtime identity yet. A new role can take 5 minutes or more, so this checks again every 30 seconds for up to 10 minutes."
    bb_spin "Waiting for Foundry to accept the new role" sleep "${BB_CHECK_WAIT:-30}"
    OUTPUT=$(check) || true
  done
  unset BB_WAITING_SINCE
fi
bb_results "$OUTPUT"
if grep -q '^AI: available$' <<<"$OUTPUT"; then
  bb_info ""
  bb_done "The connection works. If AI is off, turn it on in Breaking B: Administration > Settings > AI features."
  exit 0
fi
previous() { sed -n "s/^$1=//p" <<<"$PREVIOUS" | tail -n 1; }
CHANGED=0
for key in "${CONNECTION_KEYS[@]}"; do
  [[ $(previous "$key") == "$(bb_config_get "$ENV_FILE" "$key")" ]] || CHANGED=1
done
if [[ -z $(previous BREAKINGB_FOUNDRY_ENDPOINT) ]]; then
  # A first setup has nothing to go back to; the settings stay so that
  # ai check can run again once the cause is fixed.
  :
elif ((CHANGED)); then
  # Another resource, identity or sign-in: the previous deployments do not
  # belong with it, so every Foundry setting goes back as it was (AI-11).
  for key in "${FOUNDRY_KEYS[@]}"; do
    if grep -q "^$key=" <<<"$PREVIOUS"; then
      bb_config_set "$ENV_FILE" "$key" "$(previous "$key")"
    else
      bb_config_unset "$ENV_FILE" "$key"
    fi
  done
  bb_info "The previous Foundry settings were restored, since the new connection failed the check."
  bb_spin "Restarting Breaking B with the previous settings" compose up -d "${ACTIVATE[@]}" >/dev/null
else
  # Same connection: a role that failed keeps the deployment it had (AI-11).
  for role in "${ROLES[@]}"; do
    ROLE_KEY=$(tr '[:lower:]' '[:upper:]' <<<"$role")
    if grep -q "^$role .*: " <<<"$OUTPUT" && ! grep -q "^$role .*: available$" <<<"$OUTPUT"; then
      old=$(sed -n "s/^BREAKINGB_FOUNDRY_$ROLE_KEY=//p" <<<"$PREVIOUS")
      old_model=$(sed -n "s/^BREAKINGB_FOUNDRY_${ROLE_KEY}_MODEL=//p" <<<"$PREVIOUS")
      if [[ -n $old ]]; then
        bb_config_set "$ENV_FILE" "BREAKINGB_FOUNDRY_$ROLE_KEY" "$old"
        if [[ -n $old_model ]]; then
          bb_config_set "$ENV_FILE" "BREAKINGB_FOUNDRY_${ROLE_KEY}_MODEL" "$old_model"
        else
          bb_config_unset "$ENV_FILE" "BREAKINGB_FOUNDRY_${ROLE_KEY}_MODEL"
        fi
        bb_info "$role keeps its active deployment, $old."
      fi
    fi
  done
  bb_spin "Restarting Breaking B" compose up -d "${ACTIVATE[@]}" >/dev/null
fi
exit 1
