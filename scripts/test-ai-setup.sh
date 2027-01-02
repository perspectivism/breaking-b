#!/usr/bin/env bash
# =====================================================================
# Tests for scripts/ai-setup.sh with a fake Azure CLI and a fake Docker
# on PATH (Spec 2 AI-10, B10: validated with fakes, no Azure calls).
# Every identifier, name and answer here is SYNTHETIC.
#
# Usage: scripts/test-ai-setup.sh
# Exit 1 when a test fails.
# =====================================================================
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
SCRIPT=$ROOT/scripts/ai-setup.sh
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
FAILED=0

readonly PROVISIONER=00000000-0000-0000-0000-00000000000a
readonly RUNTIME=00000000-0000-0000-0000-00000000000b
readonly ACCOUNT_ID=/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-synthetic/providers/Microsoft.CognitiveServices/accounts/synthetic-ai
readonly SUB=00000000-0000-0000-0000-000000000000
readonly OTHER=00000000-0000-0000-0000-000000000099

# The fakes: each logs its arguments and answers from files in $FAKE.
mkdir -p "$WORK/bin"
cat >"$WORK/bin/az" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$FAKE/az.log"
body=$*
body=${body##* --body }
body=${body% -o none}
case "$*" in
  "account show") echo '{}' ;;
  "account show --query id -o tsv") cat "$FAKE/subscription" ;;
  "account show --query name -o tsv") echo "Synthetic subscription" ;;
  "account show --query user.type -o tsv") echo user ;;
  "account set "*) ;;
  "provider show -n Microsoft.CognitiveServices --query registrationState -o tsv") if [[ -f $FAKE/unregistered ]]; then echo NotRegistered; else echo Registered; fi ;;
  "ad signed-in-user show --query id -o tsv") cat "$FAKE/provisioner" ;;
  "group exists "*) cat "$FAKE/group-exists" ;;
  "group show "*) cat "$FAKE/group.json" ;;
  "cognitiveservices account show "*) [[ ! -f $FAKE/reads-fail ]] || { echo "ERROR: (InternalServerError) Synthetic" >&2; exit 1; }
    [[ -f $FAKE/account ]] || exit 3; cat "$FAKE/account" ;;
  "cognitiveservices account list -o json") if [[ -f $FAKE/account ]]; then jq -s . "$FAKE/account"; else echo '[]'; fi ;;
  "cognitiveservices account deployment list "*) [[ -s $FAKE/deployments ]] || { echo '[]'; exit; }
    jq -Rn '[inputs | split(" ") | {name: .[0], sku: {name: "DataZoneStandard", capacity: ((.[2] // "0") | tonumber)}}]' "$FAKE/deployments" ;;
  "cognitiveservices account deployment show "*)
    args="$*"; name=${args##*--deployment-name }; name=${name%% *}
    [[ ! -f $FAKE/reads-fail ]] || { echo "ERROR: (InternalServerError) Synthetic" >&2; exit 1; }
    grep -q "^$name " "$FAKE/deployments" 2>/dev/null || exit 3
    if [[ $* == *"--query properties.model.name -o tsv" ]]; then sed -n "s/^$name \([^ ]*\).*/\1/p" "$FAKE/deployments"
    else
      # A deployment is not ready at the first look.
      state=Succeeded
      [[ ! -f $FAKE/new-$name ]] || { state=Creating; rm "$FAKE/new-$name"; }
      [[ ! -f $FAKE/deploy-fails ]] || state=Failed
      jq -n --arg n "$name" --arg s "$state" --arg g "$(cat "$FAKE/guardrail-of-$name" 2>/dev/null)" --arg at "$(cat "$FAKE/created-at")" \
        '{name: $n, properties: ({provisioningState: $s} + (if $g == "" then {} else {raiPolicyName: $g} end))} + (if $at == "" then {} else {systemData: {createdAt: $at}} end)'
    fi ;;
  "rest --method put "*/raiPolicies/*) [[ ! -f $FAKE/guardrail-refused ]] || { echo "ERROR: Bad Request: Synthetic" >&2; exit 1; }
    if [[ -f $FAKE/guardrail-weakened ]]; then jq '.properties.contentFilters |= map(select(.name != "Indirect Attack"))' <<<"$body"; else printf '%s' "$body"; fi >"$FAKE/guardrail" ;;
  "rest --method get "*/raiPolicies/*) [[ ! -f $FAKE/reads-fail ]] || { echo "ERROR: Internal Server Error: Synthetic" >&2; exit 1; }
    name=${5##*/}; name=${name%%\?*}
    if [[ $name == breaking-b && -f $FAKE/guardrail ]]; then cat "$FAKE/guardrail"
    elif [[ -f $FAKE/policy-$name ]]; then cat "$FAKE/policy-$name"
    else echo 'ERROR: Not Found({"error":{"code":"NotFound","message":"Synthetic"}})' >&2; exit 1; fi ;;
  "rest --method delete "*/raiPolicies/breaking-b*) [[ ! -s $FAKE/deployments ]] || { echo "ERROR: Conflict: Synthetic: in use" >&2; exit 1; }
    rm -f "$FAKE/guardrail" ;;
  "rest --method put "*/deployments/*)
    # As Azure does, a deployment cannot name a guardrail that is not there.
    [[ -f $FAKE/guardrail ]] || { echo "ERROR: Bad Request: Synthetic: no such guardrail" >&2; exit 1; }
    name=${5##*/}; name=${name%%\?*}
    jq -r .properties.raiPolicyName <<<"$body" >"$FAKE/guardrail-of-$name"
    touch "$FAKE/new-$name"
    grep -q "^$name " "$FAKE/deployments" 2>/dev/null || echo "$name $(jq -r '"\(.properties.model.name) \(.sku.capacity)"' <<<"$body")" >>"$FAKE/deployments" ;;
  "cognitiveservices account deployment delete "*) [[ ! -f $FAKE/delete-fails ]] || exit 1
    args="$*"; name=${args##*--deployment-name }; sed -i "/^${name%% *} /d" "$FAKE/deployments" ;;
  "cognitiveservices model list "* | "cognitiveservices account list-models "*) cat "$FAKE/models.json" ;;
  "cognitiveservices usage list "*) cat "$FAKE/usage.json" ;;
  "group create "*) echo true >"$FAKE/group-exists" ;;
  "cognitiveservices account create "*) cp "$FAKE/account.json" "$FAKE/account" ;;
  "resource update "*) ;;
  "rest --method get "*) cat "$FAKE/permissions.json" ;;
  "role assignment list "*) ;;
  "role assignment create "*) echo "/subscriptions/00000000-0000-0000-0000-000000000000/providers/Microsoft.Authorization/roleAssignments/synthetic" ;;
  "cognitiveservices account delete "*) rm -f "$FAKE/account" ;;
  "role assignment delete "* | "group delete "*) ;;
  "resource list "*) if [[ -f $FAKE/account ]]; then echo 1; else echo 0; fi ;;
  *) echo "fake az: unexpected call: $*" >&2; exit 9 ;;
esac
EOF
cat >"$WORK/bin/docker" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$FAKE/docker.log"
case "$*" in
  "version "*) [[ ! -f $FAKE/docker-stopped ]] || { echo "Cannot connect to the Docker daemon: Synthetic" >&2; exit 1; } ;;
  *" ps --status running --services") cat "$FAKE/running" 2>/dev/null || true ;;
  *" port app 8080") grep -qsx app "$FAKE/running" && echo 127.0.0.1:18080 ;;
  *" up -d app"*) grep -qsx app "$FAKE/running" || echo app >>"$FAKE/running" ;;
  "volume rm "*) [[ ! -f $FAKE/volume-busy ]] ;;
  *" ai sign-in" | *" ai sign-in browser "*) [[ ! -f $FAKE/sign-in-fails ]] || { echo "Sign-in failed: Synthetic" >&2; exit 1; } ;;
  *" exec -T app dotnet BreakingB.Worker.dll ai check")
    n=$(($(cat "$FAKE/checks" 2>/dev/null || echo 0) + 1)); echo "$n" >"$FAKE/checks"
    cat "$FAKE/check-$n"; [[ $(tail -1 "$FAKE/check-$n") == "AI: available" ]] ;;
  *) ;;
