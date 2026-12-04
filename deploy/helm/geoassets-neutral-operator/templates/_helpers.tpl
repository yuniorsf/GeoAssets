{{- define "geoassets-neutral-operator.fullname" -}}
{{- .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "geoassets-neutral-operator.selectorLabels" -}}
app.kubernetes.io/name: geoassets-neutral-operator
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "geoassets-neutral-operator.labels" -}}
{{ include "geoassets-neutral-operator.selectorLabels" . }}
app.kubernetes.io/component: neutral-operator
app.kubernetes.io/part-of: geoassets
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end -}}

{{- define "geoassets-neutral-operator.serviceAccountName" -}}
{{- if .Values.serviceAccount.create -}}
{{ .Values.serviceAccount.name | default (include "geoassets-neutral-operator.fullname" .) }}
{{- else -}}
{{ .Values.serviceAccount.name | default "default" }}
{{- end -}}
{{- end -}}

{{- define "geoassets-neutral-operator.image" -}}
{{- $repository := required "image.repository is required" .Values.image.repository -}}
{{- if .Values.image.digest -}}
{{ $repository }}@{{ .Values.image.digest }}
{{- else -}}
{{ $repository }}:{{ required "image.tag (or image.digest) is required" .Values.image.tag }}
{{- end -}}
{{- end -}}

{{- define "geoassets-neutral-operator.secretName" -}}
{{- required "secret.name is required: an existing Secret with the connection string and the service-caller client secret (see README.md \"Secrets\")" .Values.secret.name -}}
{{- end -}}

{{/* The workflow broker's settings (Workflow:Outbox:Transport and its client options). */}}
{{- define "geoassets-neutral-operator.brokerEnv" -}}
{{- $transport := .Values.broker.transport -}}
{{- if not (has $transport (list "None" "ServiceBus" "Kafka")) -}}
{{- fail (printf "broker.transport must be None, ServiceBus or Kafka (got %q)" $transport) -}}
{{- end -}}
- name: Workflow__Outbox__Transport
  value: {{ $transport | quote }}
{{- if eq $transport "ServiceBus" }}
{{- $sb := .Values.broker.serviceBus }}
{{- range $name := list "WorkflowServiceBus" "WorkflowServiceBusConsumer" }}
- name: {{ $name }}__ConnectionString
  valueFrom:
    secretKeyRef:
      name: {{ include "geoassets-neutral-operator.secretName" $ }}
      key: {{ $.Values.secret.keys.serviceBusConnectionString }}
- name: {{ $name }}__TopicName
  value: {{ $sb.topicName | quote }}
{{- end }}
{{- with $sb.subscriptionName }}
- name: WorkflowServiceBusConsumer__SubscriptionName
  value: {{ . | quote }}
{{- end }}
{{- range $key, $subscription := $sb.consumers }}
- name: WorkflowServiceBusConsumer__Consumers__{{ $key }}__SubscriptionName
  value: {{ $subscription | quote }}
{{- end }}
{{- else if eq $transport "Kafka" }}
{{- $kafka := .Values.broker.kafka }}
{{- range $name := list "WorkflowKafka" "WorkflowKafkaConsumer" }}
- name: {{ $name }}__BootstrapServers
  value: {{ required "broker.kafka.bootstrapServers is required with the Kafka transport" $kafka.bootstrapServers | quote }}
- name: {{ $name }}__TopicName
  value: {{ $kafka.topicName | quote }}
{{- end }}
{{- with $kafka.groupId }}
- name: WorkflowKafkaConsumer__GroupId
  value: {{ . | quote }}
{{- end }}
{{- end }}
{{- end -}}

{{- define "geoassets-neutral-operator.observabilityEnv" -}}
- name: Observability__ServiceName
  value: {{ .Values.observability.serviceName | default (include "geoassets-neutral-operator.fullname" .) | quote }}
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
{{- define "geoassets-neutral-operator.topologySpreadConstraints" -}}
{{- $constraints := list -}}
{{- range .Values.topologySpreadConstraints -}}
{{- $constraint := deepCopy . -}}
{{- if not $constraint.labelSelector -}}
{{- $_ := set $constraint "labelSelector" (dict "matchLabels" (fromYaml (include "geoassets-neutral-operator.selectorLabels" $))) -}}
{{- end -}}
{{- $constraints = append $constraints $constraint -}}
{{- end -}}
{{- toYaml $constraints -}}
{{- end -}}

{{/* Database migrations (XD01-554): the hook Jobs' labels — never the Deployment's selector labels, so a migration
pod is no endpoint of the Service, no PodDisruptionBudget member and outside the release's NetworkPolicy. */}}
{{- define "geoassets-neutral-operator.migrationsSelectorLabels" -}}
app.kubernetes.io/name: geoassets-neutral-operator-migrations
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "geoassets-neutral-operator.migrationsLabels" -}}
{{ include "geoassets-neutral-operator.migrationsSelectorLabels" . }}
app.kubernetes.io/component: migrations
app.kubernetes.io/part-of: geoassets
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end -}}

{{- define "geoassets-neutral-operator.migrationsServiceAccountName" -}}
{{- if .Values.migrations.serviceAccount.create -}}
{{ .Values.migrations.serviceAccount.name | default (printf "%s-migrations" (include "geoassets-neutral-operator.fullname" .) | trunc 63 | trimSuffix "-") }}
{{- else -}}
{{ .Values.migrations.serviceAccount.name | default "default" }}
{{- end -}}
{{- end -}}

{{/* The migration image: built with the release's app images (deploy/migrations/Dockerfile), the app's tag by default. */}}
{{- define "geoassets-neutral-operator.migrationsImage" -}}
{{- $image := .Values.migrations.image -}}
{{- $repository := required "migrations.image.repository is required (the migration image, deploy/migrations/Dockerfile), or set migrations.enabled: false" $image.repository -}}
{{- if $image.digest -}}
{{ $repository }}@{{ $image.digest }}
{{- else -}}
{{ $repository }}:{{ required "migrations.image.tag (or migrations.image.digest) is required when image.tag is not set" ($image.tag | default .Values.image.tag) }}
{{- end -}}
{{- end -}}
