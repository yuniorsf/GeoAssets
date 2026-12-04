variable "platform" {
  description = "The environment's silo_platform output."
  type = object({
    name                          = string
    location                      = string
    tags                          = map(string)
    zones                         = list(string)
    tenant_id                     = string
    key_vault_officer_object_ids  = list(string)
    deployer_ip_ranges            = list(string)
    aks_cluster_id                = string
    aks_subnet_id                 = string
    oidc_issuer_url               = string
    postgres_subnet_id            = string
    postgres_private_dns_zone_id  = string
    private_endpoints_subnet_id   = string
    key_vault_private_dns_zone_id = string
    log_analytics_workspace_id    = string
    servicebus_topic_id           = string
    message_types                 = map(string)
  })
}

variable "name" {
  description = "The silo's company (the COMPANY of deploy/distributor-silo, e.g. \"coelba\"): names its pool, server, database geoassets_<name>, subscriptions silo-<name>-*, vault and identity."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9]{1,9}$", var.name)) && !contains(["shared", "tls"], var.name)
    error_message = "name must be 2-10 lowercase letters or digits, starting with a letter (it ends up in a 12-character node pool name and a 24-character vault name), and not \"shared\" or \"tls\" (the shared tier's names)."
  }
}

variable "tenant_domain" {
  description = "The silo's tenant domain (TENANT_DOMAIN of deploy/distributor-silo, e.g. \"coelba.<domain>\"): its GeoAssets:Catalog:InstanceId, so silo-<name>-apply admits only the mutation batches addressed to it."
  type        = string

  validation {
    condition     = can(regex("^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$", var.tenant_domain))
    error_message = "tenant_domain must be a lowercase host name such as \"coelba.example.org\"."
  }
}

variable "node_pool" {
  description = "The silo's own node pool, tainted geoassets.io/silo=<name>:NoSchedule."
  type = object({
    vm_size   = string
    min_count = number
    max_count = number
  })

  validation {
    condition     = var.node_pool.min_count >= 1 && var.node_pool.max_count >= var.node_pool.min_count
    error_message = "node_pool needs min_count >= 1 and max_count >= min_count."
  }
}

variable "postgres" {
  description = "The silo's own Flexible Server."
  type = object({
    sku_name          = string
    storage_mb        = number
    high_availability = bool
    # Bump to rotate the admin password and rewrite the server's connection strings (README, "Rotation").
    administrator_password_version = optional(number, 1)
  })
}

variable "namespace" {
  description = "Kubernetes namespace of the silo's kernel release (deploy/helm installs every release of an environment in one namespace)."
  type        = string
  default     = "geoassets"
}

variable "service_account" {
  description = "Service account of the silo kernel's pods (federated to its workload identity with its migration Jobs' silo-<name>-migrations); null = the release name silo-<name> (the chart's default)."
  type        = string
  default     = null
}