esac
EOF
# The app answers while its container runs, unless it fails inside it.
cat >"$WORK/bin/curl" <<'EOF'
#!/usr/bin/env bash
[[ $* == *" http://127.0.0.1:18080/health/live" && ! -f $FAKE/app-crashes ]]
EOF
chmod +x "$WORK/bin/az" "$WORK/bin/curl" "$WORK/bin/docker"

# Waits for a deployment take no time here.
export BB_DEPLOY_WAIT=0

# A fresh fake world: no resource group, the default models available
# with quota, and a provisioning account that may assign roles.
world() {
  FAKE=$(mktemp -d "$WORK/case.XXXXXX")
  export FAKE
  echo "$PROVISIONER" >"$FAKE/provisioner"
  echo "$SUB" >"$FAKE/subscription"
  echo false >"$FAKE/group-exists"
  echo app >"$FAKE/running"
  echo 2026-01-02T03:04:05.678Z >"$FAKE/created-at"
  echo '{"tags": {"breakingb-tool": "ai-setup"}}' >"$FAKE/group.json"
  jq -n --arg id "$ACCOUNT_ID" '{id: $id, location: "synthetic-region", tags: {"breakingb-tool": "ai-setup"},
    properties: {endpoint: "https://synthetic-ai.cognitiveservices.azure.com/",
    endpoints: {"Azure OpenAI Legacy API - Latest moniker": "https://synthetic-ai.openai.azure.com/"}}}' >"$FAKE/account.json"
  jq -n '[("gpt-6-luna", "gpt-6-sol", "text-embedding-3-small") as $m
    | {model: {name: $m, version: "1", format: "OpenAI", isDefaultVersion: true, skus: [{name: "DataZoneStandard", usageName: ("OpenAI.DataZoneStandard." + $m)}]}}]' >"$FAKE/models.json"
  jq -n '[("gpt-6-luna", "gpt-6-sol", "text-embedding-3-small") as $m | {name: {value: ("OpenAI.DataZoneStandard." + $m)}, currentValue: 0, limit: 100}]' >"$FAKE/usage.json"
  echo '{"value": [{"actions": ["*"], "notActions": []}]}' >"$FAKE/permissions.json"
  printf 'explanations (explanations-gpt-6-luna): available\nembeddings (embeddings-text-embedding-3-small): available\nproposals (proposals-gpt-6-sol): available\nAI: available\n' >"$FAKE/check-1"
  CONFIG=$FAKE/ai-setup.env
  ENV=$FAKE/.env
}

run() { PATH="$WORK/bin:$PATH" "$SCRIPT" --config "$CONFIG" --env-file "$ENV" --yes --resource synthetic-ai --resource-group rg-synthetic \
  --location synthetic-region "$@" >"$FAKE/out" 2>&1; }

pass() { printf 'ok   %s\n' "$1"; }
fail() { printf 'FAIL %s\n' "$1"; sed 's/^/     /' "$FAKE/out"; FAILED=1; }
created() { grep -c " create \|^rest --method put " "$FAKE/az.log" || true; }
# deployed: each deployment the run made or changed: group, resource, name, thousands of tokens.
deployed() {
  sed -n 's|^rest --method put --url https://management.azure.com/subscriptions/[^/]*/resourceGroups/\([^/]*\)/providers/Microsoft.CognitiveServices/accounts/\([^/]*\)/deployments/\([^?]*\)?.* --body .*"capacity":\([0-9]*\).*|\1 \2 \3 \4|p' "$FAKE/az.log"
}

# --- Tests ---------------------------------------------------------

world
if run --runtime-object-id "$RUNTIME" --daily-requests 50 &&
  grep -q ' exec -T app dotnet BreakingB.Worker.dll ai limits {"dailyRequests":50}$' "$FAKE/docker.log" &&
  grep -q "^group create -n rg-synthetic -l synthetic-region --tags managed-by=breaking-b breakingb-tool=ai-setup breakingb-run=synthetic-ai$" "$FAKE/az.log" &&
  grep -q "^cognitiveservices account create -n synthetic-ai .*--kind AIServices" "$FAKE/az.log" &&
  [[ $(deployed | wc -l) == 3 ]] &&
  grep -q "^role assignment create --assignee-object-id $RUNTIME --assignee-principal-type User --role 53ca6127-db72-4b80-b1b0-d745d6d5456d --scope $ACCOUNT_ID " "$FAKE/az.log" &&
  grep -qx "BREAKINGB_FOUNDRY_ENDPOINT=https://synthetic-ai.openai.azure.com/" "$ENV" &&
  grep -qx "BREAKINGB_FOUNDRY_PROPOSALS=proposals-gpt-6-sol" "$ENV" &&
  grep -qx "BREAKINGB_FOUNDRY_REGION=synthetic-region" "$ENV" &&
  grep -qx "BREAKINGB_FOUNDRY_DEPLOYMENT_TYPE=DataZoneStandard" "$ENV" &&
  ! grep -qi "key\|token\|secret" "$ENV" &&
  [[ $(stat -c %a "$ENV") == 600 ]] &&
  grep -qx "resource update --ids $ACCOUNT_ID --set properties.disableLocalAuth=true -o none" "$FAKE/az.log" &&
  grep -q "AI: available" "$FAKE/out"; then
  pass "a new setup creates the resource without access keys, one deployment a role and one role assignment, sets the limits given, and writes no key"
else
  fail "a new setup creates the resource without access keys, one deployment a role and one role assignment, sets the limits given, and writes no key"
fi

# The resource is there already: what else uses it is not ours to know, so keys are only warned about.
world
echo true >"$FAKE/group-exists"
cp "$FAKE/account.json" "$FAKE/account"
cp "$FAKE/check-1" "$FAKE/check-2"
if run --runtime-object-id "$RUNTIME" && ! grep -q "^resource update " "$FAKE/az.log" &&
  grep -q "synthetic-ai also accepts access keys.*az resource update --ids $ACCOUNT_ID --set properties.disableLocalAuth=true" "$FAKE/out" &&
  jq '.properties.disableLocalAuth = true' "$FAKE/account" >"$FAKE/a" && mv "$FAKE/a" "$FAKE/account" &&
  run --runtime-object-id "$RUNTIME" && ! grep -q "accepts access keys" "$FAKE/out"; then
  pass "an existing resource that accepts access keys is said, with the command that turns them off, and not changed"
else
  fail "an existing resource that accepts access keys is said, with the command that turns them off, and not changed"
fi

world
if ! run --runtime-object-id "${PROVISIONER^^}" && [[ $(created) == 0 ]] && grep -q "must not be the account running this script" "$FAKE/out"; then
  pass "the provisioning account is refused as the runtime identity, before anything is created"
else
  fail "the provisioning account is refused as the runtime identity, before anything is created"
fi

world
jq '.[0].currentValue = 95' "$FAKE/usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/usage.json"
if ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] && grep -q "gpt-6-luna needs 10 thousand tokens a minute, but your subscription has only 5 thousand of its DataZoneStandard quota left in synthetic-region. You can also choose another --location or request more quota" "$FAKE/out"; then
  pass "too little quota stops the run before anything is created, saying how to fix it"
