locals {
  namespace = var.namespace
  # The silo's Helm release (deploy/helm: chart geoassets-kernel with values-silo-<name>.yaml).
  release = "silo-${var.name}"
  tags    = merge(var.platform.tags, { silo = var.name })
}

# The silo's Azure resources sit in a resource group of their own (cost attribution, clean removal); its node pool is
# in the environment's cluster and its subscriptions on the environment's topic.
resource "azurerm_resource_group" "this" {
  name     = "rg-${var.platform.name}-silo-${var.name}"
  location = var.platform.location
  tags     = local.tags
}

resource "azurerm_kubernetes_cluster_node_pool" "this" {
  name                  = "s${var.name}"
  kubernetes_cluster_id = var.platform.aks_cluster_id
  mode                  = "User"
  vm_size               = var.node_pool.vm_size
  auto_scaling_enabled  = true
  min_count             = var.node_pool.min_count
  max_count             = var.node_pool.max_count
  zones                 = var.platform.zones
  vnet_subnet_id        = var.platform.aks_subnet_id
  os_sku                = "AzureLinux"
  node_labels           = { "geoassets.io/silo" = var.name }
  node_taints           = ["geoassets.io/silo=${var.name}:NoSchedule"]
  tags                  = local.tags

  temporary_name_for_rotation = "t${var.name}"

  upgrade_settings {
    max_surge = "33%"
  }

  lifecycle {
    ignore_changes = [node_count]
  }
}

module "key_vault" {
  source = "../key-vault"

  name                       = "kv-${var.platform.name}-${var.name}"
  location                   = var.platform.location
  resource_group_name        = azurerm_resource_group.this.name
  tenant_id                  = var.platform.tenant_id
  private_endpoint_subnet_id = var.platform.private_endpoints_subnet_id
  private_dns_zone_id        = var.platform.key_vault_private_dns_zone_id
  deployer_ip_ranges         = var.platform.deployer_ip_ranges
  officer_object_ids         = var.platform.key_vault_officer_object_ids
  log_analytics_workspace_id = var.platform.log_analytics_workspace_id
  tags                       = local.tags
}

module "postgres" {
  source = "../postgres"

  name                           = "psql-${var.platform.name}-${var.name}"
  location                       = var.platform.location
  resource_group_name            = azurerm_resource_group.this.name
  delegated_subnet_id            = var.platform.postgres_subnet_id
  private_dns_zone_id            = var.platform.postgres_private_dns_zone_id
  sku_name                       = var.postgres.sku_name
  storage_mb                     = var.postgres.storage_mb
  high_availability              = var.postgres.high_availability
  administrator_password_version = var.postgres.administrator_password_version
  databases                      = { "geoassets_${var.name}" = "geoassets-connection-string" }
  key_vault_id                   = module.key_vault.id
  tags                           = local.tags
}

module "consumer" {
  source = "../servicebus-consumer"

  name     = "silo-${var.name}"
  topic_id = var.platform.servicebus_topic_id
  subscriptions = {
    "silo-${var.name}-ledger" = { label = var.platform.message_types.order_state_changed }
    "silo-${var.name}-apply" = {
      label      = var.platform.message_types.mutation_batch_requested
      properties = { catalogInstanceId = var.tenant_domain }
    }
  }
  key_vault_id = module.key_vault.id
  secret_name  = "servicebus-connection-string"
}

module "identity" {
  source = "../workload-identity"

  name                = "silo-${var.name}"
  location            = var.platform.location
  resource_group_name = azurerm_resource_group.this.name
  oidc_issuer_url     = var.platform.oidc_issuer_url
  namespace           = local.namespace
  release             = local.release
  service_account     = var.service_account
  key_vault_id        = module.key_vault.id
  tags                = local.tags
}
