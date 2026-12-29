# shellcheck shell=bash
# =====================================================================
# Breaking B shared library for ai-setup.sh, deploy.sh, teardown.sh and
# db-connect.sh (Spec 2 AI-10, DEP-02 to DEP-05, TDN-01, DB-09). Source it; it defines functions
# only and changes nothing until one is called.
#
# Inputs resolve in this order (DEP-03): flags, then BREAKINGB_*
# environment variables, then the --config file, then a prompt, then
# the default. Prompts read from /dev/tty, so they work when the script
# is piped; with --yes nothing is asked and defaults are used.
#
# The config file holds lines KEY=VALUE with keys BREAKINGB_*. It is
# read as data, never run, and holds no secrets.
#
# deploy.sh, teardown.sh and db-connect.sh need bash 5 or later: bb_bash_ok,
# their first step, stops an older one (ADR 0061).
# =====================================================================

BB_YES=${BB_YES:-0}
BB_CONFIG=${BB_CONFIG:-}

bb_info() { printf '%s\n' "$*" >&2; }
bb_warn() { printf 'Warning: %s\n' "$*" >&2; }
bb_die() { printf 'Error: %s\n' "$*" >&2; exit 1; }
bb_step() { printf '\n== %s\n' "$*" >&2; }

# bb_at_exit PATH: remove PATH, a directory this run created, when the
# script exits. One EXIT trap runs every removal, so a bundled release
# asset and the script inside it each remove only their own directory.
BB_REMOVE_AT_EXIT=()
bb_on_exit() {
  local status=$? path
  for path in ${BB_REMOVE_AT_EXIT[@]+"${BB_REMOVE_AT_EXIT[@]}"}; do rm -rf -- "$path"; done
  bb_restore_subscription
  exit "$status"
}
bb_at_exit() {
  [[ -n $1 && -d $1 ]] || return 0
  BB_REMOVE_AT_EXIT+=("$1")
  trap bb_on_exit EXIT
}

# bb_use_subscription ID: make ID the Azure CLI's subscription for this
# run. The CLI keeps it as the default for later commands too, so the one
# the caller had is set again when the script exits.
BB_CALLER_SUBSCRIPTION=""
bb_use_subscription() {
  local current
  current=$(az account show --query id -o tsv)
  [[ $current != "$1" ]] || return 0
  [[ -n $BB_CALLER_SUBSCRIPTION ]] || BB_CALLER_SUBSCRIPTION=$current
  trap bb_on_exit EXIT
  az account set --subscription "$1"
}
bb_restore_subscription() {
  [[ -n $BB_CALLER_SUBSCRIPTION ]] || return 0
  az account set --subscription "$BB_CALLER_SUBSCRIPTION" 2>/dev/null ||
    bb_warn "Could not set the Azure CLI back to subscription $BB_CALLER_SUBSCRIPTION; run: az account set --subscription $BB_CALLER_SUBSCRIPTION"
  BB_CALLER_SUBSCRIPTION=""
}

# The repository root: the directory above scripts/.
bb_root() { (cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd); }

# bb_require COMMAND HINT: stop with HINT when COMMAND is missing.
bb_require() {
  command -v "$1" >/dev/null 2>&1 || bb_die "$1 is not installed. $2"
}

# bb_system: macos, debian (Debian, Ubuntu and their derivatives, WSL's
# default among them) or other, to say how to install a missing tool.
bb_system() {
  if [[ $(uname -s) == Darwin ]]; then
    echo macos
  elif [[ -r /etc/os-release ]] && grep -qE '^ID(_LIKE)?=.*\b(debian|ubuntu)\b' /etc/os-release; then
    echo debian
  else
    echo other
  fi
}

# bb_install_hint TOOL SYSTEM: how to install TOOL there. The Azure CLI's
# commands are Microsoft Learn's (install-azure-cli-macos and
# install-azure-cli-linux, apt; retrieved 2026-12-21), jq's are jqlang.org's
# (download; retrieved 2026-12-21).
bb_install_hint() {
  case $1:$2 in
    az:macos) echo "brew update && brew install azure-cli" ;;
    az:debian) echo "curl -fsSL 'https://azurecliprod.blob.core.windows.net/\$root/deb_install.sh' | sudo bash" ;;
    az:*) echo "see https://learn.microsoft.com/cli/azure/install-azure-cli" ;;
    jq:macos) echo "brew install jq" ;;
    jq:debian) echo "sudo apt-get install jq" ;;
    jq:*) echo "see https://jqlang.org/download/" ;;
    curl:macos) echo "brew install curl" ;;
    curl:debian) echo "sudo apt-get install curl" ;;
    kubectl:* | kubelogin:*) echo "az aks install-cli" ;;
    psql:*) echo "the PostgreSQL client, version 16 or later: see https://www.postgresql.org/download/" ;;
    *) echo "install it with your package manager" ;;
  esac
}

