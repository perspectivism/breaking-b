#!/usr/bin/env bash
# =====================================================================
# Breaking B guard: configuration that runs on the maintainer's machine.
#
# The dev container configuration, the root Compose configuration, the
# kind cluster configuration and the Helm chart run with the host's
# Docker or on a local cluster, outside every sandbox. This check
# rejects:
#   - privileged containers, services or pods
#   - Docker socket mounts and Docker access features
#   - host paths outside the repository (bind mounts, devices, hostPath
#     volumes, Compose secrets, configs, env_file and build contexts
#     read from host files)
#   - a dev container initializeCommand (it runs on the host); the
#     Compose files a dev container names are checked like Compose
#   - host networking and other host namespaces
#   - added Linux capabilities and weakened security options
#   - ports published on all interfaces (Compose, dev container runArgs
#     and appPort, and kind publish on 127.0.0.1 only; Spec 2 LOC-01)
#   - anything that breaks the Restricted Pod Security Standard
#     (Kubernetes manifests, including Helm hook resources)
#   - Helm template functions that make renderings differ between this
#     check and the install: lookup, getHostByName, random values,
#     generated keys and certificates, salted hashes, encryption with a
#     random IV, the time and .Capabilities (in every text file of the
#     chart)
# Compose is rendered as "docker compose up" would run it: with the
# default override file and every profile. Anything that cannot be
# listed, parsed or rendered blocks.
#
# Usage:
#   check-host-config.sh            check every host-run file that exists
#                                   in the repository
#   check-host-config.sh [options]  check only the given inputs:
#     --devcontainer FILE   a devcontainer.json (strict JSON, no comments)
#     --compose FILE        a Compose file, rendered with
#                           "docker compose config" (never printed),
#                           after its env_file paths are checked
#     --compose-source FILE a Compose file's env_file paths, read from
#                           the file without rendering it: Compose
#                           resolves them and drops the paths
#     --compose-json FILE   an already rendered effective Compose config
#     --manifests FILE      rendered Kubernetes manifests (YAML stream)
#     --helm-values FILE    values file for the --helm-chart options
#                           that follow (repeatable)
#     --helm-chart DIR      a chart: template scan, then the install and
#                           upgrade renderings with hooks included;
#                           discovery renders it once with each of its
#                           tests/values-*.yaml files
#     --kind FILE           a kind cluster configuration
#     --repo-root DIR       repository root for host-path checks
#                           (default: the git top-level directory)
#
# Requires jq and yq (mikefarah v4; pinned in
# scripts/dev/install-host-tools.sh), plus docker for --compose and helm
# for --helm-chart. A missing tool fails the check; it never passes
# silently. Findings print the file, object and category only.
# Exit 1 when blocked, 2 on a usage or tool error.
# =====================================================================
set -euo pipefail

red()  { printf '\033[31m%s\033[0m\n' "$*" >&2; }
info() { printf '%s\n' "$*" >&2; }
usage() { sed -n '/^# Usage:/,/^# Requires/p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
need() {
  command -v "$1" >/dev/null 2>&1 && return 0
  red "ERROR: $1 is required for $2 but is not installed."
  info "Install the pinned host tools:  scripts/dev/install-host-tools.sh"
  exit 2
}

repo_root=""
inputs=()
helm_values=()
discover=1
while [ "$#" -gt 0 ]; do
  case "$1" in
    --devcontainer|--compose|--compose-source|--compose-json|--manifests|--kind)
      [ "$#" -ge 2 ] || usage
      inputs+=("${1#--}" "$2"); discover=0; shift 2 ;;
    --helm-chart)
      [ "$#" -ge 2 ] || usage
      inputs+=("helm-chart" "$2|$(IFS=,; printf '%s' "${helm_values[*]+"${helm_values[*]}"}")"); discover=0; shift 2 ;;
    --helm-values)
      [ "$#" -ge 2 ] || usage
      helm_values+=("$2"); shift 2 ;;
    --repo-root)
      [ "$#" -ge 2 ] || usage
      repo_root="$2"; shift 2 ;;
    -h|--help) usage ;;
    *) usage ;;
  esac
