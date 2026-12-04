# Offline: mocked providers, plan only. Run from modules/silo: terraform init -backend=false && terraform test
mock_provider "azurerm" {}
mock_provider "random" {}
mock_provider "azapi" {}

variables {
  name          = "coelba"
  tenant_domain = "coelba.example.org"
  node_pool     = { vm_size = "Standard_D4s_v5", min_count = 1, max_count = 2 }
  postgres      = { sku_name = "GP_Standard_D2ds_v5", storage_mb = 65536, high_availability = false }
  platform = {
    name                          = "ga-stg"
    location                      = "brazilsouth"
    tags                          = { environment = "staging" }
    zones                         = ["1", "2", "3"]
    tenant_id                     = "00000000-0000-0000-0000-000000000000"
    key_vault_officer_object_ids  = ["00000000-0000-0000-0000-000000000000"]
    deployer_ip_ranges            = ["203.0.113.0/24"]
    aks_cluster_id                = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-ga-stg/providers/Microsoft.ContainerService/managedClusters/aks-ga-stg"
    aks_subnet_id                 = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-ga-stg/providers/Microsoft.Network/virtualNetworks/vnet-ga-stg/subnets/snet-aks"
    oidc_issuer_url               = "https://oidc.example.invalid/"
    postgres_subnet_id            = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-ga-stg/providers/Microsoft.Network/virtualNetworks/vnet-ga-stg/subnets/snet-postgres"
    postgres_private_dns_zone_id  = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-ga-stg/providers/Microsoft.Network/privateDnsZones/ga-stg.private.postgres.database.azure.com"
    private_endpoints_subnet_id   = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-ga-stg/providers/Microsoft.Network/virtualNetworks/vnet-ga-stg/subnets/snet-private-endpoints"
    key_vault_private_dns_zone_id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-ga-stg/providers/Microsoft.Network/privateDnsZones/privatelink.vaultcore.azure.net"
    log_analytics_workspace_id    = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-ga-stg/providers/Microsoft.OperationalInsights/workspaces/log-ga-stg"
    servicebus_topic_id           = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-ga-stg/providers/Microsoft.ServiceBus/namespaces/sb-ga-stg/topics/geoassets.workflow"
    message_types = {
      order_state_changed      = "geoassets.workflow.order-state-changed.v1"
      mutation_batch_requested = "geoassets.assets.mutation-batch-requested.v1"
      mutation_batch_applied   = "geoassets.assets.mutation-batch-applied.v1"
      mutation_batch_rejected  = "geoassets.assets.mutation-batch-rejected.v1"
    }
  }
}

run "one_call_provisions_the_whole_silo" {
  command = plan

  assert {
    condition     = output.node_pool_name == "scoelba"
    error_message = "the silo's node pool is s<name>"
  }

  assert {
    condition     = azurerm_kubernetes_cluster_node_pool.this.node_taints == tolist(["geoassets.io/silo=coelba:NoSchedule"])
    error_message = "the silo's pool must be tainted for the silo only"
  }

  assert {
    condition     = output.subscription_names == tolist(["silo-coelba-apply", "silo-coelba-ledger"])
    error_message = "the silo's subscriptions must be the ones deploy/distributor-silo's broker.env names"
  }

  assert {
    condition     = output.subscription_filters["silo-coelba-apply"].properties == tomap({ catalogInstanceId = "coelba.example.org" })
    error_message = "silo-<name>-apply must admit only the batches addressed to the silo's tenant domain"
  }

  assert {
    condition     = length(output.subscription_filters["silo-coelba-ledger"].properties) == 0
    error_message = "silo-<name>-ledger filters on the subject only"
  }

  assert {
    condition     = output.namespace == "geoassets" && output.release == "silo-coelba"
    error_message = "the workload identity is federated for the Helm release silo-<name> in the releases' namespace by default"
  }

  assert {
    condition = output.federated_subjects == tolist([
      "system:serviceaccount:geoassets:silo-coelba",
      "system:serviceaccount:geoassets:silo-coelba-migrations",
    ])
    error_message = "the identity must federate the release's pods and its migration Jobs' hook service account (XD01-554/557)"
  }

  assert {
    condition     = module.identity.federated_subjects[1] == "system:serviceaccount:geoassets:silo-coelba-migrations"
    error_message = "the migration Jobs' service account is <release>-migrations"
  }

  assert {
    condition     = output.key_vault_name == "kv-ga-stg-coelba"
    error_message = "the silo has a vault of its own"
  }

  assert {
    condition     = output.secret_names == { connection_string = "geoassets-connection-string", servicebus_connection_string = "servicebus-connection-string" }
    error_message = "the silo's vault holds its connection string and its broker connection"
  }

  assert {
    condition     = azurerm_resource_group.this.name == "rg-ga-stg-silo-coelba"
    error_message = "the silo's resources are in a resource group of their own"
  }
}

run "federates_a_chosen_service_account_and_the_migrations_one" {
  command = plan

  variables {
    namespace       = "silos"
    service_account = "geoassets-server"
  }

  assert {
    condition = output.federated_subjects == tolist([
      "system:serviceaccount:silos:geoassets-server",
      "system:serviceaccount:silos:silo-coelba-migrations",
    ])
    error_message = "a chosen pod service account is federated with the release's <release>-migrations"
  }
}

run "rejects_a_name_too_long_for_a_node_pool" {
  command = plan

  variables {
    name = "companynamex"
  }

  expect_failures = [var.name]
}

run "rejects_the_shared_tiers_names" {
  command = plan

  variables {
    name = "shared"
  }

  expect_failures = [var.name]
}
