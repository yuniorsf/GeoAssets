locals {
  tags = {
    environment = "shared"
    workload    = "geoassets"
    owner       = var.owner
    managed_by  = "terraform"
  }
}

resource "azurerm_resource_group" "this" {
  name     = "rg-${var.name_prefix}-shared"
  location = var.location
  tags     = local.tags
}

# One registry for staging and production: an image is promoted by digest, never rebuilt. Standard tier: Entra-only
# pulls (AcrPull for each cluster's kubelet identity), no admin user, no anonymous pull. Private endpoints and network
# rules need Premium (README, "Accepted findings").
resource "azurerm_container_registry" "this" {
  name                   = var.registry_name
  location               = var.location
  resource_group_name    = azurerm_resource_group.this.name
  sku                    = "Standard"
  admin_enabled          = false
  anonymous_pull_enabled = false
  tags                   = local.tags

  lifecycle {
    prevent_destroy = true
  }
}
