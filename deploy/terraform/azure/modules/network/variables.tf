variable "name" {
  description = "Base name of the environment (e.g. \"ga-stg\"); the VNet is vnet-<name>."
  type        = string
}

variable "location" {
  description = "Azure region."
  type        = string
}

variable "resource_group_name" {
  description = "Resource group the network is created in."
  type        = string
}

variable "address_space" {
  description = "The VNet's /16 (e.g. \"10.40.0.0/16\"). Must not overlap the AKS pod and service CIDRs (10.244.0.0/16, 172.16.0.0/16)."
  type        = string

  validation {
    condition     = can(cidrnetmask(var.address_space)) && endswith(var.address_space, "/16")
    error_message = "address_space must be an IPv4 /16, e.g. \"10.40.0.0/16\"."
  }
}

variable "tags" {
  description = "Tags applied to every resource."
  type        = map(string)
}
