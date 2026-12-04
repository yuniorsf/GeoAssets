output "client_id" {
  description = "Client id for the service account's azure.workload.identity/client-id annotation and the SecretProviderClass's clientID."
  value       = azurerm_user_assigned_identity.this.client_id
}

output "principal_id" {
  description = "Object id of the identity."
  value       = azurerm_user_assigned_identity.this.principal_id
}

output "federated_subjects" {
  description = "The service accounts federated to the identity: the release's pods, then its migration Jobs' hook account."
  value = tolist([
    "system:serviceaccount:${var.namespace}:${local.service_account}",
    "system:serviceaccount:${var.namespace}:${local.migrations_service_account}",
  ])
}
