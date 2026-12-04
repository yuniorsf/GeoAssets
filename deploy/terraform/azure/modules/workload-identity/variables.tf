variable "name" {
  description = "Identity name (id-<name>)."
  type        = string
}

variable "location" {
  description = "Azure region."
  type        = string
}

variable "resource_group_name" {
  description = "Resource group of the identity."
  type        = string
}

variable "oidc_issuer_url" {
  description = "The AKS cluster's OIDC issuer."
  type        = string
}

variable "namespace" {
  description = "Kubernetes namespace of the service account."
  type        = string

  validation {
    condition     = can(regex("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$", var.namespace))
    error_message = "namespace must be a DNS label."
  }
}

variable "release" {
  description = "Helm release the identity serves (e.g. kernel, silo-coelba, neutral-operator): its migration Jobs run as <release>-migrations."
  type        = string

  validation {
    # A DNS label short enough for "<release>-migrations" to stay one (63 characters), as the charts name it.
    condition     = can(regex("^[a-z0-9]([a-z0-9-]{0,50}[a-z0-9])?$", var.release))
    error_message = "release must be a DNS label of at most 52 characters."
  }
}

variable "service_account" {
  description = "Kubernetes service account the release's pods run as (annotated azure.workload.identity/client-id); null = the release name, the charts' default."
  type        = string
  default     = null

  validation {
    condition     = var.service_account == null || can(regex("^[a-z0-9]([a-z0-9.-]{0,251}[a-z0-9])?$", var.service_account))
    error_message = "service_account must be a DNS subdomain name."
  }
}

variable "key_vault_id" {
  description = "Vault whose secrets this identity reads (Key Vault Secrets User)."
  type        = string
}

variable "tags" {
  description = "Tags applied to every resource."
  type        = map(string)
}
