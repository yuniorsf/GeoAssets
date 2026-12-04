output "cluster_id" {
  description = "AKS cluster id."
  value       = azurerm_kubernetes_cluster.this.id
}

output "cluster_name" {
  description = "AKS cluster name."
  value       = azurerm_kubernetes_cluster.this.name
}

output "oidc_issuer_url" {
  description = "OIDC issuer the workload identities' federated credentials trust."
  value       = azurerm_kubernetes_cluster.this.oidc_issuer_url
}

output "egress_ip_address" {
  description = "The cluster's single outbound IP."
  value       = azurerm_public_ip.egress.ip_address
}
