data "azurerm_client_config" "current" {}

locals {
  base = "${var.name_prefix}-${var.environment == "production" ? "prd" : "stg"}"
  tags = {
    environment = var.environment
    workload    = "geoassets"
    owner       = var.owner
    managed_by  = "terraform"
  }
  zones = ["1", "2", "3"]

  # Service Bus subjects of the workflow messages (deploy/broker/Config.json).
  message_types = {
    order_state_changed      = "geoassets.workflow.order-state-changed.v1"
    mutation_batch_requested = "geoassets.assets.mutation-batch-requested.v1"
    mutation_batch_applied   = "geoassets.assets.mutation-batch-applied.v1"
    mutation_batch_rejected  = "geoassets.assets.mutation-batch-rejected.v1"
  }
}

resource "azurerm_resource_group" "this" {
  name     = "rg-${local.base}"
  location = var.location
  tags     = local.tags
}

resource "azurerm_log_analytics_workspace" "this" {
  name                = "log-${local.base}"
  location            = var.location
  resource_group_name = azurerm_resource_group.this.name
  sku                 = "PerGB2018"
  retention_in_days   = var.log_retention_days
  daily_quota_gb      = var.log_daily_quota_gb
  tags                = local.tags
}

module "network" {
  source = "../network"

  name                = local.base
  location            = var.location
  resource_group_name = azurerm_resource_group.this.name
  address_space       = var.address_space
  tags                = local.tags
}

module "aks" {
  source = "../aks"

  name                            = local.base
  location                        = var.location
  resource_group_name             = azurerm_resource_group.this.name
  kubernetes_version              = var.kubernetes_version
  sku_tier                        = var.aks_sku_tier
  subnet_id                       = module.network.aks_subnet_id
  zones                           = local.zones
  system_pool                     = var.system_pool
  shared_pool                     = var.shared_pool
  api_server_authorized_ip_ranges = var.api_server_authorized_ip_ranges
  admin_group_object_ids          = var.aks_admin_group_object_ids
  container_registry_id           = var.container_registry_id
  log_analytics_workspace_id      = azurerm_log_analytics_workspace.this.id
  tags                            = local.tags
}

# The shared tier's vault: its connection strings, broker connections and the service-caller client secrets (set by an
# operator, see README). Each silo has a vault of its own.
module "key_vault" {
  source = "../key-vault"

  name                       = "kv-${local.base}"
  location                   = var.location
  resource_group_name        = azurerm_resource_group.this.name
  tenant_id                  = data.azurerm_client_config.current.tenant_id
  private_endpoint_subnet_id = module.network.private_endpoints_subnet_id
  private_dns_zone_id        = module.network.key_vault_private_dns_zone_id
  deployer_ip_ranges         = var.deployer_ip_ranges
  officer_object_ids         = var.key_vault_officer_object_ids
  log_analytics_workspace_id = azurerm_log_analytics_workspace.this.id
  tags                       = local.tags
}

# The sites' TLS certificates, apart: the Application Gateway reads only this vault, and no workload identity reads it.
module "tls_key_vault" {
  source = "../key-vault"

  name                       = "kv-${local.base}-tls"
  location                   = var.location
  resource_group_name        = azurerm_resource_group.this.name
  tenant_id                  = data.azurerm_client_config.current.tenant_id
  private_endpoint_subnet_id = module.network.private_endpoints_subnet_id
  private_dns_zone_id        = module.network.key_vault_private_dns_zone_id
  deployer_ip_ranges         = var.deployer_ip_ranges
  officer_object_ids         = var.key_vault_officer_object_ids
  officer_role               = "Key Vault Certificates Officer"
  log_analytics_workspace_id = azurerm_log_analytics_workspace.this.id
  tags                       = local.tags
}

module "postgres" {
  source = "../postgres"

  name                           = "psql-${local.base}-shared"
  location                       = var.location
  resource_group_name            = azurerm_resource_group.this.name
  delegated_subnet_id            = module.network.postgres_subnet_id
  private_dns_zone_id            = module.network.postgres_private_dns_zone_id
  sku_name                       = var.shared_postgres.sku_name
  storage_mb                     = var.shared_postgres.storage_mb
  high_availability              = var.shared_postgres.high_availability
  administrator_password_version = var.shared_postgres.administrator_password_version
  databases                      = var.shared_databases
  key_vault_id                   = module.key_vault.id
  tags                           = local.tags
}

