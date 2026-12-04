variable "name_prefix" {
  description = "Short prefix of every resource name (2-6 lowercase letters/digits); the shared root's."
  type        = string
}

variable "owner" {
  description = "Value of the owner tag."
  type        = string
}

variable "container_registry_id" {
  description = "The shared root's registry_id output."
  type        = string
}

variable "api_server_authorized_ip_ranges" {
  description = "CIDRs allowed to reach the AKS API server (operators, CI runners)."
  type        = list(string)
}

variable "aks_admin_group_object_ids" {
  description = "Entra ID groups given cluster-admin."
  type        = list(string)
}

variable "deployer_ip_ranges" {
  description = "CIDRs of whoever runs Terraform, admitted by the Key Vault firewalls (empty = run from inside the VNet)."
  type        = list(string)
}

variable "key_vault_officer_object_ids" {
  description = "Object ids managing the vaults' content: the principal running Terraform and the operators."
  type        = list(string)
}

variable "alert_email_addresses" {
  description = "Addresses notified by the Service Bus alerts."
  type        = list(string)
  default     = []
}

variable "coelba_tenant_domain" {
  description = "COELBA silo's tenant domain (its GeoAssets:Catalog:InstanceId)."
  type        = string
}

variable "servicebus_extra_ip_ranges" {
  description = "Operator CIDRs admitted by the Service Bus firewall besides the cluster's egress IP."
  type        = list(string)
  default     = []
}

variable "app_host_name" {
  description = "Public host of the Web app."
  type        = string
}

variable "api_host_name" {
  description = "Public host of the API gateway."
  type        = string
}

variable "tls_certificates_imported" {
  description = "true once both certificates are in the shared vault (creates the Application Gateway)."
  type        = bool
  default     = false
}
