variable "name" {
  description = "Base name of the environment; the gateway is agw-<name>."
  type        = string
}

variable "location" {
  description = "Azure region."
  type        = string
}

variable "resource_group_name" {
  description = "Resource group of the gateway."
  type        = string
}

variable "subnet_id" {
  description = "Subnet dedicated to the gateway."
  type        = string
}

variable "zones" {
  description = "Availability zones of the gateway and its public IP."
  type        = list(string)
  default     = ["1", "2", "3"]
}

variable "min_capacity" {
  description = "Autoscale minimum instances (0 = pay only the fixed price while idle)."
  type        = number

  validation {
    condition     = var.min_capacity >= 0 && var.min_capacity <= 125
    error_message = "min_capacity must be between 0 and 125."
  }
}

variable "max_capacity" {
  description = "Autoscale maximum instances."
  type        = number

  validation {
    condition     = var.max_capacity >= 2 && var.max_capacity <= 125
    error_message = "max_capacity must be between 2 and 125."
  }
}

variable "key_vault_id" {
  description = "Vault holding the TLS certificates; the gateway's identity gets Key Vault Secrets User on it."
  type        = string
}

variable "sites" {
  description = <<-EOT
    Public sites, keyed by a short name ("app", "api"): the host name, the versionless Key Vault secret id of its
    certificate (https://<vault>.vault.azure.net/secrets/<certificate name>), and the internal load balancer address
    and port in AKS it forwards to, with its health probe path.
  EOT
  type = map(object({
    host_name                    = string
    certificate_key_vault_secret = string
    backend_ip_address           = string
    backend_port                 = number
    probe_path                   = string
  }))

  validation {
    condition     = length(var.sites) > 0 && alltrue([for k, s in var.sites : can(regex("^[a-z][a-z0-9-]{0,20}$", k)) && can(regex("^([a-z0-9]([a-z0-9-]*[a-z0-9])?\\.)+[a-z]{2,}$", s.host_name)) && can(regex("^https://[a-zA-Z0-9-]+\\.vault\\.azure\\.net/secrets/[a-zA-Z0-9-]+$", s.certificate_key_vault_secret)) && can(cidrhost("${s.backend_ip_address}/32", 0)) && startswith(s.probe_path, "/")])
    error_message = "each site needs a lowercase host name, a versionless https://<vault>.vault.azure.net/secrets/<name> id, an IPv4 backend address and a probe path starting with /."
  }
}

variable "request_timeout_seconds" {
  description = "Backend request timeout (bulk imports and large tile pages take longer than the default 30 s)."
  type        = number
  default     = 120
}

variable "log_analytics_workspace_id" {
  description = "Workspace receiving the access and WAF logs (needed to tune the prevention-mode WAF)."
  type        = string
}

variable "tags" {
  description = "Tags applied to every resource."
  type        = map(string)
}
