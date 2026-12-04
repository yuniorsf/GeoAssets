output "client_id" {
  description = "Client id for the service account's azure.workload.identity/client-id annotation and the SecretProviderClass's clientID."
  value       = azurerm_user_assigned_identity.this.client_id
}

output "principal_id" {
  description = "Object id of the identity."
  value       = azurerm_user_assigned_identity.this.principal_id
}