else
  fail "too little quota stops the run before anything is created, saying how to fix it"
fi

world
jq '.[0].currentValue = .[0].limit' "$FAKE/usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/usage.json"
name="no quota at all is said without the advice to lower the capacity, which cannot help"
if ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] && grep -q "your subscription has no DataZoneStandard quota left for it in synthetic-region. You can also choose another --location, choose another --sku or request more quota" "$FAKE/out"; then
  pass "$name"
else
  fail "$name"
fi

# capacity ROLE-MODEL: what the last run asked for.
capacity() { deployed | awk -v name="$1" '$3 == name { c = $4 } END { print c }'; }

world
jq 'map(.limit = 1000)' "$FAKE/usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/usage.json"
name="search by meaning gets 500 thousand tokens a minute and the other roles 100, or what --capacity says"
if run --runtime-object-id "$RUNTIME" && [[ $(capacity embeddings-text-embedding-3-small) == 500 &&
  $(capacity explanations-gpt-6-luna) == 100 && $(capacity proposals-gpt-6-sol) == 100 ]] &&
  world && run --runtime-object-id "$RUNTIME" --capacity 60 && [[ $(capacity explanations-gpt-6-luna) == 60 && $(capacity proposals-gpt-6-sol) == 60 ]]; then
  pass "$name"
else
  fail "$name"
fi

world
jq 'map(.limit = 30)' "$FAKE/usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/usage.json"
cp "$FAKE/check-1" "$FAKE/check-2"
name="without --capacity a lower quota is used as it is, in equal parts by the roles on one model, and a rerun keeps the parts"
if run --runtime-object-id "$RUNTIME" --proposals-model gpt-6-luna && [[ $(capacity explanations-gpt-6-luna) == 15 &&
  $(capacity proposals-gpt-6-luna) == 15 && $(capacity embeddings-text-embedding-3-small) == 30 ]] &&
  grep -q "15 thousand tokens per minute" "$FAKE/out" &&
  jq 'map(.currentValue = 30)' "$FAKE/usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/usage.json" &&
  run --runtime-object-id "$RUNTIME" --proposals-model gpt-6-luna &&
  [[ $(deployed | grep -c " 15$") == 4 && $(deployed | grep -c " 30$") == 2 ]] &&
  world && jq 'map(.limit = 30)' "$FAKE/usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/usage.json" &&
  ! run --runtime-object-id "$RUNTIME" --capacity 100 && [[ $(created) == 0 ]] && grep -q "needs 100 thousand .* only 30 thousand of .*No other model there .* You can lower --capacity" "$FAKE/out"; then
  pass "$name"
else
  fail "$name"
fi

world
name="--embeddings-capacity is used as given, and too much of it is refused with that option's name"
if run --runtime-object-id "$RUNTIME" --embeddings-capacity 40 && [[ $(capacity embeddings-text-embedding-3-small) == 40 ]] &&
  world && ! run --runtime-object-id "$RUNTIME" --embeddings-capacity 101 && [[ $(created) == 0 ]] &&
  grep -q "needs 101 thousand .* You can lower --embeddings-capacity" "$FAKE/out"; then
  pass "$name"
else
  fail "$name"
fi

world
name="two roles on one model share its quota, and too little for both stops the run before anything is created"
if ! run --runtime-object-id "$RUNTIME" --proposals-model gpt-6-luna --capacity 60 && [[ $(created) == 0 ]] &&
  grep -q "proposals: gpt-6-luna needs 60 thousand .* only 40 thousand of" "$FAKE/out"; then
  pass "$name"
else
  fail "$name"
fi

world
cp "$FAKE/check-1" "$FAKE/check-2"
name="a rerun reuses the quota its own deployments hold, also when they took all of it"
if run --runtime-object-id "$RUNTIME" --proposals-model gpt-6-luna --capacity 50 &&
  jq 'map(if .name.value | endswith("gpt-6-sol") then . else .currentValue = 100 end)' "$FAKE/usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/usage.json" &&
  run --runtime-object-id "$RUNTIME" --proposals-model gpt-6-luna --capacity 50 &&
  [[ $(capacity proposals-gpt-6-luna) == 50 && $(capacity embeddings-text-embedding-3-small) == 100 ]]; then
  pass "$name"
else
  fail "$name"
fi

world
touch "$FAKE/unregistered"
name="a subscription without AI services stops the run before anything is asked or created, with the command that switches them on"
if ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] && grep -q "az provider register --wait --namespace Microsoft.CognitiveServices" "$FAKE/out" && ! grep -q "usage list" "$FAKE/az.log"; then
  pass "$name"
else
  fail "$name"
fi

world
if ! run --runtime-object-id "$RUNTIME" --daily-requests 0 && [[ $(created) == 0 ]] && grep -q "dailyRequests is a whole number above 0" "$FAKE/out"; then
  pass "a limit that is not a whole number above 0 stops the run before anything is created"
else
  fail "a limit that is not a whole number above 0 stops the run before anything is created"
fi

world
if ! run --runtime-object-id "$RUNTIME" --proposals-model synthetic-model@2 && [[ $(created) == 0 ]] &&
  grep -q "proposals: synthetic-model@2 is not available in synthetic-region" "$FAKE/out"; then
  pass "an unavailable override is reported with the reason, and nothing changes"
else
  fail "an unavailable override is reported with the reason, and nothing changes"
fi