done
if [ -z "$repo_root" ]; then repo_root="$(git rev-parse --show-toplevel)"; fi
repo_root="$(cd -- "$repo_root" && pwd -P)"

need jq "every check"
need yq "every check"
if ! yq --version 2>/dev/null | grep -q 'mikefarah'; then
  red "ERROR: yq is not mikefarah yq v4 (scripts/dev/install-host-tools.sh installs the pinned one)."
  exit 2
fi

tmp="$(mktemp -d)"
trap 'rm -rf -- "${tmp:?}"' EXIT

# ---------------------------------------------------------------------
# Shared jq definitions. A path is inside the repository when it is
# relative without ".." segments, starts with ${localWorkspaceFolder}
# without ".." segments, or is absolute under the repository root.
# Anything with ~ or another variable is treated as outside.
# ---------------------------------------------------------------------
# shellcheck disable=SC2016  # a jq program: its $variables are jq's
jq_lib='
def dotdot: test("(^|/)\\.\\.(/|$)");
def inside($root):
  if type != "string" then false
  elif startswith("${localWorkspaceFolder}") then (dotdot | not)
  elif test("^[~$]") or test("\\$\\{") then false
  elif startswith("/") then ((dotdot | not) and (. == $root or startswith($root + "/")))
  else (dotdot | not) end;
def docker_sock: type == "string" and test("docker\\.sock|^/var/run/docker(/|$)|^/run/docker(/|$)");
def bad_secopt: type == "string" and (ascii_downcase | test("^(seccomp|apparmor|systempaths)[=:]unconfined$|^label[=:]disable$"));
def loopback: . == "127.0.0.1" or . == "::1" or . == "localhost";
def publish_loopback: test("^(127\\.0\\.0\\.1|\\[::1\\]|localhost):");
def local_path: type == "string" and (test("^[A-Za-z][A-Za-z0-9+.-]*://") or test("^(docker-image|service|target):")) | not;
def f($cat; $where): "\($cat)\t\($where)";
'

# Emits findings for one source; prints them; returns 1 if any.
report() {
  local file="$1" findings="$2" cat where
  [ -z "$findings" ] && return 0
  while IFS=$'\t' read -r cat where; do
    red "BLOCKED (host-run configuration, $cat): $file: $where"
  done <<< "$findings"
  return 1
}

