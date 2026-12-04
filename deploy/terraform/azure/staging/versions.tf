terraform {
  required_version = ">= 1.9, < 2.0"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.50"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.7"
    }
  }

  # Partial configuration: `terraform init -backend-config=../backend.hcl -backend-config=key=<root>.tfstate`
  # (README, "State"). The real names are never committed.
  backend "azurerm" {}
}