# A catalog in which the defaults have no quota and others do: some of the
# wrong kind, retired, sold by others, or too small.
catalog() {
  jq '. + [({name: "synthetic-mini", version: "2026-02-01", capabilities: {responses: "true"}}, {name: "synthetic-old", version: "2026-01-01"},
      {name: "synthetic-tiny", version: "2026-09-01"}, {name: "synthetic-realtime", version: "2026-09-02"}, {name: "text-embedding-synthetic", version: "3"},
      {name: "synthetic-voice", version: "2026-09-03", capabilities: {chatCompletion: "false"}}, {name: "synthetic-partner", version: "2026-09-04", format: "SyntheticPublisher"},
      {name: "synthetic-gone", version: "2026-09-05", lifecycleStatus: "Deprecated"}, {name: "synthetic-going", version: "2026-09-06", lifecycleStatus: "Deprecating"},
      {name: "synthetic-past", version: "2026-09-07", deprecation: {inference: "2000-01-01T00:00:00Z"}}, {name: "synthetic-global", version: "2026-09-08", sku: "GlobalStandard"})
    | {model: ({format: "OpenAI", isDefaultVersion: true} + . + {skus: [{name: (.sku // "DataZoneStandard"), usageName: ("OpenAI.DataZoneStandard." + .name)}]})}]' "$FAKE/models.json" >"$FAKE/m" && mv "$FAKE/m" "$FAKE/models.json"
  jq --slurpfile models "$FAKE/models.json" '[$models[0][].model.name | {name: {value: ("OpenAI.DataZoneStandard." + .)}, currentValue: 0,
    limit: (if startswith("gpt-6") then 0 elif . == "synthetic-tiny" then 9 elif . == "synthetic-mini" then 200 else 100 end)}]' "$FAKE/usage.json" >"$FAKE/u" && mv "$FAKE/u" "$FAKE/usage.json"
}
# ask ANSWERS [option...]: run on a terminal that gives ANSWERS, one a line.
ask() {
  local answers=$1
  shift
  BB_TTY=/dev/fd/3 PATH="$WORK/bin:$PATH" "$SCRIPT" --config "$CONFIG" --env-file "$ENV" --subscription "$SUB" --resource synthetic-ai --resource-group rg-synthetic \
    --location synthetic-region --runtime-object-id "$RUNTIME" --runtime-type User --sku DataZoneStandard "$@" 3< <(printf '%b' "$answers") >"$FAKE/out" 2>&1
}
listed() { sed -n 's/^ *[0-9]*  \([a-z0-9-]*\) .* thousand tokens a minute free$/\1/p' "$FAKE/out" | paste -sd ' ' -; }

world
catalog
name="without anyone to ask, models that cannot be deployed stop the run before anything is created, with those that can for each role and the whole command to run next"
if ! run --runtime-object-id "$RUNTIME" --explanations-model gpt-6-luna && [[ $(created) == 0 && $(listed) == "synthetic-mini synthetic-old synthetic-mini synthetic-old" ]] &&
  grep -q "explanations: gpt-6-luna cannot be used" "$FAKE/out" && grep -q "proposals: gpt-6-sol cannot be used" "$FAKE/out" &&
  grep -q "Also offered there, but your subscription does not have enough quota for them: synthetic-tiny, gpt-6-sol, gpt-6-luna\.$" "$FAKE/out" &&
  next=$(sed -n 's/^  \(.*ai-setup.sh .*\)/\1/p' "$FAKE/out") && [[ $next != *gpt-6* && $next == *" --explanations-model synthetic-mini --proposals-model synthetic-mini" ]] &&
  (PATH="$WORK/bin:$PATH" bash -c "$next") >"$FAKE/out" 2>&1 && [[ $(capacity explanations-synthetic-mini) == 100 && $(capacity proposals-synthetic-mini) == 100 ]]; then
  pass "$name"
else
  fail "$name"
fi

world
catalog
name="on a terminal, a model that cannot be deployed is asked for again from the list, by number or name, and the run goes on (AI-11)"
# Capacity, three models; 7 is not in the list; 1; a name that does not exist; one that does; yes.
if ask '\n\n\n\n7\n1\nsynthetic-none\nsynthetic-old\ny\n' && grep -q "There is no 7 in the list" "$FAKE/out" && grep -q "The check at the end of setup tries the one you choose" "$FAKE/out" &&
  grep -q "synthetic-none is not available in synthetic-region" "$FAKE/out" &&
  [[ $(capacity explanations-synthetic-mini) == 100 && $(capacity proposals-synthetic-old) == 100 && $(capacity embeddings-text-embedding-3-small) == 100 ]]; then
  pass "$name"
else
  fail "$name"
fi

world
catalog
name="Enter in place of a model stops the run before anything is created"
if ! ask '\n\n\n\n\n' && [[ $(created) == 0 ]] && grep -q "Error: Nothing was changed. You can also choose another --location" "$FAKE/out"; then
  pass "$name"
else
  fail "$name"
fi

world
catalog
name="search by meaning is offered only models that do it"
if ! run --runtime-object-id "$RUNTIME" --explanations-model synthetic-mini --proposals-model synthetic-mini --embeddings-model synthetic-none && [[ $(created) == 0 ]] &&
  [[ $(listed) == "text-embedding-synthetic text-embedding-3-small" ]]; then
  pass "$name"
else
  fail "$name"
fi

world
jq '[.[] | if .model.name == "gpt-6-sol" then .model.lifecycleStatus = "Deprecated" else . end]' "$FAKE/models.json" >"$FAKE/m" && mv "$FAKE/m" "$FAKE/models.json"
if ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] && grep -q "proposals: gpt-6-sol is retired in synthetic-region" "$FAKE/out"; then
  pass "a retired model is refused before anything is created"
else
  fail "a retired model is refused before anything is created"
fi

world
jq '[.[] | if .model.name == "gpt-6-sol" then .model.deprecation.inference = "2000-01-01T00:00:00Z" else . end]' "$FAKE/models.json" >"$FAKE/m" && mv "$FAKE/m" "$FAKE/models.json"
if ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] && grep -q "proposals: gpt-6-sol is retired in synthetic-region" "$FAKE/out"; then
  pass "a model past its retirement date is refused before anything is created"
else
  fail "a model past its retirement date is refused before anything is created"
fi

world
jq '[.[] | if .model.name == "gpt-6-sol" then .model.lifecycleStatus = "Deprecating" | .model.deprecation.inference = "2999-01-01T00:00:00Z" else . end]' "$FAKE/models.json" >"$FAKE/m" && mv "$FAKE/m" "$FAKE/models.json"
if run --runtime-object-id "$RUNTIME" && grep -q "proposals: *Deploy gpt-6-sol .*; Deprecated: only a subscription that deployed this version before can deploy it, and it retires on 2999-01-01" "$FAKE/out"; then
  pass "a deprecated model is planned with a warning that only earlier customers can deploy it"
else
  fail "a deprecated model is planned with a warning that only earlier customers can deploy it"
fi

world
jq '. + [{model: {name: "synthetic-model", version: "2", format: "SyntheticPublisher", isDefaultVersion: true,
  skus: [{name: "DataZoneStandard", usageName: "OpenAI.DataZoneStandard.gpt-6-sol"}]}}]' "$FAKE/models.json" >"$FAKE/m" && mv "$FAKE/m" "$FAKE/models.json"
if run --runtime-object-id "$RUNTIME" --proposals-model synthetic-model &&
  grep -q "explanations: *Deploy gpt-6-luna .*; Status: provisional; Billing: sold by Azure; Needs: structuredOutput,toolCalls" "$FAKE/out" &&
  grep -q "proposals: *Deploy synthetic-model .*; Status: compatible once the check in step 7 passes; Billing: see the model card" "$FAKE/out"; then
  pass "the plan shows each role's model status, billing route and needed capabilities before anything is created"
else
  fail "the plan shows each role's model status, billing route and needed capabilities before anything is created"
fi

world
echo '{"value": [{"actions": ["Microsoft.CognitiveServices/*"], "notActions": []}]}' >"$FAKE/permissions.json"
if ! run --runtime-object-id "$RUNTIME" && grep -q "may not assign roles" "$FAKE/out" &&
  grep -q "^group delete -n rg-synthetic --yes$" "$FAKE/az.log" && [[ $(created) == 1 ]] && ! grep -qs BREAKINGB_AI_CREATED "$CONFIG"; then
  pass "an account that may not assign roles is told so, and the empty group it needed to check is deleted"
else
  fail "an account that may not assign roles is told so, and the empty group it needed to check is deleted"
fi

world
echo true >"$FAKE/group-exists"
echo '{"value": [{"actions": ["*"], "notActions": ["Microsoft.Authorization/*/Write"]}, {"actions": ["Microsoft.CognitiveServices/*"], "notActions": []}]}' >"$FAKE/permissions.json"
if ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] && grep -q "may not assign roles" "$FAKE/out"; then
  pass "in an existing group, an account that may not assign roles is stopped before anything is created"
else
  fail "in an existing group, an account that may not assign roles is stopped before anything is created"
fi

world
printf 'BREAKINGB_FOUNDRY_ENDPOINT=https://synthetic-ai.openai.azure.com/\nBREAKINGB_FOUNDRY_RUNTIME_OBJECT_ID=%s\nBREAKINGB_FOUNDRY_PROPOSALS=proposals-earlier\nOTHER=kept\n' "$RUNTIME" >"$ENV"
printf 'explanations (explanations-gpt-6-luna): available\nembeddings (embeddings-text-embedding-3-small): available\nproposals (proposals-gpt-6-sol): It did not return structured output that follows the schema.\nAI: not available\n' >"$FAKE/check-1"
if ! run --runtime-object-id "$RUNTIME" && grep -qx "BREAKINGB_FOUNDRY_PROPOSALS=proposals-earlier" "$ENV" &&
  grep -qx "BREAKINGB_FOUNDRY_EXPLANATIONS=explanations-gpt-6-luna" "$ENV" && grep -qx "OTHER=kept" "$ENV" &&
  grep -q "proposals keeps its active deployment, proposals-earlier" "$FAKE/out"; then
  pass "a role whose new deployment fails the check keeps its active deployment"
