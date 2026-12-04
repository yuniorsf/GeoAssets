variable "name" {
  description = "Key Vault name (3-24 characters, globally unique; kept 90 days after deletion by soft delete + purge protection)."
  type        = string

  validation {
    condition     = can(regex("^[a-zA-Z][a-zA-Z0-9-]{1,22}[a-zA-Z0-9]$", var.name))
    error_message = "name must be 3-24 characters: letters, digits and hyphens, starting with a letter."
  }
}

variable "location" {
  description = "Azure region."
  type        = string
}

variable "resource_group_name" {
  description = "Resource group of the vault."
  type        = string
}

variable "tenant_id" {
  description = "Entra tenant of the subscription (from azurerm_client_config, never committed)."
  type        = string
}

variable "private_endpoint_subnet_id" {
  description = "Subnet of the vault's private endpoint (how the cluster and the Application Gateway reach it)."
  type        = string
}

variable "private_dns_zone_id" {
  description = "privatelink.vaultcore.azure.net zone linked to the VNet."
  type        = string
}

variable "deployer_ip_ranges" {
  description = "CIDRs of whoever runs Terraform (it writes and refreshes secrets over the vault's public endpoint). Empty = no public access: run Terraform from inside the VNet."
  type        = list(string)

  validation {
    condition     = alltrue([for c in var.deployer_ip_ranges : can(cidrnetmask(c)) && tonumber(split("/", c)[1]) >= 8])
    error_message = "deployer_ip_ranges must be IPv4 CIDRs with a prefix of /8 or longer."
  }
}

variable "officer_object_ids" {
  description = "Principals managing the vault's content, one role assignment each: the principal running Terraform (it writes the secrets) and the operators importing certificates or setting service-caller secrets."
  type        = list(string)

  validation {
    condition     = length(var.officer_object_ids) > 0 && alltrue([for id in var.officer_object_ids : can(regex("^[0-9a-fA-F-]{36}$", id))])
    error_message = "officer_object_ids must list at least one object id (GUID)."
  }
}

variable "officer_role" {
  description = "Role the officers get: \"Key Vault Secrets Officer\" (app secrets) or \"Key Vault Certificates Officer\" (the TLS vault)."
  type        = string
  default     = "Key Vault Secrets Officer"

  validation {
    condition     = contains(["Key Vault Secrets Officer", "Key Vault Certificates Officer"], var.officer_role)
    error_message = "officer_role must be \"Key Vault Secrets Officer\" or \"Key Vault Certificates Officer\"."
  }
}

variable "log_analytics_workspace_id" {
  description = "Workspace receiving the vault's audit log."
  type        = string
}

variable "tags" {
  description = "Tags applied to every resource."
  type        = map(string)
}
