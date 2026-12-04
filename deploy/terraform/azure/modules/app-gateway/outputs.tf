output "public_ip_address" {
  description = "Public address the sites' DNS records point to."
  value       = azurerm_public_ip.this.ip_address
}

output "id" {
  description = "Application Gateway id."
  value       = azurerm_application_gateway.this.id
}