else
  fail "a role whose new deployment fails the check keeps its active deployment"
fi

world
printf 'AI: not available: Sign in to Foundry again.\n' >"$FAKE/check-1"
cp "$FAKE/check-1" "$FAKE/check-1.keep"
printf 'explanations (explanations-gpt-6-luna): available\nAI: available\n' >"$FAKE/check-2"
if run --runtime-object-id "$RUNTIME" && grep -Eq " run --rm --no-deps --publish 127\.0\.0\.1:(840[0-9]):8500 app dotnet BreakingB.Worker.dll ai sign-in browser \1 8500$" "$FAKE/docker.log" &&
  grep -q "Getting the sign-in link" "$FAKE/out"; then
  pass "a signed-out instance asks the operator to sign in as the runtime identity, on a port published to this computer only, then checks again"
else
  fail "a signed-out instance asks the operator to sign in as the runtime identity, on a port published to this computer only, then checks again"
fi

world
printf 'AI: not available: Sign in to Foundry again.\n' >"$FAKE/check-1"
printf 'AI: available\n' >"$FAKE/check-2"
if run --runtime-object-id "$RUNTIME" --device-code && grep -q " exec app dotnet BreakingB.Worker.dll ai sign-in$" "$FAKE/docker.log"; then
  pass "--device-code signs in with a code inside the app container"
else
  fail "--device-code signs in with a code inside the app container"
fi

world
touch "$FAKE/docker-stopped"
if ! run --runtime-object-id "$RUNTIME" && grep -q "Docker is not running" "$FAKE/out" && grep -q "Cannot connect to the Docker daemon: Synthetic" "$FAKE/out" &&
  grep -q "Nothing was created" "$FAKE/out" && [[ ! -f $FAKE/az.log && ! -f $ENV ]]; then
  pass "with Docker stopped, a run ends before it asks Azure anything"
else
  fail "with Docker stopped, a run ends before it asks Azure anything"
fi

world
touch "$FAKE/docker-stopped"
if run --runtime-object-id "$RUNTIME" --skip-check && [[ ! -f $FAKE/docker.log ]]; then
  pass "--skip-check needs no Docker"
else
  fail "--skip-check needs no Docker"
fi

world
rm "$FAKE/running"
if run --runtime-object-id "$RUNTIME" && grep -q "Breaking B is running" "$FAKE/out" &&
  [[ $(grep -m1 " up -d app$" "$FAKE/docker.log") != *--env-file* ]]; then
  pass "a run starts Breaking B first when it is not running, also before there is a variables file"
else
  fail "a run starts Breaking B first when it is not running, also before there is a variables file"
fi

world
rm "$FAKE/running"
touch "$FAKE/app-crashes"
if ! BB_START_TRIES=1 run --runtime-object-id "$RUNTIME" && grep -q "Breaking B did not start. Nothing was created." "$FAKE/out" &&
  grep -q "docker compose logs app" "$FAKE/out" && [[ ! -f $FAKE/az.log ]]; then
  pass "a run ends before Azure when the container starts but Breaking B in it does not answer"
else
  fail "a run ends before Azure when the container starts but Breaking B in it does not answer"
fi

world
echo 'BREAKINGB_FOUNDRY_ENDPOINT=https://earlier-ai.openai.azure.com/' >"$ENV"
echo "BREAKINGB_AI_CREATED=group=$SUB/rg-synthetic" >"$CONFIG"
touch "$FAKE/docker-stopped"
if ! run --remove && grep -q "Nothing was removed" "$FAKE/out" && [[ ! -f $FAKE/az.log ]] &&
  grep -q BREAKINGB_FOUNDRY_ENDPOINT "$ENV" && grep -q BREAKINGB_AI_CREATED "$CONFIG"; then
  pass "--remove with Docker stopped removes nothing, so the sign-in cannot stay behind"
else
  fail "--remove with Docker stopped removes nothing, so the sign-in cannot stay behind"
fi

world
if ! run --sign-in && grep -q "not connected to Foundry yet" "$FAKE/out" && [[ ! -f $FAKE/docker.log ]]; then
  pass "--sign-in on an instance without a Foundry resource says to connect it first"
else
  fail "--sign-in on an instance without a Foundry resource says to connect it first"
fi

world
echo 'BREAKINGB_FOUNDRY_ENDPOINT=https://earlier-ai.openai.azure.com/' >"$ENV"
if run --sign-in && grep -q " ai sign-in browser " "$FAKE/docker.log" && grep -q "The connection works" "$FAKE/out" && [[ ! -f $FAKE/az.log ]]; then
  pass "--sign-in signs in and checks, without the Azure CLI"
else
  fail "--sign-in signs in and checks, without the Azure CLI"
fi

world
echo 'BREAKINGB_FOUNDRY_ENDPOINT=https://earlier-ai.openai.azure.com/' >"$ENV"
touch "$FAKE/sign-in-fails"
if ! run --sign-in && grep -q "ai-setup.sh --sign-in --device-code" "$FAKE/out" && ! grep -q " ai check" "$FAKE/docker.log"; then
  pass "a browser sign-in that fails names the other way"
else
  fail "a browser sign-in that fails names the other way"
fi

world
printf 'BREAKINGB_FOUNDRY_ENDPOINT=https://earlier-ai.openai.azure.com/\nBREAKINGB_FOUNDRY_RUNTIME_OBJECT_ID=%s\nBREAKINGB_FOUNDRY_PROPOSALS=proposals-earlier\n' "$RUNTIME" >"$ENV"
cp "$ENV" "$FAKE/earlier"
touch "$FAKE/sign-in-fails"
printf 'AI: not available: Sign in to Foundry again.\n' | tee "$FAKE/check-1" >"$FAKE/check-2"
if ! run --runtime-object-id "$RUNTIME" && diff <(sort "$ENV") <(sort "$FAKE/earlier") >/dev/null &&
  grep -q "Sign-in failed" "$FAKE/out" && grep -q "The previous Foundry settings were restored" "$FAKE/out"; then
  pass "a sign-in that fails on a changed connection puts the previous settings back (AI-11)"
else
  fail "a sign-in that fails on a changed connection puts the previous settings back (AI-11)"
fi

# The sentences are the app's: Unavailable.NoAccess and SignedIn.Problem.
NO_ACCESS="Foundry refused this instance's account. It needs the Foundry User role on the Foundry resource, and a new role can take 5 minutes or more to work."
world
printf 'explanations (explanations-gpt-6-luna): %s\nAI: not available\n' "$NO_ACCESS" | tee "$FAKE/check-1" >"$FAKE/check-2"
printf 'explanations (explanations-gpt-6-luna): available\nAI: available\n' >"$FAKE/check-3"
if BB_CHECK_WAIT=0 run --runtime-object-id "$RUNTIME" && [[ $(cat "$FAKE/checks") == 3 ]] &&
  [[ $(grep -c "checks again every 30 seconds" "$FAKE/out") == 1 ]] && ! grep -q " ai sign-in" "$FAKE/docker.log"; then
  pass "a role not in effect yet is waited for, without another sign-in"
else
  fail "a role not in effect yet is waited for, without another sign-in"
fi

world
printf 'Signed in as object ID %s, not the runtime identity %s that holds the Foundry User role.\nexplanations (explanations-gpt-6-luna): %s\nAI: not available\n' "$PROVISIONER" "$RUNTIME" "$NO_ACCESS" >"$FAKE/check-1"
if ! BB_CHECK_WAIT=0 run --runtime-object-id "$RUNTIME" && [[ $(cat "$FAKE/checks") == 1 ]]; then
  pass "another account than the runtime identity is not waited for"
