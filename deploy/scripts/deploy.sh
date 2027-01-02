#!/usr/bin/env bash
# =====================================================================
# Breaking B: deploy to your Azure subscription (Spec 2 DEP-01 to
# DEP-08, INF-01 to INF-05). Runs with your Azure CLI sign-in, from a
# terminal of your own (Linux, macOS or Windows Subsystem for Linux) or
# Azure Cloud Shell; it never signs in for you and holds no secret. Bicep creates everything in one resource group, and Flux
# installs the release's Helm chart from inside the cluster.
#
# Usage:
#   deploy.sh [options]                deploy, or update a deployment
#   deploy.sh --show-endpoints         print a deployment's summary again
#
# The Azure Developer CLI hooks (azure.yaml) use two more modes:
#   deploy.sh --parameters-only FILE   preflight and plan; create the
#                                      resource group and write the
#                                      deployment's parameters to FILE
#   deploy.sh --after-deployment       the steps after the deployment, and
#                                      the summary; also finishes a run whose
#                                      terminal closed during the deployment
#
# Options (each also BREAKINGB_<NAME> in the environment or the config
# file; flags win, then the environment, then the file, then a prompt):
#   --config FILE              settings file (default deploy.env, if present)
#   --subscription ID          SUBSCRIPTION (asked only if you have several)
#   --location REGION          LOCATION (default eastus2)
#   --resource-group NAME      RESOURCE_GROUP (default rg-breaking-b);
#                              created if missing, otherwise reused
#   --name PREFIX              NAME: 3 to 16 lowercase letters and digits
#                              (default the deployment already in the resource
#                              group, else breakingb and a random suffix); also
#                              the deployment ID
#   --size SIZE                SIZE: small, standard or large (default small).
#                              An update moves between standard and large only
#   --hostname NAME            HOSTNAME: the custom domain name people use,
#                              such as breaking-b.example.com (required)
#   --grafana-hostname NAME    GRAFANA_HOSTNAME: Grafana's own domain name
#                              (default the hostname's first part with -grafana,
#                              such as breaking-b-grafana.example.com); none
#                              leaves Grafana out
#   --dns-zone ID              DNS_ZONE: resource ID of the Azure DNS zone where
#                              deploy.sh writes both names' records; without it
#                              you add them at your DNS provider. An update keeps
#                              its zone; none stops using it
#   --certificate-file FILE    CERTIFICATE_FILE: a PFX or PEM certificate for
#                              both names, imported into the Key Vault. One
#                              file with the certificate, its chain and the
#                              private key, without a password
#   --admins LIST              ADMINS: comma-separated users or groups, by
#                              sign-in name, object ID, or a display name
#                              that only one of them has
#   --users LIST               USERS: the same, for the User role
#   --readers LIST             READERS: the same, for read-only database access
#   --no-deployer-admin        NO_DEPLOYER_ADMIN=1: do not make yourself an Admin
#                              (a service principal deploying never is one)
#   --ai on|off                AI: AI features (default off)
#   --ai-sku NAME              AI_SKU, the deployment type
#                              (default DataZoneStandard)
#   --ai-capacity N            AI_CAPACITY, thousands of tokens per minute for
#                              each model deployment (default by size:
#                              small 30, standard 60, large 100)
#   --ai-embeddings-capacity N AI_EMBEDDINGS_CAPACITY, the same for search by
#                              meaning only (default 500, or what your quota
#                              has free)
#   --<role>-model ID[@VER]    AI_MODEL_<ROLE>: the model for the role
#                              (explanations, embeddings, proposals)
#   --max-output-tokens N, --daily-answers N, --batch-requests N,
#   --daily-requests N, --batch-searches N, --daily-searches N
#                              AI_MAX_OUTPUT_TOKENS, AI_DAILY_ANSWERS,
#                              AI_BATCH_REQUESTS, AI_DAILY_REQUESTS,
#                              AI_BATCH_SEARCHES and AI_DAILY_SEARCHES:
#                              first-install AI usage limits: 100 to
#                              100,000 tokens a request; 1 to 100,000 AI
#                              requests a day; for web lookups, 1 to 500
#                              requests a batch, 1 to 100,000 a day, 1 to
#                              1,500 searches a batch, 1 to 300,000 a day; a
#                              batch no more than a day. Never asked.
#   --budget N                 BUDGET: monthly budget alert in US dollars
#                              (default the estimate of what it counts,
#                              rounded up). It counts the cluster's nodes
#                              only when you may create budgets on the
#                              subscription
#   --budget-email LIST        BUDGET_EMAIL: comma-separated addresses for
#                              the alert (default your sign-in name)
#   --api-server-cidrs LIST    API_SERVER_CIDRS: addresses allowed to the
#                              cluster's API server (default none). An update
#                              keeps its list; none empties it
#   --app-memory GIB           APP_MEMORY: the most memory each app and worker
#                              pod may use, 2 to 11 GiB (default 3), and at
#                              most 5 with small. Raise it when a pod's log
#                              says OutOfMemoryException
#   --update-window DAY-TIME   UPDATE_WINDOW: when Azure may upgrade the
#                              cluster each week, which restarts the app: a day
#                              and a time in UTC, for four hours (default
#                              Sunday-07:00)
#   --node-generation v5|v6|v7 NODE_GENERATION: which generation of Azure's
#                              machines the cluster runs on (default v6). Use
#                              another when your subscription has no quota for
#                              v6; deploy.sh does not change it later
#   --zone-redundant on|off    ZONE_REDUNDANT: standard and large only
#                              (default off)
#   --defender on|off          DEFENDER: Microsoft Defender for Cloud threat
#                              protection on the database server, billed
#                              separately (default off)
#   --audit-logs on|off        AUDIT_LOGS: database audit logs of schema and
#                              role changes, kept 7 days (default off)
#   --release TAG              RELEASE: the release to install, such as v1.2.0
#   --image-digest DIGEST      IMAGE_DIGEST: that release's image digest
#   --repository OWNER/NAME    REPOSITORY: the GitHub repository that
#                              published the release (default the one the
#                              release asset names, else the deployment's,
#                              else perspectivism/breaking-b)
#   --skip-consent             SKIP_CONSENT=1: do not grant sign-in consent
#                              for your organization; nobody can sign in
#                              until an administrator grants it
#   --deployment-id ID         DEPLOYMENT_ID, for --show-endpoints and
#                              --after-deployment
#   --what-if                  preview the changes; create nothing
#   --yes                      ask nothing; use defaults
#   --help
#
# Requires bash 5 or later, the Azure CLI 2.73.0 or later, jq and curl; run
# from a checkout, also Bicep 0.36.1 or later. Exit 1 on a failure, 2 on a usage
# error.
# =====================================================================
set -euo pipefail

HERE=$(cd "$(dirname "${BASH_SOURCE[0]:-.}")" && pwd)
# The release asset carries the library inline (B13); a checkout sources it.
# shellcheck source=scripts/lib/common.sh
[[ $(type -t bb_value) == function ]] || source "$HERE/../../scripts/lib/common.sh"
# Before anything else, so that the bash macOS ships says what to install.
bb_bash_ok "$BASH_VERSION"

# The minimums for Microsoft Graph Bicep resources (directory.bicep), from
# learn.microsoft.com/graph/templates/bicep/quickstart-install-bicep-tools
# (retrieved 2026-12-11).
readonly MIN_AZ=2.73.0
readonly MIN_BICEP=0.36.1
# Stamped into the release asset by the release workflow; empty in a checkout.
STAMPED_RELEASE=""
STAMPED_RELEASE_COMMIT=""
STAMPED_IMAGE_DIGEST=""
STAMPED_CHART_DIGEST=""
STAMPED_REPOSITORY=""
# The system node pool's smallest and largest size, from
# deploy/bicep/modules/cluster.bicep.
readonly SYSTEM_MIN_NODES=2 SYSTEM_MAX_NODES=3
# Monthly estimates in US dollars from docs/specification/costs.md (East US 2,
# pay as you go, starting node counts, before AI usage).
cost() { case $1 in small) echo 470 ;; standard) echo 840 ;; large) echo 1280 ;; esac; }
# What of it is in the deployment's own resource group: the database server
# and its storage.
group_cost() { case $1 in small) echo 54 ;; standard) echo 137 ;; large) echo 275 ;; esac; }
readonly NAMESPACE=breaking-b
readonly CERTIFICATE=breaking-b
readonly PROVIDERS=(Microsoft.Compute Microsoft.Consumption Microsoft.ContainerService Microsoft.DBforPostgreSQL Microsoft.KeyVault
  Microsoft.Kubernetes Microsoft.KubernetesConfiguration Microsoft.ManagedIdentity Microsoft.Network Microsoft.Storage)

# A bundled release asset carries its help in BB_USAGE, since piped it has no file to read.
usage() {
  if [[ -n ${BB_USAGE-} ]]; then printf '%s\n' "$BB_USAGE"; else sed -n '/^# Usage:/,/^# =====/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; fi >&2
  exit 2
}

ROOT=$(bb_root)
SHOW=0
WHAT_IF=0
AFTER=0
PARAMS_ONLY=""
[[ -f deploy.env ]] && BB_CONFIG=deploy.env
BB_ARGS=("$@")
while (($#)); do
  case $1 in
    --config) BB_CONFIG=${2:?}; [[ -f $BB_CONFIG ]] || bb_die "No config file $BB_CONFIG."; shift ;;
    --subscription | --location | --resource-group | --name | --size | --hostname | --grafana-hostname | --dns-zone | --certificate-file | \
      --admins | --users | --readers | --ai | --ai-sku | --ai-capacity | --ai-embeddings-capacity | --budget | --budget-email | \
      --api-server-cidrs | --app-memory | --update-window | --node-generation | --zone-redundant | --defender | --audit-logs | --release | --image-digest | --repository | --deployment-id | \
      --max-output-tokens | --daily-answers | --batch-requests | --daily-requests | --batch-searches | --daily-searches)
      key=$(tr '[:lower:]-' '[:upper:]_' <<<"${1#--}")
      case $key in MAX_OUTPUT_TOKENS | BATCH_* | DAILY_*) key=AI_$key ;; esac
      bb_flag "$key" "${2:?$1 needs a value}"; shift ;;
    --explanations-model | --embeddings-model | --proposals-model)
      role=${1#--}; role=${role%-model}; bb_flag "AI_MODEL_$(tr '[:lower:]' '[:upper:]' <<<"$role")" "${2:?}"; shift ;;
    --no-deployer-admin) bb_flag NO_DEPLOYER_ADMIN 1 ;;
    --skip-consent) bb_flag SKIP_CONSENT 1 ;;
    --show-endpoints) SHOW=1 ;;
    --parameters-only) PARAMS_ONLY=${2:?--parameters-only needs a file}; shift ;;
    --after-deployment) AFTER=1 ;;
    --what-if) WHAT_IF=1 ;;
    --yes) BB_YES=1 ;;
    --help | -h) usage ;;
    *) bb_info "Unknown option: $1"; usage ;;
  esac
  shift
done

lower() { tr '[:upper:]' '[:lower:]' <<<"$1"; }
# certificate_ok FILE: stops when the certificate file cannot be read or, for
# a PEM file, is not what the Key Vault takes: the certificate and its private
# key in one file, the key in PKCS #8 without a password
# (https://learn.microsoft.com/azure/key-vault/certificates/certificate-scenarios,
# retrieved 2026-12-29). What a PFX file holds only Azure can say.
certificate_ok() {
  [[ -r $1 ]] || bb_die "Cannot read the certificate file $1."
  grep -aq -- '-----BEGIN ' "$1" || return 0
  grep -aq 'BEGIN CERTIFICATE' "$1" || bb_die "The file $1 holds no certificate. Put the certificate, its chain and the private key in one file."
  grep -aqE 'BEGIN ([A-Z]+ )?PRIVATE KEY' "$1" ||
    bb_die "The file $1 holds no private key. Put the certificate, its chain and the private key in one file: cat certificate.pem private-key.pem > breaking-b.pem"
  grep -aq 'BEGIN PRIVATE KEY' "$1" ||
    bb_die "The Key Vault does not take the private key in $1 as it is. Convert the key with openssl pkcs8 -topk8 -nocrypt -in private-key.pem -out new-key.pem, then put the certificate, its chain and the new key in one file."
}
# certificate_names FILE: the names the certificate in FILE is for, one a
# line; nothing when openssl is not here or cannot read the file, such as a
# PFX file with a password.
certificate_names() {
  command -v openssl >/dev/null 2>&1 || return 0
  { if grep -aq -- '-----BEGIN ' "$1"; then cat "$1"; else openssl pkcs12 -in "$1" -nokeys -passin pass:; fi |
    openssl crl2pkcs7 -nocrl -certfile /dev/stdin | openssl pkcs7 -print_certs -text -noout; } 2>/dev/null |
    grep -oE 'DNS:[^,[:space:]]+' | cut -d: -f2 | tr '[:upper:]' '[:lower:]' || true
}
# certificate_covers FILE HOST ADVICE: stops when the certificate is for other
# names, before anything is created. A wildcard stands for one part of a name.
certificate_covers() {
  local names
  names=$(certificate_names "$1")
  [[ -z $names ]] || grep -qxF -e "$2" -e "*.${2#*.}" <<<"$names" ||
    bb_die "The certificate in $1 is for $(sort -u <<<"$names" | paste -sd , - | sed 's/,/, /g'), not for $2. $3"
}
on() { [[ $(lower "$1") =~ ^(on|1|yes|true)$ ]]; }
# split LIST: comma-separated items, one a line, trimmed.
split() { tr ',' '\n' <<<"$1" | sed 's/^[[:space:]]*//; s/[[:space:]]*$//; /^$/d'; }

# ---------------------------------------------------------------------
# The summary (DEP-06), from a deployment's outputs and live checks, so
# --show-endpoints reproduces it from any machine (DEP-07).
# ---------------------------------------------------------------------

# gateway_address GROUP NODE_GROUP: the public address of the gateway's load
# balancer, found by the tag the Azure cloud provider puts on it; nothing
# while there is none. Fails when it cannot be read: AKS makes the node
# resource group, so access to the deployment's own is no access to it.
gateway_address() {
  local addresses
  addresses=$(bb_az_read network public-ip list -g "$1") || return 1
  jq -r --arg svc "$NAMESPACE/$NAMESPACE-approuting-istio" \
    '[.[] | select((.tags["k8s-azure-service"] // "") | split(",") | index($svc)) | .ipAddress] | first // empty' <<<"${addresses:-[]}"
}
# What reading the gateway's address takes, NODE_GROUP being where it is.
address_access() { echo "Reading it takes the Reader role on the cluster's node resource group, $1, which AKS made."; }

