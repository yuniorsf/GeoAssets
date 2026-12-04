output "namespace_id" {
  description = "Namespace id."
  value       = azurerm_servicebus_namespace.this.id
}

output "topic_id" {
  description = "Workflow topic id (consumers add their subscriptions to it)."
  value       = azurerm_servicebus_topic.workflow.id
}

output "topic_name" {
  description = "Workflow topic name."
  value       = azurerm_servicebus_topic.workflow.name
}
