# shellcheck shell=bash
# =====================================================================
# Breaking B shared library for ai-setup.sh, deploy.sh, teardown.sh and
# db-connect.sh (Spec 2 AI-10, DEP-02 to DEP-05, TDN-01, DB-09). Source it; it defines functions
# and how they look, and changes nothing until one is called.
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

# ---------------------------------------------------------------------
# How the scripts look. On a terminal: colour, bold, spacing and lines
# wrapped to its width. Anywhere else (a file, a pipe, CI), and with
# NO_COLOR (https://no-color.org) or TERM=dumb: the same words as plain
# text. BB_LOOK is 1 or 0; tests set it. This part also runs on bash 3.2,
# since bb_bash_ok reports through it.
# ---------------------------------------------------------------------
if [[ -z ${BB_LOOK-} ]]; then
  BB_LOOK=0
  if [[ -t 2 && -z ${NO_COLOR-} && ${TERM:-dumb} != dumb ]]; then BB_LOOK=1; fi
fi
BB_OFF='' BB_BOLD='' BB_KEY='' BB_LABEL='' BB_COMMAND='' BB_BADGE='' BB_GOOD='' BB_CAUTION='' BB_BAD='' BB_FAINT=''
if [[ $BB_LOOK == 1 ]]; then
  BB_OFF=$'\033[0m' BB_BOLD=$'\033[1m' BB_KEY=$'\033[1;33m' BB_LABEL=$'\033[36m' BB_COMMAND=$'\033[1;36m'
  # The badge's black is color 16 of 256: Windows Terminal shows the
  # standard black as gray when it is bold.
  BB_BADGE=$'\033[1;38;5;16;46m' BB_GOOD=$'\033[1;32m' BB_CAUTION=$'\033[1;33m' BB_BAD=$'\033[1;31m' BB_FAINT=$'\033[2;36m'
fi
case ${LC_ALL:-${LC_CTYPE:-${LANG:-}}} in
  *[Uu][Tt][Ff]*) BB_TICK='✓' BB_CROSS='✗' BB_PROMPT='›' BB_LINE='─' ;;
  *) BB_TICK='+' BB_CROSS='x' BB_PROMPT='>' BB_LINE='-' ;;
esac