else
  fail "another account than the runtime identity is not waited for"
fi

world
run --runtime-object-id "$RUNTIME" || true
printf 'app\ningest\n' >"$FAKE/running"
echo "$OTHER" >"$FAKE/subscription"
: >"$FAKE/az.log"
: >"$FAKE/docker.log"
if run --remove &&
  [[ $(grep -c "^role assignment delete --ids " "$FAKE/az.log") == 1 ]] &&
  [[ $(grep -c "^cognitiveservices account deployment delete --subscription $SUB " "$FAKE/az.log") == 3 ]] &&
  grep -q "^cognitiveservices account delete --subscription $SUB -g rg-synthetic -n synthetic-ai$" "$FAKE/az.log" &&
  grep -q "^group delete --subscription $SUB -n rg-synthetic --yes$" "$FAKE/az.log" &&
  ! grep -q "^account set " "$FAKE/az.log" &&
  grep -q " ai sign-out$" "$FAKE/docker.log" &&
  [[ $(grep -n " rm --stop --force app credentials ingest$" "$FAKE/docker.log" | cut -d: -f1) -lt $(grep -n "^volume rm --force breaking-b_foundry-sign-in$" "$FAKE/docker.log" | cut -d: -f1) ]] &&
  [[ $(grep -n "^volume rm " "$FAKE/docker.log" | cut -d: -f1) -lt $(grep -n " --env-file $ENV up -d app ingest$" "$FAKE/docker.log" | cut -d: -f1) ]] &&
  grep -q "The account Breaking B used still exists" "$FAKE/out" &&
  ! grep -q "BREAKINGB_FOUNDRY_" "$ENV" && ! grep -qs BREAKINGB_AI_CREATED "$CONFIG"; then
  pass "--remove deletes what earlier runs created in the subscription they were created in, removes every container using the sign-in volume before the volume, and restarts what was running (DS-18)"
else
  fail "--remove deletes what earlier runs created in the subscription they were created in, removes every container using the sign-in volume before the volume, and restarts what was running (DS-18)"
fi

world
run --runtime-object-id "$RUNTIME" || true
echo '{"tags": {"breakingb-tool": "something-else"}}' >"$FAKE/group.json"
touch "$FAKE/delete-fails"
: >"$FAKE/az.log"
if ! run --remove && ! grep -q "^group delete" "$FAKE/az.log" && grep -q "no longer carries this script's tag" "$FAKE/out" &&
  [[ $(grep -o "deployment=$SUB/rg-synthetic/synthetic-ai/[a-z0-9.-]*@2026-01-02T03:04:05.678Z" "$CONFIG" | wc -l) == 3 ]] &&
  grep -q "Foundry resource synthetic-ai still has deployments" "$FAKE/out" && grep -q "account=$SUB/rg-synthetic/synthetic-ai" "$CONFIG" &&
  ! grep -q "group=\|role-assignment=" "$CONFIG"; then
  pass "--remove keeps a group no longer tagged as this script's, and a deletion that fails stays recorded and fails the run"
else
  fail "--remove keeps a group no longer tagged as this script's, and a deletion that fails stays recorded and fails the run"
fi

world
run --runtime-object-id "$RUNTIME" || true
echo app >"$FAKE/running"
touch "$FAKE/volume-busy"
: >"$FAKE/docker.log"
if ! run --remove && grep -q "still in use" "$FAKE/out" && grep -q " up -d app$" "$FAKE/docker.log"; then
  pass "--remove fails, and restarts the app, when the sign-in volume is still in use"
else
  fail "--remove fails, and restarts the app, when the sign-in volume is still in use"
fi

world
echo true >"$FAKE/group-exists"
cp "$FAKE/account.json" "$FAKE/account"
echo "proposals-gpt-6-sol gpt-6-sol" >"$FAKE/deployments"
if ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] &&
  grep -q "proposals: synthetic-ai already has a deployment named proposals-gpt-6-sol that this script did not create" "$FAKE/out"; then
  pass "a deployment with the name a run would use, which no earlier run created, is not taken over (DS-18)"
else
  fail "a deployment with the name a run would use, which no earlier run created, is not taken over (DS-18)"
fi

world
echo true >"$FAKE/group-exists"
cp "$FAKE/account.json" "$FAKE/account"
run --runtime-object-id "$RUNTIME" || true
: >"$FAKE/az.log"
rm -f "$FAKE/checks"
if run --runtime-object-id "$RUNTIME" && [[ $(deployed | wc -l) == 3 ]]; then
  pass "a run again updates the deployments an earlier run created"
else
  fail "a run again updates the deployments an earlier run created"
fi

world
printf 'ingest\njobs\n' >"$FAKE/running"
if run --runtime-object-id "$RUNTIME" && grep -q "^compose --project-directory .* --env-file $ENV up -d app ingest jobs$" "$FAKE/docker.log" &&
  grep -q " --env-file $ENV exec -T app dotnet BreakingB.Worker.dll ai check$" "$FAKE/docker.log"; then
  pass "the check uses the variables file written, and recreates every running service that reads the Foundry settings (AI-10)"
else
  fail "the check uses the variables file written, and recreates every running service that reads the Foundry settings (AI-10)"
fi

world
printf 'BREAKINGB_FOUNDRY_ENDPOINT=https://earlier.example.com/\nBREAKINGB_FOUNDRY_RUNTIME_OBJECT_ID=%s\nBREAKINGB_FOUNDRY_PROPOSALS=proposals-earlier\nOTHER=kept\n' "$RUNTIME" >"$ENV"
printf 'explanations (explanations-gpt-6-luna): available\nembeddings (embeddings-text-embedding-3-small): available\nproposals (proposals-gpt-6-sol): It did not return structured output that follows the schema.\nAI: not available\n' >"$FAKE/check-1"
: >"$FAKE/docker.log"
if ! run --runtime-object-id "$RUNTIME" && grep -qx "BREAKINGB_FOUNDRY_ENDPOINT=https://earlier.example.com/" "$ENV" &&
  grep -qx "BREAKINGB_FOUNDRY_PROPOSALS=proposals-earlier" "$ENV" && ! grep -q "BREAKINGB_FOUNDRY_EXPLANATIONS" "$ENV" &&
  grep -qx "OTHER=kept" "$ENV" && [[ $(grep -c " up -d app$" "$FAKE/docker.log") == 2 ]] &&
  grep -q "previous Foundry settings were restored" "$FAKE/out"; then
  pass "a new connection that fails the check gets every previous Foundry setting back, and the services restart with them (AI-11)"
else
  fail "a new connection that fails the check gets every previous Foundry setting back, and the services restart with them (AI-11)"
fi

world
echo true >"$FAKE/group-exists"
cp "$FAKE/account.json" "$FAKE/account"
run --runtime-object-id "$RUNTIME" || true
: >"$FAKE/az.log"
if run --remove && [[ $(grep -c "^cognitiveservices account deployment delete " "$FAKE/az.log") == 3 ]] &&
  ! grep -q "^cognitiveservices account delete\|^group delete" "$FAKE/az.log"; then
  pass "--remove keeps a resource group and Foundry resource that existed before"
else
  fail "--remove keeps a resource group and Foundry resource that existed before"
fi

