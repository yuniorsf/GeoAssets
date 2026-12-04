variable "name_prefix" {
  description = "The prefix the environments use (2-6 lowercase letters/digits)."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9]{1,5}$", var.name_prefix))
    error_message = "name_prefix must be 2-6 lowercase letters or digits, starting with a letter."
  }
}

variable "registry_name" {
  description = "Container registry name (<name>.azurecr.io is globally unique): 5-50 lowercase letters and digits."
  type        = string

  validation {
    condition     = can(regex("^[a-z0-9]{5,50}$", var.registry_name))
    error_message = "registry_name must be 5-50 lowercase letters or digits."
  }
}

variable "location" {
  description = "Azure region."
  type        = string
  default     = "brazilsouth"
}

variable "owner" {
  description = "Value of the owner tag."
  type        = string
}
