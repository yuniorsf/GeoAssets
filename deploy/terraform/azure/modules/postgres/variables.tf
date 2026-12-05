variable "name" {
  description = "Server name (<name>.postgres.database.azure.com is globally unique; the A record goes to the private zone)."
  type        = string

  validation {
    condition     = can(regex("^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$", var.name))
    error_message = "name must be 3-63 lowercase letters, digits and hyphens."
  }
}

variable "location" {
  description = "Azure region."
  type        = string
}

variable "resource_group_name" {
  description = "Resource group of the server."
  type        = string
}

variable "delegated_subnet_id" {
  description = "Subnet delegated to Microsoft.DBforPostgreSQL/flexibleServers (private access only)."
  type        = string
}

variable "private_dns_zone_id" {
  description = "Private DNS zone (*.private.postgres.database.azure.com) linked to the VNet."
  type        = string
}

variable "sku_name" {
  description = "Compute SKU, e.g. \"B_Standard_B2s\", \"GP_Standard_D2ds_v5\"."
  type        = string

  validation {
    condition     = can(regex("^(B|GP|MO)_Standard_", var.sku_name))
    error_message = "sku_name must be a Flexible Server SKU such as \"GP_Standard_D2ds_v5\"."
  }
}

variable "storage_mb" {
  description = "Provisioned storage in MB (one of Flexible Server's sizes; auto-grow is on)."
  type        = number

  validation {
    condition     = contains([32768, 65536, 131072, 262144, 524288, 1048576, 2097152, 4193280, 4194304, 8388608, 16777216, 33553408], var.storage_mb)
    error_message = "storage_mb must be one of Flexible Server's storage sizes (e.g. 65536, 131072, 262144)."
  }
}

variable "postgres_version" {
  description = "PostgreSQL major version (the local stack runs postgis/postgis:16-3.5)."
  type        = string
  default     = "16"
}

variable "zone" {
  description = "Availability zone of the primary."
  type        = string
  default     = "1"
}

variable "high_availability" {
  description = "Zone-redundant standby in another zone (doubles the compute cost)."
  type        = bool
  default     = false
}

variable "administrator_login" {
  description = "Server admin login (its password is generated, ephemeral, and stored only in the connection string secrets)."
  type        = string
  default     = "geoassets_admin"

  validation {
    condition     = can(regex("^[a-z][a-z0-9_]{2,62}$", var.administrator_login)) && !contains(["admin", "administrator", "root", "postgres", "azure_superuser", "azure_pg_admin", "guest", "public"], var.administrator_login)
    error_message = "administrator_login must be a lowercase identifier and not a reserved name (admin, postgres, root, ...)."
  }
}

variable "administrator_password_version" {
  description = "Bump to rotate the admin password (and rewrite this server's connection string secrets)."
  type        = number
  default     = 1
}

variable "extensions" {
  description = "azure.extensions allow-list. The kernel's migrations create postgis and pg_trgm."
  type        = list(string)
  default     = ["POSTGIS", "PG_TRGM"]
}

variable "databases" {
  description = "Databases to create, keyed by database name; each value is the Key Vault secret holding its Npgsql connection string."
  type        = map(string)

  validation {
    condition     = alltrue([for db, secret in var.databases : can(regex("^[a-z][a-z0-9_]{0,62}$", db)) && can(regex("^[a-zA-Z0-9-]{1,127}$", secret))])
    error_message = "database names must be lowercase identifiers and secret names letters, digits and hyphens."
  }
}

variable "max_pool_size" {
  description = "Maximum Pool Size of every connection string: the connections one replica of a host opens at most. Replicas x this, summed over the hosts sharing the server, must stay below the SKU's max_connections (README, \"Database connections\")."
  type        = number
  default     = 30

  validation {
    condition     = var.max_pool_size >= 1 && var.max_pool_size <= 200 && floor(var.max_pool_size) == var.max_pool_size
    error_message = "max_pool_size must be a whole number from 1 to 200."
  }
}

variable "key_vault_id" {
  description = "Vault receiving the connection string secrets."
  type        = string
}

variable "tags" {
  description = "Tags applied to every resource."
  type        = map(string)
}