# The message IAM-05 gives when a group could not be given its app role.
readonly GROUP_ROLE_NOTE="Group assignment requires Entra ID P1 or P2; assign users individually or upgrade."

# missing_groups OUTPUTS PARAMETERS: prints "ROLE OBJECT_ID missing" for each
# group in the Admins or Users list that does not hold its app role yet, or
# "ROLE OBJECT_ID unknown" for each group when the assignments cannot be read.
missing_groups() {
  local sp url page held='[]' state=missing
  sp=$(jq -r '.appRoles.value.principalId // empty' <<<"$1")
  [[ -n $sp ]] || return 0
  url="https://graph.microsoft.com/v1.0/servicePrincipals/$sp/appRoleAssignedTo"
  while [[ -n $url ]]; do
    if ! page=$(az rest --method get --url "$url" -o json 2>/dev/null); then
      state=unknown held='[]'
      break
    fi
    held=$(jq -c --argjson held "$held" '$held + [.value[] | {principalId, appRoleId}]' <<<"$page")
    url=$(jq -r '."@odata.nextLink" // empty' <<<"$page")
  done
  jq -r --argjson held "$held" --arg state "$state" --argjson roles "$(jq -c .appRoles.value <<<"$1")" '
    [(.admins.value // [] | map(. + {role: "Admin"})), (.users.value // [] | map(. + {role: "User"}))] | add
    | .[] | select(.type == "Group")
    | select(. as $g | $held | any(.principalId == $g.objectId and .appRoleId == $roles[$g.role]) | not)
    | "\(.role) \(.objectId) \($state)"' <<<"$2"
}

# The note for a group whose role assignments could not be read.
group_unknown() { echo "Could not read whether group $2 holds the $1 role; check the app registration's Users and groups page in the Microsoft Entra admin center."; }

# assign_groups OUTPUTS PARAMETERS: gives each group in the Admins or Users
# list its app role; one that fails is reported (IAM-05) and the rest go on.
assign_groups() {
  local sp role group state body error
  sp=$(jq -r '.appRoles.value.principalId // empty' <<<"$1")
  while read -r role group state; do
    if [[ $state == unknown ]]; then
      bb_warn "$(group_unknown "$role" "$group")"
      continue
    fi
    body=$(jq -nc --arg p "$group" --arg r "$sp" --arg a "$(jq -r --arg role "$role" '.appRoles.value[$role]' <<<"$1")" \
      '{principalId: $p, resourceId: $r, appRoleId: $a}')
    if ! error=$(az rest --method post --url "https://graph.microsoft.com/v1.0/servicePrincipals/$sp/appRoleAssignedTo" \
      --headers Content-Type=application/json --body "$body" -o none 2>&1); then
      bb_warn "Group $group was not given the $role role. $GROUP_ROLE_NOTE Microsoft Graph: $(tail -n 1 <<<"$error")"
    fi
  done < <(missing_groups "$1" "$2")
}

# The app role ID of Microsoft Graph's Application.Read.All, from
# learn.microsoft.com/graph/permissions-reference (retrieved 2026-12-18).
readonly GRAPH_READ_APPS=9a5d68dd-52b0-4cc2-bd40-abcf44ac3a30

# consent_state PRINCIPAL SCOPE...: whether consent for everyone to each
# SCOPE exists now for the service principal: granted, missing, or unknown
# when it cannot be read (IAM-03). An earlier run, or an administrator, may
# have granted it.
consent_state() {
  local sp=$1 grants
  shift
  grants=$(az rest --method get --url "https://graph.microsoft.com/v1.0/servicePrincipals/$sp/oauth2PermissionGrants" -o json 2>/dev/null) ||
    { echo unknown; return; }
  jq -r '[.value[] | select(.consentType == "AllPrincipals") | .scope | splits(" +")] as $held
    | if $ARGS.positional - $held == [] then "granted" else "missing" end' --args "$@" <<<"$grants"
}

# role_list_state OUTPUTS: whether the app may read who holds its roles,
# which the No Admin alert needs (IAM-06): granted, missing or unknown.
role_list_state() {
  local api held
  api=$(jq -r 'first(.identities.value[]? | select(.unit == "api") | .principalId) // empty' <<<"$1")
  if [[ -z $api ]] || ! held=$(az rest --method get --url "https://graph.microsoft.com/v1.0/servicePrincipals/$api/appRoleAssignments" -o json 2>/dev/null); then
    echo unknown
    return
  fi
  jq -r --arg role "$GRAPH_READ_APPS" 'if any(.value[]; .appRoleId == $role) then "granted" else "missing" end' <<<"$held"
}

summary() {
  local group=$1 id=$2 outputs details sub location size host grafana zone cluster node_rg vault attention=() ip
  local name
  name=$(bb_deployment_name "$group" "$id")
  [[ -n $name ]] || bb_die "No deployment $id in $group."
  outputs=$(bb_outputs "$group" "$name") || exit 1
  details=$(az deployment group show -g "$group" -n "$name" --query properties.parameters -o json)
  out() { jq -r --arg k "$1" '.[$k].value' <<<"$outputs"; }
  par() { jq -r --arg k "$1" '.[$k].value | if . == null then empty else . end' <<<"$details"; }
  sub=$(az account show --query id -o tsv)
  location=$(par location)
  [[ -n $location ]] || location=$(az group show -n "$group" --query location -o tsv)
  size=$(out size)
  host=$(par hostname)
  grafana=$(par grafanaHostname)
  zone=$(par dnsZoneResourceId)
  cluster=$(out clusterName)
  node_rg=$(out nodeResourceGroup)
  vault=$(out keyVault)

  local line
  while IFS= read -r line; do attention+=("$line"); done < <(out attention | jq -r '.[]?' 2>/dev/null || true)
  local role member state lacking=()
  while read -r role member state; do
    lacking+=("$role")
    if [[ $state == unknown ]]; then
      attention+=("$(group_unknown "$role" "$member")")
    else
      attention+=("Group $member does not hold the $role role. $GROUP_ROLE_NOTE")
    fi
  done < <(missing_groups "$outputs" "$details")
  local how="An administrator who may grant consent grants it in Microsoft Entra admin center > Enterprise applications > Breaking B ($id) > Permissions > Grant admin consent."
  if [[ -n $grafana && $(consent_state "$(out grafanaPrincipalId)" openid) == missing ]]; then
    attention+=("Sign-in consent is not granted for Grafana, and nobody can open it until it is. ${how/"($id)"/"($id) Grafana"}")
  fi
  case $(consent_state "$(jq -r '.appRoles.value.principalId // empty' <<<"$outputs")" app.access openid) in
    granted) ;;
    missing) attention+=("Sign-in consent is not granted for your organization, and nobody can sign in until it is: Breaking B requires assignment, so people cannot consent themselves. $how") ;;
    *) [[ $(par grantConsent) == true ]] ||
      attention+=("The last run did not grant sign-in consent for your organization, and whether it was granted before could not be read. Nobody can sign in without it. $how") ;;
  esac
  case $(role_list_state "$outputs") in
    granted) ;;
    missing) attention+=("Optional: Breaking B may not read who holds its roles, so the Roles page lists nobody, and neither the No Admin alert nor its banner can appear. A Privileged Role Administrator can allow it: see Let Breaking B list its role holders in the deployment guide (docs/deployment/azure.md).") ;;
    *) attention+=("Whether Breaking B may read who holds its roles could not be checked. Without that permission, neither the No Admin alert nor its banner can appear: see Let Breaking B list its role holders in the deployment guide (docs/deployment/azure.md).") ;;
  esac
  if ! az keyvault certificate show --vault-name "$vault" -n "$CERTIFICATE" --query id -o tsv >/dev/null 2>&1; then
    attention+=("Import the certificate for $host${grafana:+ and $grafana} (or, if it is there, ask for read access to the vault): az keyvault certificate import --vault-name $vault -n $CERTIFICATE -f <certificate.pfx>. The file holds the certificate, its chain and the private key; if it has a password, add --password. HTTPS starts once it is there (ADR 0031).")
  fi
  # Flux's state: whether the requested release is what runs (DEP-06, DEP-07).
  local flux release stopped=0
  release=$(par releaseTag)
  if [[ $(az aks show -g "$group" -n "$cluster" --query powerState.code -o tsv 2>/dev/null || true) == Stopped ]]; then
    stopped=1
    attention+=("The cluster is stopped, so nothing answers at these addresses. Start it: az aks start -g $group -n $cluster")
  fi
  flux=$(az resource show --ids "$(az aks show -g "$group" -n "$cluster" --query id -o tsv 2>/dev/null)/providers/Microsoft.KubernetesConfiguration/fluxConfigurations/breaking-b" \
    --api-version 2025-04-01 --query properties.complianceState -o tsv 2>/dev/null || true)
  [[ $flux == Compliant || $stopped == 1 ]] ||
    attention+=("Flux reports ${flux:-no state} for release $release, so that release may not be running yet. Check again later with deploy.sh --show-endpoints; if it stays so, see Troubleshooting in the deployment docs.")
  local name record held app unread=""
  ip=$(gateway_address "$node_rg" 2>/dev/null) || unread=1
  if [[ -n $unread ]]; then
    attention+=("The gateway's public address could not be read, so $([[ -n $zone ]] && echo "whether the DNS zone ${zone##*/} points to it is not known" || echo "the address to point $host${grafana:+ and $grafana} to is not shown here"). $(address_access "$node_rg") With that role, run deploy.sh $([[ -n $zone ]] && echo "again to write the DNS records" || echo "--show-endpoints again").")
  elif [[ -z $ip && -n $zone ]]; then
    attention+=("The gateway has no public address yet, so the DNS zone ${zone##*/} does not point to it. In a few minutes, write the DNS records with: deploy.sh --after-deployment --subscription $sub --resource-group $group --deployment-id $id")
  elif [[ -z $ip ]]; then
    attention+=("The gateway has no public address yet. Run deploy.sh --show-endpoints again in a few minutes: it shows the address to point $host${grafana:+ and $grafana} to.")
  elif [[ -z $zone ]]; then
    attention+=("At your DNS provider, point $host${grafana:+ and $grafana} to $ip (an A record${grafana:+ each}), unless $([[ -n $grafana ]] && echo "they already do" || echo "it already does").")
  else
    for name in "$host" $grafana; do
      held=unread
      ! record=$(bb_az_read rest --method get --url "$(record_url "$zone" "$name")") || held=$(record_addresses <<<"$record")
      case $held in
        "$ip") ;;
        unread) attention+=("The A record for $name could not be read in the DNS zone ${zone##*/}. It must hold $ip.") ;;
        "") attention+=("The DNS zone ${zone##*/} has no A record for $name. Run deploy.sh again to add it, or add one that holds $ip.") ;;
        *) if [[ $(record_owner <<<"$record") == "$id" ]]; then
          attention+=("The A record for $name in the DNS zone ${zone##*/} holds $held, the gateway's address before. Run deploy.sh again to change it to $ip.")
          continue
        fi
          attention+=("The A record for $name in the DNS zone ${zone##*/} holds $held, which this deployment did not write, so it was left alone. Change it to $ip if $name is this deployment's.") ;;
      esac
    done
  fi
  app=$(out urls | jq -r .app)
  if ((stopped)); then
    :
  elif ! curl -fsS -o /dev/null --max-time 10 "$app"; then
    attention+=("HTTPS is not answering yet at $app: it needs the certificate, the DNS record and the first start; Flux installs the chart within about 30 minutes of the deployment. If it stays so, see HTTPS does not answer in the troubleshooting guide (docs/deployment/troubleshooting.md).")
  elif [[ -n $grafana ]] && ! curl -fsS -o /dev/null --max-time 10 "$(out urls | jq -r .grafana)api/health"; then
    attention+=("Grafana is not answering yet at $(out urls | jq -r .grafana): the certificate must be for $grafana too, and the name needs its own DNS record.")
  fi

  cat <<EOF

Breaking B is deployed.

1. Addresses
   App:          $app
   API:          $(out urls | jq -r .api) (how to use it: Administration > Status, after signing in)
   MCP endpoint: $(out urls | jq -r .mcp) (client ID for MCP clients: $(out mcpClientId))
   Grafana:      $([[ -n $grafana ]] && out urls | jq -r .grafana || echo "not installed (deploy.sh --grafana-hostname NAME adds it)")

2. Sign-in
   Admins: $(($(par admins | jq -r 'length') - $(printf '%s\n' ${lacking[@]+"${lacking[@]}"} | grep -cx Admin))) of those named assigned. Users: $(($(par users | jq -r 'length') - $(printf '%s\n' ${lacking[@]+"${lacking[@]}"} | grep -cx User))) of those named assigned.
   deploy.sh adds access and never removes it; earlier assignments stay.
   To add or remove people: Microsoft Entra admin center > Enterprise applications > Breaking B ($id) > Users and groups.$([[ -z $grafana ]] || printf '\n   Grafana has a list of its own, which Breaking B Admins are not on: Enterprise applications, Breaking B (%s) Grafana, Users and groups.%s' "$id" "$([[ $(par deployerType) != User ]] || echo " Whoever last ran deploy.sh is on it.")")

3. First data load
   The first data load starts by itself. Watch it on the Status page: ${app}admin/status

4. Next step
   Sign in as an Admin and finish first-run setup: ${app}admin

5. Deployment
   Subscription: $sub
   Resource group: $group
   Region: $location
   Size: $size
   Release: $release (Flux: ${flux:-unknown})
   Name prefix: $(par name) (deploy.sh --name, to update this deployment)
   Deployment ID: $id

6. Cost and control
   Estimated monthly cost: about \$$(cost "$size") before AI usage (docs: Costs).
   Budget alert: \$$(par budgetAmount) a month, by email to $(par budgetEmails | jq -r 'join(", ")'). It can arrive days late and stops nothing (--budget, --budget-email).
   Stop the cluster:  az aks stop -g $group -n $cluster
   Start it again:    az aks start -g $group -n $cluster
   Tear down:         teardown.sh --resource-group $group --deployment-id $id

7. Database access
   db-connect.sh --resource-group $group --deployment-id $id

