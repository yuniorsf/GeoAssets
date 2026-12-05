# The hosts read a plain Npgsql connection string (ConnectionStrings__*), so the server keeps password authentication.
# The password is never in Terraform state: an ephemeral value, sent write-only to the server and to each connection
# string secret, and only when the version below changes. The version follows administrator_password_version, the
# set of databases *and* max_pool_size, so adding a database or resizing the pools rotates the password and rewrites
# every connection string of this server in the same apply (a secret written alone would carry a password the server
# never received). Rotation: bump administrator_password_version (README, "Rotation").
ephemeral "random_password" "administrator" {
  length      = 40
  special     = false
  min_upper   = 2
  min_lower   = 2
  min_numeric = 2
}

locals {
  password_version = parseint(substr(sha256("${var.administrator_password_version}|${join(",", sort(keys(var.databases)))}|${var.max_pool_size}"), 0, 12), 16)
}

resource "azurerm_postgresql_flexible_server" "this" {
  name                              = var.name
  location                          = var.location
  resource_group_name               = var.resource_group_name
  version                           = var.postgres_version
  sku_name                          = var.sku_name
  storage_mb                        = var.storage_mb
  auto_grow_enabled                 = true
  zone                              = var.zone
  delegated_subnet_id               = var.delegated_subnet_id
  private_dns_zone_id               = var.private_dns_zone_id
  public_network_access_enabled     = false
  backup_retention_days             = 14
  geo_redundant_backup_enabled      = false
  administrator_login               = var.administrator_login
  administrator_password_wo         = ephemeral.random_password.administrator.result
  administrator_password_wo_version = local.password_version

  authentication {
    password_auth_enabled         = true
    active_directory_auth_enabled = false
  }

  dynamic "high_availability" {
    for_each = var.high_availability ? [1] : []
    content {
      mode = "ZoneRedundant"
    }
  }

  # Tuesday 06:00 UTC (03:00 in Brasília): never on AKS's weekend windows.
  maintenance_window {
    day_of_week  = 2
    start_hour   = 6
    start_minute = 0
  }

  tags = var.tags

  lifecycle {
    prevent_destroy = true
    # Azure may swap primary and standby zones on a failover, and storage auto-grow raises storage_mb: don't fight
    # either (with prevent_destroy, a shrink would block every plan).
    ignore_changes = [zone, high_availability[0].standby_availability_zone, storage_mb]
  }
}

# Server parameters one at a time: Azure refuses a parameter change while another is in progress on the server.
resource "azurerm_postgresql_flexible_server_configuration" "extensions" {
  name      = "azure.extensions"
  server_id = azurerm_postgresql_flexible_server.this.id
  value     = join(",", var.extensions)
}

resource "azurerm_postgresql_flexible_server_configuration" "log_connections" {
  name      = "log_connections"
  server_id = azurerm_postgresql_flexible_server.this.id
  value     = "on"

  depends_on = [azurerm_postgresql_flexible_server_configuration.extensions]
}

resource "azurerm_postgresql_flexible_server_configuration" "log_checkpoints" {
  name      = "log_checkpoints"
  server_id = azurerm_postgresql_flexible_server.this.id
  value     = "on"

  depends_on = [azurerm_postgresql_flexible_server_configuration.log_connections]
}

resource "azurerm_postgresql_flexible_server_configuration" "connection_throttle" {
  name      = "connection_throttle.enable"
  server_id = azurerm_postgresql_flexible_server.this.id
  value     = "on"

  depends_on = [azurerm_postgresql_flexible_server_configuration.log_checkpoints]
}

# XD01-605: the hosts' reads are short; compiling a 10,000-row read cost about 1 s of its 3.3 s in the pilot rehearsal.
resource "azurerm_postgresql_flexible_server_configuration" "jit" {
  name      = "jit"
  server_id = azurerm_postgresql_flexible_server.this.id
  value     = "off"

  depends_on = [azurerm_postgresql_flexible_server_configuration.connection_throttle]
}

resource "azurerm_postgresql_flexible_server_database" "this" {
  for_each = var.databases

  name      = each.key
  server_id = azurerm_postgresql_flexible_server.this.id
  charset   = "UTF8"
  collation = "en_US.utf8"

  depends_on = [azurerm_postgresql_flexible_server_configuration.jit]

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_key_vault_secret" "connection_string" {
  for_each = var.databases

  name             = each.value
  key_vault_id     = var.key_vault_id
  content_type     = "npgsql-connection-string"
  value_wo         = "Host=${azurerm_postgresql_flexible_server.this.fqdn};Port=5432;Database=${azurerm_postgresql_flexible_server_database.this[each.key].name};Username=${var.administrator_login};Password=${ephemeral.random_password.administrator.result};SSL Mode=VerifyFull;Maximum Pool Size=${var.max_pool_size}"
  value_wo_version = local.password_version
}
