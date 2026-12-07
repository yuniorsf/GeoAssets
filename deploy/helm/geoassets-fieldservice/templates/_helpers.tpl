{{- define "geoassets-fieldservice.fullname" -}}
{{- .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "geoassets-fieldservice.selectorLabels" -}}
app.kubernetes.io/name: geoassets-fieldservice
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "geoassets-fieldservice.labels" -}}
{{ include "geoassets-fieldservice.selectorLabels" . }}
multitenancy.geoassets.io/mode: {{ .Values.multiTenancy.mode }}
{{- with .Values.multiTenancy.tenantName }}
multitenancy.geoassets.io/tenant: {{ . }}
{{- end }}
app.kubernetes.io/component: field-service
app.kubernetes.io/part-of: geoassets
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end -}}

{{- define "geoassets-fieldservice.serviceAccountName" -}}
{{- if .Values.serviceAccount.create -}}
{{ .Values.serviceAccount.name | default (include "geoassets-fieldservice.fullname" .) }}
{{- else -}}
{{ .Values.serviceAccount.name | default "default" }}
{{- end -}}
{{- end -}}

{{- define "geoassets-fieldservice.image" -}}
{{- $repository := required "image.repository is required" .Values.image.repository -}}
{{- if .Values.image.digest -}}
{{ $repository }}@{{ .Values.image.digest }}
{{- else -}}
{{ $repository }}:{{ required "image.tag (or image.digest) is required" .Values.image.tag }}
{{- end -}}
{{- end -}}

{{- define "geoassets-fieldservice.secretName" -}}
{{- required "secret.name is required: an existing Secret with the connection string and the service-caller client secret (see README.md \"Secrets\")" .Values.secret.name -}}
{{- end -}}

{{- define "geoassets-fieldservice.observabilityEnv" -}}
- name: Observability__ServiceName
  value: {{ .Values.observability.serviceName | default (include "geoassets-fieldservice.fullname" .) | quote }}
- name: Observability__ServiceVersion
  value: {{ .Values.observability.serviceVersion | default .Chart.AppVersion | quote }}
- name: Observability__ExportEnabled
  value: {{ .Values.observability.exportEnabled | default false | quote }}
{{- with .Values.observability.otlpEndpoint }}
- name: Observability__Otlp__Endpoint
  value: {{ . | quote }}
- name: Observability__Otlp__Protocol
  value: {{ $.Values.observability.otlpProtocol | quote }}
{{- end }}
{{- end -}}

{{/* topologySpreadConstraints with this release's selector added where a constraint names none. */}}
{{- define "geoassets-fieldservice.topologySpreadConstraints" -}}
{{- $constraints := list -}}
{{- range .Values.topologySpreadConstraints -}}
{{- $constraint := deepCopy . -}}
{{- if not $constraint.labelSelector -}}
{{- $_ := set $constraint "labelSelector" (dict "matchLabels" (fromYaml (include "geoassets-fieldservice.selectorLabels" $))) -}}
{{- end -}}
{{- $constraints = append $constraints $constraint -}}
{{- end -}}
{{- toYaml $constraints -}}
{{- end -}}

{{/* Database migrations (XD01-554): the hook Jobs' labels — never the Deployment's selector labels, so a migration
pod is no endpoint of the Service, no PodDisruptionBudget member and outside the release's NetworkPolicy. */}}
{{- define "geoassets-fieldservice.migrationsSelectorLabels" -}}
app.kubernetes.io/name: geoassets-fieldservice-migrations
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "geoassets-fieldservice.migrationsLabels" -}}
{{ include "geoassets-fieldservice.migrationsSelectorLabels" . }}
app.kubernetes.io/component: migrations
app.kubernetes.io/part-of: geoassets
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end -}}

{{- define "geoassets-fieldservice.migrationsServiceAccountName" -}}
{{- if .Values.migrations.serviceAccount.create -}}
{{ .Values.migrations.serviceAccount.name | default (printf "%s-migrations" (include "geoassets-fieldservice.fullname" .) | trunc 63 | trimSuffix "-") }}
{{- else -}}
{{ .Values.migrations.serviceAccount.name | default "default" }}
{{- end -}}
{{- end -}}

{{/* The migration image: built with the release's app images (deploy/migrations/Dockerfile), the app's tag by default. */}}
{{- define "geoassets-fieldservice.migrationsImage" -}}
{{- $image := .Values.migrations.image -}}
{{- $repository := required "migrations.image.repository is required (the migration image, deploy/migrations/Dockerfile), or set migrations.enabled: false" $image.repository -}}
{{- if $image.digest -}}
{{ $repository }}@{{ $image.digest }}
{{- else -}}
{{ $repository }}:{{ required "migrations.image.tag (or migrations.image.digest) is required when image.tag is not set" ($image.tag | default .Values.image.tag) }}
{{- end -}}
{{- end -}}
