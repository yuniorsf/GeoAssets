terraform {
  required_version = ">= 1.11, < 2.0"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.50"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.7"
    }
    azapi = {
      source  = "azure/azapi"
      version = "~> 2.14"
    }
  }

  # Partial configuration: `terraform init -backend-config=../backend.hcl -backend-config=container_name=tfstate-<root>`
  # (README, "State"). The real names are never committed.
  backend "azurerm" {}
}