8. Needs attention
EOF
  if ((${#attention[@]})); then
    printf '   - %s\n' "${attention[@]}"
  else
    echo "   Nothing."
  fi
}

# show SUMMARY: on standard output, in colour only when that is a terminal.
show() { if [[ -t 1 ]]; then bb_sheet <<<"$1"; else printf '%s\n' "$1"; fi; }

# record_url ZONE HOST: the address of HOST's A record in the DNS zone ZONE,
# a resource ID, in Azure Resource Manager.
record_url() {
  local zone name
  zone=$(lower "${1##*/}")
  name=${2%".$zone"}
  [[ $name != "$zone" ]] || name=@
  echo "https://management.azure.com$1/A/$name?api-version=2018-05-01"
}
# record_addresses, record_owner: the addresses an A record read from
# standard input holds, separated by a comma and a space, and the deployment
# that marked it as its own; nothing for each that it lacks.
record_addresses() { jq -r '[.properties.ARecords[]?.ipv4Address] | join(", ")'; }
record_owner() { jq -r '.properties.metadata.breakingbdeployment // empty'; }

# write_records OUTPUTS PARAMETERS: the A records of the app's and Grafana's
# names in the operator's Azure DNS zone (--dns-zone), written with your own
# access: nothing in Azure or the cluster is given access to the zone (ADR
# 0087). A record that holds other addresses and carries no mark of this
# deployment is left alone; the summary names it.
write_records() {
  local zone node_group ip="" host record held body error unread=0
  zone=$(jq -r '.dnsZoneResourceId.value // empty' <<<"$2")
  [[ -n $zone ]] || return 0
  node_group=$(jq -r .nodeResourceGroup.value <<<"$1")
  for _ in $(seq "${BB_ADDRESS_WAITS:-20}"); do
    # An answer that does not come is not one that says no; three in a row are.
    if ip=$(gateway_address "$node_group" 2>/dev/null); then unread=0; else unread=$((unread + 1)); fi
    if ((unread == 3)); then
      bb_warn "No DNS record was written: the gateway's public address could not be read. $(address_access "$node_group")"
      return 0
    fi
    [[ -z $ip ]] || break
    bb_spin "Waiting for the gateway's public address" sleep "${BB_ADDRESS_SLEEP:-15}"
  done
  [[ -n $ip ]] || return 0
  body=$(jq -nc --arg ip "$ip" --arg id "$ID" '{properties: {TTL: 300, metadata: {breakingbdeployment: $id}, ARecords: [{ipv4Address: $ip}]}}')
  while IFS= read -r host; do
    record=$(bb_az_read rest --method get --url "$(record_url "$zone" "$host")") || continue
    held=$(record_addresses <<<"$record")
    [[ $held != "$ip" ]] || continue
    [[ -z $held || $(record_owner <<<"$record") == "$ID" ]] || continue
    if error=$(az rest --method put --url "$(record_url "$zone" "$host")" --headers Content-Type=application/json --body "$body" -o none 2>&1); then
      bb_done "Pointed $host to $ip in the DNS zone ${zone##*/}."
    else
      bb_warn "Could not write the A record for $host in the DNS zone ${zone##*/}: $(tail -n 1 <<<"$error")"
    fi
  done < <(jq -r '.hostname.value, (.grafanaHostname.value // "") | select(. != "")' <<<"$2")
}

# after_deployment: what follows the deployment, then the summary. Uses
# GROUP, ID, DEPLOYER, DEPLOYER_TYPE and CERTIFICATE_FILE.
after_deployment() {
  local NAME OUTPUTS PARAMETERS SERVER CLUSTER_ID VAULT FLUX state attempt SUMMARY SAVED
  NAME=$(bb_deployment_name "$GROUP" "$ID") || bb_die "Could not read the deployments of $GROUP; see the message above."
  [[ -n $NAME ]] || bb_die "No deployment $ID found in $GROUP. Check --resource-group and --deployment-id."
  OUTPUTS=$(bb_outputs "$GROUP" "$NAME") || exit 1
  CLUSTER_ID=$(az aks show -g "$GROUP" -n "$(jq -r .clusterName.value <<<"$OUTPUTS")" --query id -o tsv)

  # The person deploying may open db-connect.sh's tunnel in the app's
  # namespace (DB-09); teardown finds this assignment by its description.
  # Never a service principal: the role runs pods as any service account
  # there, migrate's among them, the database administrator (IAM-08).
  if [[ $DEPLOYER_TYPE == User ]] && ! az role assignment list --scope "$CLUSTER_ID/namespaces/$NAMESPACE" --assignee "$DEPLOYER" \
    --role "Azure Kubernetes Service RBAC Writer" --query "[0].id" -o tsv | grep -q .; then
    az role assignment create --scope "$CLUSTER_ID/namespaces/$NAMESPACE" --assignee-object-id "$DEPLOYER" \
      --assignee-principal-type "$DEPLOYER_TYPE" --role "Azure Kubernetes Service RBAC Writer" \
      --description "breaking-b-deployment=$ID" -o none ||
      bb_warn "Could not give you access to the $NAMESPACE namespace; db-connect.sh needs it."
  fi

  PARAMETERS=$(az deployment group show -g "$GROUP" -n "$(bb_deployment_name "$GROUP" "$ID")" --query properties.parameters -o json)
  assign_groups "$OUTPUTS" "$PARAMETERS"
  # IAM-04: someone holds the Admin role when the deployment ends. A user
  # always does (Bicep assigns users); a group only once its assignment held.
  local admin_groups held
  NO_ADMIN=0
  if ! jq -e 'any(.admins.value[]?; .type != "Group")' <<<"$PARAMETERS" >/dev/null; then
    admin_groups=$(jq '[.admins.value[]? | select(.type == "Group")] | length' <<<"$PARAMETERS")
    held=$((admin_groups - $(missing_groups "$OUTPUTS" "$PARAMETERS" | grep -c '^Admin .* missing$' || true)))
    ((held > 0)) || NO_ADMIN=1
  fi

  # The budget on the subscription counts this group too, so one an earlier
  # run made on the group alone would send every alert twice.
  if [[ $(jq -r '.budgetCoversNodes.value' <<<"$PARAMETERS") == true ]]; then
    local scope budget earlier
    scope=/subscriptions/$(az account show --query id -o tsv)/resourceGroups/$GROUP
    earlier=$(bb_budgets "$scope" "$ID" | jq -r '.[] | select(.ours) | .id') ||
      bb_warn "Could not read the budgets in $GROUP. If an earlier run made one there, its alerts come beside the subscription's."
    while IFS= read -r budget; do
      [[ -z $budget ]] || az rest --method delete --url "https://management.azure.com$budget?api-version=2024-08-01" -o none ||
        bb_warn "Could not delete the earlier budget ${budget##*/} in $GROUP. Its alerts come beside the subscription's."
    done <<<"$earlier"
  fi

  # Audit logging's preload setting takes effect only at a restart, when it
  # is turned on and when it is turned off (SEC-15).
  SERVER=psql-$(jq -r .name.value <<<"$PARAMETERS")
  if [[ $(az resource show --api-version 2025-08-01 --query properties.isConfigPendingRestart -o tsv --ids \
    "/subscriptions/$(az account show --query id -o tsv)/resourceGroups/$GROUP/providers/Microsoft.DBforPostgreSQL/flexibleServers/$SERVER/configurations/shared_preload_libraries" \
    2>/dev/null) == true ]]; then
    bb_info "Restarting the database server so that the audit logging setting takes effect (a few minutes)."
    BB_WAITING="Restarting the database server" az postgres flexible-server restart -g "$GROUP" -n "$SERVER" -o none ||
      bb_warn "Could not restart $SERVER; the audit logging setting takes effect at its next restart: az postgres flexible-server restart -g $GROUP -n $SERVER"
  fi

  if [[ -n $CERTIFICATE_FILE ]]; then
    bb_step "7. Certificate"
    VAULT=$(jq -r .keyVault.value <<<"$OUTPUTS")
    # A new role assignment can take a few minutes to apply. Anything else
    # Azure refuses, such as a file with a password, it says at once.
    for attempt in 1 2 3 4 5 6; do
      problem=$(az keyvault certificate import --vault-name "$VAULT" -n "$CERTIFICATE" -f "$CERTIFICATE_FILE" -o none 2>&1) && break
      if ! grep -qiE 'forbidden|not authorized' <<<"$problem"; then
        bb_warn "Azure did not take the certificate file $CERTIFICATE_FILE: $(head -n 3 <<<"$problem")
  The file must hold the certificate, its chain and the private key. If it has a password, import it with:
  az keyvault certificate import --vault-name $VAULT -n $CERTIFICATE -f $(printf %q "$CERTIFICATE_FILE") --password '<password>'"
        break
      fi
      ((attempt < 6)) || { bb_warn "Azure still refuses you access to the Key Vault, so the certificate is not imported: $(head -n 3 <<<"$problem")
  The summary shows the command to run later."; break; }
      ((attempt > 1)) || bb_info "Waiting for your access to the Key Vault to take effect (up to 3 minutes)."
      bb_spin "Waiting for your access to the Key Vault" sleep 30
    done
  fi

  bb_step "8. Waiting for Flux to install the chart (up to 30 minutes)"
  FLUX=$CLUSTER_ID/providers/Microsoft.KubernetesConfiguration/fluxConfigurations/breaking-b
  BB_WAITING_SINCE=$SECONDS BB_WAITING="Installing the app"
  for _ in $(seq 60); do
    state=$(az resource show --ids "$FLUX" --api-version 2025-04-01 --query properties.complianceState -o tsv 2>/dev/null || true)
    [[ $state == Compliant ]] && break
    bb_spin "$BB_WAITING" sleep 30
  done
  unset BB_WAITING_SINCE BB_WAITING
  if [[ $state == Compliant ]]; then
    bb_done "The app is installed."
  else
    bb_warn "Flux reports ${state:-nothing yet}; the chart may still be installing. deploy.sh --show-endpoints shows the state later."
  fi

  write_records "$OUTPUTS" "$PARAMETERS"
  SUMMARY=$(summary "$GROUP" "$ID")
  show "$SUMMARY"
  SAVED=$HOME/breaking-b-$ID.txt
  printf '%s\n' "$SUMMARY" >"$SAVED" && bb_info "" && bb_done "Saved to $SAVED. Run deploy.sh --show-endpoints to see it again from any machine."
  ((!NO_ADMIN)) ||
    bb_die "Nobody holds the Admin role: no Admin group could be given it. Give a user the Admin role (Microsoft Entra admin center > Enterprise applications > Breaking B ($ID) > Users and groups), or run deploy.sh again with --admins naming a user (IAM-04)."
}

# ---------------------------------------------------------------------
# Preflight (DEP-04): nothing is created until every check passes.
# ---------------------------------------------------------------------

bb_shell_ok
bb_require_tools az jq curl

bb_title "Deployment" "Installs or updates Breaking B on Azure. Nothing is created until you have seen the plan and said yes."
bb_step "1. Azure CLI and sign-in"
AZ_VERSION=$(az version -o json | jq -r '."azure-cli"')
bb_version_at_least "$AZ_VERSION" "$MIN_AZ" ||
  bb_die "Azure CLI $AZ_VERSION is older than $MIN_AZ. Upgrade it, then run this again:
  az upgrade"
az account show >/dev/null 2>&1 || bb_die "Sign in to Azure first, then run this again:
  az login
Where no browser can open:
  az login --use-device-code"
ENABLED=$(az account list --query "[?state=='Enabled'].id" -o tsv)
if [[ -n $(bb_optional SUBSCRIPTION) || $(wc -l <<<"$ENABLED") -gt 1 ]]; then
  CURRENT=$(az account show --query id -o tsv)
  SUBSCRIPTION=$(bb_value SUBSCRIPTION "$CURRENT" "Subscription" "$(az account show --query name -o tsv), $CURRENT")
  bb_use_subscription "$SUBSCRIPTION"
fi
SUBSCRIPTION=$(az account show --query id -o tsv)

if ((SHOW)); then
  found=$(bb_find_deployment)
  read -r GROUP ID <<<"$found"
  SUMMARY=$(summary "$GROUP" "$ID")
  show "$SUMMARY"
  exit 0
fi

# A release's deploy.sh carries the template already built, so only a
# checkout, which builds main.bicep, needs Bicep.
TEMPLATE=${BB_TEMPLATE_FILE:-$ROOT/deploy/bicep/main.bicep}
if [[ $TEMPLATE == *.bicep ]]; then
  BICEP_VERSION=$(az bicep version 2>/dev/null | grep -Eo '[0-9]+\.[0-9]+\.[0-9]+' | head -n1 || true)
  [[ -n $BICEP_VERSION ]] || bb_die "Bicep is not installed in the Azure CLI. Install it, then run this again:
  az bicep install"
  bb_version_at_least "$BICEP_VERSION" "$MIN_BICEP" ||
    bb_die "Bicep $BICEP_VERSION is older than $MIN_BICEP, which the Microsoft Graph extension needs. Upgrade it, then run this again:
  az bicep upgrade"
fi

readonly READ_DIRECTORY="A service principal, such as the one GitHub Actions signs in with, reads the directory only with the Directory Readers role in Microsoft Entra ID; ask an administrator to give it."
if [[ $(az account show --query user.type -o tsv) == servicePrincipal ]]; then
  DEPLOYER_TYPE=ServicePrincipal
  DEPLOYER=$(az ad sp show --id "$(az account show --query user.name -o tsv)" --query id -o tsv) ||
    bb_die "Could not read the service principal you are signed in with. See Azure's message above. $READ_DIRECTORY"
  DEPLOYER_PATH=servicePrincipals/$DEPLOYER
else
  DEPLOYER_TYPE=User
  DEPLOYER=$(az ad signed-in-user show --query id -o tsv) ||
    bb_die "Could not read your own account in Microsoft Entra ID. See Azure's message above."
  DEPLOYER_PATH=me
fi

if ((AFTER)); then
  # The command printed before the deployment names the group and the ID, so
  # a deployment still running before its cluster exists is found by its
  # record (DEP-05); without both, the cluster's tags find it.
  GROUP=$(bb_optional RESOURCE_GROUP)
  ID=$(bb_optional DEPLOYMENT_ID)
  if [[ -z $GROUP || -z $ID ]]; then
    found=$(bb_find_deployment)
    read -r GROUP ID <<<"$found"
  fi
  bb_id_ok "$ID" || bb_die "A deployment ID is 3 to 40 letters, digits and hyphens, not starting or ending with a hyphen: $ID"
  CERTIFICATE_FILE=$(bb_optional CERTIFICATE_FILE)
  [[ -z $CERTIFICATE_FILE ]] || certificate_ok "$CERTIFICATE_FILE"
  after_deployment
  exit 0
fi

bb_done "Signed in to Azure."
bb_step "2. Settings"
GROUP=$(bb_value RESOURCE_GROUP rg-breaking-b "Resource group")
random_name() { printf 'breakingb%s' "$(bb_random 5)"; }
NAME_DEFAULT=$(random_name)
# The deployments this group still holds, by the tags of its resources, with
# the name each was recorded with: running again without --name updates the
# one there, and never makes a second beside it.
HELD='[]'
if [[ $(az group exists -n "$GROUP") == true ]]; then
  HELD=$(az resource list -g "$GROUP" -o json | jq -c '[.[].tags["breaking-b-deployment"] // empty] | unique') ||
    bb_die "Could not list what is in $GROUP; nothing was changed."
  # A run that stopped before its first resource left only the group, which
  # says who made it: another name would leave the group to nobody. A group
  # that holds something, or whose maker finished once, was kept by a
  # teardown, and its maker's settings are not for a new deployment.
  MAKER=""
  if [[ $HELD == '[]' && $(az resource list -g "$GROUP" -o json | jq length) == 0 ]]; then
    MAKER=$(az group show -n "$GROUP" --query 'tags."breaking-b-created-by"' -o tsv) || bb_die "Could not read $GROUP; nothing was changed."
    if [[ $MAKER == None ]] || ! bb_id_ok "$MAKER"; then MAKER=""; fi
  fi
  if [[ $HELD != '[]' || -n $MAKER ]]; then
    HELD=$({ bb_az_read deployment group list -g "$GROUP" || echo failed; } | jq -c --argjson held "$HELD" --arg maker "$MAKER" --arg new "$NAME_DEFAULT" '
      def named: test("^[a-z][a-z0-9]{2,15}$");
      sort_by(.properties.timestamp) | map(select(.properties.parameters.releaseTag != null)
        | {id: .properties.parameters.deploymentId.value, name: .properties.parameters.name.value, state: .properties.provisioningState}) as $runs
      | def name: . as $id | [$runs[] | select(.id == $id) | .name] | last // $id;
      if $maker == "" then $held | map({id: ., name: name} | select(.name | named))
      elif any($runs[]; .id == $maker and .state == "Succeeded") then []
      else [{id: $maker, name: ($maker | name | if named then . else $new end)}] end') ||
      bb_die "Could not read the deployments in $GROUP; nothing was changed."
  fi
fi
if [[ -z $(bb_optional NAME) ]]; then
  wanted=$(bb_optional DEPLOYMENT_ID)
  MINE=$(jq -c --arg id "$wanted" 'map(select($id == "" or .id == $id))' <<<"$HELD")
  case $(jq length <<<"$MINE") in
    0) ;;
    1) NAME_DEFAULT=$(jq -r '.[0].name' <<<"$MINE") ;;
    *) bb_die "$GROUP holds several deployments: $(jq -r 'map(.name) | join(", ")' <<<"$MINE"). Say which one to update with --name, or give a new --name for another." ;;
  esac
fi
NAME=$(bb_value NAME "$NAME_DEFAULT" "Name prefix")
# A deployment whose ID is not its name keeps its ID.
[[ -n $(bb_optional DEPLOYMENT_ID) ]] ||
  bb_flag DEPLOYMENT_ID "$(jq -r --arg n "$NAME" 'if any(.[]; .id == $n) then "" else [.[] | select(.name == $n) | .id] | last // "" end' <<<"$HELD")"
[[ $NAME =~ ^[a-z][a-z0-9]{2,15}$ ]] || bb_die "The name prefix is 3 to 16 lowercase letters and digits, starting with a letter: $NAME"
# An update starts from the settings the deployment last ran with; a flag,
# variable or config file still changes one (DEP-02).
previous=""
PREVIOUS='{}'
if [[ $(az group exists -n "$GROUP") == true ]]; then
  previous=$(bb_optional DEPLOYMENT_ID)
  # Failing to read them must not look like a first deployment, which would
  # put every setting back to its default.
  previous=$(bb_deployment_name "$GROUP" "${previous:-$NAME}") ||
    bb_die "Could not read the deployments in $GROUP; nothing was changed."
  [[ -z $previous ]] || PREVIOUS=$(bb_az_read deployment group show -g "$GROUP" -n "$previous" --query properties.parameters) ||
    bb_die "Could not read the settings $previous last ran with; nothing was changed."
  [[ -n $PREVIOUS && $PREVIOUS != null ]] || PREVIOUS='{}'
  [[ $PREVIOUS == '{}' ]] || bb_info "Updating: the defaults are the settings of $previous."
fi
# was KEY DEFAULT: the setting the deployment last ran with, as asked for.
was() {
  # Not "//", which would take a recorded "off" for no record.
  jq -r --arg k "$1" --arg d "$2" '.[$k].value | if . == null then $d else . end
    | if type == "boolean" then (if . then "on" else "off" end) elif type == "array" then join(",") else tostring end' <<<"$PREVIOUS"
}
LOCATION=$(lower "$(bb_value LOCATION "$(was location eastus2)" "Region")")
SIZE=$(bb_value SIZE "$(was size small)" "Size (small, standard, large)")
[[ $SIZE =~ ^(small|standard|large)$ ]] || bb_die "The size is small, standard or large, not $SIZE."
HOST=$(lower "$(bb_value HOSTNAME "$(was hostname "")" "Hostname people use, such as breaking-b.example.com (a domain you own)")")
[[ $HOST =~ ^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$ ]] || bb_die "Not a hostname: $HOST"
# kept NAME PREVIOUS: an optional setting an update keeps, unless it is none.
kept() {
  local value
  value=$(bb_optional "$1")
  [[ $(lower "$value") == none ]] || printf '%s' "${value:-$2}"
}
# Grafana's own name (ADR 0087): beside the app's, so that a certificate for
# *.example.com is for both. A name such as example.com or example.co.uk has
# no room beside it: that name would be in a domain registrars sell from, and
# could be someone else's. Grafana's then goes under it. The Azure DNS zone,
# when there is one, says where the domain ends; without one, the second
# levels registrars commonly sell from do.
DNS_ZONE=$(kept DNS_ZONE "$(was dnsZoneResourceId "")")
GRAFANA_DEFAULT=${HOST%%.*}-grafana.${HOST#*.}
if [[ $HOST != *.*.* || ! ${GRAFANA_DEFAULT%%.*} =~ ^.{1,63}$ ]]; then
  GRAFANA_DEFAULT=grafana.$HOST
elif [[ -n $DNS_ZONE ]]; then
  [[ $GRAFANA_DEFAULT == *."$(lower "${DNS_ZONE##*/}")" ]] || GRAFANA_DEFAULT=grafana.$HOST
elif [[ $HOST =~ ^[^.]+\.(ac|asso|biz|co|com|edu|firm|go|gob|gouv|gov|govt|gv|id|in|info|ltd|me|mil|name|ne|net|nom|or|org|plc|pro|sch|web)\.[a-z]{2}$ || $HOST =~ ^[^.]+\.[a-z]{2}\.(com|net|org)$ ]]; then
  GRAFANA_DEFAULT=grafana.$HOST
fi
if jq -e 'has("grafanaHostname")' <<<"$PREVIOUS" >/dev/null; then
  GRAFANA_DEFAULT=$(was grafanaHostname "")
  GRAFANA_DEFAULT=${GRAFANA_DEFAULT:-none}
fi
GRAFANA_HOST=$(lower "$(bb_value GRAFANA_HOSTNAME "$GRAFANA_DEFAULT" "Grafana's own address (none leaves Grafana out)")")
[[ $GRAFANA_HOST != none ]] || GRAFANA_HOST=""
[[ -z $GRAFANA_HOST || $GRAFANA_HOST =~ ^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$ ]] || bb_die "Not a hostname: $GRAFANA_HOST"
[[ $GRAFANA_HOST != "$HOST" ]] || bb_die "Grafana needs an address of its own, not $HOST. Give another --grafana-hostname, or none to leave Grafana out."
if [[ -n $DNS_ZONE ]]; then
  zone_name=$(az resource show --ids "$DNS_ZONE" --query name -o tsv 2>/dev/null) ||
    bb_die "No DNS zone $DNS_ZONE, or you may not read it."
  zone_name=$(lower "$zone_name")
  for name in "$HOST" $GRAFANA_HOST; do
    [[ $name == *."$zone_name" || $name == "$zone_name" ]] || bb_die "$name is not in the DNS zone $zone_name."
  done
fi
CERTIFICATE_FILE=$(bb_optional CERTIFICATE_FILE)
if [[ -n $CERTIFICATE_FILE ]]; then
  certificate_ok "$CERTIFICATE_FILE"
  certificate_covers "$CERTIFICATE_FILE" "$HOST" "Give the certificate for $HOST, or another --hostname."
  [[ -z $GRAFANA_HOST ]] ||
    certificate_covers "$CERTIFICATE_FILE" "$GRAFANA_HOST" "Grafana has an address of its own: give a certificate that is for both names, a --grafana-hostname that this one is for, or --grafana-hostname none to leave Grafana out."
fi
AI=$(bb_value AI "$(was aiEnabled off)" "AI features (on, off)")
# opt NAME DEFAULT: a setting DEP-02 does not ask for.
opt() { local value; value=$(bb_optional "$1"); printf '%s' "${value:-$2}"; }
ZONES=$(opt ZONE_REDUNDANT "$(was zoneRedundant off)")
if on "$ZONES" && [[ $SIZE == small ]]; then
  bb_warn "Zone redundancy needs standard or large; small stays in one zone."
  ZONES=off
fi
NODE_GENERATION=$(lower "$(opt NODE_GENERATION "$(was nodeGeneration v6)")")
[[ $NODE_GENERATION =~ ^v[567]$ ]] || bb_die "The node generation is v5, v6 or v7, not $NODE_GENERATION."
UPDATE_WINDOW=$(lower "$(opt UPDATE_WINDOW "$(was updateWindow Sunday-07:00)")")
[[ $UPDATE_WINDOW =~ ^(mon|tues|wednes|thurs|fri|satur|sun)day-([01][0-9]|2[0-3]):[0-5][0-9]$ ]] ||
  bb_die "The update window is a day and a time in UTC, such as Sunday-07:00, not $UPDATE_WINDOW."
UPDATE_WINDOW=${UPDATE_WINDOW^}
APP_MEMORY=$(opt APP_MEMORY "$(was appMemoryGiB 3)")
[[ $APP_MEMORY =~ ^([2-9]|1[01])$ ]] || bb_die "The app's memory is 2 to 11, in GiB, not $APP_MEMORY."
# Optional security features, off by default for their cost (SEC-15).
DEFENDER=$(opt DEFENDER "$(was defender off)")
AUDIT_LOGS=$(opt AUDIT_LOGS "$(was auditLogs off)")
RELEASE=$(bb_value RELEASE "$STAMPED_RELEASE" "Release to install, such as v1.2.0")
[[ $RELEASE =~ ^v[0-9]+\.[0-9]+\.[0-9]+([-+][0-9A-Za-z.-]+)?$ ]] || bb_die "Not a release tag: $RELEASE"
# The chart, its commit and the image digest are one release (SEC-13): a
# digest is offered only for the release it was stamped or last deployed
# with, so naming another release never keeps the first one's image.
DIGEST_DEFAULT=""
if [[ $RELEASE == "$STAMPED_RELEASE" ]]; then
  DIGEST_DEFAULT=$STAMPED_IMAGE_DIGEST
elif [[ $RELEASE == "$(was releaseTag "")" ]]; then
  DIGEST_DEFAULT=$(was imageDigest "")
fi
DIGEST=$(bb_value IMAGE_DIGEST "$DIGEST_DEFAULT" "Image digest of $RELEASE (sha256:..., from its release notes)")
[[ -n $DIGEST ]] || bb_die "Give the image digest of $RELEASE with --image-digest: it is in that release's notes. Or run that release's own deploy.sh, which has it."
[[ $DIGEST =~ ^sha256:[0-9a-f]{64}$ ]] || bb_die "Not an image digest: $DIGEST"
# Flux reads deploy/flux at the release's commit, which a moved tag cannot
# change: the stamped release's, or the one this release was last deployed
# with; any other is read at its tag.
RELEASE_COMMIT=""
# The repository that published the release (CI-04, SEC-13): Flux reads its
# deploy/flux, pulls the chart its release workflow pushed, and accepts only
# that workflow's signature, so a fork's release installs the fork's own.
REPOSITORY=$(opt REPOSITORY "${STAMPED_REPOSITORY:-$(was repository perspectivism/breaking-b)}")
[[ $REPOSITORY =~ ^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$ ]] || bb_die "The repository is OWNER/NAME, as GitHub shows it: $REPOSITORY"
# The chart by its digest, which its version tag cannot be moved from
# (SEC-13): the stamped release's, or the one this release was last deployed
# with; for any other, a checkout's among them, Flux takes the version tag.
CHART_DIGEST=""
if [[ $RELEASE == "$STAMPED_RELEASE" && $REPOSITORY == "$STAMPED_REPOSITORY" ]]; then
  CHART_DIGEST=$STAMPED_CHART_DIGEST
  RELEASE_COMMIT=$STAMPED_RELEASE_COMMIT
elif [[ $RELEASE == "$(was releaseTag "")" && $REPOSITORY == "$(was repository "")" ]]; then
  CHART_DIGEST=$(was chartDigest "")
  RELEASE_COMMIT=$(was releaseCommit "")
fi
BUDGET=$(opt BUDGET "")
[[ -z $BUDGET || $BUDGET =~ ^[1-9][0-9]*$ ]] || bb_die "The budget is a whole number of US dollars."
BUDGET_EMAIL=$(opt BUDGET_EMAIL "$(was budgetEmails "$(az account show --query user.name -o tsv)")")
CIDRS=$(kept API_SERVER_CIDRS "$(was apiServerAllowedCidrs "")")
ID=$(bb_optional DEPLOYMENT_ID)
[[ -z $ID ]] || bb_id_ok "$ID" || bb_die "A deployment ID is 3 to 40 letters, digits and hyphens, not starting or ending with a hyphen: $ID"
ATTENTION=()
# attend NOTE: something left for the operator, shown now and in the summary.
attend() { ATTENTION+=("$1"); bb_warn "$1"; }

json_list() { split "$1" | jq -R . | jq -sc .; }
BUDGET_EMAILS=$(json_list "$BUDGET_EMAIL")
jq -e 'all(test("^[^@[:space:]]+@[^@[:space:]]+$"))' <<<"$BUDGET_EMAILS" >/dev/null ||
  bb_die "The budget alert needs email addresses: $BUDGET_EMAIL"
API_CIDRS=$(json_list "$CIDRS")
jq -e 'all(test("^[0-9]{1,3}(\\.[0-9]{1,3}){3}(/[0-9]{1,2})?$"))' <<<"$API_CIDRS" >/dev/null ||
  bb_die "API server addresses are IPv4 addresses or ranges: $CIDRS"

bb_step "3. Preflight"
# What the subscription offers can be read only with a role on it: Azure
# answers someone whose roles are on the resource group alone with a refusal,
# which is never taken for "not offered" or "taken". Such checks go in
# UNCHECKED and are left to the deployment itself.
UNCHECKED=()
# Provider registrations.
missing=()
for provider in "${PROVIDERS[@]}" $(on "$AI" && echo Microsoft.CognitiveServices); do
  state=$(bb_az_read provider show -n "$provider" --query registrationState 2>/dev/null) || { UNCHECKED+=("the resource providers and what $LOCATION offers"); break; }
  [[ $state == '"Registered"' ]] || missing+=("$provider")
done
if ((${#missing[@]})); then
  bb_die "These resource providers are not registered: ${missing[*]}. Someone with Contributor or Owner on the subscription runs this once; then try again:$(printf '\n  az provider register --wait --namespace %s' "${missing[@]}")"
fi

# The region offers each service.
offers() {
  az provider show -n "$1" --query "resourceTypes[?resourceType=='$2'].locations[]" -o json |
    jq -e --arg loc "$LOCATION" 'any(.[]; (ascii_downcase | gsub(" "; "")) == $loc)' >/dev/null
}
if ((${#UNCHECKED[@]} == 0)); then
  offers Microsoft.ContainerService managedClusters || bb_die "AKS is not offered in $LOCATION. Choose another --location."
  offers Microsoft.DBforPostgreSQL flexibleServers ||
    bb_die "Azure Database for PostgreSQL flexible server is not offered in $LOCATION. Choose another --location."
fi

# Whether this is an update: anything in the group tagged with the
# deployment's ID, not only its cluster, so a deployment that stopped
# partway is retried rather than refused for its own names (DEP-04, INF-02).
# A resource with one of the names this deployment uses that carries no such
# tag belongs to something else, and nothing is changed (INF-02).
OWN_ID=${ID:-$NAME}
REDEPLOY=0
if [[ $(az group exists -n "$GROUP") == true ]]; then
  IN_GROUP=$(az resource list -g "$GROUP" -o json)
  if jq -e --arg id "$OWN_ID" 'any(.[]; .tags["breaking-b-deployment"] == $id)' <<<"$IN_GROUP" >/dev/null; then
    REDEPLOY=1
    bb_info "Updating the existing deployment $OWN_ID in $GROUP."
  fi
  KV_NAME=kv-$NAME
  CLASHES=$(jq -r --arg id "$OWN_ID" --arg n "$NAME" --arg kv "${KV_NAME:0:24}" '
    .[] | select(.name as $r | [("aks-" + $n), ("vnet-" + $n), ("psql-" + $n), $kv, ("ai-" + $n), ($n + ".private.postgres.database.azure.com")]
      | index($r) or ($r | startswith("id-" + $n + "-")))
    | select(.tags["breaking-b-deployment"] != $id) | .id' <<<"$IN_GROUP")
  [[ -z $CLASHES ]] ||
    bb_die "These resources in $GROUP have names this deployment uses but do not belong to deployment $OWN_ID; nothing was changed. Choose another --name or resource group:
$CLASHES"
  # A budget takes no tags: its notifications name its deployment (INF-02).
  BUDGETS=$(bb_budgets "/subscriptions/$SUBSCRIPTION/resourceGroups/$GROUP" "$OWN_ID") ||
    bb_die "Could not read the budgets in $GROUP, so a budget of this name that belongs to something else could be overwritten. Nothing was changed."
  ! jq -e --arg name "/budget-$NAME" 'any(.[]; (.id | endswith($name)) and (.ours | not))' <<<"$BUDGETS" >/dev/null ||
    bb_die "The budget budget-$NAME in $GROUP does not belong to deployment $OWN_ID; nothing was changed. Choose another --name or resource group."
fi

# Node size, zones and vCPU quota, from the size preset in the template.
WORK=$(mktemp -d)
bb_at_exit "$WORK"
if [[ $TEMPLATE == *.bicep ]]; then
  AZURE_BICEP_CHECK_VERSION=false az bicep build --file "$TEMPLATE" --outfile "$WORK/main.json" ||
    bb_die "The template $TEMPLATE does not build."
  TEMPLATE=$WORK/main.json
fi
PRESET=$(bb_preset "$TEMPLATE" "$SIZE") || bb_die "The template's $SIZE preset is missing or is not literal values; use a release's own deploy.sh."
# node_size KEY GENERATION: a pool's machine size in that generation, as main.bicep names it.
node_size() { jq -r --arg key "$1" --arg generation "$2" '.[$key] | sub("_v6$"; "_" + $generation)' <<<"$PRESET"; }
VM_SIZE=$(node_size vmSize "$NODE_GENERATION")
SYSTEM_VM_SIZE=$(node_size systemVmSize "$NODE_GENERATION")
SKUS='[]'
# read_sizes SIZE...: what Azure says of each size, into SKUS.
read_sizes() {
  local size found
  while IFS= read -r size; do
    # --all: without it, a size this subscription may not use looks like one that is not offered.
    found=$(bb_az_read vm list-skus -l "$LOCATION" --size "$size" --resource-type virtualMachines --all 2>/dev/null) || return 1
    SKUS=$(jq -c --argjson found "${found:-[]}" --arg size "$size" '. + ($found | map(select(.name == $size)))' <<<"$SKUS")
  done < <(printf '%s\n' "$@" | sort -u)
}
# size_problem SIZE: why it cannot be used. It must be offered, unrestricted
# and, with zones, in three.
size_problem() {
  local sku
  sku=$(jq -c --arg size "$1" 'map(select(.name == $size)) | first // empty' <<<"$SKUS")
  if [[ -z $sku ]]; then
    echo "$1 is not offered in $LOCATION."
  elif jq -e 'any(.restrictions[]?; .type == "Location")' <<<"$sku" >/dev/null; then
    echo "$1 is restricted for this subscription in $LOCATION. Azure support can lift that."
  elif on "$ZONES" && jq -e '([.locationInfo[]?.zones[]?] | unique) - [.restrictions[]? | select(.type == "Zone") | .restrictionInfo.zones[]?] | length < 3' <<<"$sku" >/dev/null; then
    echo "$1 has fewer than three zones for this subscription in $LOCATION. --zone-redundant off needs only one."
  fi
}
SIZES_READ=1 SIZE_PROBLEM=""
if read_sizes "$SYSTEM_VM_SIZE" "$VM_SIZE"; then
  SIZE_PROBLEM=$(size_problem "$SYSTEM_VM_SIZE")
  [[ -n $SIZE_PROBLEM ]] || SIZE_PROBLEM=$(size_problem "$VM_SIZE")
else
  UNCHECKED+=("the node sizes and your vCPU quota in $LOCATION")
  SIZES_READ=0
fi
vcpus() { jq -r --arg size "$1" 'map(select(.name == $size)) | first // {} | [.capabilities[]? | select(.name == "vCPUs") | .value] | first // 0' <<<"$SKUS"; }
family() { jq -r --arg size "$1" 'map(select(.name == $size)) | first | .family' <<<"$SKUS"; }
# What Azure and the other pods leave of a node's memory: AKS keeps up to a
# quarter of it for itself
# (https://learn.microsoft.com/azure/aks/node-resource-reservations,
# retrieved 2026-12-31). The rest of the margin is this script's own.
NODE_MEMORY=$(jq -r --arg size "$VM_SIZE" 'map(select(.name == $size)) | first // {} | [.capabilities[]? | select(.name == "MemoryGB") | .value | tonumber | floor] | first // 0' <<<"$SKUS")
MOST_MEMORY=$((NODE_MEMORY * 7 / 10))
# Where Azure would not say, what the documented sizes leave.
((NODE_MEMORY)) || MOST_MEMORY=$([[ $SIZE == small ]] && echo 5 || echo 11)
((APP_MEMORY <= MOST_MEMORY)) ||
  bb_die "A pod can have $MOST_MEMORY GiB of memory on the $SIZE size's nodes: Azure and the other pods need the rest. Give an --app-memory of $MOST_MEMORY or less$([[ $SIZE == small ]] && echo ", or deploy with --size standard")."
USAGE='[]'
if ((SIZES_READ)); then
  USAGE=$(bb_az_read vm list-usage -l "$LOCATION" 2>/dev/null) || { UNCHECKED+=("your vCPU quota in $LOCATION"); USAGE='[]'; }
fi
# An update already holds its nodes, which the usage counts: they are free
# for it (DEP-04). Azure changes a node pool's machine size by a command of its
# own and never in a deployment that changes anything else, so an update stops
# before deploying when either pool has another.
POOLS='[]'
if ((REDEPLOY)); then
  # A cluster that cannot be read is not one that is not there: its nodes
  # would go back to their first number.
  CLUSTER=$(bb_az_read aks show -g "$GROUP" -n "aks-$NAME" --query '{power: powerState.code, pools: agentPoolProfiles[].{name: name, vmSize: vmSize, count: count, zones: availabilityZones}}') ||
    bb_die "Could not read the cluster aks-$NAME; nothing was changed. See the message above."
  CLUSTER=${CLUSTER:-"{}"}
  POOLS=$(jq -c '.pools // []' <<<"$CLUSTER")
  [[ $(jq -r '.power // empty' <<<"$CLUSTER") != Stopped ]] ||
    bb_die "The cluster aks-$NAME is stopped, and Azure changes no stopped cluster; nothing was changed. Start it, then run this again: az aks start -g $GROUP -n aks-$NAME"
  held=$(jq -r --arg name system '[.[] | select(.name == $name) | .vmSize] | first // empty' <<<"$POOLS")
  for generation in v5 v6 v7; do
    [[ $generation == "$NODE_GENERATION" || $held != "$(node_size systemVmSize "$generation")" ]] ||
      bb_die "The cluster runs on $generation machines, and deploy.sh does not change them; nothing was changed. Use --node-generation $generation, or change the machines first (docs/deployment/upgrade.md > Changing the machines)."
  done
  [[ -z $held || $held == "$SYSTEM_VM_SIZE" ]] ||
    bb_die "The cluster's system node pool runs $held; this release needs $SYSTEM_VM_SIZE (AKS system pools need at least 4 vCPUs). Nothing was changed. Change the machines first, then run this again: az aks nodepool update -g $GROUP --cluster-name aks-$NAME --name system --node-vm-size $SYSTEM_VM_SIZE (docs/deployment/upgrade.md > Changing the machines)."
  held=$(jq -r '[.[] | select(.name == "user") | .vmSize] | first // empty' <<<"$POOLS")
  [[ -z $held || $held == "$VM_SIZE" ]] ||
    bb_die "The app's nodes are $held, and the $SIZE size needs $VM_SIZE. Nothing was changed. Use --size $(jq -r --arg held "$held" '.variables.presets | to_entries | map(select(.value.vmSize == $held) | .key) | if . == [] then "the deployment was made with" else join(" or ") end' "$TEMPLATE"), or change the machines first, then run this again: az aks nodepool update -g $GROUP --cluster-name aks-$NAME --name user --node-vm-size $VM_SIZE (docs/deployment/upgrade.md > Changing the machines)."
  # After the sizes: small has no zones, so there the size is what to say.
  ! on "$ZONES" || jq -e 'all((.zones // []) != [])' <<<"$POOLS" >/dev/null ||
    bb_die "The cluster's nodes are not spread over zones, and Azure cannot change that in a node pool that exists; nothing was changed. Use --zone-redundant off, or deploy a second one with a new --name and hostname."
  # From what it was made with: Azure's own answer can name zones it chose itself.
  on "$ZONES" || [[ $(was zoneRedundant off) != on || $POOLS == '[]' ]] ||
    bb_die "The cluster's nodes are spread over zones, and Azure cannot change that in a node pool that exists; nothing was changed. Leave --zone-redundant on, or deploy a second one with a new --name and hostname."
fi
# quota_of NAME SYSTEM_SIZE USER_SIZE: what the pools need of a quota, a
# machine family's or the region's total (cores), and what it has:
# START to start, MAX at most, SPARE for the node an automatic upgrade adds
# while it replaces the others, FREE for this deployment, TAKEN by others.
# Fails where Azure's list has no such quota: its name there can differ from the
# one in the machine sizes, so a missing one is not known to be zero.
quota_of() {
  local held=0 pool usage used
  START=0 MAX=0 SPARE=0
  if [[ $1 == cores || $1 == "$(family "$2")" ]]; then
    SPARE=$(vcpus "$2")
    START=$((SYSTEM_MIN_NODES * SPARE)) MAX=$((SYSTEM_MAX_NODES * SPARE))
  fi
  if [[ $1 == cores || $1 == "$(family "$3")" ]]; then
    used=$(vcpus "$3")
    START=$((START + $(jq -r .userMin <<<"$PRESET") * used)) MAX=$((MAX + $(jq -r .userMax <<<"$PRESET") * used))
    ((SPARE >= used)) || SPARE=$used
  fi
  for pool in $(jq -r '.[] | "\(.vmSize)=\(.count)"' <<<"$POOLS"); do
    [[ $1 == cores || $1 == "$(family "${pool%=*}")" ]] && held=$((held + ${pool#*=} * $(vcpus "${pool%=*}")))
  done
  # Azure spells a family in the sizes and in the quotas apart only by case, at times.
  usage=$(jq -c --arg name "$1" 'map(select((.name.value | ascii_downcase) == ($name | ascii_downcase))) | first // empty' <<<"$USAGE")
  [[ -n $usage ]] || return 1
  used=$(jq -r '.currentValue | tonumber' <<<"$usage")
  FREE=$(($(jq -r '.limit | tonumber' <<<"$usage") - used + held))
  TAKEN=$((used - held))
  HELD=$held
  # As the portal lists it.
  QUOTA=$(jq -r '.name.localizedValue // .localName // .name.value' <<<"$usage")
}
quotas_of() { printf '%s\n' "$(family "$1")" "$(family "$2")" | sort -u; echo cores; }
# generation_fits GENERATION: whether this size can start on those machines.
generation_fits() {
  local system user name
  system=$(node_size systemVmSize "$1") user=$(node_size vmSize "$1")
  read_sizes "$system" "$user" && [[ -z $(size_problem "$system")$(size_problem "$user") ]] || return 1
  for name in $(quotas_of "$system" "$user"); do
    quota_of "$name" "$system" "$user" || return 1
    ((FREE >= START)) || return 1
  done
}
SHORT=()
if [[ $USAGE != '[]' && -z $SIZE_PROBLEM ]]; then
  for quota in $(quotas_of "$SYSTEM_VM_SIZE" "$VM_SIZE"); do
    if ! quota_of "$quota" "$SYSTEM_VM_SIZE" "$VM_SIZE"; then
      attend "Could not check your quota for the $VM_SIZE machines in $LOCATION: Azure's list of quotas has none named $quota. If it is too small, the deployment stops partway and says so; then raise it in Azure portal > Quotas > Compute."
      continue
    fi
    in_use=$((HELD > START ? HELD : START))
    if ((FREE < START)); then
      SHORT+=("- $QUOTA: $((TAKEN + MAX + SPARE)). It needs $START to start, and $FREE $( ((FREE == 1)) && echo is || echo are) free.")
    elif ((FREE < in_use + SPARE)); then
      attend "Azure's automatic node upgrades need room for one more node ($SPARE vCPUs), and only $((FREE - in_use)) of $QUOTA in $LOCATION stay free, so upgrades will fail and autoscaling cannot add nodes. In Azure portal > Quotas > Compute, raise $QUOTA to at least $((TAKEN + in_use + SPARE)), or $((TAKEN + MAX + SPARE)) to cover autoscaling too."
    elif ((FREE < MAX)); then
      attend "Autoscaling can reach $MAX vCPUs, and $FREE of $QUOTA in $LOCATION are free, so it stops below its maximum. To cover it, raise $QUOTA to $((TAKEN + MAX + SPARE)) in Azure portal > Quotas > Compute."
    fi
  done
fi
if [[ -n $SIZE_PROBLEM ]] || ((${#SHORT[@]})); then
  why=$SIZE_PROBLEM
  [[ -n $why ]] || why="Your subscription has too little vCPU quota in $LOCATION for the $SIZE size."
  why+=" Nothing was changed."
  # A node pool keeps its machines, so an update has no other to use.
  OTHER=""
  if ((!REDEPLOY)) && [[ $USAGE != '[]' ]]; then
    for generation in v7 v6 v5; do
      if [[ $generation != "$NODE_GENERATION" ]] && generation_fits "$generation"; then OTHER=$generation; break; fi
    done
  fi
  if [[ -n $OTHER ]]; then
    BB_AGAIN=(--node-generation "$OTHER")
    why+="
It can run on $OTHER machines there, which are the same sizes and cost a little more or less. To use them, run:
  $(bb_again)"
  fi
  either=""
  [[ -z $OTHER ]] || either="Or "
  if ((${#SHORT[@]})); then
    ask=${either:+Or ask}
    why+="
${ask:-Ask} for more quota, which costs nothing: Azure portal > Quotas > Compute. Filter to the region $LOCATION, select each of these, then New Quota Request > Enter a new limit:
$(printf '%s\n' "${SHORT[@]}")
These numbers also cover automatic upgrades and autoscaling."
    either="Or "
  fi
  if ((!REDEPLOY)); then
    choose=${either:+Or choose}
    why+="
${choose:-Choose} another --location$([[ $SIZE == small ]] || echo ", or a smaller --size")."
  fi
  bb_die "$why"
fi

# The database server an update already has. Its disk grows by itself and
# Azure cannot make one smaller, so the deployment never asks for less.
SERVER_NOW=
if ((REDEPLOY)); then
  SERVER_NOW=$(bb_az_read resource show --api-version 2025-08-01 --query '{gib: properties.storage.storageSizeGB, ha: properties.highAvailability.mode}' --ids \
    "/subscriptions/$SUBSCRIPTION/resourceGroups/$GROUP/providers/Microsoft.DBforPostgreSQL/flexibleServers/psql-$NAME") ||
    bb_die "Could not read the database server psql-$NAME; nothing was changed."
fi
[[ -n $SERVER_NOW ]] || SERVER_NOW='{}'
DB_GIB_NOW=$(jq -r '.gib // 0' <<<"$SERVER_NOW")
DB_DISK="$(jq -r .dbGiB <<<"$PRESET") GiB"
((DB_GIB_NOW <= $(jq -r .dbGiB <<<"$PRESET"))) || DB_DISK="$DB_GIB_NOW GiB (its disk now; Azure cannot make it smaller)"

# PostgreSQL 18 and the preset's compute in the region. Azure keeps some
# subscriptions from making servers in some regions, and says so in the
# region's features (https://learn.microsoft.com/azure/postgresql/troubleshoot/how-to-resolve-capacity-errors,
# retrieved 2026-12-29).
DB_SKU=$(jq -r .dbSku <<<"$PRESET")
if PG=$(az postgres flexible-server list-skus -l "$LOCATION" -o json 2>/dev/null); then
  jq -e --arg sku "$DB_SKU" '[.. | objects | .name? // empty] | index($sku)' <<<"$PG" >/dev/null ||
    bb_die "PostgreSQL compute $DB_SKU is not offered in $LOCATION. Choose another --location."
  jq -e '[.. | objects | select(has("supportedServerVersions")) | .supportedServerVersions[]? | .name? // .] | index("18")' <<<"$PG" >/dev/null ||
    bb_die "PostgreSQL 18 is not offered in $LOCATION. Choose another --location."
  feature() { jq -r --arg name "$1" '[.[] | .supportedFeatures[]? | select(.name == $name) | .status] | first // empty' <<<"$PG"; }
  ELSEWHERE="Choose another --location"
  ((!REDEPLOY)) || ELSEWHERE="Remove what the earlier run created (teardown.sh) and deploy with another --location"
  [[ $SERVER_NOW != '{}' || $(feature OfferRestricted) != Enabled ]] ||
    bb_die "Azure does not let this subscription create PostgreSQL servers in $LOCATION. $ELSEWHERE, or ask Azure support for access to PostgreSQL in the region."
  if on "$ZONES" && [[ $(jq -r .ha <<<"$SERVER_NOW") != ZoneRedundant && $(feature ZoneRedundantHa) == Disabled ]]; then
    bb_die "Azure does not offer a zone-redundant database in $LOCATION now. Choose another --location, or --zone-redundant off."
  fi
else
  bb_warn "Could not list PostgreSQL offerings in $LOCATION; the deployment checks them."
fi

# Names that must be unique across Azure, and soft-deleted ones (INF-03).
# name_state NAME: free, taken, or unread when Azure would not say.
name_state() {
  local kv=kv-$1 pg=psql-$1 ai=ai-$1 api=https://management.azure.com/subscriptions/$SUBSCRIPTION/providers answer answers=()
  kv=${kv:0:24}
  # ask ARGS...: whether one name is free, true or false; deleted ARGS...: the
  # same from a list of the soft-deleted ones that have it.
  ask() { answers+=("$(bb_az_read rest --method post "$@" 2>/dev/null || echo unread)"); }
  deleted() { answers+=("$(bb_az_read "$@" 2>/dev/null | jq -r 'length == 0' || echo unread)"); }
  ask --url "$api/Microsoft.KeyVault/checkNameAvailability?api-version=2025-05-01" \
    --body "{\"name\":\"$kv\",\"type\":\"Microsoft.KeyVault/vaults\"}" --query nameAvailable
  deleted keyvault list-deleted --resource-type vault --query "[?name=='$kv'].name"
  ask --url "$api/Microsoft.DBforPostgreSQL/checkNameAvailability?api-version=2025-08-01" \
    --body "{\"name\":\"$pg\",\"type\":\"Microsoft.DBforPostgreSQL/flexibleServers\"}" --query nameAvailable
  if on "$AI"; then
    ask --url "$api/Microsoft.CognitiveServices/checkDomainAvailability?api-version=2025-12-01" \
      --body "{\"subdomainName\":\"$ai\",\"type\":\"Microsoft.CognitiveServices/accounts\"}" --query isSubdomainAvailable
    deleted cognitiveservices account list-deleted --query "[?name=='$ai'].name"
  fi
  for answer in "${answers[@]}"; do [[ $answer != false ]] || { echo taken; return; }; done
  for answer in "${answers[@]}"; do [[ $answer == true ]] || { echo unread; return; }; done
  echo free
}
if ((!REDEPLOY)); then
  tries=0
  while state=$(name_state "$NAME"); [[ $state != free ]]; do
    if [[ $state == unread ]]; then
      # Azure's name checks are actions, which Reader does not include.
      bb_warn "Could not check whether the names built from $NAME are free. The check takes Contributor on the subscription, or another role there that allows it. The deployment goes on, and stops partway if one is taken; then give another --name."
      break
    fi
    [[ $NAME == "$NAME_DEFAULT" ]] ||
      bb_die "A name built from $NAME is taken, or held by a soft-deleted Key Vault or Foundry resource. Choose another --name, or purge the deleted one (teardown.sh --purge)."
    ((++tries < 5)) || bb_die "Could not find a free name; pass --name."
    NAME=$(random_name)
    NAME_DEFAULT=$NAME
  done
fi
ID=${ID:-$NAME}
((${#UNCHECKED[@]} == 0)) ||
  bb_warn "Could not check $(printf '%s\n' "${UNCHECKED[@]}" | paste -sd ';' - | sed 's/;/; /g'). Checking takes the Reader role on the subscription. The deployment goes on and stops partway if Azure refuses one of them."

# Permission to create resources and assign roles.
GROUP_SCOPE=/subscriptions/$SUBSCRIPTION/resourceGroups/$GROUP
if [[ $(az group exists -n "$GROUP") == true ]]; then
  PERMISSION_SCOPE=$GROUP_SCOPE
else
  PERMISSION_SCOPE=/subscriptions/$SUBSCRIPTION
  bb_may "$PERMISSION_SCOPE" Microsoft.Resources/subscriptions/resourceGroups/write ||
    bb_die "You may not create resource groups in this subscription. Ask an Owner or Contributor to create $GROUP, then try again."
fi
for action in Microsoft.Resources/deployments/write Microsoft.ContainerService/managedClusters/write \
  Microsoft.Authorization/roleAssignments/write; do
  bb_may "$PERMISSION_SCOPE" "$action" ||
    bb_die "You may not $action in $GROUP. Deploying needs Owner, or Contributor with Role Based Access Control Administrator, on the resource group, and Reader on the subscription."
done
if [[ -n $DNS_ZONE ]]; then
  bb_may "$DNS_ZONE" Microsoft.Network/dnsZones/A/write ||
    bb_die "You may not write records in the DNS zone ${DNS_ZONE##*/}. Ask for DNS Zone Contributor on it, or use --dns-zone none and add the records yourself."
fi

# The budget alert. The nodes, most of the cost, are in a resource group that
# Azure makes for the cluster, which a budget on this one does not count; one
# on the subscription, filtered to both groups, does, for whoever may create it.
SUB_SCOPE=/subscriptions/$SUBSCRIPTION
BUDGET_COVERS_NODES=false
# budget_default COVERS_NODES: what the alert counts, at the amount that keeps
# a month as planned below the 80 percent the first mail is sent at, rounded up.
budget_default() {
  local estimate
  if [[ $1 == true ]]; then estimate=$(cost "$SIZE"); else estimate=$(group_cost "$SIZE"); fi
  echo $(((estimate * 100 / 80 + 99) / 100 * 100))
}
# budget_amount: --budget's, else the one the deployment has, unless that was
# only the default for another size or for what the alert counted then.
budget_amount() {
  local had counted=true
  had=$(was budgetAmount "")
  [[ $(was budgetCoversNodes on) == on ]] || counted=false
  if [[ -n $BUDGET ]]; then
    echo "$BUDGET"
  elif [[ -n $had && $SIZE == "$(was size "")" && $had != "$(budget_default "$counted")" ]]; then
    echo "$had"
  else
    budget_default "$BUDGET_COVERS_NODES"
  fi
}
if bb_may "$SUB_SCOPE" Microsoft.Consumption/budgets/write 2>/dev/null && bb_may "$SUB_SCOPE" Microsoft.Resources/deployments/write 2>/dev/null; then
  BUDGET_COVERS_NODES=true
  BUDGET=$(budget_amount)
  BUDGETS=$(bb_budgets "$SUB_SCOPE" "$ID" "$GROUP") ||
    bb_die "Could not read the subscription's budgets, so a budget of this name that belongs to something else could be overwritten. Nothing was changed."
  ! jq -e --arg name "/budget-$NAME" 'any(.[]; (.id | endswith($name)) and (.ours | not))' <<<"$BUDGETS" >/dev/null ||
    bb_die "The subscription's budget budget-$NAME does not belong to deployment $ID in $GROUP; nothing was changed. Choose another --name."
else
  BUDGET=$(budget_amount)
  attend "The budget alert counts only what is in $GROUP, not the cluster's nodes, which are most of the cost: you may not create budgets on the subscription. It is set at \$$BUDGET a month for what it counts. For an alert on all of it, someone who also has Contributor on the subscription runs deploy.sh again with the same --name and settings.$([[ $(was budgetCoversNodes off) != on ]] || echo " The budget an earlier run made on the subscription counts the nodes and stays, with that run's amount and addresses.")"
fi
# Whether any run made one on the subscription, so that teardown.sh never takes
# one it cannot see for one that is not there.
BUDGET_MADE=$BUDGET_COVERS_NODES
[[ $(was subscriptionBudgetMade off) != on && $(was budgetCoversNodes off) != on ]] || BUDGET_MADE=true
# An update keeps its budget's start date, which names the month it was made in.
BUDGET_START=$(jq -r --arg name "/budget-$NAME" 'first(.[] | select(.ours and (.id | endswith($name))) | .start) // empty' <<<"${BUDGETS:-[]}")

# Directory: app registrations, sign-in consent, people and groups.
ROLES_READ=1
DIRECTORY_ROLES=$(az rest --method get --url "https://graph.microsoft.com/v1.0/$DEPLOYER_PATH/memberOf/microsoft.graph.directoryRole?\$select=displayName" \
  --query "value[].displayName" -o json 2>/dev/null) || { ROLES_READ=0; DIRECTORY_ROLES='[]'; }
has_role() { jq -e --argjson want "$1" 'any(.[]; . as $r | $want | index($r))' <<<"$DIRECTORY_ROLES" >/dev/null; }
if ! has_role '["Application Administrator","Application Developer","Cloud Application Administrator","Global Administrator"]'; then
  [[ $(az rest --method get --url https://graph.microsoft.com/v1.0/policies/authorizationPolicy \
    --query defaultUserRolePermissions.allowedToCreateApps -o tsv 2>/dev/null) == true && $DEPLOYER_TYPE == User ]] || {
    ((ROLES_READ)) || bb_die "Could not read which directory roles you hold, so whether you may create app registrations is not known. $READ_DIRECTORY"
    bb_die "You may not create app registrations in this tenant. Ask for the Application Developer role, or ask an Application Administrator to run deploy.sh."
  }
fi
# An app registration with this deployment's unique name may be another's: the
# same ID in another subscription or resource group of the tenant. Deploying
# would change it, so it must be this deployment's own (INF-02).
RECORDED_APPS='[]'
if [[ -n $previous ]]; then
  RECORDED_APPS=$(bb_az_read deployment group show -g "$GROUP" -n "$previous" --query properties.outputs.owned.value.directoryObjects) ||
    bb_die "Could not read what $previous recorded; nothing was changed."
  [[ -n $RECORDED_APPS && $RECORDED_APPS != null ]] || RECORDED_APPS='[]'
fi
for unique in "breaking-b-$ID" "breaking-b-$ID-mcp" "breaking-b-$ID-grafana"; do
  app=$(bb_az_read rest --method get --url "https://graph.microsoft.com/v1.0/applications(uniqueName='$unique')?\$select=id,appId,displayName,tags") ||
    bb_die "Could not look up the app registration $unique in this tenant, which another deployment may own. Nothing was changed."
  [[ -z $app || $(bb_app_owner "$app" "$GROUP_SCOPE" "$ID" "$RECORDED_APPS") == ours ]] ||
    bb_die "The app registration $unique already exists in this tenant and does not belong to deployment $ID in $GROUP; nothing was changed. Choose another --name, or delete it in the Entra admin center if nothing uses it."
done
CONSENT=true
if on "$(bb_optional SKIP_CONSENT)"; then
  CONSENT=false
elif ! has_role '["AI Administrator","Application Administrator","Cloud Application Administrator","Global Administrator","Privileged Role Administrator"]'; then
  CONSENT=false
  bb_warn "You may not grant sign-in consent for the organization. Nobody can sign in until an administrator grants it; the summary says how."
fi

# Entra accepts an https application ID URI only on a domain verified in the tenant, or a subdomain of one
# (https://learn.microsoft.com/entra/identity-platform/identifier-uri-restrictions). On one, the app's identifier is
# https://<hostname>/mcp, which interactive MCP sign-in needs (ADR 0011); otherwise api://<tenant ID>/<app name>,
# and everything else works. Any member may read the verified domains (User.Read).
VERIFIED_DOMAINS=$(az rest --method get --url "https://graph.microsoft.com/v1.0/organization?\$select=verifiedDomains" \
  --query "value[0].verifiedDomains[].name" -o json 2>/dev/null || echo null)
HOSTNAME_VERIFIED=$(jq -r --arg host "$HOST" 'if type == "array" then any(.[]; ascii_downcase as $d | $host == $d or ($host | endswith("." + $d))) else "unknown" end' <<<"$VERIFIED_DOMAINS")
if [[ $HOSTNAME_VERIFIED == unknown && $HOST == "$(was hostname "")" && $(was hostnameVerified off) == on ]]; then
  # What cannot be read now is no reason to take the sign-in away from people who have it.
  bb_warn "Could not read this tenant's verified domains. $HOST was on one at the last deployment, so MCP clients keep their sign-in."
  HOSTNAME_VERIFIED=true
elif [[ $HOSTNAME_VERIFIED == unknown ]]; then
  attend "Could not read this tenant's verified domains, so whether $HOST is on one is not known: sign-in works, but MCP clients cannot sign in interactively. If the domain is verified in Entra (Entra ID > Domain names), run deploy.sh again signed in as someone who may read it."
  HOSTNAME_VERIFIED=false
elif [[ $HOSTNAME_VERIFIED != true ]]; then
  attend "$HOST is not on a domain verified in this Entra tenant: sign-in works, but MCP clients cannot sign in interactively. To allow it, verify the domain in Entra (Entra ID > Domain names) and run deploy.sh again."
  HOSTNAME_VERIFIED=false
fi

# principal ENTRY: prints {objectId, name, type} for a user principal name or
# an object ID, or for a display name that only one user or group has (IAM-05);
# prints the matches as an array when it is not exactly one, "refused" when
# Microsoft Graph refuses to look, and "failed" when the lookup fails for
# another reason: neither is "no such person".
principal() {
  local found="" groups="" quoted status=0 type=User
  if [[ $1 == *@* || $1 =~ ^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$ ]]; then
    found=$(look user show --id "$1" --query '{objectId: id, name: userPrincipalName}') || status=$?
    if ((status == 1)); then
      status=0 type=Group
      found=$(look group show --group "$1" --query '{objectId: id, name: displayName}') || status=$?
    fi
    case $status in 0) jq -c --arg type "$type" '. + {type: $type}' <<<"$found" ;; 1) echo '[]' ;; 2) echo '"refused"' ;; *) echo '"failed"' ;; esac
    return
  fi
  # OData quotes a single quote by doubling it. --display-name would match prefixes.
  quoted=${1//\'/\'\'}
  # shellcheck disable=SC2016 # backticks are JMESPath literals
  found=$(look user list --filter "displayName eq '$quoted'" --query '[].{objectId: id, name: userPrincipalName, type: `User`}') || status=$?
  # shellcheck disable=SC2016
  ((status)) || groups=$(look group list --filter "displayName eq '$quoted'" --query '[].{objectId: id, name: displayName, type: `Group`}') || status=$?
  case $status in
    0) jq -c -s 'add | if length == 1 then .[0] else . end' <<<"$found $groups" ;;
    2) echo '"refused"' ;;
    *) echo '"failed"' ;;
  esac
}
# look ARGS...: what an az ad command answers, as JSON. Fails with 1 when
# there is no such object (az exits with 3, or says so in words), with 2 when
# Microsoft Graph refuses, and with 3 and az's message for anything else.
look() {
  local errors status=0
  errors=$(mktemp)
  az ad "$@" -o json 2>"$errors" || status=$?
  if ((status)); then
    if grep -qiE 'insufficient privileges|Authorization_RequestDenied|forbidden' "$errors"; then
      status=2
    elif ((status == 3)) || grep -qiE 'does not exist|ResourceNotFound|no (group|user) matches' "$errors"; then
      status=1
    else
      status=3
      cat "$errors" >&2
    fi
  fi
  rm -f -- "$errors"
  return "$status"
}

# principals KIND LIST: sets PRINCIPALS to the entries as [{objectId, type,
# name}]. Groups are given their app roles after the deployment
# (assign_groups), so a tenant without Microsoft Entra ID P1 or P2 fails only
# those assignments, reported as IAM-05 says.
principals() {
  local entry found result='[]'
  while IFS= read -r entry; do
    found=$(principal "$entry") || bb_die "Could not look up $entry in this tenant (in the $1 list)."
    [[ $found != '"refused"' ]] ||
      bb_die "You may not look up $entry in this tenant (in the $1 list). $READ_DIRECTORY"
    [[ $found != '"failed"' ]] ||
      bb_die "Could not look up $entry in this tenant (in the $1 list); nothing was changed. See Azure's message above."
    if [[ $(jq -r type <<<"$found") == array ]]; then
      [[ $(jq length <<<"$found") -gt 0 ]] || bb_die "No user or group $entry in this tenant (in the $1 list)."
      bb_die "$entry names $(jq length <<<"$found") users or groups (in the $1 list); give a user principal name or an object ID instead:
$(jq -r '.[] | "  \(.type) \(.name) \(.objectId)"' <<<"$found")"
    else
      result=$(jq -c --argjson f "$found" '. + [$f]' <<<"$result")
    fi
  done < <(split "$2")
  PRINCIPALS=$result
}
principals Admin "$(bb_optional ADMINS)"
ADMINS=$PRINCIPALS
if on "$(bb_optional NO_DEPLOYER_ADMIN)"; then
  [[ $(jq length <<<"$ADMINS") -gt 0 ]] ||
    bb_die "--no-deployer-admin needs at least one user in BREAKINGB_ADMINS; nobody would be an Admin (IAM-04)."
elif [[ $DEPLOYER_TYPE == User ]]; then
  ADMINS=$(jq -c --arg id "$DEPLOYER" 'if any(.[]; .objectId == $id) then . else . + [{objectId: $id, type: "User", name: "you"}] end' <<<"$ADMINS")
fi
# A service principal is never made an Admin: it cannot sign in to the web
# app, and the role would only give a pipeline's identity rights it does not
# need. Someone who can sign in must be named instead (IAM-04).
[[ $DEPLOYER_TYPE == User ]] || [[ $(jq length <<<"$ADMINS") -gt 0 ]] ||
  bb_die "You are signed in as a service principal, which cannot sign in to the web app and is never made an Admin. Name the Admins with --admins (a group is easiest to keep up to date)."
principals User "$(bb_optional USERS)"
USERS=$PRINCIPALS
principals "database reader" "$(bb_optional READERS)"
READERS=$(jq -c 'map({name, objectId, objectType: (.type | ascii_downcase)})' <<<"$PRINCIPALS")
# The chart and the database take at most 20 readers, each a login name of
# at most 63 characters (values.schema.json, Logins.cs; DB-09).
[[ $(jq length <<<"$READERS") -le 20 ]] ||
  bb_die "At most 20 database readers; $(jq length <<<"$READERS") were given. Name a group instead of its members."
LONG=$(jq -r '.[] | select(.name | length > 63) | .name' <<<"$READERS")
[[ -z $LONG ]] || bb_die "A database reader's login is its sign-in or group name, at most 63 characters (PostgreSQL's limit); these are longer: $LONG"
ADMINS_PARAM=$(jq -c 'map({objectId, type})' <<<"$ADMINS")
USERS_PARAM=$(jq -c 'map({objectId, type})' <<<"$USERS")

# AI: each role's model, checked against the region's models and quota
# (AI-11, DEP-04).
AI_DEPLOYMENTS='[]'
AI_PLAN=()
LIMITS='{}'
if on "$AI"; then
  # ran ROLE FIELD: what the deployment last ran a role's model with, if anything.
  ran() { jq -r --arg r "$1" --arg f "$2" '[.aiDeployments.value[]? | select(.role == $r or $r == "")][0][$f] // empty | tostring' <<<"$PREVIOUS"; }
  sku=$(ran "" sku)
  AI_SKU=$(bb_value AI_SKU "${sku:-DataZoneStandard}" "AI deployment type")
  # The size presets' planned capacity (docs/specification/deployment.md#size-presets).
  case $SIZE in small) capacity=30 ;; standard) capacity=60 ;; large) capacity=100 ;; esac
  [[ $SIZE != "$(was size "")" || -z $(ran "" capacity) ]] || capacity=$(ran "" capacity)
  AI_CAPACITY=$(bb_value AI_CAPACITY "$capacity" "Capacity for each model deployment, thousands of tokens per minute")
  # An update keeps what search by meaning has.
  SEARCH_CAPACITY=$(bb_optional AI_EMBEDDINGS_CAPACITY)
  SEARCH_CAPACITY=${SEARCH_CAPACITY:-$(ran embeddings capacity)}
  [[ $AI_CAPACITY =~ ^[1-9][0-9]*$ && ${SEARCH_CAPACITY:-1} =~ ^[1-9][0-9]*$ ]] || bb_die "The AI capacity is a whole number of thousands of tokens per minute."
  # Without these no model can be chosen, so they are not left to the deployment.
  { MODELS_JSON=$(bb_az_read cognitiveservices model list -l "$LOCATION") && AI_USAGE=$(bb_az_read cognitiveservices usage list -l "$LOCATION") && [[ -n $MODELS_JSON && -n $AI_USAGE ]]; } ||
    bb_die "Could not read the AI models and quota your subscription has in $LOCATION. That takes the Reader role on the subscription. Nothing was created."
  # Roles that share a model share its quota: thousands planned per model, as
  # JSON.
  planned='{}'
  # model_free ROLE FOUND: what the quota has left for it (bb_model_settle).
  # An update's deployments of the model already hold their capacity (DEP-04).
  # shellcheck disable=SC2329
  model_free() {
    local free
    free=$(bb_model_free "$2" "$AI_USAGE" "$AI_SKU")
    [[ -n $free ]] || return 0
    ((!REDEPLOY)) || free=$((free + $(jq -r --arg m "$(jq -r .name <<<"$2")" --arg sku "$AI_SKU" \
      '[.aiDeployments.value[]? | select(.model == $m and .sku == $sku) | .capacity] | add // 0' <<<"$PREVIOUS")))
    echo $((free - $(jq -r --arg m "$(jq -r .name <<<"$2")" '.[$m] // 0' <<<"$planned")))
  }
  # A deployment stays in its region.
  BB_AI_MODELS=$MODELS_JSON BB_AI_SKU=$AI_SKU BB_AI_REGION=$LOCATION BB_AI_FIXED=$REDEPLOY BB_AI_PREFIX=ai-
  while IFS= read -r role; do
    key=$(tr '[:lower:]' '[:upper:]' <<<"$role")
    wanted=$(bb_model_default "$role" model)
    [[ -z $(ran "$role" model) ]] || wanted=$(ran "$role" model)@$(ran "$role" version)
    wanted=$(bb_value "AI_MODEL_$key" "$wanted" "Model $(bb_role_use "$role")")
    capacity=$AI_CAPACITY
    [[ $role != embeddings ]] || capacity=${SEARCH_CAPACITY:-10}
    bb_model_settle "$role" "$wanted" "$capacity"
    wanted=$BB_MODEL
    model=${wanted%@*}
    version=""
    [[ $wanted == *@* ]] && version=${wanted#*@}
    found=$(bb_model_find "$MODELS_JSON" "$model" "$version")
    [[ $role != embeddings || -n $SEARCH_CAPACITY ]] || capacity=$(bb_capacity "$role" "$(model_free "$role" "$found")" 1)
    planned=$(jq -c --arg m "$model" --argjson c "$capacity" '.[$m] = (.[$m] // 0) + $c' <<<"$planned")
    AI_DEPLOYMENTS=$(jq -c --arg role "$role" --argjson f "$found" --arg sku "$AI_SKU" --argjson capacity "$capacity" \
      '. + [{role: $role, deployment: ($role + "-" + $f.name), format: $f.format, model: $f.name, version: $f.version, sku: $sku, capacity: $capacity}]' \
      <<<"$AI_DEPLOYMENTS")
    AI_PLAN+=("$role: $model version $(jq -r .version <<<"$found") ($AI_SKU, $capacity thousand tokens per minute)")
  done < <(bb_roles)
  bb_models_settled
  LIMITS=$(bb_ai_limits)
  # SEC-02: document attack detection is off by default in Foundry, and the
  # template cannot turn it on yet (open item 37).
  attend "Turn on Prompt Shields document attack detection for the three model deployments: Foundry portal > ai-$NAME > Guardrails > Create guardrail > Document attack > User input > Block. Then assign it to each deployment."
fi

# ---------------------------------------------------------------------
# Plan, cost and confirmation (DEP-05).
# ---------------------------------------------------------------------
bb_done "Every check passed. Nothing has been created yet."
bb_step "4. Plan"
GROUP_EXISTS=$(az group exists -n "$GROUP")
CREATED_GROUP=false
if [[ $GROUP_EXISTS == false ]]; then
  CREATED_GROUP=true
elif [[ $(az group show -n "$GROUP" --query 'tags."breaking-b-created-by"' -o tsv) == "$ID" ]]; then
  CREATED_GROUP=true
fi
bb_part "Where"
bb_row "Subscription" "$SUBSCRIPTION"
bb_row "Resource group" "$GROUP" "$([[ $GROUP_EXISTS == true ]] && echo "existing; reused, and kept by teardown unless this deployment created it" || echo "new")"
bb_row "Region" "$LOCATION"
bb_row "Name prefix" "$NAME" "--name; give it again to update or retry this deployment"
bb_row "Deployment ID" "$ID"
bb_row "Address" "https://$HOST/" "$([[ -n $DNS_ZONE ]] && echo "deploy.sh writes the DNS record" || echo "you add the DNS record")"
if [[ -n $GRAFANA_HOST ]]; then
  bb_row "Grafana" "https://$GRAFANA_HOST/" "view only, with a list of people of its own; --grafana-hostname gives it another address"
else
  bb_row "Grafana" "not installed"
fi
bb_part "What"
bb_row "Release" "$RELEASE" "$DIGEST"
bb_row "Size" "$SIZE" "AKS ($(jq -r .tier <<<"$PRESET") tier)
$(jq -r .userMin <<<"$PRESET") to $(jq -r .userMax <<<"$PRESET") $VM_SIZE nodes for the app
$SYSTEM_MIN_NODES to $SYSTEM_MAX_NODES $SYSTEM_VM_SIZE nodes for the system
PostgreSQL 18 $DB_SKU, $DB_DISK$(on "$ZONES" && echo ", zone-redundant")"
bb_row "Creates" "Azure resources" "virtual network
AKS cluster with Flux
PostgreSQL server
storage account
Key Vault for the certificate
managed identities
Microsoft Entra app registrations \"Breaking B ($ID)\"$([[ -n $GRAFANA_HOST ]] && echo ", with one for Grafana")
budget alert at \$$BUDGET a month, $([[ $BUDGET_COVERS_NODES == true ]] && echo "nodes included" || echo "without the nodes"), by email to ${BUDGET_EMAIL//,/, }$(on "$AI" && printf '\nMicrosoft Foundry resource')"
bb_row "Azure upgrades" "${UPDATE_WINDOW%-*}s from ${UPDATE_WINDOW#*-} UTC" "for four hours, the database's in the first; they restart the app"
bb_part "Who"
bb_row "Admins to add" "$(jq -r 'map(.name) | join(", ")' <<<"$ADMINS")"
bb_row "Users to add" "$(jq -r 'if length == 0 then "none" else map(.name) | join(", ") end' <<<"$USERS")" "deploy.sh adds access and never removes it; earlier Admins, Users and readers keep theirs"
bb_row "Sign-in consent" "$([[ $CONSENT == true ]] && echo "granted for the organization" || echo "not granted by this run")" "$([[ $CONSENT == true ]] || echo "nobody can sign in unless it was granted before, or until an administrator grants it")"
bb_part "Security"
bb_row "Defender" "$(on "$DEFENDER" && echo on || echo off)" "for the database$(on "$DEFENDER" && echo "; billed separately, see the Costs page")"
bb_row "Audit logs" "$(on "$AUDIT_LOGS" && echo on || echo off)" "$(on "$AUDIT_LOGS" && echo "restarts the database server once")"
if on "$AI"; then
  bb_part "AI"
  for entry in "${AI_PLAN[@]}"; do bb_row "${entry%%: *}" "${entry#*: }"; done
  [[ $LIMITS == '{}' ]] || bb_row "AI limits" "$LIMITS" "first install only"
fi
bb_part "Cost"
bb_info "Estimated cost: about \$$(cost "$SIZE") a month before AI usage and autoscaling (East US 2 prices; see the Costs page)."

if ((WHAT_IF)); then
  [[ $GROUP_EXISTS == true ]] || { bb_info "The what-if preview needs the resource group; it would be created. Nothing was changed."; exit 0; }
fi
((WHAT_IF)) || bb_confirm "Deploy now?" || bb_die "Nothing was created."

# ---------------------------------------------------------------------
# Deployment.
# ---------------------------------------------------------------------
TAGS=(app=breaking-b "breaking-b-deployment=$ID")
if [[ $GROUP_EXISTS == false ]] && ((!WHAT_IF)); then
  bb_step "5. Resource group"
  BB_WAITING="Creating the resource group $GROUP" az group create -n "$GROUP" -l "$LOCATION" --tags "${TAGS[@]}" "breaking-b-created-by=$ID" -o none
  bb_done "Created the resource group $GROUP."
fi

# A new DNS zone or name (INF-02, TDN-02): the previous record is named for the
# operator to delete, since something else may use it by now. One whose name is
# still in use, no other zone having been named, is still needed.
OLD_ZONE=$(was dnsZoneResourceId "")
# Every other zone deploy.sh wrote in before, so that teardown.sh looks there too.
EARLIER_ZONES=$(jq -c --arg now "$DNS_ZONE" '[.earlierDnsZones.value[]?, (.dnsZoneResourceId.value // empty)]
  | map(select(. != "" and ascii_downcase != ($now | ascii_downcase))) | unique_by(ascii_downcase)' <<<"$PREVIOUS")
if [[ -z $OLD_ZONE ]]; then
  for name in $(was hostname "") $(was grafanaHostname ""); do
    [[ $name == "$HOST" || $name == "$GRAFANA_HOST" ]] ||
      attend "The address record for $name at your DNS provider, if you made one, pointed at this deployment before; delete it if nothing else uses it."
  done
else
  for name in $(was hostname "") $(was grafanaHostname ""); do
    if [[ $name != "$HOST" && $name != "$GRAFANA_HOST" ]] || [[ -n $DNS_ZONE && $(lower "$OLD_ZONE") != "$(lower "$DNS_ZONE")" ]]; then
      attend "The A record for $name in the DNS zone ${OLD_ZONE##*/} pointed at this deployment before; delete it if nothing else uses it."
    elif [[ -z $DNS_ZONE ]]; then
      attend "The A record for $name in the DNS zone ${OLD_ZONE##*/}, if there is one, is still needed. deploy.sh does not update it from now on; teardown.sh still removes this deployment's address from it."
    fi
  done
fi
if [[ -z $GRAFANA_HOST && -n $(was grafanaHostname "") ]]; then
  attend "Grafana leaves the cluster. Its app registration, Breaking B ($ID) Grafana, stays with its list of people until teardown.sh removes it."
fi

# Codex signs in at /callback/<ID>, where the ID is the start of the SHA-256 of the server's address in base64url (seen in
# codex-cli 0.180.0). Entra accepts only a registered path, so this one is registered with the others (ADR 0011).
CODEX_HASH=$(printf %s "https://$HOST/mcp" | { sha256sum 2>/dev/null || shasum -a 256; } | cut -c1-18)
[[ $CODEX_HASH =~ ^[0-9a-f]{18}$ ]] || bb_die "Could not work out the address Codex signs in at: sha256sum and shasum gave nothing."
CODEX_BYTES=
for ((i = 0; i < ${#CODEX_HASH}; i += 2)); do CODEX_BYTES+="\\x${CODEX_HASH:i:2}"; done
CODEX_CALLBACK="http://127.0.0.1/callback/$(printf %b "$CODEX_BYTES" | base64 | tr '+/' '-_')"

ATTENTION_JSON=$(if ((${#ATTENTION[@]})); then printf '%s\n' "${ATTENTION[@]}" | jq -R . | jq -sc .; else echo '[]'; fi)
jq -n \
  --arg id "$ID" --arg name "$NAME" --arg location "$LOCATION" --arg size "$SIZE" --arg host "$HOST" --arg grafana "$GRAFANA_HOST" --argjson verified "$HOSTNAME_VERIFIED" \
  --arg codex "$CODEX_CALLBACK" \
  --arg zone "$DNS_ZONE" --argjson earlier "$EARLIER_ZONES" --argjson created "$CREATED_GROUP" --arg deployer "$DEPLOYER" --arg type "$DEPLOYER_TYPE" \
  --argjson admins "$ADMINS_PARAM" --argjson users "$USERS_PARAM" --argjson readers "$READERS" \
  --argjson consent "$CONSENT" --argjson cidrs "$API_CIDRS" --argjson zones "$(on "$ZONES" && echo true || echo false)" \
  --arg generation "$NODE_GENERATION" --arg window "$UPDATE_WINDOW" --argjson memory "$APP_MEMORY" --argjson disk "$DB_GIB_NOW" \
  --argjson defender "$(on "$DEFENDER" && echo true || echo false)" --argjson audit "$(on "$AUDIT_LOGS" && echo true || echo false)" \
  --argjson ai "$(on "$AI" && echo true || echo false)" --argjson deployments "$AI_DEPLOYMENTS" \
  --arg limits "$([[ $LIMITS == '{}' ]] || echo "$LIMITS")" --argjson budget "$BUDGET" --argjson emails "$BUDGET_EMAILS" \
  --arg release "$RELEASE" --arg commit "$RELEASE_COMMIT" --arg digest "$DIGEST" --arg chart "$CHART_DIGEST" --arg repository "$REPOSITORY" --argjson attention "$ATTENTION_JSON" \
  --argjson pools "$POOLS" --argjson nodes "$BUDGET_COVERS_NODES" --argjson made "$BUDGET_MADE" --arg start "$BUDGET_START" '
  def nodes($pool): [$pools[] | select(.name == $pool) | .count] | first // 0;
  {"$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#", contentVersion: "1.0.0.0",
   parameters: ({deploymentId: $id, name: $name, location: $location, size: $size, hostname: $host, grafanaHostname: $grafana, hostnameVerified: $verified, mcpClientCallbacks: [$codex],
     dnsZoneResourceId: $zone, earlierDnsZones: $earlier, systemNodeCount: nodes("system"), userNodeCount: nodes("user"), createdResourceGroup: $created, deployerObjectId: $deployer, deployerType: $type,
     admins: $admins, users: $users, readers: $readers, grantConsent: $consent, apiServerAllowedCidrs: $cidrs,
     nodeGeneration: $generation, zoneRedundant: $zones, updateWindow: $window, appMemoryGiB: $memory, databaseStorageGiB: $disk, defender: $defender, auditLogs: $audit, aiEnabled: $ai, aiDeployments: $deployments, aiLimits: $limits, budgetAmount: $budget,
     budgetEmails: $emails, budgetCoversNodes: $nodes, subscriptionBudgetMade: $made, releaseTag: $release, releaseCommit: $commit, imageDigest: $digest, chartDigest: $chart, repository: $repository, attention: $attention}
     + (if $start == "" then {} else {budgetStartDate: $start} end)
     | map_values({value: .}))}' >"$WORK/parameters.json"

if [[ -n $PARAMS_ONLY ]]; then
  cp "$WORK/parameters.json" "$PARAMS_ONLY"
  bb_info "Wrote the parameters to $PARAMS_ONLY."
  exit 0
fi

if ((WHAT_IF)); then
  bb_step "5. What-if preview"
  az deployment group what-if -g "$GROUP" -n "breaking-b-$ID" --template-file "$TEMPLATE" --parameters "@$WORK/parameters.json"
  exit 0
fi

bb_step "6. Deployment (about 20 minutes)"
# If the terminal closes from here on, Azure carries on; the steps after the
# deployment can be run on their own once it has finished.
FINISH="deploy.sh --after-deployment --subscription $SUBSCRIPTION --resource-group $GROUP --deployment-id $ID"
# The certificate's path in full and quoted, so the command works pasted
# anywhere, spaces and all.
[[ -z $CERTIFICATE_FILE ]] || FINISH="$FINISH --certificate-file $(printf %q "$(cd "$(dirname "$CERTIFICATE_FILE")" && pwd)/$(basename "$CERTIFICATE_FILE")")"
bb_info "Deployment ID $ID in resource group $GROUP. If this terminal closes before the summary, the deployment carries on in Azure. When the Deployments page of $GROUP in the Azure portal shows breaking-b-$ID as Succeeded, finish with:
  $FINISH"
bb_cloud_shell_note "Then finish with the command above, from a terminal of your own if you can."
BB_WAITING="Creating the Azure resources" az deployment group create -g "$GROUP" -n "breaking-b-$ID" --template-file "$TEMPLATE" \
  --parameters "@$WORK/parameters.json" -o none ||
  bb_die "The deployment failed; see the message above. To retry, run deploy.sh again with --name $NAME and the same other settings, or teardown.sh --resource-group $GROUP --deployment-id $ID to remove what was created."
bb_done "The Azure resources are ready."

after_deployment
