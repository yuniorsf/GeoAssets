locals {
  frontend_ip   = "public"
  port_http     = "http"
  port_https    = "https"
  ordered_sites = sort(keys(var.sites))
  # Rule priorities: HTTPS rules 100, 110, ...; their HTTP->HTTPS redirects 1100, 1110, ...
  priority = { for i, k in local.ordered_sites : k => 100 + i * 10 }
}

resource "azurerm_public_ip" "this" {
  name                = "pip-agw-${var.name}"
  location            = var.location
  resource_group_name = var.resource_group_name
  allocation_method   = "Static"
  sku                 = "Standard"
  zones               = var.zones
  tags                = var.tags
}

resource "azurerm_user_assigned_identity" "this" {
  name                = "id-agw-${var.name}"
  location            = var.location
  resource_group_name = var.resource_group_name
  tags                = var.tags
}

# Certificates are read as secrets (the PFX behind a Key Vault certificate).
resource "azurerm_role_assignment" "key_vault" {
  scope                = var.key_vault_id
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.this.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_web_application_firewall_policy" "this" {
  name                = "waf-${var.name}"
  location            = var.location
  resource_group_name = var.resource_group_name
  tags                = var.tags

  policy_settings {
    enabled                          = true
    mode                             = "Prevention"
    request_body_check               = true
    request_body_inspect_limit_in_kb = 128
    # Projects (layer scope up to ~6.5 MB) and bulk import chunks exceed the WAF's 2 MB body limit: inspect the first
    # 128 KB and let the rest through instead of rejecting the request.
    request_body_enforcement    = false
    max_request_body_size_in_kb = 2000
    file_upload_limit_in_mb     = 100
  }

  managed_rules {
    managed_rule_set {
      type    = "Microsoft_DefaultRuleSet"
      version = "2.1"
    }
  }
}

resource "azurerm_application_gateway" "this" {
  name                              = "agw-${var.name}"
  location                          = var.location
  resource_group_name               = var.resource_group_name
  zones                             = var.zones
  firewall_policy_id                = azurerm_web_application_firewall_policy.this.id
  force_firewall_policy_association = true
  http2_enabled                     = true
  tags                              = var.tags

  sku {
    name = "WAF_v2"
    tier = "WAF_v2"
  }

  autoscale_configuration {
    min_capacity = var.min_capacity
    max_capacity = var.max_capacity
  }

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.this.id]
  }

  ssl_policy {
    policy_type = "Predefined"
    policy_name = "AppGwSslPolicy20220101S"
  }

  gateway_ip_configuration {
    name      = "gateway"
    subnet_id = var.subnet_id
  }

  frontend_ip_configuration {
    name                 = local.frontend_ip
    public_ip_address_id = azurerm_public_ip.this.id
  }

  frontend_port {
    name = local.port_http
    port = 80
  }

  frontend_port {
    name = local.port_https
    port = 443
  }

  dynamic "ssl_certificate" {
    for_each = var.sites
    content {
      name                = ssl_certificate.key
      key_vault_secret_id = ssl_certificate.value.certificate_key_vault_secret
    }
  }

  dynamic "backend_address_pool" {
    for_each = var.sites
    content {
      name         = backend_address_pool.key
      ip_addresses = [backend_address_pool.value.backend_ip_address]
    }
  }

  dynamic "probe" {
    for_each = var.sites
    content {
      name                = probe.key
      protocol            = "Http"
      host                = probe.value.host_name
      path                = probe.value.probe_path
      interval            = 30
      timeout             = 30
      unhealthy_threshold = 3

      match {
        status_code = ["200-399"]
      }
    }
  }

  # TLS ends here; the hop to the internal load balancer stays inside the VNet. The original Host header is kept.
  dynamic "backend_http_settings" {
    for_each = var.sites
    content {
      name                  = backend_http_settings.key
      protocol              = "Http"
      port                  = backend_http_settings.value.backend_port
      cookie_based_affinity = "Disabled"
      request_timeout       = var.request_timeout_seconds
      probe_name            = backend_http_settings.key
    }
  }

  dynamic "http_listener" {
    for_each = var.sites
    content {
      name                           = "${http_listener.key}-https"
      frontend_ip_configuration_name = local.frontend_ip
      frontend_port_name             = local.port_https
      protocol                       = "Https"
      host_name                      = http_listener.value.host_name
      require_sni                    = true
      ssl_certificate_name           = http_listener.key
    }
  }

  dynamic "http_listener" {
    for_each = var.sites
    content {
      name                           = "${http_listener.key}-http"
      frontend_ip_configuration_name = local.frontend_ip
      frontend_port_name             = local.port_http
      protocol                       = "Http"
      host_name                      = http_listener.value.host_name
    }
  }

  dynamic "redirect_configuration" {
    for_each = var.sites
    content {
      name                 = "${redirect_configuration.key}-to-https"
      redirect_type        = "Permanent"
      target_listener_name = "${redirect_configuration.key}-https"
      include_path         = true
      include_query_string = true
    }
  }

  dynamic "request_routing_rule" {
    for_each = var.sites
    content {
      name                       = "${request_routing_rule.key}-https"
      priority                   = local.priority[request_routing_rule.key]
      rule_type                  = "Basic"
      http_listener_name         = "${request_routing_rule.key}-https"
      backend_address_pool_name  = request_routing_rule.key
      backend_http_settings_name = request_routing_rule.key
    }
  }

  dynamic "request_routing_rule" {
    for_each = var.sites
    content {
      name                        = "${request_routing_rule.key}-http"
      priority                    = local.priority[request_routing_rule.key] + 1000
      rule_type                   = "Basic"
      http_listener_name          = "${request_routing_rule.key}-http"
      redirect_configuration_name = "${request_routing_rule.key}-to-https"
    }
  }

  depends_on = [azurerm_role_assignment.key_vault]
}

resource "azurerm_monitor_diagnostic_setting" "this" {
  name                       = "logs"
  target_resource_id         = azurerm_application_gateway.this.id
  log_analytics_workspace_id = var.log_analytics_workspace_id

  enabled_log {
    category = "ApplicationGatewayAccessLog"
  }

  enabled_log {
    category = "ApplicationGatewayFirewallLog"
  }
}
