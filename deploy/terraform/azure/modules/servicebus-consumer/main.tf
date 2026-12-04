# Send (outbox relay) + Listen (consumers) on the workflow topic only. A topic-scoped rule can listen on every
# subscription of the topic: SAS can't be narrowed to one subscription (RBAC can, once the hosts use workload identity).
resource "azurerm_servicebus_topic_authorization_rule" "this" {
  name     = var.name
  topic_id = var.topic_id
  listen   = true
  send     = true
  manage   = false
}

resource "azurerm_servicebus_subscription" "this" {
  for_each = var.subscriptions

  name                                      = each.key
  topic_id                                  = var.topic_id
  max_delivery_count                        = var.max_delivery_count
  lock_duration                             = var.lock_duration
  dead_lettering_on_message_expiration      = true
  dead_lettering_on_filter_evaluation_error = true
  requires_session                          = false
}

# Replaces the subscription's implicit "$Default" (TrueFilter) rule, which would otherwise admit every message type
# alongside the correlation filter.
resource "azurerm_servicebus_subscription_rule" "only_message_type" {
  for_each = var.subscriptions

  name            = "$Default"
  subscription_id = azurerm_servicebus_subscription.this[each.key].id
  filter_type     = "CorrelationFilter"

  correlation_filter {
    label = each.value
  }
}

resource "azurerm_key_vault_secret" "connection_string" {
  name         = var.secret_name
  key_vault_id = var.key_vault_id
  content_type = "servicebus-connection-string"
  value        = azurerm_servicebus_topic_authorization_rule.this.primary_connection_string
}