replaced() {
  world
  run --runtime-object-id "$RUNTIME" || return 1
  # Someone deleted every deployment and made others with the same names.
  echo 2026-06-07T08:09:10.111Z >"$FAKE/created-at"
  : >"$FAKE/az.log"
  ! run --remove && ! grep -q " deployment delete \|^cognitiveservices account delete \|^group delete " "$FAKE/az.log" &&
    grep -q "explanations-gpt-6-luna on synthetic-ai was created at 2026-06-07T08:09:10.111Z, not by this script" "$FAKE/out" &&
    grep -q "Foundry resource synthetic-ai still has deployments" "$FAKE/out" && grep -q "account=$SUB/rg-synthetic/synthetic-ai" "$CONFIG"
}
name="--remove keeps a deployment someone made again under a recorded name, and the resource holding it (DS-18)"
if replaced; then pass "$name"; else fail "$name"; fi

replaced_rerun() {
  world
  run --runtime-object-id "$RUNTIME" || return 1
  echo 2026-06-07T08:09:10.111Z >"$FAKE/created-at"
  : >"$FAKE/az.log"
  ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] && grep -q "already has a deployment named .* that this script did not create" "$FAKE/out"
}
name="a run again does not take over a deployment someone made again under a recorded name (DS-18)"
if replaced_rerun; then pass "$name"; else fail "$name"; fi

# A run again with no answers but the ones [Enter] gives.
again() { : >"$FAKE/az.log"; rm -f "$FAKE/checks"; PATH="$WORK/bin:$PATH" "$SCRIPT" --config "$CONFIG" --env-file "$ENV" --yes "$@" >"$FAKE/out" 2>&1; }