# ---------------------------------------------------------------------
# Dev container configuration
# ---------------------------------------------------------------------
check_devcontainer() {
  local file="$1" findings
  if ! jq -e 'type == "object"' "$file" >/dev/null 2>&1; then
    red "BLOCKED (host-run configuration, not strict JSON; comments are not supported by this check): $file"
    return 1
  fi
  if ! findings="$(jq -r --arg root "$repo_root" "$jq_lib"'
    def mount_fields:
      if type == "string" then
        (reduce (split(",")[] | capture("^(?<k>[^=]+)=(?<v>.*)$")) as $kv ({}; .[$kv.k] = $kv.v)
          | {type: (.type // null), source: (.source // .src // null), target: (.target // .dst // .destination // null)})
      else {type: (.type // null), source: (.source // null), target: (.target // null)} end;
    def check_mount($where):
      mount_fields as $m
      | (if ($m.source | docker_sock) or ($m.target | docker_sock) then f("Docker socket mount"; $where) else empty end),
        (if ($m.type == "bind" or ($m.type == null and (($m.source // "") | test("[/~$]"))))
            and (($m.source | inside($root)) | not)
            and ((($m.source | docker_sock) or ($m.target | docker_sock)) | not)
         then f("host path outside the repository"; $where) else empty end);
    def check_volume_arg($where):
      (split(":")) as $p
      | if ($p | length) >= 2 then {source: $p[0], target: $p[1], type: (if ($p[0] | test("[/~$.]")) then "bind" else "volume" end)} | check_mount($where)
        else empty end;
    (if .privileged == true then f("privileged container"; "privileged") else empty end),
    (if .initializeCommand != null then f("command run on the host"; "initializeCommand") else empty end),
    (if ((.capAdd // []) | length) > 0 then f("added Linux capability"; "capAdd") else empty end),
    ((.securityOpt // [])[] | select(bad_secopt) | f("weakened security option"; "securityOpt")),
    ((.mounts // [])[] | check_mount("mounts")),
    (if .workspaceMount then (.workspaceMount | check_mount("workspaceMount")) else empty end),
    ((.features // {}) | keys[] | select(test("docker-in-docker|docker-outside-of-docker")) | f("Docker access feature"; "features")),
    ((.runArgs // []) as $a
      | range(0; $a | length) as $i
      | ($a[$i] | tostring) as $x
      | (if ($x | test("^--?[A-Za-z-]+=")) then ($x | capture("^(?<o>--?[A-Za-z-]+)=(?<v>.*)$"))
         elif ($x | test("^-[vp].")) then {o: $x[0:2], v: $x[2:]}
         else {o: $x, v: (($a[$i + 1] // "") | tostring)} end) as $kv
      | if $kv.o == "--privileged" and ($x | test("=false$") | not) then f("privileged container"; "runArgs")
        elif ($kv.o == "--network" or $kv.o == "--net") and $kv.v == "host" then f("host networking"; "runArgs")
        elif ($kv.o | test("^--(pid|ipc|uts|userns|cgroupns)$")) and $kv.v == "host" then f("host namespace"; "runArgs")
        elif $kv.o == "--cap-add" then f("added Linux capability"; "runArgs")
        elif $kv.o == "--security-opt" and ($kv.v | bad_secopt) then f("weakened security option"; "runArgs")
        elif ($kv.o | test("^--device")) then f("host device"; "runArgs")
        elif $kv.o == "-v" or $kv.o == "--volume" then ($kv.v | check_volume_arg("runArgs"))
        elif $kv.o == "--mount" then ($kv.v | check_mount("runArgs"))
        elif ($kv.o == "-p" or $kv.o == "--publish") and ($kv.v | publish_loopback | not) then f("port published on all interfaces"; "runArgs")
        elif $kv.o == "-P" or $kv.o == "--publish-all" then f("port published on all interfaces"; "runArgs")
        else empty end),
    ((.appPort // empty) | (if type == "array" then .[] else . end) | tostring
      | select(publish_loopback | not) | f("port published on all interfaces"; "appPort"))
  ' "$file")"; then
    red "ERROR: the check could not run (jq failed): $file"
    return 1
  fi
  local bad=0 ref refs dir path opts
  report "$file" "$findings" || bad=1
  # The image build runs on the host's Docker: its context and Dockerfile
  # must lie in the repository (paths are relative to devcontainer.json),
  # and no build option may reach host resources.
  dir="$(cd -- "$(dirname -- "$file")" && pwd -P)" || { red "ERROR: the check could not run (no folder for $file)."; return 1; }
  if ! refs="$(jq -r 'if (.build | type) == "object" then (.build.context // "."), (.build.dockerfile // empty) else empty end | tostring' "$file")" \
     || ! opts="$(jq -r '(.build.options // []) | map(tostring) | join(" ")' "$file")"; then
    red "ERROR: the check could not run (jq failed): $file"
    return 1
  fi
  while IFS= read -r ref; do
    [ -n "$ref" ] || continue
    ref="${ref//\$\{localWorkspaceFolder\}/$repo_root}"
    case "$ref" in
      *\$\{*) path="" ;;
      /*) path="$(realpath -m -- "$ref")" ;;
      *) path="$(realpath -m -- "$dir/$ref")" ;;
    esac
    if [ -z "$path" ] || { [ "$path" != "$repo_root" ] && [[ "$path" != "$repo_root"/* ]]; }; then
      red "BLOCKED (host-run configuration, host path outside the repository): $file: build"
      bad=1
    fi
  done <<<"$refs"
  if [[ " $opts " =~ \ --?(build-context|ssh|secret|allow)([=\ ]) ]] || [[ " $opts " =~ \ --network[=\ ]host\  ]]; then
    red "BLOCKED (host-run configuration, build option that reaches the host): $file: build.options"
    bad=1
  fi
  # A Compose-based dev container: its Compose files run on the host too.
  if ! refs="$(jq -r '(.dockerComposeFile // empty) | if type == "array" then .[] else . end | tostring' "$file")"; then
    red "ERROR: the check could not run (jq failed): $file"
    return 1
  fi
  while IFS= read -r ref; do
    [ -n "$ref" ] || continue
    case "$ref" in /*) ;; *) ref="$(dirname -- "$file")/$ref" ;; esac
    check_compose "$ref" || bad=1
  done <<<"$refs"
  return "$bad"
}

# ---------------------------------------------------------------------
# Compose: the effective configuration as JSON
# ---------------------------------------------------------------------
check_compose_json() {
  local label="$1" json="$2" findings
  if ! findings="$(jq -r --arg root "$repo_root" "$jq_lib"'
    ((.services // {}) | to_entries[] | .key as $s | .value as $v
      | (if $v.privileged == true then f("privileged container"; "service " + $s) else empty end),
        (if $v.network_mode == "host" then f("host networking"; "service " + $s) else empty end),
        (["pid", "ipc", "uts", "userns_mode", "cgroup"][] as $ns | select($v[$ns] == "host") | f("host namespace"; "service " + $s)),
        (if (($v.cap_add // []) | length) > 0 then f("added Linux capability"; "service " + $s) else empty end),
        (($v.security_opt // [])[] | select(bad_secopt) | f("weakened security option"; "service " + $s)),
        (if (($v.devices // []) | length) > 0 then f("host device"; "service " + $s) else empty end),
        (($v.volumes // [])[]
          | if (.source | docker_sock) or (.target | docker_sock) then f("Docker socket mount"; "service " + $s)
            elif .type == "bind" and ((.source | inside($root)) | not) then f("host path outside the repository"; "service " + $s)
            else empty end),
        (($v.ports // [])[] | select(((.host_ip // "") | loopback) | not)
          | f("port published on all interfaces"; "service " + $s)),
        (($v.env_file // []) | (if type == "array" then .[] else . end) | (if type == "object" then .path else . end)
          | select((inside($root)) | not) | f("host path outside the repository"; "service " + $s + " env_file")),
        (($v.build // null) | if type == "object" then
            ((.context // empty), ((.additional_contexts // {}) | .[]?))
            | select(local_path) | select((inside($root)) | not)
            | f("host path outside the repository"; "service " + $s + " build context")
          elif type == "string" then select(local_path) | select((inside($root)) | not)
            | f("host path outside the repository"; "service " + $s + " build context")
          else empty end)),
    ((.volumes // {}) | to_entries[] | select(.value.driver_opts.device != null)
      | select(((.value.driver_opts.device | inside($root)) | not) or (.value.driver_opts.device | docker_sock))
      | f("host path outside the repository"; "volume " + .key)),
    (((.secrets // {}), (.configs // {})) | to_entries[] | select(.value.file != null)
      | select((.value.file | inside($root)) | not)
      | f("host path outside the repository"; "secret or config " + .key)),
    ((.networks // {}) | to_entries[] | select(.value.driver == "host" or .value.name == "host" or .key == "host")
      | f("host networking"; "network " + .key))
  ' "$json")"; then
    red "ERROR: the check could not run (jq failed): $label"
    return 1
  fi
  report "$label" "$findings"
}

# The env_file paths a Compose file names, read from the file itself:
# "docker compose config" reads those files into the environment and
# drops the paths, so the rendered configuration cannot show them. A
# relative path is relative to the file's folder.
check_compose_source() {
  local file="$1" dir findings
  if ! dir="$(cd -- "$(dirname -- "$file")" && pwd -P)" || ! yq -o=json -I=0 'explode(.)' "$file" >"$tmp/compose-source.json" 2>/dev/null; then
    red "BLOCKED (host-run configuration, not valid YAML): $file"
    return 1
  fi
  if ! findings="$(jq -r --arg root "$repo_root" --arg dir "$dir" "$jq_lib"'
    select(type == "object") | (.services // {}) | to_entries[] | .key as $s
    | (.value.env_file // []) | (if type == "array" then .[] else . end) | (if type == "object" then .path else . end)
    | (if type == "string" and (startswith("/") | not) and (test("^[~$]") | not) then $dir + "/" + . else . end)
    | select((inside($root)) | not) | f("host path outside the repository"; "service " + $s + " env_file")
  ' "$tmp/compose-source.json")"; then
    red "ERROR: the check could not run (jq failed): $file"
    return 1
  fi
  report "$file" "$findings"
}

check_compose() {
  local file="$1" out="$tmp/compose.json" dir base o f
  local -a files=(-f "$file")
  need docker "--compose (the effective configuration comes from docker compose config)"
  # Render what "docker compose up" in that folder would run: the file,
  # the override file Compose merges by default, and every profile.
  dir="$(dirname -- "$file")"
  base="$(basename -- "$file")"
  for o in "${base%.*}.override.yaml" "${base%.*}.override.yml"; do
    [ -f "$dir/$o" ] && files+=(-f "$dir/$o")
  done
  # Their env_file paths first: rendering reads those files.
  for f in "${files[@]}"; do
    [ "$f" = -f ] || check_compose_source "$f" || return 1
  done
  # The effective configuration can hold interpolated values; it is
  # written only to a private temporary file and never printed.
  if ! env -u COMPOSE_FILE -u COMPOSE_PROFILES docker compose "${files[@]}" --profile '*' config --format json >"$out" 2>"$tmp/compose.err"; then
    red "BLOCKED (host-run configuration, docker compose config failed): $file"
    return 1
  fi
  check_compose_json "$file" "$out"
}

# ---------------------------------------------------------------------
# Kubernetes manifests: Baseline and Restricted Pod Security Standards
# (kubernetes.io/docs/concepts/security/pod-security-standards/)
# ---------------------------------------------------------------------
check_manifests() {
  local label="$1" file="$2" findings
  if ! yq -o=json -I=0 '.' "$file" >"$tmp/manifests.json" 2>/dev/null; then
    red "BLOCKED (host-run configuration, not valid YAML): $label"
    return 1
  fi
  if ! findings="$(jq -r "$jq_lib"'
    def podspec:
      if .kind == "Pod" then .spec
      elif (.kind | IN("Deployment", "StatefulSet", "DaemonSet", "ReplicaSet", "ReplicationController", "Job")) then .spec.template.spec
      elif .kind == "CronJob" then .spec.jobTemplate.spec.template.spec
      elif .kind == "PodTemplate" then .template.spec
      elif .kind == "ScaledJob" then .spec.jobTargetRef.template.spec
      else null end;
    def safe_sysctls: ["kernel.shm_rmid_forced", "net.ipv4.ip_local_port_range", "net.ipv4.ip_unprivileged_port_start", "net.ipv4.tcp_syncookies", "net.ipv4.ping_group_range", "net.ipv4.ip_local_reserved_ports", "net.ipv4.tcp_keepalive_time", "net.ipv4.tcp_fin_timeout", "net.ipv4.tcp_keepalive_intvl", "net.ipv4.tcp_keepalive_probes", "net.ipv4.tcp_rmem", "net.ipv4.tcp_wmem", "net.ipv4.tcp_slow_start_after_idle", "net.ipv4.tcp_notsent_lowat"];
    def allowed_volume_keys: ["configMap", "csi", "downwardAPI", "emptyDir", "ephemeral", "persistentVolumeClaim", "projected", "secret"];
    def selinux_types: ["", "container_t", "container_init_t", "container_kvm_t", "container_engine_t"];
    select(type == "object")
    | (podspec) as $p
    | select($p != null)
    | "\(.kind)/\(.metadata.name // "?")" as $obj
    | ($p.securityContext // {}) as $psc
    | (
        (if $p.hostNetwork == true then f("host networking"; $obj) else empty end),
        (if $p.hostPID == true or $p.hostIPC == true then f("host namespace"; $obj) else empty end),
        (if $psc.windowsOptions.hostProcess == true then f("privileged container (hostProcess)"; $obj) else empty end),
        (($p.volumes // [])[]
          | if .hostPath != null then f("host path volume"; $obj + " volume " + (.name // "?"))
            elif ([keys[] | select(. != "name")] | all(IN(allowed_volume_keys[]))) | not then f("volume type not allowed by Restricted"; $obj + " volume " + (.name // "?"))
            else empty end),
        (if ($psc.appArmorProfile.type // "RuntimeDefault") | IN("RuntimeDefault", "Localhost") | not then f("AppArmor profile overridden"; $obj) else empty end),
        ((.metadata.annotations // {}) | to_entries[] | select(.key | startswith("container.apparmor.security.beta.kubernetes.io/"))
          | select((.value == "runtime/default" or (.value | startswith("localhost/"))) | not) | f("AppArmor profile overridden"; $obj)),
        (if ($psc.seLinuxOptions.type // "") | IN(selinux_types[]) | not then f("SELinux type not allowed"; $obj) else empty end),
        (if ($psc.seLinuxOptions.user // "") != "" or ($psc.seLinuxOptions.role // "") != "" then f("SELinux user or role set"; $obj) else empty end),
        (if $psc.seccompProfile.type == "Unconfined" then f("seccomp Unconfined"; $obj) else empty end),
        (if $psc.runAsUser == 0 then f("runs as root (runAsUser 0)"; $obj) else empty end),
        (($psc.sysctls // [])[] | select((.name | IN(safe_sysctls[])) | not) | f("unsafe sysctl"; $obj)),
        ((($p.containers // []) + ($p.initContainers // []) + ($p.ephemeralContainers // []))[]
          | ($obj + " container " + (.name // "?")) as $c
          | (.securityContext // {}) as $sc
          | (if $sc.privileged == true then f("privileged container"; $c) else empty end),
            (if $sc.windowsOptions.hostProcess == true then f("privileged container (hostProcess)"; $c) else empty end),
            (if ($sc.allowPrivilegeEscalation == false) | not then f("allowPrivilegeEscalation not false"; $c) else empty end),
            (if (if $sc.runAsNonRoot == null then $psc.runAsNonRoot else $sc.runAsNonRoot end) != true then f("runAsNonRoot not true"; $c) else empty end),
            (if $sc.runAsUser == 0 then f("runs as root (runAsUser 0)"; $c) else empty end),
            (if ($sc.seccompProfile.type // $psc.seccompProfile.type // "") | IN("RuntimeDefault", "Localhost") | not then f("seccomp profile not RuntimeDefault or Localhost"; $c) else empty end),
            (if (($sc.capabilities.drop // []) | index("ALL")) == null then f("capabilities do not drop ALL"; $c) else empty end),
            (($sc.capabilities.add // [])[] | select(. != "NET_BIND_SERVICE") | f("added Linux capability"; $c)),
            (if ($sc.procMount // "Default") != "Default" then f("procMount not Default"; $c) else empty end),
            (if ($sc.appArmorProfile.type // "RuntimeDefault") | IN("RuntimeDefault", "Localhost") | not then f("AppArmor profile overridden"; $c) else empty end),
            (if ($sc.seLinuxOptions.type // "") | IN(selinux_types[]) | not then f("SELinux type not allowed"; $c) else empty end),
            (if ($sc.seLinuxOptions.user // "") != "" or ($sc.seLinuxOptions.role // "") != "" then f("SELinux user or role set"; $c) else empty end),
            ((.ports // [])[] | select((.hostPort // 0) != 0) | f("host port"; $c)),
            ([.livenessProbe, .readinessProbe, .startupProbe, .lifecycle.postStart, .lifecycle.preStop][]
              | select(. != null) | select(((.httpGet.host // "") != "") or ((.tcpSocket.host // "") != ""))
              | f("probe or lifecycle hook sets host"; $c)))
      )
  ' "$tmp/manifests.json")"; then
    red "ERROR: the check could not run (jq failed): $label"
    return 1
  fi
  report "$label" "$findings"
}

# ---------------------------------------------------------------------
# Helm charts: template scan, then install and upgrade renderings
# ---------------------------------------------------------------------
# Template functions whose output differs between renderings or depends
# on the cluster or network.
# A function name not preceded by a dot or $ (so .Values.x.random and
# $now are fields and variables, not calls), or .Capabilities.
helm_nondeterministic='(^|[^A-Za-z0-9_.$])(lookup|getHostByName|rand[A-Za-z]*|shuffle|uuidv4|genPrivateKey|genCA|genCAWithKey|genSelfSignedCert|genSelfSignedCertWithKey|genSignedCert|genSignedCertWithKey|bcrypt|htpasswd|now|ago|encryptAES)([^A-Za-z0-9_]|$)|[.]Capabilities([^A-Za-z0-9_]|$)'

# Template actions of one file: the code between {{ and }}, outside
# string literals ("..." and `...`), with {{/* comments */}} dropped.
# Exit 0 if an action matches RE, 1 if none does (2 is an awk error).
# shellcheck disable=SC2016  # an awk program
helm_actions_awk='
  { s = s $0 " " }
  END {
    len = length(s); i = 1; found = 0
    while (i <= len && !found) {
      if (substr(s, i, 2) != "{{") { i++; continue }
      i += 2
      k = i
      while (substr(s, k, 1) == "-" || substr(s, k, 1) == " " || substr(s, k, 1) == "\t") k++
      if (substr(s, k, 2) == "/*") {
        e = index(substr(s, k + 2), "*/")
        if (e == 0) break
        i = k + 2 + e + 1
        continue
      }
      a = ""; q = ""
      while (i <= len) {
        c = substr(s, i, 1)
        if (q != "") {
          if (q == "\"" && c == "\\") { i += 2; continue }
          if (c == q) q = ""
          i++; continue
        }
        if (c == "\"" || c == "`") { q = c; a = a " "; i++; continue }
        if (substr(s, i, 2) == "}}") { i += 2; break }
        a = a c; i++
      }
      if (a ~ RE) found = 1
    }
    exit (found ? 0 : 1)
  }'

check_helm_chart() {
  local spec="$1" chart values bad=0 f mode
  local -a vargs=()
  chart="${spec%%|*}"
  values="${spec#*|}"
  if [ -n "$values" ]; then
    IFS=, read -r -a vfiles <<< "$values"
    for f in "${vfiles[@]}"; do vargs+=(--values "$f"); done
  fi
  if [ ! -f "$chart/Chart.yaml" ]; then
    red "BLOCKED (host-run configuration, not a Helm chart): $chart"
    return 1
  fi
  # Template actions only ({{ ... }}), so prose such as "now" in a value
  # or a comment does not count. Every text file in the chart: Helm
  # renders any file under templates/ whatever its extension, and tpl
  # can render a file read with .Files. A symlink (the chart loader
  # follows it) and a binary file under templates/ block; other binary
  # files are skipped. Each step writes a file and its status is
  # checked, so a failure can never read as "no match".
  if ! find "$chart" -type l -print0 >"$tmp/links" || ! find "$chart" -type f -print0 >"$tmp/templates"; then
    red "ERROR: the check could not run (listing the chart files failed): $chart"
    return 1
  fi
  if [ -s "$tmp/links" ]; then
    red "BLOCKED (host-run configuration, symlink in a Helm chart): $chart"
    bad=1
  fi
  while IFS= read -r -d '' f; do
    local rc=0
    if [ "$(head -c 8000 "$f" | tr -dc '\000' | wc -c)" -gt 0 ]; then
      case "$f" in
        "$chart"/templates/*) red "BLOCKED (host-run configuration, binary file under templates/): $f"; bad=1 ;;
      esac
      continue
    fi
    awk -v RE="$helm_nondeterministic" "$helm_actions_awk" "$f" || rc=$?
    case "$rc" in
      0) red "BLOCKED (host-run configuration, template function that differs between check and install): $f"; bad=1 ;;
      1) ;;
      *) red "ERROR: the check could not run (scanning the template failed): $f"; return 1 ;;
    esac
  done <"$tmp/templates"
  need helm "--helm-chart"
  for mode in install upgrade; do
    local -a extra=()
    [ "$mode" = upgrade ] && extra=(--is-upgrade)
    if ! helm template breaking-b-check "$chart" "${vargs[@]+"${vargs[@]}"}" "${extra[@]+"${extra[@]}"}" >"$tmp/helm-$mode.yaml" 2>"$tmp/helm.err"; then
      red "BLOCKED (host-run configuration, helm template failed for the $mode rendering): $chart"
      bad=1
      continue
    fi
    check_manifests "$chart ($mode rendering)" "$tmp/helm-$mode.yaml" || bad=1
  done
  return "$bad"
}

# ---------------------------------------------------------------------
# kind cluster configuration
# ---------------------------------------------------------------------
check_kind() {
  local file="$1" findings
  if ! yq -o=json -I=0 '.' "$file" >"$tmp/kind.json" 2>/dev/null; then
    red "BLOCKED (host-run configuration, not valid YAML): $file"
    return 1
  fi
  if ! findings="$(jq -r --arg root "$repo_root" "$jq_lib"'
    select(type == "object")
    | ((.nodes // [])[] | (.role // "node") as $n
        | ((.extraMounts // [])[]
            | if (.hostPath | docker_sock) or (.containerPath | docker_sock) then f("Docker socket mount"; "node " + $n)
              elif (.hostPath | inside($root)) | not then f("host path outside the repository"; "node " + $n)
              else empty end),
          ((.extraPortMappings // [])[] | select(((.listenAddress // "0.0.0.0") | loopback) | not)
            | f("port published on all interfaces"; "node " + $n))),
      (if ((.networking.apiServerAddress // "127.0.0.1") | loopback) | not then f("API server listens beyond loopback"; "networking") else empty end)
  ' "$tmp/kind.json")"; then
    red "ERROR: the check could not run (jq failed): $file"
    return 1
  fi
  report "$file" "$findings"
}

# ---------------------------------------------------------------------
# Discovery: every host-run file in the repository (tracked or not
# ignored), when no inputs are given.
# ---------------------------------------------------------------------
if [ "$discover" -eq 1 ]; then
  cd -- "$repo_root"
  # Fail closed: a listing or a probe that cannot run blocks.
  if ! git ls-files -z --cached --others --exclude-standard >"$tmp/files"; then
    red "ERROR: the check could not run (git could not list the files of $repo_root)."
    exit 1
  fi
  while IFS= read -r -d '' f; do
    case "$f" in
      .devcontainer.json|.devcontainer/devcontainer.json|.devcontainer/*/devcontainer.json)
        inputs+=(devcontainer "$repo_root/$f") ;;
      compose.yaml|compose.yml|docker-compose.yaml|docker-compose.yml|*/compose.yaml|*/compose.yml|*/docker-compose.yaml|*/docker-compose.yml)
        inputs+=(compose "$repo_root/$f") ;;
      */Chart.yaml|Chart.yaml)
        # A chart that needs deployment values is rendered with each of the
        # values files it keeps for its tests (tests/values-*.yaml).
        chart="$repo_root/$(dirname "$f")"
        found=0
        for v in "$chart"/tests/values-*.yaml; do
          [ -f "$v" ] || continue
          inputs+=(helm-chart "$chart|$v")
          found=1
        done
        [ "$found" -eq 1 ] || inputs+=(helm-chart "$chart|") ;;
      *.yaml|*.yml)
        # A kind configuration names its kind and API group; the kind
        # check then parses it (an unparsable one blocks there).
        rc=0
        grep -Eq '^[[:space:]]*kind:[[:space:]]*.?Cluster' "$f" || rc=$?
        [ "$rc" -eq 0 ] && { grep -Eq 'kind\.x-k8s\.io/' "$f" || rc=$?; }
        case "$rc" in
          0) inputs+=(kind "$repo_root/$f") ;;
          1) ;;
          *) red "ERROR: the check could not run (could not read $f)."; exit 1 ;;
        esac ;;
    esac
  done <"$tmp/files"
  if [ "${#inputs[@]}" -eq 0 ]; then
    info "check-host-config: no host-run configuration found."
    exit 0
  fi
fi

failed=0
checked=0
set -- "${inputs[@]}"
while [ "$#" -gt 0 ]; do
  kind="$1" arg="$2"
  shift 2
  case "$kind" in
    devcontainer) check_devcontainer "$arg" || failed=1 ;;
    compose)      check_compose "$arg" || failed=1 ;;
    compose-source) check_compose_source "$arg" || failed=1 ;;
    compose-json) check_compose_json "$arg" "$arg" || failed=1 ;;
    manifests)    check_manifests "$arg" "$arg" || failed=1 ;;
    helm-chart)   check_helm_chart "$arg" || failed=1 ;;
    kind)         check_kind "$arg" || failed=1 ;;
  esac
  checked=$((checked + 1))
done
if [ "$failed" -eq 0 ]; then
  info "check-host-config: $checked input(s) passed."
fi
exit "$failed"
