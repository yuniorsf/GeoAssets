output "node_pool_name" {
  description = "The silo's node pool (schedule with a toleration for geoassets.io/silo=<name> and a nodeSelector on that label)."
  value       = azurerm_kubernetes_cluster_node_pool.this.name
}

output "namespace" {
  description = "Namespace the workload identity is federated for."
  value       = local.namespace
}

output "release" {
  description = "The silo's Helm release (deploy/helm), whose pods and migration Jobs the workload identity is federated for."
  value       = local.release
}

output "federated_subjects" {
  description = "The service accounts federated to the silo's workload identity: its pods', then its migration Jobs'."
  value       = module.identity.federated_subjects
}

output "key_vault_name" {
  description = "The silo's own vault."
  value       = module.key_vault.name
}

output "postgres_fqdn" {
  description = "The silo's own Flexible Server (private)."
  value       = module.postgres.fqdn
}

output "subscription_names" {
  description = "The silo's subscriptions on the workflow topic."
  value       = module.consumer.subscription_names
}

output "subscription_filters" {
  description = "The silo's subscriptions' correlation filters."
  value       = module.consumer.filters
}

output "identity_client_id" {
  description = "The silo kernel's workload identity."
  value       = module.identity.client_id
}

output "secret_names" {
  description = "Secrets in the silo's vault: ConnectionStrings__GeoAssets and the broker connection."
  value = {
    connection_string            = module.postgres.connection_string_secret_names["geoassets_${var.name}"]
    servicebus_connection_string = module.consumer.connection_string_secret_name
  }
}
