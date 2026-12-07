output "resource_group_name" {
  description = "The environment's resource group."
  value       = azurerm_resource_group.this.name
}

output "aks_cluster_name" {
  description = "AKS cluster (az aks get-credentials -g <resource group> -n <this>)."
  value       = module.aks.cluster_name
}

output "aks_egress_ip_address" {
  description = "The cluster's outbound IP."
  value       = module.aks.egress_ip_address
}

output "key_vault_name" {
  description = "The shared tier's Key Vault."
  value       = module.key_vault.name
}

output "tls_key_vault_name" {
  description = "The vault the sites' certificates are imported into."
  value       = module.tls_key_vault.name
}

output "postgres_fqdn" {
  description = "The shared tier's Flexible Server (private)."
  value       = module.postgres.fqdn
}

output "servicebus_topic_name" {
  description = "The workflow topic."
  value       = module.servicebus.topic_name
}

output "kernel_identity_client_id" {
  description = "GeoAssets.Server's workload identity (service account annotation, SecretProviderClass clientID)."
  value       = module.kernel_identity.client_id
}

output "neutral_operator_identity_client_id" {
  description = "GeoAssets.NeutralOperator.Server's workload identity."
  value       = module.neutral_operator_identity.client_id
}

output "field_service_identity_client_id" {
  description = "GeoAssets.FieldService.Server's workload identity."
  value       = module.field_service_identity.client_id
}

output "app_gateway_public_ip_address" {
  description = "Address for the app/api DNS records (null until tls_certificates_imported)."
  value       = try(module.app_gateway[0].public_ip_address, null)
}

output "silo_platform" {
  description = "Everything a silo module call needs from its environment."
  value = {
    name                          = local.base
    location                      = var.location
    tags                          = local.tags
    zones                         = local.zones
    tenant_id                     = data.azurerm_client_config.current.tenant_id
    key_vault_officer_object_ids  = var.key_vault_officer_object_ids
    deployer_ip_ranges            = var.deployer_ip_ranges
    aks_cluster_id                = module.aks.cluster_id
    aks_subnet_id                 = module.network.aks_subnet_id
    oidc_issuer_url               = module.aks.oidc_issuer_url
    postgres_subnet_id            = module.network.postgres_subnet_id
    postgres_private_dns_zone_id  = module.network.postgres_private_dns_zone_id
    private_endpoints_subnet_id   = module.network.private_endpoints_subnet_id
    key_vault_private_dns_zone_id = module.network.key_vault_private_dns_zone_id
    log_analytics_workspace_id    = azurerm_log_analytics_workspace.this.id
    servicebus_topic_id           = module.servicebus.topic_id
    message_types                 = local.message_types
  }
}
