output "virtual_network_id" {
  description = "VNet id."
  value       = azurerm_virtual_network.this.id
}

output "aks_subnet_id" {
  description = "Subnet of the AKS nodes."
  value       = azurerm_subnet.aks.id
}

output "aks_subnet_cidr" {
  description = "CIDR of the AKS node subnet (internal load balancer IPs come from it)."
  value       = local.subnets.aks
}

output "postgres_subnet_id" {
  description = "Subnet delegated to Postgres Flexible Server."
  value       = azurerm_subnet.postgres.id
}

output "app_gateway_subnet_id" {
  description = "Subnet dedicated to the Application Gateway."
  value       = azurerm_subnet.app_gateway.id
}

output "private_endpoints_subnet_id" {
  description = "Subnet of the private endpoints."
  value       = azurerm_subnet.private_endpoints.id
}

output "postgres_private_dns_zone_id" {
  description = "Private DNS zone of the environment's Flexible Servers (linked before any server is created)."
  value       = azurerm_private_dns_zone.postgres.id
  depends_on  = [azurerm_private_dns_zone_virtual_network_link.postgres]
}

output "key_vault_private_dns_zone_id" {
  description = "privatelink.vaultcore.azure.net zone, linked to the VNet."
  value       = azurerm_private_dns_zone.key_vault.id
  depends_on  = [azurerm_private_dns_zone_virtual_network_link.key_vault]
}
