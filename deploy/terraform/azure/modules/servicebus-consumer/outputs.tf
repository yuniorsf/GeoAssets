output "subscription_names" {
  description = "The host's subscriptions (WorkflowServiceBusConsumer:SubscriptionName / Consumers:{key}:SubscriptionName)."
  value       = sort(keys(azurerm_servicebus_subscription.this))
}

output "connection_string_secret_name" {
  description = "Key Vault secret holding the host's broker connection string."
  value       = azurerm_key_vault_secret.connection_string.name
}

output "filters" {
  description = "Each subscription's correlation filter (subject and required application properties)."
  value       = var.subscriptions
}
