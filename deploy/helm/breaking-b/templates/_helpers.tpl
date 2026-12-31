{{/* The release's name: every object is named after it. */}}
{{- define "bb.name" -}}
{{- .Release.Name | trunc 40 | trimSuffix "-" -}}
{{- end -}}

{{/* Labels on every object; "bb.labels" takes (dict "root" $ "component" "api"). */}}
{{- define "bb.labels" -}}
app.kubernetes.io/name: breaking-b
app.kubernetes.io/instance: {{ .root.Release.Name }}
app.kubernetes.io/component: {{ .component }}
app.kubernetes.io/version: {{ .root.Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .root.Release.Service }}
helm.sh/chart: {{ printf "%s-%s" .root.Chart.Name .root.Chart.Version }}
{{- end -}}

{{- define "bb.selector" -}}
app.kubernetes.io/name: breaking-b
app.kubernetes.io/instance: {{ .root.Release.Name }}
app.kubernetes.io/component: {{ .component }}
{{- end -}}

{{/* The application image, by digest when one is set (SEC-13). */}}
{{- define "bb.image" -}}
{{- $tag := default .Chart.AppVersion .Values.image.tag -}}
{{- if .Values.image.digest -}}
{{ .Values.image.repository }}:{{ $tag }}@{{ .Values.image.digest }}
{{- else -}}
{{ .Values.image.repository }}:{{ $tag }}
{{- end -}}
{{- end -}}

{{/* Restricted Pod Security for every pod (SEC-08). */}}
{{- define "bb.podSecurity" -}}
runAsNonRoot: true
seccompProfile:
  type: RuntimeDefault
{{- end -}}

{{/*
The application image's pods: its user (APP_UID), whose group owns mounted
secrets and the archive claim.
*/}}
{{- define "bb.appPodSecurity" -}}
{{ include "bb.podSecurity" . }}
runAsUser: 1654
runAsGroup: 1654
fsGroup: 1654
{{- end -}}

{{- define "bb.containerSecurity" -}}
allowPrivilegeEscalation: false
capabilities:
  drop: [ALL]
readOnlyRootFilesystem: true
runAsNonRoot: true
{{- end -}}

{{/* Pod labels for Workload ID; "bb.identityLabels" takes (dict "root" $ "unit" "api"). */}}
{{- define "bb.identityLabels" -}}
{{- if and .root.Values.workloadIdentity.enabled (index .root.Values.workloadIdentity.clientIds .unit) }}
azure.workload.identity/use: "true"
{{- end }}
{{- end -}}

{{/*
The database connection for a unit (IAM-08, SEC-14, LOC-03): the string, how
it signs in and, for password files, where the file is mounted.
"bb.databaseEnv" takes (dict "root" $ "unit" "api" "login" "api" "pool" 15).
*/}}
{{- define "bb.databaseEnv" -}}
{{- $db := .root.Values.database -}}
{{- $login := index $db.logins .login -}}
- name: ConnectionStrings__Database
  value: {{ printf "Host=%s;Port=%d;Database=%s;Username=%s;SSL Mode=%s;Maximum Pool Size=%d" $db.host (int $db.port) $db.name $login.name $db.sslMode (int .pool) | quote }}
- name: Database__Authentication
  value: {{ $db.authentication | quote }}
{{- if eq $db.authentication "PasswordFile" }}
- name: Database__PasswordFile
  value: /run/breakingb/database/password
{{- end }}
{{- end -}}

{{- define "bb.databaseVolume" -}}
{{- if eq .root.Values.database.authentication "PasswordFile" }}
- name: database-password
  secret:
    secretName: {{ required "database.passwordSecret is required with PasswordFile" .root.Values.database.passwordSecret }}
    defaultMode: 0400
    items:
      - key: {{ .login }}
        path: password
{{- end }}
{{- end -}}

{{- define "bb.databaseMount" -}}
{{- if eq .root.Values.database.authentication "PasswordFile" }}
- name: database-password
  mountPath: /run/breakingb/database
  readOnly: true
{{- end }}
{{- end -}}

{{/* Settings every unit of the application image shares. */}}
{{- define "bb.commonEnv" -}}
- name: ASPNETCORE_ENVIRONMENT
  value: {{ .Values.environment | quote }}
- name: DOTNET_ENVIRONMENT
  value: {{ .Values.environment | quote }}
