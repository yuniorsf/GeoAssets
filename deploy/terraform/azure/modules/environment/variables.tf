variable "environment" {
  description = "\"staging\" or \"production\"."
  type        = string

  validation {
    condition     = contains(["staging", "production"], var.environment)
    error_message = "environment must be \"staging\" or \"production\"."
  }
}

variable "name_prefix" {
  description = "Short prefix of every resource name (2-6 lowercase letters/digits). Globally unique names (Key Vault, Postgres, Service Bus) derive from it, so pick one nobody else uses."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9]{1,5}$", var.name_prefix))
    error_message = "name_prefix must be 2-6 lowercase letters or digits, starting with a letter."
  }
}

variable "location" {
  description = "Azure region."
  type        = string
  default     = "brazilsouth"
}

variable "owner" {
  description = "Value of the owner tag (team or contact alias)."
  type        = string
}

variable "address_space" {
  description = "The environment's VNet /16."
  type        = string
}

variable "kubernetes_version" {
  description = "AKS Kubernetes minor version; null = AKS's default."
  type        = string
  default     = null
}

variable "aks_sku_tier" {
  description = "AKS control plane tier (\"Free\" or \"Standard\")."
  type        = string
}

variable "system_pool" {
  description = "AKS system pool sizing."
  type = object({
    vm_size   = string
    min_count = number
    max_count = number
  })
}

variable "shared_pool" {
  description = "AKS shared workload pool sizing."
  type = object({
    vm_size   = string
    min_count = number
    max_count = number
  })
}

variable "api_server_authorized_ip_ranges" {
  description = "CIDRs allowed to reach the AKS API server."
  type        = list(string)
}

variable "aks_admin_group_object_ids" {
  description = "Entra ID groups given cluster-admin."
  type        = list(string)
}

variable "deployer_ip_ranges" {
  description = "CIDRs of whoever runs Terraform, admitted by the Key Vault firewalls. Empty = run Terraform from inside the VNet."
  type        = list(string)
}

variable "key_vault_officer_object_ids" {
  description = "Object ids given Key Vault Secrets Officer on the app-secret vaults and Key Vault Certificates Officer on the TLS vault: the principal running Terraform (it writes the secrets) and the operators."
  type        = list(string)
}

variable "alert_email_addresses" {
  description = "Addresses notified by the Service Bus backlog and dead-letter alerts (empty = the alerts show in the portal only)."
  type        = list(string)
  default     = []
}

variable "kernel_catalog_instance_id" {
  description = "The kernel's GeoAssets:Catalog:InstanceId (\"default\" unless configured): kernel-apply admits only the mutation batches addressed to it."
  type        = string
  default     = "default"
}

variable "servicebus_extra_ip_ranges" {
  description = "Operator CIDRs admitted by the Service Bus firewall besides the AKS egress IP (e.g. for Service Bus Explorer)."
  type        = list(string)
  default     = []
}

variable "container_registry_id" {
  description = "Resource id of the shared registry (output registry_id of the shared root)."
  type        = string

  validation {
    condition     = can(regex("^/subscriptions/[^/]+/resourceGroups/[^/]+/providers/Microsoft.ContainerRegistry/registries/[^/]+$", var.container_registry_id))
    error_message = "container_registry_id must be a container registry resource id."
  }
}

variable "shared_postgres" {
  description = "The shared tier's Flexible Server."
  type = object({
    sku_name          = string
    storage_mb        = number
    high_availability = bool
    # Bump to rotate the admin password and rewrite the server's connection strings (README, "Rotation").
    administrator_password_version = optional(number, 1)
  })
}

variable "shared_databases" {
  description = "The shared server's databases => Key Vault secret of each connection string. Add geoassets_ipbilling (ipbilling-connection-string) when IpBilling.Server moves to Azure."
  type        = map(string)
  default = {
    geoassets                  = "kernel-connection-string"
    geoassets_neutral_operator = "neutral-operator-connection-string"
    geoassets_fieldservice     = "field-service-connection-string"
  }
}

variable "workload_namespace" {
  description = "Kubernetes namespace of the shared tier's workloads."
  type        = string
  default     = "geoassets"
}

variable "kernel_release" {
  description = "Helm release of GeoAssets.Server, the shared kernel (deploy/helm): its pods' and its migration Jobs' (<release>-migrations) service accounts are federated to its workload identity."
  type        = string
  default     = "kernel"
}

variable "kernel_service_account" {
  description = "Service account of GeoAssets.Server's pods; null = the release name (the chart's default)."
  type        = string
  default     = null
}

variable "neutral_operator_release" {
  description = "Helm release of GeoAssets.NeutralOperator.Server: its pods' and its migration Jobs' (<release>-migrations) service accounts are federated to its workload identity."
  type        = string
  default     = "neutral-operator"
}

variable "neutral_operator_service_account" {
  description = "Service account of GeoAssets.NeutralOperator.Server's pods; null = the release name (the chart's default)."
  type        = string
  default     = null
}

variable "field_service_release" {
  description = "Helm release of GeoAssets.FieldService.Server (XD01-617): its pods' and its migration Jobs' (<release>-migrations) service accounts are federated to its workload identity."
  type        = string
  default     = "field-service"
}

variable "field_service_service_account" {
  description = "Service account of GeoAssets.FieldService.Server's pods; null = the release name (the chart's default)."
  type        = string
  default     = null
}

variable "tls_certificates_imported" {
  description = "Set to true once the sites' certificates are in the TLS vault: the Application Gateway can't be created before (see README, apply order)."
  type        = bool
  default     = false
}

variable "app_host_name" {
  description = "Public host of the Web app (app.<domain>, or its staging twin)."
  type        = string
}

variable "api_host_name" {
  description = "Public host of the API gateway (api.<domain>, or its staging twin)."
  type        = string
}

variable "app_certificate_name" {
  description = "Name of the certificate served for app_host_name, in the TLS vault."
  type        = string
  default     = "app-tls"
}

variable "api_certificate_name" {
  description = "Name of the certificate served for api_host_name, in the TLS vault."
  type        = string
  default     = "api-tls"
}

variable "web_backend_ip_address" {
  description = "Internal load balancer IP of the Web service in AKS (from the node subnet); null = the subnet's host 1000."
  type        = string
  default     = null
}

variable "gateway_backend_ip_address" {
  description = "Internal load balancer IP of the API gateway service in AKS; null = the subnet's host 1001."
  type        = string
  default     = null
}

variable "app_gateway_capacity" {
  description = "Application Gateway autoscale bounds."
  type = object({
    min = number
    max = number
  })
}

variable "log_retention_days" {
  description = "Log Analytics retention."
  type        = number
  default     = 30

  validation {
    condition     = var.log_retention_days >= 30 && var.log_retention_days <= 730
    error_message = "log_retention_days must be between 30 and 730."
  }
}

variable "log_daily_quota_gb" {
  description = "Log Analytics daily ingestion cap (keeps the bill bounded; -1 = none)."
  type        = number
}
