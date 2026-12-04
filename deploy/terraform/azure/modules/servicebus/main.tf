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
  max_size_in_megabytes        = 1024
  requires_duplicate_detection = false
  batched_operations_enabled   = true
}
