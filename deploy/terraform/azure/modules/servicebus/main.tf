# Standard tier: topics and an IP firewall, no private endpoint (Premium only). SAS stays on because the hosts build
# ServiceBusClient from a connection string; each consumer gets its own topic-scoped rule (servicebus-consumer module),
# never the namespace's RootManageSharedAccessKey.
resource "azurerm_servicebus_namespace" "this" {
  name                          = var.name
  location                      = var.location
  resource_group_name           = var.resource_group_name
  sku                           = "Standard"
  minimum_tls_version           = "1.2"
  local_auth_enabled            = true
  public_network_access_enabled = true

  network_rule_set {
    default_action                = "Deny"
    public_network_access_enabled = true
    trusted_services_allowed      = false
    ip_rules                      = var.allowed_ip_ranges
  }

  tags = var.tags
}

resource "azurerm_servicebus_topic" "workflow" {
  name                         = var.topic_name
  namespace_id                 = azurerm_servicebus_namespace.this.id
  default_message_ttl          = var.message_ttl
  max_size_in_megabytes        = 5120
  requires_duplicate_detection = false
  batched_operations_enabled   = true
}

# Messages piling up (a consumer down) or dead-lettered (a handler failing). Service Bus platform metrics split by
# EntityName (the topic), not by subscription: the alert says that the topic has a backlog; Service Bus Explorer or the
# hosts' own metrics say which subscription.
resource "azurerm_monitor_metric_alert" "this" {
  for_each = {
    active = {
      metric      = "ActiveMessages"
      aggregation = "Average"
      threshold   = var.active_messages_threshold
      severity    = 2
      description = "Active messages on the workflow topic above the threshold: a consumer is down or too slow."
    }
    dead_lettered = {
      metric      = "DeadletteredMessages"
      aggregation = "Maximum"
      threshold   = 0
      severity    = 1
      description = "Dead-lettered messages on the workflow topic: a handler keeps failing (see the subscription's DLQ)."
    }
  }

  name                = "alert-${var.name}-${each.key}"
  resource_group_name = var.resource_group_name
  scopes              = [azurerm_servicebus_namespace.this.id]
  description         = each.value.description
  severity            = each.value.severity
  frequency           = "PT5M"
  window_size         = "PT15M"
  tags                = var.tags

  criteria {
    metric_namespace = "Microsoft.ServiceBus/namespaces"
    metric_name      = each.value.metric
    aggregation      = each.value.aggregation
    operator         = "GreaterThan"
    threshold        = each.value.threshold

    dimension {
      name     = "EntityName"
      operator = "Include"
      values   = [azurerm_servicebus_topic.workflow.name]
    }
  }

  action {
    action_group_id = var.action_group_id
  }
}
