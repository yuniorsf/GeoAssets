variable "name" {
  description = "Consumer host (\"kernel\", \"neutral-operator\", \"silo-<company>\"): names its SAS rule."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{1,40}$", var.name))
    error_message = "name must be lowercase letters, digits and hyphens."
  }
}

variable "topic_id" {
  description = "The workflow topic."
  type        = string
}

variable "subscriptions" {
  description = <<-EOT
    This host's subscriptions: subscription name => its correlation filter, the message type (Service Bus subject,
    "label") and the application properties a message must also carry (e.g. catalogInstanceId). Mirrors
    deploy/broker/Config.json, narrowed by catalogInstanceId on the apply subscriptions.
  EOT
  type = map(object({
    label      = string
    properties = optional(map(string), {})
  }))

  validation {
    condition     = length(var.subscriptions) > 0 && alltrue([for s, f in var.subscriptions : can(regex("^[a-z][a-z0-9-]{1,49}$", s)) && length(f.label) > 0])
    error_message = "subscriptions needs at least one entry; names are lowercase letters, digits and hyphens (max 50)."
  }
}

variable "max_delivery_count" {
  description = "Deliveries before a message is dead-lettered (the emulator's is 10)."
  type        = number
  default     = 10
}

variable "lock_duration" {
  description = "Peek-lock duration (ISO 8601; the emulator's is PT1M)."
  type        = string
  default     = "PT1M"
}

variable "key_vault_id" {
  description = "Vault receiving the host's broker connection string."
  type        = string
}

variable "secret_name" {
  description = "Key Vault secret holding the connection string (WorkflowServiceBus:ConnectionString and WorkflowServiceBusConsumer:ConnectionString)."
  type        = string
}
