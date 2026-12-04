locals {
  container_insights_streams = ["Microsoft-ContainerLogV2", "Microsoft-KubeEvents", "Microsoft-KubePodInventory"]
}

resource "azurerm_user_assigned_identity" "control_plane" {
  name                = "id-aks-${var.name}"
  location            = var.location
  resource_group_name = var.resource_group_name
  tags                = var.tags
}

# A fixed egress address, so the Service Bus IP firewall can admit exactly the cluster.
resource "azurerm_public_ip" "egress" {
  name                = "pip-aks-${var.name}-egress"
  location            = var.location
  resource_group_name = var.resource_group_name
  allocation_method   = "Static"
  sku                 = "Standard"
  zones               = var.zones
  tags                = var.tags
}

# The control plane identity joins nodes and internal load balancers to the BYO subnet and attaches the egress IP.
resource "azurerm_role_assignment" "subnet" {
  scope                = var.subnet_id
  role_definition_name = "Network Contributor"
  principal_id         = azurerm_user_assigned_identity.control_plane.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "egress_ip" {
  scope                = azurerm_public_ip.egress.id
  role_definition_name = "Network Contributor"
  principal_id         = azurerm_user_assigned_identity.control_plane.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_kubernetes_cluster" "this" {
  name                = "aks-${var.name}"
  location            = var.location
  resource_group_name = var.resource_group_name
  dns_prefix          = "aks-${var.name}"
  node_resource_group = "rg-${var.name}-aks-nodes"
  kubernetes_version  = var.kubernetes_version
  sku_tier            = var.sku_tier

  automatic_upgrade_channel = "patch"
  node_os_upgrade_channel   = "NodeImage"

  local_account_disabled            = true
  role_based_access_control_enabled = true
  oidc_issuer_enabled               = true
  workload_identity_enabled         = true
  image_cleaner_enabled             = true
  azure_policy_enabled              = true
  image_cleaner_interval_hours      = 48

  azure_active_directory_role_based_access_control {
    azure_rbac_enabled     = true
    admin_group_object_ids = var.admin_group_object_ids
  }

  api_server_access_profile {
    authorized_ip_ranges = var.api_server_authorized_ip_ranges
  }

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.control_plane.id]
  }

  default_node_pool {
    name                         = "system"
    vm_size                      = var.system_pool.vm_size
    auto_scaling_enabled         = true
    min_count                    = var.system_pool.min_count
    max_count                    = var.system_pool.max_count
    zones                        = var.zones
    vnet_subnet_id               = var.subnet_id
    os_sku                       = "AzureLinux"
    only_critical_addons_enabled = true
    temporary_name_for_rotation  = "systemtmp"

    upgrade_settings {
      max_surge = "33%"
    }
  }

  network_profile {
    network_plugin      = "azure"
    network_plugin_mode = "overlay"
    network_data_plane  = "cilium"
    network_policy      = "cilium"
    load_balancer_sku   = "standard"
    outbound_type       = "loadBalancer"
    pod_cidr            = var.pod_cidr
    service_cidr        = var.service_cidr
    dns_service_ip      = cidrhost(var.service_cidr, 10)

    load_balancer_profile {
      outbound_ip_address_ids = [azurerm_public_ip.egress.id]
    }
  }

  key_vault_secrets_provider {
    secret_rotation_enabled  = true
    secret_rotation_interval = "2m"
  }

  oms_agent {
    log_analytics_workspace_id      = var.log_analytics_workspace_id
    msi_auth_for_monitoring_enabled = true
  }

  # Weekend nights in Brasília, Kubernetes on Sunday and node images on Saturday; Postgres maintains on Tuesday.
  maintenance_window_auto_upgrade {
    frequency   = "Weekly"
    interval    = 1
    day_of_week = "Sunday"
    start_time  = "00:00"
    utc_offset  = "-03:00"
    duration    = 4
  }

  maintenance_window_node_os {
    frequency   = "Weekly"
    interval    = 1
    day_of_week = "Saturday"
    start_time  = "00:00"
    utc_offset  = "-03:00"
    duration    = 4
  }

  tags = var.tags

  lifecycle {
    ignore_changes = [default_node_pool[0].node_count]
  }

  depends_on = [
    azurerm_role_assignment.subnet,
    azurerm_role_assignment.egress_ip,
  ]
}