kept() {
  world
  run --runtime-object-id "$RUNTIME" --explanations-model gpt-6-sol --capacity 40 --client-id "$OTHER" || return 1
  again || return 1
  [[ $(deployed | sort) == "rg-synthetic synthetic-ai embeddings-text-embedding-3-small 100
rg-synthetic synthetic-ai explanations-gpt-6-sol 40
rg-synthetic synthetic-ai proposals-gpt-6-sol 40" ]] &&
    ! grep -q "^group create \|^cognitiveservices account create " "$FAKE/az.log" && grep -q "Keep gpt-6-sol as explanations-gpt-6-sol" "$FAKE/out" &&
    grep -q "^role assignment list --assignee-object-id $RUNTIME " "$FAKE/az.log" && grep -qx "BREAKINGB_FOUNDRY_CLIENT_ID=$OTHER" "$ENV" || return 1
  # Only what is given changes.
  again --explanations-model gpt-6-luna --client-id none &&
    [[ $(deployed | sort) == "rg-synthetic synthetic-ai embeddings-text-embedding-3-small 100
rg-synthetic synthetic-ai explanations-gpt-6-luna 100
rg-synthetic synthetic-ai proposals-gpt-6-sol 40" ]] && ! grep -q CLIENT_ID "$ENV"
}
name="a run again updates the resource in use and keeps its models, capacity, runtime identity and client, except what is given (AI-10)"
if kept; then pass "$name"; else fail "$name"; fi

kept_own() {
  world
  echo true >"$FAKE/group-exists"
  cp "$FAKE/account.json" "$FAKE/account"
  echo "my-model gpt-6-luna 20" >"$FAKE/deployments"
  run --runtime-object-id "$RUNTIME" --explanations-deployment my-model || return 1
  again && [[ $(deployed | wc -l) == 2 ]] && grep -qx "BREAKINGB_FOUNDRY_EXPLANATIONS=my-model" "$ENV" || return 1
  again --explanations-model gpt-6-luna && grep -qx "BREAKINGB_FOUNDRY_EXPLANATIONS=explanations-gpt-6-luna" "$ENV"
}
name="a run again keeps a deployment the operator named, until a model is given for its role (AI-10)"
if kept_own; then pass "$name"; else fail "$name"; fi

resumed() {
  world
  run --runtime-object-id "$RUNTIME" || return 1
  # As after a run that stopped once the resource was there.
  rm "$ENV"
  again --runtime-object-id "$RUNTIME" && [[ $(deployed | wc -l) == 3 ]] && ! grep -q "^cognitiveservices account create " "$FAKE/az.log"
}
name="a run after one that stopped goes on with the resource that one created (AI-10)"
if resumed; then pass "$name"; else fail "$name"; fi

elsewhere() {
  world
  run --runtime-object-id "$RUNTIME" || return 1
  rm "$FAKE/account" "$FAKE/deployments"
  again --location synthetic-region && grep -q "uses the Foundry resource synthetic-ai now, which this subscription does not have" "$FAKE/out" &&
    grep -Eq "^cognitiveservices account create -n breakingb-ai-[a-z0-9]{6} " "$FAKE/az.log"
}
name="a run again in a subscription without the resource in use says so (AI-10)"
if elsewhere; then pass "$name"; else fail "$name"; fi

unread() {
  world
  run --runtime-object-id "$RUNTIME" || return 1
  touch "$FAKE/reads-fail"
  : >"$FAKE/az.log"
  ! run --remove && ! grep -q " deployment delete \|^cognitiveservices account delete " "$FAKE/az.log" &&
    [[ $(grep -o "deployment=$SUB/" "$CONFIG" | wc -l) == 3 ]] && grep -q "account=$SUB/" "$CONFIG" || return 1
  ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] && grep -q "Could not look up the Foundry resource synthetic-ai" "$FAKE/out"
}
name="what cannot be looked up stays recorded and is never taken as gone, and a run stops before changing anything (DS-18)"
if unread; then pass "$name"; else fail "$name"; fi

undated() {
  world
  : >"$FAKE/created-at"
  run --runtime-object-id "$RUNTIME" && grep -q "so --remove will keep it" "$FAKE/out" || return 1
  : >"$FAKE/az.log"
  ! run --remove && ! grep -q " deployment delete " "$FAKE/az.log" && grep -q "Nothing shows that the deployment" "$FAKE/out"
}
name="a deployment Azure gives no creation time for is kept by --remove, as the run that made it said (DS-18)"
if undated; then pass "$name"; else fail "$name"; fi

shielded() {
  local order
  world
  run --runtime-object-id "$RUNTIME" && grep -q "Prompt Shields is on: attacks typed in a prompt or hidden in a document are blocked" "$FAKE/out" &&
    grep -q "^Prompt Shields:  *Block attacks" "$FAKE/out" && grep -q "guardrail=$SUB/rg-synthetic/synthetic-ai/breaking-b" "$CONFIG" &&
    [[ $(jq -c .properties "$FAKE/guardrail") == "$(jq -c . "$ROOT/data/ai/guardrail.json")" ]] &&
    [[ $(cat "$FAKE"/guardrail-of-* | sort -u) == breaking-b && $(cat "$FAKE"/guardrail-of-* | wc -l) == 3 ]] || return 1
  # The guardrail comes first, and a run again puts it back as it was.
  order=$(grep -n "^rest --method put" "$FAKE/az.log" | head -1)
  [[ $order == *"$ACCOUNT_ID/raiPolicies/breaking-b?api-version="* ]] || return 1
  jq '.properties.contentFilters = []' "$FAKE/guardrail" >"$FAKE/g" && mv "$FAKE/g" "$FAKE/guardrail"
  again && [[ $(jq '.properties.contentFilters | length' "$FAKE/guardrail") == 12 ]] || return 1
  # It goes with the rest, after the deployments that use it.
  : >"$FAKE/az.log"
  run --remove && [[ ! -f $FAKE/guardrail ]] && ! grep -qs BREAKINGB_AI_CREATED "$CONFIG"
}
name="every deployment gets a guardrail that blocks attacks in prompts and documents; a run again restores it and --remove deletes it (AI-08, SEC-02)"
if shielded; then pass "$name"; else fail "$name"; fi

unshielded() {
  local how
  for how in guardrail-refused guardrail-weakened; do
    world
    touch "$FAKE/$how"
    ! run --runtime-object-id "$RUNTIME" && [[ -z $(deployed) ]] && grep -qi "no model was deployed" "$FAKE/out" && ! grep -q "Prompt Shields is on" "$FAKE/out" || return 1
  done
  # A failed deployment is said, and recorded for --remove.
  world
  touch "$FAKE/deploy-fails"
  ! run --runtime-object-id "$RUNTIME" && grep -q "is Failed" "$FAKE/out" && grep -q "was not deployed" "$FAKE/out" &&
    grep -q "deployment=$SUB/rg-synthetic/synthetic-ai/[a-z0-9.-]*@2026" "$CONFIG"
}
name="a guardrail Azure refuses, or keeps without the protection for documents, stops the run before a model is deployed (SEC-02)"
if unshielded; then pass "$name"; else fail "$name"; fi

others() {
  world
  echo true >"$FAKE/group-exists"
  cp "$FAKE/account.json" "$FAKE/account"
  echo '{"properties": {"contentFilters": []}}' >"$FAKE/guardrail"
  ! run --runtime-object-id "$RUNTIME" && [[ $(created) == 0 ]] && grep -q "already has a guardrail named breaking-b that this script did not create" "$FAKE/out" || return 1
  # The operator's own deployment is left as it is, and said to lack the protection until it has it.
  rm "$FAKE/guardrail"
  echo "my-model gpt-6-luna 20" >"$FAKE/deployments"
  run --runtime-object-id "$RUNTIME" --explanations-deployment my-model && [[ ! -f $FAKE/guardrail-of-my-model ]] &&
    grep -q "Your own deployment my-model does not block attacks hidden in documents" "$FAKE/out" || return 1
  echo mine >"$FAKE/guardrail-of-my-model"
  jq '{properties: .}' "$ROOT/data/ai/guardrail.json" >"$FAKE/policy-mine"
  again && ! grep -q "Your own deployment" "$FAKE/out"
}
name="a guardrail or deployment that the script did not create is not changed, and one without the protection is said (DS-18, SEC-02)"
if others; then pass "$name"; else fail "$name"; fi

# Every question says what Enter gives and that another answer can be typed; a
# required value has no such offer.
questions() {
  world
  (
    # shellcheck source=scripts/lib/common.sh
    source "$ROOT/scripts/lib/common.sh"
    # shellcheck disable=SC2329 # the library calls it
    bb_tty_read() { printf '%s\n' "$1${2:+ ($2)}" >>"$FAKE/out"; }
    BB_YES=0 BB_CONFIG=$CONFIG
    [[ $(bb_value SYNTHETIC group "Resource group") == group ]]
    [[ $(bb_value SYNTHETIC - "Synthetic ID" "the default") == - ]]
    [[ $(bb_value SYNTHETIC - "Deployment" "a new one" "press [Enter] for a new one, or type a name") == - ]]
    (bb_value SYNTHETIC "" "Region") 2>/dev/null || true
    ! bb_confirm "Delete these?"
    # Every role says what it is for.
    while IFS= read -r role; do [[ $(bb_role_use "$role") == "that "* ]]; done < <(bb_roles)
  ) || return 1
  [[ $(cat "$FAKE/out") == "Resource group (press [Enter] for group, or type another)
Synthetic ID (press [Enter] for the default, or type another)
Deployment (press [Enter] for a new one, or type a name)
Region
Delete these? (type y for yes, or press [Enter] for no)" ]]
}
name="each question says what Enter gives and that another answer can be typed (AI-10, DEP-02)"
if questions; then pass "$name"; else fail "$name"; fi

# On a terminal the same words in colour; a command stays whole on its own line, whatever the width.
look() {
  world
  local expected long
  long="az synthetic --with $(printf 'x%.0s' {1..120})"
  expected="Synthetic words enough to need a second line on a terminal of eighty columns, then run:
  $long"
  (
    # shellcheck source=scripts/lib/common.sh
    BB_LOOK=$1 && source "$ROOT/scripts/lib/common.sh"
    bb_step "3. Synthetic step"
    bb_row "Region" "synthetic-region" "synthetic note"
    bb_die "$expected"
  ) 2>"$FAKE/out" && return 1
  grep -qF "$long" "$FAKE/out" || return 1
  if [[ $1 == 0 ]]; then
    [[ $(cat "$FAKE/out") == "
== 3. Synthetic step
Region:         synthetic-region (synthetic note)
Error: $expected" ]]
  else
    grep -q $'\033\\[1;31mError:' "$FAKE/out" && [[ $(grep -cF "Synthetic words" "$FAKE/out") == 1 ]] && ! grep -q "Synthetic words.*then run" "$FAKE/out"
  fi
}
name="output is plain text away from a terminal, and in colour with whole commands on one (AI-10, DEP-02)"
if look 0 && look 1; then pass "$name"; else fail "$name"; fi

# A slow command on a terminal (util-linux script makes one): the turning slash and its text are on the terminal
# only, and the command's answer, errors and exit code are its own.
waiting() {
  world
  cat >"$FAKE/wait.sh" <<EOF
set -euo pipefail
source "$ROOT/scripts/lib/common.sh"
bb_title Synthetic Synthetic
status=0
answer=\$(BB_WAITING="Synthetic wait" az slow 2>"$FAKE/errors") || status=\$?
echo "answer=\$answer status=\$status" >"$FAKE/answer"
EOF
  mkdir "$FAKE/bin"
  printf '#!/usr/bin/env bash\nsleep 0.3; echo synthetic; echo problem >&2; exit 7\n' >"$FAKE/bin/az"
  chmod +x "$FAKE/bin/az"
  PATH="$FAKE/bin:$PATH" TERM=xterm NO_COLOR='' script -qec "bash $FAKE/wait.sh" "$FAKE/out" >/dev/null </dev/null || return 1
  [[ $(cat "$FAKE/answer") == "answer=synthetic status=7" && $(cat "$FAKE/errors") == problem ]] &&
    grep -q "Synthetic wait" "$FAKE/out" && grep -qF $'\033[?25h' "$FAKE/out"
}
name="while Azure works, a terminal says what it waits for, and the answer, errors and exit code stay the command's own (AI-10)"
if waiting; then pass "$name"; else fail "$name"; fi

# The check's lines on a terminal: a tick, a cross, and a tick for the account signed in unless it is the wrong one.
marks() {
  world
  local tick='✓' cross='✗'
  cat >"$FAKE/marks.sh" <<EOF
source "$ROOT/scripts/lib/common.sh"
bb_results "Signed in as object ID $RUNTIME.
embeddings (synthetic): available
proposals (synthetic): It gave no answer."
bb_results "Signed in as object ID $PROVISIONER.
Signed in as object ID $PROVISIONER, not the runtime identity $RUNTIME that holds the Foundry User role."
EOF
  LC_ALL=C.UTF-8 TERM=xterm NO_COLOR='' script -qec "bash $FAKE/marks.sh" "$FAKE/out" >/dev/null </dev/null || return 1
  sed -i -E $'s/\033\\[[0-9;?]*[A-Za-z]//g; s/\r//g' "$FAKE/out"
  grep -qx "  $tick Signed in as object ID ${RUNTIME}[.]" "$FAKE/out" && grep -q "^  $tick embeddings (synthetic): available" "$FAKE/out" &&
    grep -q "^  $cross proposals (synthetic): It gave no answer" "$FAKE/out" &&
    grep -qx "  Signed in as object ID ${PROVISIONER}[.]" "$FAKE/out" && grep -q "^  $cross Signed in as object ID $PROVISIONER, not" "$FAKE/out"
}
name="the check marks what works, the account signed in included, and what does not (AI-10)"
if marks; then pass "$name"; else fail "$name"; fi

exit "$FAILED"