resource "azurerm_monitor_action_group" "alerts" {
  name                = "ag-${local.base}"
  resource_group_name = azurerm_resource_group.this.name
  short_name          = substr("ga${replace(local.base, "-", "")}", 0, 12)
  tags                = local.tags

  dynamic "email_receiver" {
    for_each = { for i, address in var.alert_email_addresses : i => address }
    content {
      name                    = "email-${email_receiver.key}"
      email_address           = email_receiver.value
      use_common_alert_schema = true
    }
  }
}

module "servicebus" {
  source = "../servicebus"

  name                = "sb-${local.base}"
  location            = var.location
  resource_group_name = azurerm_resource_group.this.name
  allowed_ip_ranges   = concat(["${module.aks.egress_ip_address}/32"], var.servicebus_extra_ip_ranges)
  action_group_id     = azurerm_monitor_action_group.alerts.id
  tags                = local.tags
}

module "kernel_consumer" {
  source = "../servicebus-consumer"

  name     = "kernel"
  topic_id = module.servicebus.topic_id
  subscriptions = {
    kernel-ledger = { label = local.message_types.order_state_changed }
    kernel-apply = {
      label      = local.message_types.mutation_batch_requested
      properties = { catalogInstanceId = var.kernel_catalog_instance_id }
    }
  }
  key_vault_id = module.key_vault.id
  secret_name  = "kernel-servicebus-connection-string"
}

module "neutral_operator_consumer" {
  source = "../servicebus-consumer"

  name     = "neutral-operator"
  topic_id = module.servicebus.topic_id
  subscriptions = {
    neutral-operator-applied  = { label = local.message_types.mutation_batch_applied }
    neutral-operator-rejected = { label = local.message_types.mutation_batch_rejected }
  }
  key_vault_id = module.key_vault.id
  secret_name  = "neutral-operator-servicebus-connection-string"
}

module "kernel_identity" {
  source = "../workload-identity"

  name                = "kernel"
  location            = var.location
  resource_group_name = azurerm_resource_group.this.name
  oidc_issuer_url     = module.aks.oidc_issuer_url
  namespace           = var.workload_namespace
  release             = var.kernel_release
  service_account     = var.kernel_service_account
  key_vault_id        = module.key_vault.id
  tags                = local.tags
}

module "neutral_operator_identity" {
  source = "../workload-identity"

  name                = "neutral-operator"
  location            = var.location
  resource_group_name = azurerm_resource_group.this.name
  oidc_issuer_url     = module.aks.oidc_issuer_url
  namespace           = var.workload_namespace
  release             = var.neutral_operator_release
  service_account     = var.neutral_operator_service_account
  key_vault_id        = module.key_vault.id
  tags                = local.tags
}

# FieldService.Server (XD01-617) reads its connection string and service-caller client secret from the shared vault. It
# has no Service Bus consumer: its outbox sends the mutation batches to the kernel over HTTP.
module "field_service_identity" {
  source = "../workload-identity"

  name                = "field-service"
  location            = var.location
  resource_group_name = azurerm_resource_group.this.name
  oidc_issuer_url     = module.aks.oidc_issuer_url
  namespace           = var.workload_namespace
  release             = var.field_service_release
  service_account     = var.field_service_service_account
  key_vault_id        = module.key_vault.id
  tags                = local.tags
}

module "app_gateway" {
  source = "../app-gateway"
  count  = var.tls_certificates_imported ? 1 : 0

  name                       = local.base
  location                   = var.location
  resource_group_name        = azurerm_resource_group.this.name
  subnet_id                  = module.network.app_gateway_subnet_id
  zones                      = local.zones
  min_capacity               = var.app_gateway_capacity.min
  max_capacity               = var.app_gateway_capacity.max
  key_vault_id               = module.tls_key_vault.id
  log_analytics_workspace_id = azurerm_log_analytics_workspace.this.id
  tags                       = local.tags

  sites = {
    app = {
      host_name                    = var.app_host_name
      certificate_key_vault_secret = "${module.tls_key_vault.vault_uri}secrets/${var.app_certificate_name}"
      backend_ip_address           = coalesce(var.web_backend_ip_address, cidrhost(module.network.aks_subnet_cidr, 1000))
      backend_port                 = 8080
      probe_path                   = "/"
    }
    api = {
      host_name                    = var.api_host_name
      certificate_key_vault_secret = "${module.tls_key_vault.vault_uri}secrets/${var.api_certificate_name}"
      backend_ip_address           = coalesce(var.gateway_backend_ip_address, cidrhost(module.network.aks_subnet_cidr, 1001))
      backend_port                 = 8080
      probe_path                   = "/healthz"
    }
  }
}
