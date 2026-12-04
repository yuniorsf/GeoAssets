{{- define "geoassets-gateway.fullname" -}}
{{- .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "geoassets-gateway.selectorLabels" -}}
app.kubernetes.io/name: geoassets-gateway
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "geoassets-gateway.labels" -}}
{{ include "geoassets-gateway.selectorLabels" . }}
app.kubernetes.io/component: gateway
app.kubernetes.io/part-of: geoassets
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end -}}

{{- define "geoassets-gateway.serviceAccountName" -}}
{{- if .Values.serviceAccount.create -}}
{{ .Values.serviceAccount.name | default (include "geoassets-gateway.fullname" .) }}
{{- else -}}
{{ .Values.serviceAccount.name | default "default" }}
{{- end -}}
{{- end -}}

{{- define "geoassets-gateway.image" -}}
{{- $repository := required "image.repository is required" .Values.image.repository -}}
{{- if .Values.image.digest -}}
{{ $repository }}@{{ .Values.image.digest }}
{{- else -}}
{{ $repository }}:{{ required "image.tag (or image.digest) is required" .Values.image.tag }}
{{- end -}}
{{- end -}}

{{- define "geoassets-gateway.observabilityEnv" -}}
- name: Observability__ServiceName
  value: {{ .Values.observability.serviceName | default (include "geoassets-gateway.fullname" .) | quote }}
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
{{- define "geoassets-gateway.topologySpreadConstraints" -}}
{{- $constraints := list -}}
{{- range .Values.topologySpreadConstraints -}}
{{- $constraint := deepCopy . -}}
{{- if not $constraint.labelSelector -}}
{{- $_ := set $constraint "labelSelector" (dict "matchLabels" (fromYaml (include "geoassets-gateway.selectorLabels" $))) -}}
{{- end -}}
{{- $constraints = append $constraints $constraint -}}
{{- end -}}
{{- toYaml $constraints -}}
{{- end -}}

{{/* Cors:AllowedOrigins from index 0, filling at least the two slots appsettings.json uses, so its development origins
     never stay listed next to the configured ones. */}}
{{- define "geoassets-gateway.corsEnv" -}}
{{- $origins := .Values.cors.allowedOrigins -}}
{{- if $origins -}}
{{- $count := max 2 (len $origins) -}}
{{- range $i := until (int $count) }}
{{- $origin := first $origins }}
{{- if lt $i (len $origins) }}{{ $origin = index $origins $i }}{{ end }}
- name: Cors__AllowedOrigins__{{ $i }}
  value: {{ $origin | quote }}
{{- end }}
{{- end -}}
{{- end -}}
