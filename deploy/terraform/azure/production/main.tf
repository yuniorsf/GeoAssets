module "environment" {
  source = "../modules/environment"

  environment   = "production"
  name_prefix   = var.name_prefix
  owner         = var.owner
  address_space = "10.40.0.0/16"

  aks_sku_tier                    = "Standard"
  system_pool                     = { vm_size = "Standard_D2s_v5", min_count = 2, max_count = 3 }
  shared_pool                     = { vm_size = "Standard_D4s_v5", min_count = 2, max_count = 4 }
  api_server_authorized_ip_ranges = var.api_server_authorized_ip_ranges
  aks_admin_group_object_ids      = var.aks_admin_group_object_ids
  container_registry_id           = var.container_registry_id

  shared_postgres = { sku_name = "GP_Standard_D2ds_v5", storage_mb = 131072, high_availability = false }

  deployer_ip_ranges           = var.deployer_ip_ranges
  key_vault_officer_object_ids = var.key_vault_officer_object_ids
  servicebus_extra_ip_ranges   = var.servicebus_extra_ip_ranges
  alert_email_addresses        = var.alert_email_addresses

  app_host_name             = var.app_host_name
  api_host_name             = var.api_host_name
  tls_certificates_imported = var.tls_certificates_imported
  app_gateway_capacity      = { min = 2, max = 5 }

  log_retention_days = 90
  log_daily_quota_gb = 5
}

# One module call per silo (README, "Adding a silo").
module "silo_coelba" {
  source = "../modules/silo"

  platform      = module.environment.silo_platform
  name          = "coelba"
  tenant_domain = var.coelba_tenant_domain
  node_pool     = { vm_size = "Standard_D4s_v5", min_count = 2, max_count = 3 }
  postgres      = { sku_name = "GP_Standard_D4ds_v5", storage_mb = 262144, high_availability = false }
}
