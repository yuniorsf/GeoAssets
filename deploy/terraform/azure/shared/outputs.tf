output "registry_id" {
  description = "Pass to the environments as container_registry_id."
  value       = azurerm_container_registry.this.id
}

output "registry_login_server" {
  description = "<name>.azurecr.io, the image repository host."
  value       = azurerm_container_registry.this.login_server
}