# bb_require_tools TOOL...: stop when any TOOL is missing, naming every
# missing one with how to install it, so a first run fails once at most.
bb_require_tools() {
  local tool system lines="" missing=0
  system=$(bb_system)
  for tool in "$@"; do
    command -v "$tool" >/dev/null 2>&1 && continue
    missing=$((missing + 1))
    lines="$lines
  $tool: $(bb_install_hint "$tool" "$system")"
  done
  ((missing == 0)) || bb_die "Install what is missing, then run this again:$lines"
}

# bb_shell_ok: stop in Git Bash and other MSYS shells on Windows. They turn
# an argument that starts with / into a Windows path before a Windows program
# such as the Azure CLI receives it (Microsoft Learn, Xbox CLI "playfab api",
# Running from Git Bash on Windows; retrieved 2026-12-21), and every Azure
# resource ID starts with /.
bb_shell_ok() {
  case $(uname -s) in
    MINGW* | MSYS*)
      bb_die "This is Git Bash or another MSYS shell, which changes Azure resource IDs into Windows paths. Run this from Windows Subsystem for Linux (WSL) or Azure Cloud Shell." ;;
  esac
}

# bb_bash_ok VERSION: stop when VERSION, this bash's, is older than 5
# (ADR 0061). macOS ships 3.2; Homebrew's bash is current.
bb_bash_ok() {
  ((${1%%.*} >= 5)) && return 0
  local how
  case $(bb_system) in
    macos) how="brew install bash, then open a new terminal" ;;
    debian) how="sudo apt-get install bash" ;;
    *) how="install it with your package manager" ;;
  esac
  bb_die "This needs bash 5 or later, and this is bash $1. Install it ($how), then run this again."
}

# bb_in_cloud_shell: true in Azure Cloud Shell, which sets ACC_LOCATION
# (Microsoft Learn, Cloud Shell FAQ; retrieved 2026-12-21).
bb_in_cloud_shell() { [[ -n ${ACC_LOCATION-} ]]; }

# bb_cloud_shell_note WHAT: in Cloud Shell, warn before a step that runs
# longer than Cloud Shell keeps a session without typing: 20 minutes, ended
# without warning (Microsoft Learn, Cloud Shell FAQ; retrieved 2026-12-21).
# WHAT says how to finish if the session ends.
bb_cloud_shell_note() {
  bb_in_cloud_shell || return 0
  bb_warn "Cloud Shell ends a session after 20 minutes without typing, and this step can take longer. Azure carries on if the session ends. $1"
}

# bb_name_ok NAME: a key the library accepts, BREAKINGB_ then capitals,
# digits and underscores.
bb_name_ok() { [[ $1 =~ ^BREAKINGB_[A-Z0-9_]+$ ]]; }

# bb_flag NAME VALUE: record a value given as a flag.
bb_flag() {
  bb_name_ok "BREAKINGB_$1" || bb_die "Not a setting name: $1"
  printf -v "BB_FLAG_$1" '%s' "$2"
}

