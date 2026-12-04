# Send (outbox relay) + Listen (consumers) on the workflow topic, never Manage. Topic-wide: the holder can receive from
# every subscription of the topic and send any message to it, so the broker is not a tenant boundary yet (README,
# "The broker is not a tenant boundary").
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

# Azure creates every subscription with a "$Default" rule (TrueFilter), which azurerm can't own: a
# azurerm_servicebus_subscription_rule named "$Default" fails with "already exists". Overwrite it in place instead, so
# the subscription admits only its correlation filter. On destroy the rule goes with its subscription.
resource "azapi_update_resource" "default_rule" {
  for_each = var.subscriptions

  type      = "Microsoft.ServiceBus/namespaces/topics/subscriptions/rules@2021-11-01"
  name      = "$Default"
  parent_id = azurerm_servicebus_subscription.this[each.key].id

  body = {
    properties = {
      filterType = "CorrelationFilter"
      correlationFilter = {
        label      = each.value.label
        properties = each.value.properties
      }
    }
  }
}

resource "azurerm_key_vault_secret" "connection_string" {
  name         = var.secret_name
  key_vault_id = var.key_vault_id
  content_type = "servicebus-connection-string"
  value        = azurerm_servicebus_topic_authorization_rule.this.primary_connection_string
}