resource "azurerm_kubernetes_cluster_node_pool" "shared" {
  name                  = "shared"
  kubernetes_cluster_id = azurerm_kubernetes_cluster.this.id
  mode                  = "User"
  vm_size               = var.shared_pool.vm_size
  auto_scaling_enabled  = true
  min_count             = var.shared_pool.min_count
  max_count             = var.shared_pool.max_count
  zones                 = var.zones
  vnet_subnet_id        = var.subnet_id
  os_sku                = "AzureLinux"
  node_labels           = { "geoassets.io/tier" = "shared" }
  tags                  = var.tags

  temporary_name_for_rotation = "sharedtmp"

  upgrade_settings {
    max_surge = "33%"
  }

  lifecycle {
    ignore_changes = [node_count]
  }
}

resource "azurerm_role_assignment" "acr_pull" {
  scope                = var.container_registry_id
  role_definition_name = "AcrPull"
  principal_id         = azurerm_kubernetes_cluster.this.kubelet_identity[0].object_id
  principal_type       = "ServicePrincipal"
}

# Container Insights with managed identity collects through a data collection rule; only the "Logs and Events" streams
# (container logs, Kubernetes events, pod inventory) to keep ingestion, and the bill, small.
resource "azurerm_monitor_data_collection_rule" "container_insights" {
  name                = "dcr-aks-${var.name}"
  location            = var.location
  resource_group_name = var.resource_group_name
  tags                = var.tags

  destinations {
    log_analytics {
      name                  = "workspace"
      workspace_resource_id = var.log_analytics_workspace_id
    }
  }

  data_flow {
    streams      = local.container_insights_streams
    destinations = ["workspace"]
  }

  data_sources {
    extension {
      name           = "ContainerInsightsExtension"
      extension_name = "ContainerInsights"
      streams        = local.container_insights_streams
      extension_json = jsonencode({
        dataCollectionSettings = {
          interval               = "1m"
          namespaceFilteringMode = "Off"
          enableContainerLogV2   = true
        }
      })
    }
  }
}

resource "azurerm_monitor_data_collection_rule_association" "container_insights" {
  name                    = "ContainerInsightsExtension"
  target_resource_id      = azurerm_kubernetes_cluster.this.id
  data_collection_rule_id = azurerm_monitor_data_collection_rule.container_insights.id
}

# Control plane audit (who did what through the API server, without the read-only noise) and Entra authentication.
resource "azurerm_monitor_diagnostic_setting" "control_plane" {
  name                       = "control-plane"
  target_resource_id         = azurerm_kubernetes_cluster.this.id
  log_analytics_workspace_id = var.log_analytics_workspace_id

  enabled_log {
    category = "kube-audit-admin"
  }

  enabled_log {
    category = "guard"
  }
}

# Workloads are reached only through the Application Gateway: a Service of type LoadBalancer must be internal.
data "azurerm_policy_definition" "internal_load_balancers" {
  name = "3fc4dc25-5baf-40d8-9b05-7fe74c1bc64e" # Kubernetes clusters should use internal load balancers
}

resource "azurerm_resource_policy_assignment" "internal_load_balancers" {
  name                 = "aks-internal-load-balancers"
  resource_id          = azurerm_kubernetes_cluster.this.id
  policy_definition_id = data.azurerm_policy_definition.internal_load_balancers.id
  parameters           = jsonencode({ effect = { value = "Deny" } })
}

# Pod Security Standards "restricted", audited (not enforced) until the charts (XD01-553) comply.
data "azurerm_policy_set_definition" "pod_security_restricted" {
  name = "42b8ef37-b724-4e24-bbc8-7a7708edfe00" # Kubernetes cluster pod security restricted standards for Linux-based workloads
}

resource "azurerm_resource_policy_assignment" "pod_security_restricted" {
  name                 = "aks-pod-security-restricted"
  resource_id          = azurerm_kubernetes_cluster.this.id
  policy_definition_id = data.azurerm_policy_set_definition.pod_security_restricted.id
  parameters           = jsonencode({ effect = { value = "Audit" } })
}