# bb_random LENGTH: that many random lowercase letters and digits. It reads
# a set number of bytes at a time: macOS's tr does not stop when its reader
# does where the broken pipe signal is ignored, so an endless stream hangs.
bb_random() {
  local text=''
  while ((${#text} < $1)); do
    text+=$(head -c 256 /dev/urandom | LC_ALL=C tr -dc 'a-z0-9')
  done
  printf '%s' "${text:0:$1}"
}

# bb_config_get FILE KEY: the value of KEY in FILE, or nothing. Values
# may be in single or double quotes; nothing in them is expanded.
bb_config_get() {
  local file=$1 key=$2 line value
  [[ -f $file ]] || return 0
  bb_name_ok "$key" || return 0
  while IFS= read -r line || [[ -n $line ]]; do
    [[ $line == "$key="* ]] || continue
    value=${line#"$key="}
    if [[ $value =~ ^\"(.*)\"$ || $value =~ ^\'(.*)\'$ ]]; then
      value=${BASH_REMATCH[1]}
    fi
    printf '%s' "$value"
  done <"$file"
}

# bb_config_set FILE KEY VALUE: set KEY in FILE, keeping every other
# line, replaced whole and readable by the owner only.
bb_config_set() {
  local file=$1 key=$2 value=$3 tmp
  bb_name_ok "$key" || bb_die "Not a setting name: $key"
  [[ $value != *$'\n'* ]] || bb_die "A setting holds one line: $key"
  tmp=$(mktemp "${file}.XXXXXX")
  chmod 600 "$tmp"
  if [[ -f $file ]]; then
    grep -v "^$key=" "$file" >"$tmp" || true
  fi
  printf '%s=%s\n' "$key" "$value" >>"$tmp"
  mv "$tmp" "$file"
}

# bb_config_unset FILE KEY: remove KEY from FILE.
bb_config_unset() {
  local file=$1 key=$2 tmp
  [[ -f $file ]] || return 0
  tmp=$(mktemp "${file}.XXXXXX")
  chmod 600 "$tmp"
  grep -v "^$key=" "$file" >"$tmp" || true
  mv "$tmp" "$file"
}

# bb_tty_read PROMPT: one line from the terminal (BB_TTY, which tests set
# to a file of answers).
bb_tty_read() {
  local answer tty=${BB_TTY:-/dev/tty}
  [[ -r $tty ]] || bb_die "No terminal to ask on. Pass the value as a flag, an environment variable or in the config file, or use --yes."
  [[ $tty == /dev/tty ]] && printf '%s' "$1" >/dev/tty
  IFS= read -r answer <"$tty" || answer=""
  printf '%s' "$answer"
}

# bb_value NAME DEFAULT QUESTION [SHOWN]: the setting NAME (without
# BREAKINGB_), by the precedence above. An empty DEFAULT means the value is
# required. The question says what Enter gives: SHOWN, or DEFAULT without it.
bb_value() {
  local default=$2 question=$3 shown=${4:-$2} var="BB_FLAG_$1" env="BREAKINGB_$1" value
  if [[ -n ${!var:-} ]]; then
    printf '%s' "${!var}"
    return
  fi
  if [[ -n ${!env:-} ]]; then
    printf '%s' "${!env}"
    return
  fi
  value=$(bb_config_get "$BB_CONFIG" "$env")
  if [[ -n $value ]]; then
    printf '%s' "$value"
    return
  fi
  if [[ $BB_YES == 1 ]]; then
    [[ -n $default ]] || bb_die "$question: no default. Pass it as a flag, $env or in the config file."
    printf '%s' "$default"
    return
  fi
  if [[ -n $default ]]; then
    value=$(bb_tty_read "$question (press Enter for $shown): ")
  else
    value=$(bb_tty_read "$question: ")
  fi
  value=${value:-$default}
  [[ -n $value ]] || bb_die "$question: a value is needed."
  printf '%s' "$value"
}

# bb_optional NAME: an optional setting (without BREAKINGB_), from a
# flag, the environment or the config file; never asked.
bb_optional() {
  local var="BB_FLAG_$1" env="BREAKINGB_$1"
  if [[ -n ${!var:-} ]]; then
    printf '%s' "${!var}"
  elif [[ -n ${!env:-} ]]; then
    printf '%s' "${!env}"
  else
    bb_config_get "$BB_CONFIG" "$env"
  fi
}

# bb_confirm QUESTION: true when the operator answers yes, or with --yes.
bb_confirm() {
  [[ $BB_YES == 1 ]] && return 0
  local answer
  answer=$(bb_tty_read "$1 Type y for yes, or press Enter for no: ")
  [[ $answer == y || $answer == Y || $answer == yes ]]
}

# bb_tags TOOL RUN: the tags on everything a script creates.
bb_tags() { printf '%s ' "managed-by=breaking-b" "breakingb-tool=$1" "breakingb-run=$2"; }

# bb_models: the committed model configuration file (AI-11); a bundled
# script names its own copy in BB_MODELS_FILE.
bb_models() { printf '%s' "${BB_MODELS_FILE:-$(bb_root)/data/ai/models.json}"; }

# bb_model_default ROLE FIELD: a role's committed default, such as its
# model or status.
bb_model_default() {
  jq -er --arg role "$1" --arg field "$2" '.roles[$role][$field] // empty | if type == "array" then join(",") else tostring end' "$(bb_models)"
}

# bb_roles: the model roles, in the file's order.
bb_roles() { jq -r '.roles | keys_unsorted[]' "$(bb_models)"; }

# bb_model_find MODELS_JSON MODEL [VERSION]: the catalog entry for MODEL,
# at VERSION or its default version, or nothing. Both listings (a region's
# and a resource's) hold the model fields at the top or under "model".
bb_model_find() {
  jq -c --arg name "$2" --arg version "${3:-}" '
    [.[] | (.model // .) | select(.name == $name)
      | select(if $version == "" then .isDefaultVersion == true else .version == $version end)] | first // empty' <<<"$1"
}

# bb_model_free FOUND USAGE_JSON SKU: the quota free for FOUND as SKU, in
# thousands of tokens a minute; nothing when FOUND cannot be deployed as SKU.
bb_model_free() {
  local usage
  usage=$(jq -r --arg sku "$3" '[.skus[]? | select(.name == $sku) | .usageName] | first // empty' <<<"$1")
  [[ -n $usage ]] || return 0
  jq -r --arg name "$usage" '[.[] | select(.name.value == $name) | (.limit - .currentValue)] | first // 0' <<<"$2"
}

# bb_quota_short ROLE MODEL NEEDS REGION FREE SKU PREFIX [fixed]: stop, saying
# how much quota the subscription has left for MODEL and what to do. PREFIX is
# what the caller's --capacity and --sku start with; with fixed, the region
# cannot be another.
bb_quota_short() {
  local left="only $5 thousand left" fix="Lower --$7capacity"
  # Nothing is low enough for none.
  (($5 > 0)) || left="none left" fix="Choose another --$7sku or --$1-model that it has quota for"
  [[ ${8:-} == fixed ]] || fix+=", choose another --location"
  bb_die "$1: $2 needs $3 thousand tokens per minute in $4, but your subscription has $left of its $6 quota there. Quota is a limit, not a cost. $fix, or request more in the Foundry portal."
}

# bb_model_retired FOUND: true when the Models API marks the version
# retired: Deprecated, or a deprecation.inference date already past.
bb_model_retired() {
  local lifecycle retires
  lifecycle=$(jq -r '.lifecycleStatus // empty' <<<"$1")
  retires=$(jq -r '.deprecation.inference // empty' <<<"$1")
  [[ $lifecycle == Deprecated || (-n $retires && ${retires:0:10} < $(date -u +%F)) ]]
}

# bb_version_at_least HAVE WANT: true when dotted version HAVE >= WANT.
# Each part is compared as a number; a missing part counts as 0. Plain bash,
# since macOS's sort may lack -V.
bb_version_at_least() {
  local have=$1 want=$2 h w
  while [[ -n $have || -n $want ]]; do
    h=${have%%.*} w=${want%%.*}
    h=${h%%[!0-9]*} w=${w%%[!0-9]*}
    ((10#${h:-0} > 10#${w:-0})) && return 0
    ((10#${h:-0} < 10#${w:-0})) && return 1
    [[ $have == *.* ]] && have=${have#*.} || have=""
    [[ $want == *.* ]] && want=${want#*.} || want=""
  done
}

# bb_az_json ARGS...: an az command's JSON output, or stop with its error.
bb_az_json() { az "$@" -o json || bb_die "az $1 $2 failed; see the message above."; }

# bb_az_read ARGS...: what an az command that reads one thing, or lists
# things, answers as JSON; nothing when Azure or Microsoft Graph says it does
# not exist. Fails, after showing the error, when it could not be read: that
# is never the same as not existing (TDN-03). An az show command exits 3 for a
# missing resource (https://learn.microsoft.com/cli/azure/release-notes-azure-cli,
# 2.0.42); az rest and list commands only say so in the error.
bb_az_read() {
  local errors answer status=0 message
  errors=$(mktemp)
  answer=$(az "$@" -o json 2>"$errors") || status=$?
  message=$(cat "$errors")
  rm -f -- "$errors"
  if ((status == 0)); then
    printf '%s' "$answer"
  elif ((status != 3)) && ! grep -qE 'Not Found\(|\(((Parent)?Resource(Group)?)?NotFound\)' <<<"$message"; then
    printf '%s\n' "$message" >&2
    return 1
  fi
}

# What says that an app registration or a budget belongs to one deployment
# (INF-02): neither shows up in a resource group with Azure tags, and their
# names repeat in another subscription or resource group of the same tenant.
# main.bicep writes both marks.
# bb_app_owner APP_JSON SCOPE ID RECORDED: "ours" when the app's tags name
# this deployment and its resource group (SCOPE, a resource ID), or when it
# names no resource group and the deployment's record, a JSON array of object
# IDs, lists it; "other" when its tags name another; else "unknown".
bb_app_owner() {
  jq -r --arg scope "breaking-b-scope=$2" --arg id "breaking-b-deployment=$3" --argjson recorded "$4" '
    (.tags // []) as $tags | .id as $object
    | if any($tags[]; startswith("breaking-b-scope=")) then
        (if ($tags | map(ascii_downcase) | index($scope | ascii_downcase)) and ($tags | index($id)) then "ours" else "other" end)
      elif $recorded | index($object) then "ours" else "unknown" end' <<<"$1"
}
# bb_budgets SCOPE ID [GROUP]: the budgets on SCOPE, a resource group's or the
# subscription's resource ID, as [{id, ours, start}]; ours when a
# notification's name carries deployment ID and, on the subscription, the
# budget's filter also names the resource group GROUP.
bb_budgets() {
  local answer
  answer=$(bb_az_read rest --method get --url "https://management.azure.com$1/providers/Microsoft.Consumption/budgets?api-version=2024-08-01") || return 1
  jq -c --arg scope "$1" --arg id "$(tr '-' '_' <<<"$2")" --arg group "${3:-}" '
    [.value[]? | (.id // "" | ascii_downcase) as $at
      | select(if $group == "" then $at | contains("/resourcegroups/" + ($scope | split("/") | last | ascii_downcase) + "/")
          else $at | contains("/resourcegroups/") | not end)
      | {id: (($scope + "/providers/Microsoft.Consumption/budgets/" + .name) | ascii_downcase),
         ours: (((.properties.notifications // {}) | has("actual80_" + $id))
           and ($group == "" or any(.properties.filter | .. | objects | select(.name? == "ResourceGroupName") | .values[]?; ascii_downcase == ($group | ascii_downcase)))),
         start: (.properties.timePeriod.startDate // "" | .[0:10])}]' <<<"${answer:-"{}"}"
}
# bb_zone_roles ZONE PRINCIPAL: the ID of the role assignment the deployment
# (modules/dns-role.bicep) gave PRINCIPAL, an object ID, on the DNS zone ZONE,
# a resource ID, as a JSON array: DNS Zone Contributor on the zone itself,
# which Azure allows once. A role the operator added, or one on a record set in
# the zone, is not the deployment's to remove. Read live: a deployment run that
# failed records no outputs.
bb_zone_roles() {
  local answer
  answer=$(bb_az_read rest --method get --url "https://management.azure.com$1/providers/Microsoft.Authorization/roleAssignments?api-version=2022-04-01&\$filter=principalId%20eq%20'$2'") || return 1
  jq -c --arg zone "$1" '
    [.value[]? | select((.properties.scope // "" | ascii_downcase) == ($zone | ascii_downcase)
      and (.properties.roleDefinitionId // "" | ascii_downcase | endswith("/befefa01-2a29-4197-83a8-272ff33ce314"))) | .id]' <<<"${answer:-"{}"}"
}

# bb_id_ok ID: whether ID can be a deployment ID: it is part of tags, names,
# addresses and queries.
bb_id_ok() { [[ $1 =~ ^[A-Za-z0-9][A-Za-z0-9-]{1,38}[A-Za-z0-9]$ ]]; }

# bb_preset TEMPLATE SIZE: the size preset in a compiled main.bicep, whose
# values are literals; fails when one is missing or a template expression,
# which would reach Azure as the name of a size.
bb_preset() {
  jq -ce --arg size "$2" '.variables.presets[$size] | del(.chart)
    | select(all(.tier, .systemVmSize, .vmSize, .dbSku, .dbTier; type == "string" and test("^[A-Za-z0-9_]+$"))
        and all(.userMin, .userMax, .dbGiB; type == "number"))' "$1"
}

# bb_may SCOPE ACTION: whether the signed-in account may perform ACTION at
# SCOPE (a resource ID such as /subscriptions/ID/resourceGroups/NAME),
# from the Permissions API. A preflight: deny assignments and role
# assignment conditions are not considered.
bb_may() {
  az rest --method get -o json \
    --url "https://management.azure.com$1/providers/Microsoft.Authorization/permissions?api-version=2022-04-01" |
    jq -e --arg action "$(tr '[:upper:]' '[:lower:]' <<<"$2")" 'def covers: ascii_downcase | gsub("\\."; "\\.") | gsub("\\*"; ".*") as $p
        | $action | test("^" + $p + "$");
      any(.value[]; any(.actions[]; covers) and (any(.notActions[]; covers) | not))' >/dev/null
}

# bb_ai_limits: first-install AI usage limits (ADM-11) as JSON, only those
# given as BREAKINGB_AI_MAX_OUTPUT_TOKENS and so on; {} for none.
bb_ai_limits() {
  local limits='{}' limit value
  for limit in maxOutputTokens:MAX_OUTPUT_TOKENS batchRequests:BATCH_REQUESTS dailyRequests:DAILY_REQUESTS \
    batchSearches:BATCH_SEARCHES dailySearches:DAILY_SEARCHES; do
    value=$(bb_optional "AI_${limit#*:}")
    [[ -z $value ]] && continue
    [[ $value =~ ^[1-9][0-9]{0,8}$ ]] || bb_die "${limit%%:*} is a whole number above 0, not $value."
    limits=$(jq -c --arg key "${limit%%:*}" --argjson value "$value" '.[$key] = $value' <<<"$limits")
  done
  printf '%s' "$limits"
}

# bb_find_deployment: "GROUP ID" of one Breaking B deployment in the
# current subscription, found by the tags on its cluster (INF-02), narrowed
# by BREAKINGB_RESOURCE_GROUP and BREAKINGB_DEPLOYMENT_ID when given.
bb_find_deployment() {
  local id group found
  id=$(bb_optional DEPLOYMENT_ID)
  group=$(bb_optional RESOURCE_GROUP)
  # The Azure CLI refuses --tag with --resource-type, so the tags are read here.
  found=$(az resource list --resource-type Microsoft.ContainerService/managedClusters -o json |
    jq -c --arg id "$id" --arg group "$group" '[.[] | select(.tags.app == "breaking-b")
      | select(($id == "" or .tags["breaking-b-deployment"] == $id)
      and ($group == "" or (.resourceGroup | ascii_downcase) == ($group | ascii_downcase)))
      | {group: .resourceGroup, id: .tags["breaking-b-deployment"]}]') ||
    bb_die "Could not list the AKS clusters in this subscription; see the message above."
  case $(jq length <<<"$found") in
    0) bb_die "No Breaking B deployment found in this subscription. Check --subscription, --resource-group and --deployment-id." ;;
    1) jq -r '.[0] | "\(.group) \(.id)"' <<<"$found" ;;
    *) bb_die "Several deployments: $(jq -r 'map("\(.id) in \(.group)") | join(", ")' <<<"$found"). Name one with --deployment-id." ;;
  esac
}

# bb_deployment_name GROUP ID: the name of deployment ID's Azure deployment
# in GROUP: breaking-b-ID from deploy.sh, or, from the Azure Developer CLI,
# the latest whose outputs name ID, or whose settings do when none finished.
# Nothing when there is none; fails when the deployments could not be read.
bb_deployment_name() {
  local found
  found=$(bb_az_read deployment group show -g "$1" -n "breaking-b-$2" --query name) || return 1
  if [[ -n $found ]]; then
    printf 'breaking-b-%s' "$2"
  else
    found=$(bb_az_read deployment group list -g "$1") || return 1
    # releaseTag: the modules' own deployments are in the group too, and some take the ID.
    jq -r --arg id "$2" 'sort_by(.properties.timestamp)
      | (map(select(.properties.outputs.deploymentId.value == $id)) | last)
        // (map(select(.properties.parameters | .deploymentId.value == $id and .releaseTag != null)) | last)
      | .name // empty' <<<"${found:-[]}"
  fi
}

# bb_outputs GROUP NAME: the outputs of the Azure deployment NAME. Stops when
# it recorded none: a run that failed replaces the record of the one before it,
# and one still running has recorded none yet.
bb_outputs() {
  local outputs state
  outputs=$(az deployment group show -g "$1" -n "$2" --query properties.outputs -o json) ||
    bb_die "Could not read the deployment $2 in $1; see the message above."
  if [[ -z $outputs || $outputs == null || $outputs == '{}' ]]; then
    state=$(az deployment group show -g "$1" -n "$2" --query properties.provisioningState -o tsv 2>/dev/null || true)
    case $state in
      Failed | Canceled | Succeeded | "") ;;
      *) bb_die "The deployment $2 in $1 is still running ($state). Wait until the Deployments page of $1 in the Azure portal shows it as Succeeded, then try again." ;;
    esac
    bb_die "The last run of the deployment $2 in $1 did not finish, so it recorded no addresses or names. Run deploy.sh again with the same --name and settings, then try again."
  fi
  printf '%s' "$outputs"
}
