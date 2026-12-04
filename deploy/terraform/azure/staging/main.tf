module "environment" {
  source = "../modules/environment"

  environment   = "staging"
  name_prefix   = var.name_prefix
  owner         = var.owner
  address_space = "10.41.0.0/16"

  aks_sku_tier                    = "Free"
  system_pool                     = { vm_size = "Standard_D2s_v5", min_count = 1, max_count = 2 }
  shared_pool                     = { vm_size = "Standard_D4s_v5", min_count = 1, max_count = 3 }
  api_server_authorized_ip_ranges = var.api_server_authorized_ip_ranges
  aks_admin_group_object_ids      = var.aks_admin_group_object_ids
  container_registry_id           = var.container_registry_id

  shared_postgres = { sku_name = "B_Standard_B2s", storage_mb = 65536, high_availability = false }

  deployer_ip_ranges           = var.deployer_ip_ranges
  key_vault_officer_object_ids = var.key_vault_officer_object_ids
  servicebus_extra_ip_ranges   = var.servicebus_extra_ip_ranges
  alert_email_addresses        = var.alert_email_addresses

  app_host_name             = var.app_host_name
  api_host_name             = var.api_host_name
  tls_certificates_imported = var.tls_certificates_imported
  app_gateway_capacity      = { min = 0, max = 2 }

  log_daily_quota_gb = 1
}

# One module call per silo (README, "Adding a silo").
module "silo_coelba" {
  source = "../modules/silo"

  platform      = module.environment.silo_platform
  name          = "coelba"
  tenant_domain = var.coelba_tenant_domain
  node_pool     = { vm_size = "Standard_D4s_v5", min_count = 1, max_count = 2 }
  postgres      = { sku_name = "GP_Standard_D2ds_v5", storage_mb = 65536, high_availability = false }
}
