{{- define "geoassets-kernel.fullname" -}}
{{- .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "geoassets-kernel.selectorLabels" -}}
app.kubernetes.io/name: geoassets-kernel
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "geoassets-kernel.labels" -}}
{{ include "geoassets-kernel.selectorLabels" . }}
app.kubernetes.io/component: kernel
app.kubernetes.io/part-of: geoassets
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- with .Values.silo.tenantDomain }}
geoassets.io/tenant-domain: {{ . }}
{{- end }}
{{- end -}}

{{- define "geoassets-kernel.serviceAccountName" -}}
{{- if .Values.serviceAccount.create -}}
{{ .Values.serviceAccount.name | default (include "geoassets-kernel.fullname" .) }}
{{- else -}}
{{ .Values.serviceAccount.name | default "default" }}
{{- end -}}
{{- end -}}

{{- define "geoassets-kernel.image" -}}
{{- $repository := required "image.repository is required" .Values.image.repository -}}
{{- if .Values.image.digest -}}
{{ $repository }}@{{ .Values.image.digest }}
{{- else -}}
{{ $repository }}:{{ required "image.tag (or image.digest) is required" .Values.image.tag }}
{{- end -}}
{{- end -}}

{{/* The silo's owning organization: required once the release is a silo (XD01-493). */}}
{{- define "geoassets-kernel.siloOrganizationId" -}}
{{- required "silo.organizationId is required when silo.tenantDomain is set: the company's organization id (the same in the kernel and the silo)" .Values.silo.organizationId -}}
{{- end -}}

{{- define "geoassets-kernel.secretName" -}}
{{- required "secret.name is required: an existing Secret with the connection string (see README.md \"Secrets\")" .Values.secret.name -}}
{{- end -}}

{{/* The workflow broker's settings (Workflow:Outbox:Transport and its client options). */}}
{{- define "geoassets-kernel.brokerEnv" -}}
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
      name: {{ include "geoassets-kernel.secretName" $ }}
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

{{- define "geoassets-kernel.observabilityEnv" -}}
- name: Observability__ServiceName
  value: {{ .Values.observability.serviceName | default (include "geoassets-kernel.fullname" .) | quote }}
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
{{- define "geoassets-kernel.topologySpreadConstraints" -}}
{{- $constraints := list -}}
{{- range .Values.topologySpreadConstraints -}}
{{- $constraint := deepCopy . -}}
{{- if not $constraint.labelSelector -}}
{{- $_ := set $constraint "labelSelector" (dict "matchLabels" (fromYaml (include "geoassets-kernel.selectorLabels" $))) -}}
{{- end -}}
{{- $constraints = append $constraints $constraint -}}
{{- end -}}
{{- toYaml $constraints -}}
{{- end -}}

{{/* Database migrations (XD01-554): the hook Jobs' labels — never the Deployment's selector labels, so a migration
pod is no endpoint of the Service, no PodDisruptionBudget member and outside the release's NetworkPolicy. */}}
{{- define "geoassets-kernel.migrationsSelectorLabels" -}}
app.kubernetes.io/name: geoassets-kernel-migrations
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "geoassets-kernel.migrationsLabels" -}}
{{ include "geoassets-kernel.migrationsSelectorLabels" . }}
app.kubernetes.io/component: migrations
app.kubernetes.io/part-of: geoassets
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- with .Values.silo.tenantDomain }}
geoassets.io/tenant-domain: {{ . }}
{{- end }}
{{- end -}}

{{- define "geoassets-kernel.migrationsServiceAccountName" -}}
{{- if .Values.migrations.serviceAccount.create -}}
{{ .Values.migrations.serviceAccount.name | default (printf "%s-migrations" (include "geoassets-kernel.fullname" .) | trunc 63 | trimSuffix "-") }}
{{- else -}}
{{ .Values.migrations.serviceAccount.name | default "default" }}
{{- end -}}
{{- end -}}

{{/* The migration image: built with the release's app images (deploy/migrations/Dockerfile), the app's tag by default. */}}
{{- define "geoassets-kernel.migrationsImage" -}}
{{- $image := .Values.migrations.image -}}
{{- $repository := required "migrations.image.repository is required (the migration image, deploy/migrations/Dockerfile), or set migrations.enabled: false" $image.repository -}}
{{- if $image.digest -}}
{{ $repository }}@{{ $image.digest }}
{{- else -}}
{{ $repository }}:{{ required "migrations.image.tag (or migrations.image.digest) is required when image.tag is not set" ($image.tag | default .Values.image.tag) }}
{{- end -}}
{{- end -}}