- name: OTEL_EXPORTER_OTLP_METRICS_ENDPOINT
  value: {{ printf "http://%s-prometheus:9090/api/v1/otlp/v1/metrics" (include "bb.name" .) | quote }}
{{- with .Values.sourceUrl }}
- name: Build__SourceUrl
  value: {{ . | quote }}
{{- end }}
{{- with .Values.publicUrl }}
- name: Notifications__AppUrl
  value: {{ . | quote }}
{{- end }}
{{- with .Values.foundry.endpoint }}
- name: Foundry__Endpoint
  value: {{ . | quote }}
- name: Foundry__Credential
  value: WorkloadIdentity
{{- end }}
{{- with .Values.foundry.region }}
- name: Foundry__Region
  value: {{ . | quote }}
{{- end }}
{{- with .Values.foundry.deploymentType }}
- name: Foundry__DeploymentType
  value: {{ . | quote }}
{{- end }}
{{- with .Values.foundry.runtimeObjectId }}
- name: Foundry__RuntimeObjectId
  value: {{ . | quote }}
{{- end }}
{{- range $role, $settings := .Values.foundry.roles }}
{{- range $key, $value := $settings }}
- name: {{ printf "Foundry__Roles__%s__%s" $role ($key | title) }}
  value: {{ $value | quote }}
{{- end }}
{{- end }}
{{- end -}}

{{/* A writable /tmp for read-only root file systems. */}}
{{- define "bb.tmpVolume" -}}
- name: tmp
  emptyDir:
    sizeLimit: 1Gi
{{- end -}}

{{- define "bb.tmpMount" -}}
- name: tmp
  mountPath: /tmp
{{- end -}}

{{/* The archive volume: "bb.archiveVolume" takes (dict "root" $ "write" true). */}}
{{- define "bb.archiveVolume" -}}
- name: archive
  persistentVolumeClaim:
{{- if eq .root.Values.archive.type "azureBlob" }}
    claimName: {{ printf "%s-archive-%s" (include "bb.name" .root) (ternary "writer" "reader" .write) }}
{{- else }}
    claimName: {{ printf "%s-archive" (include "bb.name" .root) }}
{{- end }}
    readOnly: {{ not .write }}
{{- end -}}

{{/* The scaler's connection, for KEDA's postgresql triggers. */}}
{{- define "bb.scalerConnection" -}}
host: {{ .Values.database.host | quote }}
port: {{ .Values.database.port | quote }}
userName: {{ .Values.database.logins.scaler.name | quote }}
dbName: {{ .Values.database.name | quote }}
sslmode: {{ ternary "require" "disable" (eq .Values.database.authentication "Entra") | quote }}
{{- end -}}

{{/*
The pod of an ingest run (ARC-02): "bb.ingestPod" takes (dict "root" $
"args" (list "ingest" "check")). It writes the archive.
*/}}
{{- define "bb.ingestPod" -}}
{{- $root := .root -}}
metadata:
  labels:
    {{- include "bb.selector" (dict "root" $root "component" "ingest") | nindent 4 }}
    {{- include "bb.identityLabels" (dict "root" $root "unit" "ingest") | nindent 4 }}
spec:
  serviceAccountName: {{ include "bb.name" $root }}-ingest
  automountServiceAccountToken: false
  restartPolicy: Never
  securityContext:
    {{- include "bb.appPodSecurity" $root | nindent 4 }}
  containers:
    - name: ingest
      image: {{ include "bb.image" $root | quote }}
      imagePullPolicy: {{ $root.Values.image.pullPolicy }}
      command: [dotnet, BreakingB.Worker.dll]
      args: {{ toJson .args }}
      env:
        {{- include "bb.commonEnv" $root | nindent 8 }}
        {{- include "bb.databaseEnv" (dict "root" $root "login" "ingest" "pool" $root.Values.database.pool.ingest) | nindent 8 }}
        - name: Archive__Directory
          value: /var/lib/breakingb/archive
      resources:
        {{- toYaml $root.Values.ingest.resources | nindent 8 }}
      securityContext:
        {{- include "bb.containerSecurity" $root | nindent 8 }}
      volumeMounts:
        {{- include "bb.tmpMount" $root | nindent 8 }}
        {{- include "bb.databaseMount" (dict "root" $root) | nindent 8 }}
        - name: archive
          mountPath: /var/lib/breakingb/archive
  volumes:
    {{- include "bb.tmpVolume" $root | nindent 4 }}
    {{- include "bb.databaseVolume" (dict "root" $root "login" "ingest") | nindent 4 }}
    {{- include "bb.archiveVolume" (dict "root" $root "write" true) | nindent 4 }}
{{- end -}}
