variable "name" {
  description = "Namespace name (<name>.servicebus.windows.net is globally unique)."
  type        = string

  validation {
    condition     = can(regex("^[a-zA-Z][a-zA-Z0-9-]{4,48}[a-zA-Z0-9]$", var.name))
    error_message = "name must be 6-50 characters: letters, digits and hyphens, starting with a letter."
  }
}

variable "location" {
  description = "Azure region."
  type        = string
}

variable "resource_group_name" {
  description = "Resource group of the namespace."
  type        = string
}

variable "topic_name" {
  description = "The workflow topic every host publishes to and reads from (WorkflowServiceBus:TopicName, WorkflowServiceBusConsumer:TopicName)."
  type        = string
  default     = "geoassets.workflow"
}

variable "message_ttl" {
  description = "Topic default message time to live (ISO 8601). Long enough to outlive a host outage; the emulator's is PT1H."
  type        = string
  default     = "P14D"
}

variable "allowed_ip_ranges" {
  description = "Addresses admitted by the namespace's IP firewall (the AKS egress IP, plus any operator range)."
  type        = list(string)

  validation {
    condition     = length(var.allowed_ip_ranges) > 0 && alltrue([for c in var.allowed_ip_ranges : can(cidrnetmask(c)) && tonumber(split("/", c)[1]) >= 8])
    error_message = "allowed_ip_ranges must list at least one IPv4 CIDR with a prefix of /8 or longer."
  }
}

variable "active_messages_threshold" {
  description = "Average active messages on the topic (over 15 minutes) that raise an alert."
  type        = number
  default     = 1000
}

variable "action_group_id" {
  description = "Action group notified by the backlog and dead-letter alerts."
  type        = string
}

variable "tags" {
  description = "Tags applied to every resource."
  type        = map(string)
}