# bb_width: the columns text may use, at most 96, so long lines stay readable.
bb_width() {
  local size columns
  size=$(stty size 2>/dev/null </dev/tty || true)
  columns=${size##* }
  [[ $columns =~ ^[0-9]+$ ]] && ((columns >= 40)) || columns=80
  ((columns <= 97)) || columns=97
  echo $((columns - 1))
}

# bb_wrap WIDTH TEXT: TEXT in lines of at most WIDTH, broken between words.
# A line that starts with two spaces is a command or a list entry: it stays
# whole, so it can be copied.
bb_wrap() {
  local width=$1 text line word out
  while IFS= read -r text; do
    if [[ $text == '  '* || ${#text} -le $width ]]; then
      printf '%s\n' "$text"
      continue
    fi
    line=$text out=''
    while [[ -n $line ]]; do
      word=${line%% *}
      if [[ $line == *' '* ]]; then line=${line#* }; else line=''; fi
      if [[ -z $out ]]; then
        out=$word
      elif ((${#out} + 1 + ${#word} <= width)); then
        out="$out $word"
      else
        printf '%s\n' "$out"
        out=$word
      fi
    done
    printf '%s\n' "$out"
  done <<<"$2"
}

# bb_say MARK LEAD TEXT [WORD]: TEXT on a terminal behind MARK, a coloured
# sign, and LEAD, which is WORD in colour; what follows is lined up under it,
# and commands stand apart.
bb_say() {
  local first=1 command=0 text
  while IFS= read -r text; do
    if [[ $text == '  '* ]]; then
      ((command)) || printf '\n'
      printf '      %s%s%s\n' "$BB_COMMAND" "${text#  }" "$BB_OFF"
      command=1
      continue
    fi
    if ((command)); then printf '\n'; fi
    command=0
    if ((first)); then
      [[ -z $2 ]] || text="$2${text#"$4"}"
      printf '  %s%s\n' "$1" "$text"
    elif [[ -n $1 ]]; then
      printf '    %s\n' "$text"
    else
      printf '  %s\n' "$text"
    fi
    first=0
  done < <(bb_wrap "$(($(bb_width) - 4))" "${4:+$4 }$3")
  if ((command)); then printf '\n'; fi
}

# Each of these wipes the line of bb_spin before it prints. BB_SPINS is 1 from
# bb_title on, when there is a terminal to show it on.
BB_SPINS=0
bb_info() {
  bb_wipe
  if [[ $BB_LOOK == 1 && -n $* ]]; then bb_say '' '' "$*" >&2; else printf '%s\n' "$*" >&2; fi
}
# bb_done TEXT: something finished.
bb_done() {
  bb_wipe
  if [[ $BB_LOOK == 1 ]]; then bb_say "$BB_GOOD$BB_TICK$BB_OFF " '' "$*" >&2; else printf '%s\n' "$*" >&2; fi
}
bb_warn() {
  bb_wipe
  if [[ $BB_LOOK == 1 ]]; then
    { printf '\n'; bb_say "$BB_CAUTION!$BB_OFF " "${BB_CAUTION}Warning:$BB_OFF" "$*" 'Warning:'; } >&2
  else
    printf 'Warning: %s\n' "$*" >&2
  fi
}
bb_die() {
  bb_wipe
  if [[ $BB_LOOK == 1 ]]; then
    { printf '\n'; bb_say "$BB_BAD$BB_CROSS$BB_OFF " "${BB_BAD}Error:$BB_OFF" "$*" 'Error:'; printf '\n'; } >&2
  else
    printf 'Error: %s\n' "$*" >&2
  fi
  exit 1
}

# bb_rule: a thin line under a heading.
bb_rule() {
  local width line=''
  width=$(($(bb_width) - 2))
  while ((${#line} < width && ${#line} < 72)); do line="$line$BB_LINE"; done
  printf '  %s%s%s\n' "$BB_FAINT" "$line" "$BB_OFF"
}
# bb_title NAME PURPOSE: what is running, at the start, on a terminal.
bb_title() {
  [[ $BB_LOOK == 1 ]] || return 0
  if { : >/dev/tty; } 2>/dev/null; then
    BB_SPINS=1
    printf '\033[?25l' >/dev/tty
    # Whatever ends the script, the cursor comes back.
    [[ -n $(trap -p EXIT) ]] || trap bb_on_exit EXIT
  fi
  { printf '\n  %s Breaking B %s %s%s%s\n' "$BB_BADGE" "$BB_OFF" "$BB_BOLD" "$1" "$BB_OFF"; bb_say '' '' "$2"; } >&2
}
# bb_step TEXT: the heading of a step; "3. Name" shows its number as a badge.
bb_step() {
  bb_wipe
  if [[ $BB_LOOK != 1 ]]; then
    printf '\n== %s\n' "$*" >&2
    return
  fi
  local text=$* number=''
  if [[ $text =~ ^([0-9]+)\.\ (.*)$ ]]; then
    number="$BB_BADGE ${BASH_REMATCH[1]} $BB_OFF " text=${BASH_REMATCH[2]}
  fi
  { printf '\n\n  %s%s%s%s\n' "$number" "$BB_BOLD" "$text" "$BB_OFF"; bb_rule; } >&2
}

# bb_part TEXT: a smaller heading inside a step.
bb_part() {
  bb_wipe
  if [[ $BB_LOOK == 1 ]]; then printf '\n  %s%s%s\n' "$BB_BOLD" "$1" "$BB_OFF" >&2; else printf '\n%s\n' "$1" >&2; fi
}

# bb_results TEXT: a check's own lines on standard output, on a terminal with a
# tick where the line ends in ": available" or names the account signed in,
# and a cross where it does not. The wrong account's line has no mark: the
# line after it says what is wrong.
bb_results() {
  local line account='^Signed in as object ID [0-9A-Fa-f-]+\.$'
  bb_wipe
  if [[ $BB_LOOK != 1 || ! -t 1 ]]; then
    printf '%s\n' "$1"
    return
  fi
  while IFS= read -r line; do
    if [[ $line =~ $account && $1 == *'not the runtime identity'* ]]; then
      printf '  %s\n' "$line"
    elif [[ $line == *': available' || $line =~ $account ]]; then
      printf '  %s%s%s %s\n' "$BB_GOOD" "$BB_TICK" "$BB_OFF" "$line"
    else
      bb_say "$BB_BAD$BB_CROSS$BB_OFF " '' "$line"
    fi
  done <<<"$1"
}

# bb_sheet: standard input, a summary or a list, as it is, or with BB_LOOK
# coloured: numbered headings, labels, commands and list entries.
bb_sheet() {
  bb_wipe
  if [[ $BB_LOOK != 1 ]]; then
    cat
    return
  fi
  local line lead text label width
  width=$(bb_width)
  while IFS= read -r line; do
    lead=${line%%[! ]*} text=${line#"${line%%[! ]*}"}
    if [[ $line =~ ^([0-9]+)\.\ (.*)$ ]]; then
      printf '  %s %s %s %s%s%s\n' "$BB_BADGE" "${BASH_REMATCH[1]}" "$BB_OFF" "$BB_BOLD" "${BASH_REMATCH[2]}" "$BB_OFF"
    elif [[ $text =~ ^([A-Z][A-Za-z\ ]*:)(\ +)((az|teardown\.sh|db-connect\.sh|deploy\.sh)\ .*)$ ]]; then
      printf '  %s%s%s%s%s%s%s%s\n' "$lead" "$BB_LABEL" "${BASH_REMATCH[1]}" "$BB_OFF" "${BASH_REMATCH[2]}" "$BB_COMMAND" "${BASH_REMATCH[3]}" "$BB_OFF"
    elif [[ $text =~ ^(az|teardown\.sh|db-connect\.sh|deploy\.sh)\ .*-- ]]; then
      printf '  %s%s%s%s\n' "$lead" "$BB_COMMAND" "$text" "$BB_OFF"
    elif [[ $text == '- '* ]]; then
      bb_wrap "$((width - ${#lead} - 4))" "${text#- }" | {
        IFS= read -r line
        printf '  %s%s-%s %s\n' "$lead" "$BB_KEY" "$BB_OFF" "$line"
        sed "s/^/  $lead  /"
      }
    elif [[ -z $lead && ( $text == *: || $text == *' is deployed.' ) ]]; then
      printf '  %s%s%s\n' "$BB_BOLD" "$text" "$BB_OFF"
    elif [[ $text =~ ^([A-Z][A-Za-z\ -]{0,24}:)\ . ]]; then
      label=${BASH_REMATCH[1]}
      bb_wrap "$((width - ${#lead} - 2))" "$text" | {
        IFS= read -r line
        printf '  %s%s%s%s%s\n' "$lead" "$BB_LABEL" "$label" "$BB_OFF" "${line#"$label"}"
        sed "s/^/  $lead/"
      }
    else
      bb_wrap "$((width - ${#lead} - 2))" "$text" | sed "s/^/  $lead/"
    fi
  done
}

# bb_row LABEL VALUE [NOTE]: one row of a plan: the value in bold, and the
# note's lines under it. As plain text: "LABEL: VALUE (NOTE; NOTE)".
bb_row() {
  local label=$1 text note=${3-}
  bb_wipe
  if [[ $BB_LOOK != 1 ]]; then
    printf '%-16s%s\n' "$label:" "$2${note:+ (${note//$'\n'/; })}" >&2
    return
  fi
  {
    while IFS= read -r text; do
      printf '  %s%-17s%s %s%s%s\n' "$BB_LABEL" "$label" "$BB_OFF" "$BB_BOLD" "$text" "$BB_OFF"
      label=''
    done < <(bb_wrap "$(($(bb_width) - 20))" "$2")
    [[ -z $note ]] || bb_wrap "$(($(bb_width) - 20))" "$note" | sed 's/^/                    /'
    # A row of several lines stands apart from the next.
    [[ $note != *$'\n'* ]] || printf '\n'
  } >&2
}

# bb_choice NUMBER NAME NOTE: one line of a numbered list to pick from.
bb_choice() {
  bb_wipe
  printf '  %s%2s%s  %s%-24s%s  %s\n' "$BB_KEY" "$1" "$BB_OFF" "$BB_BOLD" "$2" "$BB_OFF" "$3" >&2
}

# bb_wipe: wipe the line bb_spin left, if any. The cursor stays hidden, but
# for a question.
bb_wipe() {
  if [[ $BB_SPINS == 1 ]]; then printf '\r\033[2K' >/dev/tty; fi
}
# bb_cursor: wipe that line and show the cursor, for another program or the end.
bb_cursor() {
  if [[ $BB_SPINS == 1 ]]; then printf '\r\033[2K\033[?25h' >/dev/tty; fi
}

# bb_spin TEXT COMMAND...: run COMMAND, on a terminal with a turning slash,
# TEXT and, after five seconds, how long it has taken. What it says on
# standard error follows when it ends, if it failed or is az, whose warnings
# matter. BB_WAITING_SINCE, a value of SECONDS, counts the time from
# there, for a wait made of several commands. The slash stops on its own when
# the script is interrupted. After az or sleep the line stays, so that several
# in a row do not flicker; whatever prints next wipes it first.
bb_spin() {
  local text=$1 status=0 errors='' caller=${BASHPID:-$$} since=${BB_WAITING_SINCE:-$SECONDS} width spinner
  shift
  if [[ $BB_SPINS != 1 ]]; then
    "$@" || status=$?
    # Named: in an EXIT trap a bare return gives the script's status.
    return "$status"
  fi
  width=$(($(bb_width) - 6))
  (
    signs="|/-\\" turn=0 now=''
    while kill -0 "$caller" 2>/dev/null; do
      elapsed=$((SECONDS - since)) note=''
      if ((elapsed >= 60)); then
        note=" ($((elapsed / 60)) min $((elapsed % 60)) s)"
      elif ((elapsed >= 5)); then
        note=" ($elapsed s)"
      fi
      line="$text$note"
      # Turned by the clock, so the next command goes on where this one stopped.
      now=${EPOCHREALTIME-}
      if [[ -n $now ]]; then turn=$((${now//[^0-9]/} / 100000 % 4)); else turn=$(((turn + 1) % 4)); fi
      printf '\r  %s%s%s %s\033[K' "$BB_KEY" "${signs:turn:1}" "$BB_OFF" "${line:0:width}"
      sleep 0.1
    done
  ) >/dev/tty 2>/dev/null </dev/null &
  spinner=$!
  { errors=$("$@" 2>&1 >&3 3>&-) || status=$?; } 3>&1
  kill "$spinner" 2>/dev/null || true
  wait "$spinner" 2>/dev/null || true
  if [[ -n $errors && ( $status != 0 || $1 == bb_az ) ]]; then
    bb_wipe
    printf '%s\n' "$errors" >&2
  elif [[ $status != 0 || ( $1 != bb_az && $1 != sleep ) ]]; then
    bb_wipe
  fi
  return "$status"
}

# az ARGS...: every Azure command of the scripts, behind bb_spin with the text
# BB_WAITING. A what-if prints its own answer to read, so it runs as it is.
bb_az() { AZURE_CORE_DISABLE_PROGRESS_BAR=true command az "$@"; }
az() {
  if [[ "$*" == *' what-if '* ]]; then
    bb_wipe
    command az "$@"
  else bb_spin "${BB_WAITING:-Waiting for Azure}" bb_az "$@"
  fi
}

# bb_at_exit PATH: remove PATH, a directory this run created, when the
# script exits. One EXIT trap runs every removal, so a bundled release
# asset and the script inside it each remove only their own directory.
BB_REMOVE_AT_EXIT=()
bb_on_exit() {
  local status=$? path
  for path in ${BB_REMOVE_AT_EXIT[@]+"${BB_REMOVE_AT_EXIT[@]}"}; do rm -rf -- "$path"; done
  bb_restore_subscription
  bb_cursor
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
    bb_warn "Could not set the Azure CLI back to subscription $BB_CALLER_SUBSCRIPTION. Run:
  az account set --subscription $BB_CALLER_SUBSCRIPTION"
  BB_CALLER_SUBSCRIPTION=""
}

# The repository root: the directory above scripts/.
bb_root() { (cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd); }

# bb_require COMMAND HINT: stop with HINT when COMMAND is missing.
bb_require() {
  type -P "$1" >/dev/null || bb_die "$1 is not installed. $2"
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
    type -P "$tool" >/dev/null && continue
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

# bb_tty_read QUESTION [HINT [SHOWN]]: one line from the terminal (BB_TTY,
# which tests set to a file of answers). HINT says what can be answered, with
# [Enter] or a word in quotes to type; SHOWN is what an empty answer means,
# written where the answer would be.
bb_tty_read() {
  local answer hint=${2-} shown=${3-} tty=${BB_TTY:-/dev/tty}
  [[ -r $tty ]] || bb_die "No terminal to ask on. Pass the value as a flag, an environment variable or in the config file, or use --yes."
  if [[ $tty == /dev/tty && $BB_LOOK == 1 ]]; then
    if [[ -n $hint ]]; then
      hint=$(tr '[:lower:]' '[:upper:]' <<<"${hint:0:1}")${hint:1}
      hint=${hint//"[Enter]"/"${BB_KEY}[Enter]$BB_OFF"}
      hint=${hint/"Type y"/"Type ${BB_KEY}y$BB_OFF"}
      [[ -z $shown ]] || hint=${hint/"for $shown"/"for $BB_LABEL$shown$BB_OFF"}
      hint="  $hint"$'\n'
    fi
    # Written at once, and the cursor shown only at the end, so it does not
    # move about.
    printf '\r\033[2K\n  %s%s%s\n%s  %s%s%s \033[?25h' "$BB_BOLD" "$1" "$BB_OFF" "$hint" "$BB_KEY" "$BB_PROMPT" "$BB_OFF" >/dev/tty
  elif [[ $tty == /dev/tty ]]; then
    printf '%s' "$1${hint:+ ($hint)}: " >/dev/tty
  fi
  IFS= read -r answer <"$tty" || answer=""
  if [[ $BB_SPINS == 1 ]]; then printf '\033[?25l' >/dev/tty; fi
  if [[ $tty == /dev/tty && $BB_LOOK == 1 && -z $answer && -n $shown ]]; then
    printf '\033[1A\r\033[2K  %s%s%s %s\n' "$BB_KEY" "$BB_PROMPT" "$BB_OFF" "$shown" >/dev/tty
  fi
  printf '%s' "$answer"
}

# bb_value NAME DEFAULT QUESTION [SHOWN [HINT]]: the setting NAME (without
# BREAKINGB_), by the precedence above. An empty DEFAULT means the value is
# required. The question says what Enter gives: SHOWN, or DEFAULT without it,
# and that another answer can be typed, or HINT in place of both.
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
    value=$(bb_tty_read "$question" "${5:-press [Enter] for $shown, or type another}" "$shown")
  else
    value=$(bb_tty_read "$question")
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
  answer=$(bb_tty_read "$1" "type y for yes, or press [Enter] for no" no)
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

# bb_role_use ROLE: what the role's model does, to end a question.
bb_role_use() {
  case $1 in
    explanations) echo "that answers questions and explains codes" ;;
    embeddings) echo "that searches by meaning" ;;
    proposals) echo "that reads changed CMS files and policy notices" ;;
    *) echo "for $1" ;;
  esac
}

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

# bb_capacity ROLE FREE SHARING: the default capacity for ROLE's deployment,
# in thousands of tokens per minute: 100, or 500 for search by meaning, which
# reads every description and document once; quota is a limit, not a cost.
# With less, an equal part of FREE for each of the SHARING roles still to come
# on the model. Never below 10: single questions would be refused, so the
# caller's quota check stops instead.
bb_capacity() {
  local most=100 part=$(($2 / $3))
  [[ $1 != embeddings ]] || most=500
  ((part < most)) || part=$most
  ((part > 10)) || part=10
  echo "$part"
}

# bb_model_retired FOUND: true when the Models API marks the version
# retired: Deprecated, or a deprecation.inference date already past.
bb_model_retired() {
  local lifecycle retires
  lifecycle=$(jq -r '.lifecycleStatus // empty' <<<"$1")
  retires=$(jq -r '.deprecation.inference // empty' <<<"$1")
  [[ $lifecycle == Deprecated || (-n $retires && ${retires:0:10} < $(date -u +%F)) ]]
}

# What the functions below read: the models of the region or resource, the
# deployment type, the region (and whether it can be another), and what the
# script's --capacity and --sku start with. The script also defines
# model_free ROLE FOUND: the thousands of tokens a minute free for ROLE on that
# catalog entry, or nothing when it cannot be deployed as BB_AI_SKU. BB_AI_NOTE
# is what else to say about the models to choose from.
BB_AI_MODELS='[]' BB_AI_SKU='' BB_AI_REGION='' BB_AI_FIXED=0 BB_AI_PREFIX='' BB_AI_NOTE=''

# bb_model_problem ROLE WANTED NEEDS: why WANTED (MODEL[@VERSION]) cannot be
# deployed for ROLE with NEEDS thousand tokens a minute, in BB_PROBLEM, which is
# empty when it can; and what helps besides another model, in BB_FIX.
bb_model_problem() {
  local wanted=$2 needs=$3 version='' found free lower="lower --${BB_AI_PREFIX}capacity" ways=()
  BB_PROBLEM='' BB_FIX=''
  [[ $wanted != *@* ]] || version=${wanted#*@}
  [[ $1 != embeddings ]] || lower="lower --${BB_AI_PREFIX}embeddings-capacity"
  ((BB_AI_FIXED)) || ways=("choose another --location")
  found=$(bb_model_find "$BB_AI_MODELS" "${wanted%@*}" "$version")
  if [[ -z $found ]]; then
    BB_PROBLEM="$wanted is not available in $BB_AI_REGION."
  elif bb_model_retired "$found"; then
    BB_PROBLEM="$wanted is retired in $BB_AI_REGION."
  else
    free=$(model_free "$1" "$found")
    if [[ -z $free ]]; then
      BB_PROBLEM="$wanted cannot be deployed as $BB_AI_SKU in $BB_AI_REGION."
      ways+=("choose another --${BB_AI_PREFIX}sku")
    elif ((free < needs)); then
      if ((free > 0)); then
        BB_PROBLEM="$wanted needs $needs thousand tokens a minute, but your subscription has only $free thousand of its $BB_AI_SKU quota left in $BB_AI_REGION."
      else
        BB_PROBLEM="$wanted cannot be used: your subscription has no $BB_AI_SKU quota left for it in $BB_AI_REGION."
        ways+=("choose another --${BB_AI_PREFIX}sku")
      fi
      # Less than 10 is too little for single questions.
      ((free < 10 || needs <= 10)) || ways=("$lower" "${ways[@]}")
      ways+=("request more quota in the Foundry portal")
    fi
  fi
  case ${#ways[@]} in
    0) ;;
    1) BB_FIX="You can also ${ways[0]}." ;;
    *) BB_FIX=$(printf '%s, ' "${ways[@]:0:${#ways[@]}-1}") BB_FIX="You can also ${BB_FIX%, } or ${ways[-1]}." ;;
  esac
}

# bb_model_others ROLE NEEDS: the models that can take ROLE with NEEDS thousand
# tokens a minute, newest first, in BB_OTHERS, each as "MODEL FREE", and in
# BB_SHORT those the quota has too little for. Only Azure OpenAI models that answer in text, or that search by meaning can use. What a
# model can do is told from its name, and refused where the catalog says no:
# Microsoft does not document the catalog's capability names (open item 38).
bb_model_others() {
  local name found free
  BB_OTHERS=() BB_SHORT=()
  while IFS= read -r name; do
    found=$(bb_model_find "$BB_AI_MODELS" "$name")
    ! bb_model_retired "$found" || continue
    free=$(model_free "$1" "$found")
    if ((${free:-0} >= $2)); then BB_OTHERS+=("$name $free"); else BB_SHORT+=("$name"); fi
  done < <(jq -r --arg role "$1" --arg sku "$BB_AI_SKU" '
    [.[] | (.model // .) | select(.isDefaultVersion == true and .format == "OpenAI" and .lifecycleStatus != "Deprecating")
      | select(any(.skus[]?; .name == $sku))
      | select(if $role == "embeddings" then .name | test("embedding") and (test("ada") | not)
        else (.name | test("audio|-chat|codex|computer|dall-e|deep-research|embedding|image|instruct|-pro|realtime|router|sora|transcribe|tts|whisper") | not)
          and (.capabilities // {} | [.chatCompletion, .responses] | map(select(. != null) | tostring) | length == 0 or any(. == "true")) end)
    ] | unique_by(.name) | sort_by(.version, .name) | reverse | .[].name' <<<"$BB_AI_MODELS")
}

# bb_model_settle ROLE WANTED NEEDS: a model that can be deployed for ROLE, in
# BB_MODEL: WANTED, or when it cannot be, another one the operator picks from
# the list of those that can. When nobody can be asked, the first of them, and
# the option for it goes to BB_AGAIN, which bb_models_settled ends the run with.
BB_AGAIN=()
bb_model_settle() {
  local other number answer short asks=0
  BB_MODEL=$2
  if [[ $BB_YES != 1 ]] && { : <"${BB_TTY:-/dev/tty}"; } 2>/dev/null; then asks=1; fi
  while bb_model_problem "$1" "$BB_MODEL" "$3" && [[ -n $BB_PROBLEM ]]; do
    bb_model_others "$1" "$3"
    short=""
    ((!${#BB_SHORT[@]})) || short=$(printf '%s, ' "${BB_SHORT[@]}")
    short=${short:+"Also offered there, but your subscription does not have enough quota for them: ${short%, }."}
    ((${#BB_OTHERS[@]})) ||
      bb_die "$1: $BB_PROBLEM No other model there can be used for this either.${short:+ $short} ${BB_FIX/can also/can} Nothing was changed."
    if ((asks)); then bb_warn "$BB_PROBLEM"; else bb_warn "$1: $BB_PROBLEM $BB_FIX"; fi
    bb_part "Models you can use instead, newest first"
    number=0
    for other in "${BB_OTHERS[@]}"; do
      number=$((number + 1))
      bb_choice "$number" "${other% *}" "${other#* } thousand tokens a minute free"
    done
    bb_info ""
    bb_info "They differ in price: https://azure.microsoft.com/pricing/details/microsoft-foundry/"
    [[ -z $BB_AI_NOTE ]] || bb_info "$BB_AI_NOTE"
    if [[ -n $short ]]; then
      bb_info ""
      bb_info "$short"
    fi
    if ((!asks)); then
      BB_MODEL=${BB_OTHERS[0]% *}
      BB_AGAIN+=("--$1-model" "$BB_MODEL")
      return
    fi
    while :; do
      answer=$(bb_tty_read "Model $(bb_role_use "$1")" "type a number from the list or a model's name, or press [Enter] to stop")
      [[ -n $answer ]] || bb_die "Nothing was changed. $BB_FIX"
      [[ $answer =~ ^[0-9]{1,3}$ ]] || break
      ((10#$answer < 1 || 10#$answer > number)) || break
      bb_warn "There is no $answer in the list."
    done
    if [[ $answer =~ ^[0-9]{1,3}$ ]]; then answer=${BB_OTHERS[10#$answer - 1]% *}; fi
    BB_MODEL=$answer
  done
}

# bb_models_settled: stop when a model has to be chosen and nobody could be
# asked, with the whole command to run next. BB_ARGS holds this run's options.
BB_ARGS=()
bb_models_settled() {
  ((${#BB_AGAIN[@]})) || return 0
  local command=$0 args=() skip=0 arg
  # Piped into bash, the script has no path of its own.
  [[ $command == */* ]] || command=deploy.sh
  for arg in "${BB_ARGS[@]}"; do
    if ((skip)); then
      skip=0
    elif [[ " ${BB_AGAIN[*]} " == *" $arg "* && $arg == --* ]]; then
      skip=1
    else
      args+=("$arg")
    fi
  done
  bb_die "Nothing was changed. Run this again with a model you choose from the list above, for example:
  $command$(printf ' %q' "${args[@]}" "${BB_AGAIN[@]}")"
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
    bb_wipe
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
