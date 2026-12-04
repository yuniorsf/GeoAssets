output "id" {
  description = "Server id."
  value       = azurerm_postgresql_flexible_server.this.id
}

output "fqdn" {
  description = "Server FQDN (resolves to a private address inside the VNet only)."
  value       = azurerm_postgresql_flexible_server.this.fqdn
}

output "connection_string_secret_names" {
  description = "Key Vault secret holding each database's connection string, by database name."
  value       = { for db, s in azurerm_key_vault_secret.connection_string : db => s.name }
}
