# shellcheck shell=bash
# =====================================================================
# Breaking B shared library for ai-setup.sh, deploy.sh and teardown.sh
# (Spec 2 AI-10, DEP-02 to DEP-05). Source it; it defines functions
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
# Works with bash 3.2 (macOS) and later: no associative arrays.
# =====================================================================

BB_YES=${BB_YES:-0}
BB_CONFIG=${BB_CONFIG:-}

bb_info() { printf '%s\n' "$*" >&2; }
bb_warn() { printf 'Warning: %s\n' "$*" >&2; }
bb_die() { printf 'Error: %s\n' "$*" >&2; exit 1; }
bb_step() { printf '\n== %s\n' "$*" >&2; }

# The repository root: the directory above scripts/.
bb_root() { (cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd); }

# bb_require COMMAND HINT: stop with HINT when COMMAND is missing.
bb_require() {
  command -v "$1" >/dev/null 2>&1 || bb_die "$1 is not installed. $2"
}

# bb_name_ok NAME: a key the library accepts, BREAKINGB_ then capitals,
# digits and underscores.
bb_name_ok() { [[ $1 =~ ^BREAKINGB_[A-Z0-9_]+$ ]]; }

# bb_flag NAME VALUE: record a value given as a flag.
bb_flag() {
  bb_name_ok "BREAKINGB_$1" || bb_die "Not a setting name: $1"
  printf -v "BB_FLAG_$1" '%s' "$2"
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

# bb_tty_read PROMPT: one line from the terminal.
bb_tty_read() {
  local answer
  [[ -r /dev/tty ]] || bb_die "No terminal to ask on. Pass the value as a flag, an environment variable or in the config file, or use --yes."
  printf '%s' "$1" >/dev/tty
  IFS= read -r answer </dev/tty || answer=""
  printf '%s' "$answer"
}

# bb_value NAME DEFAULT QUESTION: the setting NAME (without BREAKINGB_),
# by the precedence above. An empty DEFAULT means the value is required.
bb_value() {
  local default=$2 question=$3 var="BB_FLAG_$1" env="BREAKINGB_$1" value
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
    value=$(bb_tty_read "$question [$default]: ")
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
  answer=$(bb_tty_read "$1 [y/N]: ")
  [[ $answer == y || $answer == Y || $answer == yes ]]
}

# bb_tags TOOL RUN: the tags on everything a script creates.
bb_tags() { printf '%s ' "managed-by=breaking-b" "breakingb-tool=$1" "breakingb-run=$2"; }

# bb_models: the committed model configuration file (AI-11).
bb_models() { printf '%s/data/ai/models.json' "$(bb_root)"; }

# bb_model_default ROLE FIELD: a role's committed default, such as its
# model or status.
bb_model_default() {
  jq -er --arg role "$1" --arg field "$2" '.roles[$role][$field] // empty | if type == "array" then join(",") else tostring end' "$(bb_models)"
}

# bb_roles: the model roles, in the file's order.
bb_roles() { jq -r '.roles | keys_unsorted[]' "$(bb_models)"; }
