locals {
  # The Helm release's pods run as service_account (the charts' default: the release name); its pre-install/pre-upgrade
  # migration Jobs (XD01-554) as the hook service account <release>-migrations, which mounts the same Key Vault secrets
  # through the Secrets Store CSI driver — so both are federated to this identity.
  service_account            = coalesce(var.service_account, var.release)
  migrations_service_account = "${var.release}-migrations"
}

resource "azurerm_user_assigned_identity" "this" {
  name                = "id-${var.name}"
  location            = var.location
  resource_group_name = var.resource_group_name
  tags                = var.tags
}

resource "azurerm_federated_identity_credential" "this" {
  name                      = "fic-${var.namespace}-${local.service_account}"
  user_assigned_identity_id = azurerm_user_assigned_identity.this.id
  audience                  = ["api://AzureADTokenExchange"]
  issuer                    = var.oidc_issuer_url
  subject                   = "system:serviceaccount:${var.namespace}:${local.service_account}"
}

resource "azurerm_federated_identity_credential" "migrations" {
  name                      = "fic-${var.namespace}-${local.migrations_service_account}"
  user_assigned_identity_id = azurerm_user_assigned_identity.this.id
  audience                  = ["api://AzureADTokenExchange"]
  issuer                    = var.oidc_issuer_url
  subject                   = "system:serviceaccount:${var.namespace}:${local.migrations_service_account}"

  # Entra refuses concurrent federated-credential writes on one identity: create them one after the other.
  depends_on = [azurerm_federated_identity_credential.this]
}

resource "azurerm_role_assignment" "secrets_user" {
  scope                = var.key_vault_id
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.this.principal_id
  principal_type       = "ServicePrincipal"
}
