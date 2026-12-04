variable "name" {
  description = "Base name of the environment (e.g. \"ga-stg\"); the cluster is aks-<name>."
  type        = string
}

variable "location" {
  description = "Azure region."
  type        = string
}

variable "resource_group_name" {
  description = "Resource group of the cluster (AKS creates its own node resource group next to it)."
  type        = string
}

variable "kubernetes_version" {
  description = "Kubernetes minor version (e.g. \"1.33\"); null = AKS's default. Patches follow the automatic upgrade channel."
  type        = string
  default     = null

  validation {
    condition     = var.kubernetes_version == null || can(regex("^1\\.[0-9]{2}$", var.kubernetes_version))
    error_message = "kubernetes_version must be a minor version such as \"1.33\", or null."
  }
}

variable "sku_tier" {
  description = "AKS control plane tier: \"Free\" (no SLA) or \"Standard\" (uptime SLA)."
  type        = string

  validation {
    condition     = contains(["Free", "Standard"], var.sku_tier)
    error_message = "sku_tier must be \"Free\" or \"Standard\"."
  }
}

variable "subnet_id" {
  description = "Node subnet (Azure CNI Overlay: pods get overlay IPs, nodes and internal load balancers this subnet's)."
  type        = string
}

variable "zones" {
  description = "Availability zones of every node pool."
  type        = list(string)
  default     = ["1", "2", "3"]
}

variable "system_pool" {
  description = "System node pool (tainted CriticalAddonsOnly)."
  type = object({
    vm_size   = string
    min_count = number
    max_count = number
  })

  validation {
    condition     = var.system_pool.min_count >= 1 && var.system_pool.max_count >= var.system_pool.min_count
    error_message = "system_pool needs min_count >= 1 and max_count >= min_count."
  }
}

variable "shared_pool" {
  description = "Shared workload pool: kernel, gateway, Web, NeutralOperator.Server (and IpBilling.Server when added)."
  type = object({
    vm_size   = string
    min_count = number
    max_count = number
  })

  validation {
    condition     = var.shared_pool.min_count >= 1 && var.shared_pool.max_count >= var.shared_pool.min_count
    error_message = "shared_pool needs min_count >= 1 and max_count >= min_count."
  }
}

variable "api_server_authorized_ip_ranges" {
  description = "CIDRs allowed to reach the public API server (operators, CI runners). Must not be empty or 0.0.0.0/0."
  type        = list(string)

  validation {
    condition     = length(var.api_server_authorized_ip_ranges) > 0 && alltrue([for c in var.api_server_authorized_ip_ranges : can(cidrnetmask(c)) && tonumber(split("/", c)[1]) >= 8])
    error_message = "api_server_authorized_ip_ranges must list at least one IPv4 CIDR with a prefix of /8 or longer."
  }
}

variable "admin_group_object_ids" {
  description = "Entra ID group object ids given cluster-admin through Azure RBAC for Kubernetes."
  type        = list(string)

  validation {
    condition     = length(var.admin_group_object_ids) > 0 && alltrue([for id in var.admin_group_object_ids : can(regex("^[0-9a-fA-F-]{36}$", id))])
    error_message = "admin_group_object_ids must list at least one object id (GUID): with local accounts off, nobody else can administer the cluster."
  }
}

variable "container_registry_id" {
  description = "Resource id of the shared container registry; the kubelet identity gets AcrPull on it."
  type        = string
}

variable "log_analytics_workspace_id" {
  description = "Workspace for Container Insights."
  type        = string
}

variable "pod_cidr" {
  description = "Overlay pod CIDR (not routed in the VNet; must not overlap it)."
  type        = string
  default     = "10.244.0.0/16"
}

variable "service_cidr" {
  description = "Kubernetes service CIDR (must not overlap the VNet)."
  type        = string
  default     = "172.16.0.0/16"
}

variable "tags" {
  description = "Tags applied to every resource."
  type        = map(string)
}
