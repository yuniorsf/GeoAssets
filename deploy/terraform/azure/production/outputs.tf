output "resource_group_name" {
  description = "The environment's resource group."
  value       = module.environment.resource_group_name
}

output "aks_cluster_name" {
  description = "AKS cluster."
  value       = module.environment.aks_cluster_name
}

output "aks_egress_ip_address" {
  description = "The cluster's outbound IP."
  value       = module.environment.aks_egress_ip_address
}

output "key_vault_name" {
  description = "The shared tier's vault (set the service-caller secrets here)."
  value       = module.environment.key_vault_name
}

output "tls_key_vault_name" {
  description = "The vault the sites' certificates are imported into."
  value       = module.environment.tls_key_vault_name
}

output "postgres_fqdn" {
  description = "The shared tier's Flexible Server."
  value       = module.environment.postgres_fqdn
}

output "kernel_identity_client_id" {
  description = "GeoAssets.Server's workload identity."
  value       = module.environment.kernel_identity_client_id
}

output "neutral_operator_identity_client_id" {
  description = "GeoAssets.NeutralOperator.Server's workload identity."
  value       = module.environment.neutral_operator_identity_client_id
}

output "field_service_identity_client_id" {
  description = "GeoAssets.FieldService.Server's workload identity."
  value       = module.environment.field_service_identity_client_id
}

output "app_gateway_public_ip_address" {
  description = "Address of the app/api DNS records."
  value       = module.environment.app_gateway_public_ip_address
}

output "silos" {
  description = "Each silo's pool, vault, server, subscriptions, identity and secret names."
  value = {
    coelba = {
      node_pool_name     = module.silo_coelba.node_pool_name
      namespace          = module.silo_coelba.namespace
      key_vault_name     = module.silo_coelba.key_vault_name
      postgres_fqdn      = module.silo_coelba.postgres_fqdn
      subscription_names = module.silo_coelba.subscription_names
      filters            = module.silo_coelba.subscription_filters
      identity_client_id = module.silo_coelba.identity_client_id
      secret_names       = module.silo_coelba.secret_names
    }
  }
}
