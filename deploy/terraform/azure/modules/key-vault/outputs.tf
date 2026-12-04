output "id" {
  description = "Vault id; available only once the officers can write to it and the private endpoint exists."
  value       = azurerm_key_vault.this.id
  depends_on  = [azurerm_role_assignment.officer, azurerm_private_endpoint.this]
}

output "name" {
  description = "Vault name."
  value       = azurerm_key_vault.this.name
}

output "vault_uri" {
  description = "Vault URI (the SecretProviderClass's keyvaultName is the name; this is for certificate secret ids)."
  value       = azurerm_key_vault.this.vault_uri
}
