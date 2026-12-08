variable "folder_id" {
  type = string
}

variable "cluster_name" {
  type    = string
  default = "crackhash"
}

variable "registry_name" {
  type    = string
  default = "crackhash"
}

variable "checker_lockbox_secret_id" {
  type        = string
  description = "Output checker_lockbox_secret_id of infra/platform."
}

variable "students" {
  type        = list(string)
  description = "Pseudonyms only (s01, s02, ...). The mapping to real names stays with the teacher, outside the cloud."

  validation {
    condition     = alltrue([for s in var.students : can(regex("^s[0-9]{2}$", s))])
    error_message = "Use pseudonyms like s01..s99 — no names or student IDs in cloud resources."
  }
}

variable "quota" {
  description = "Per-student namespace quota. Sized for the reference Lab 3 deployment with up to 3 workers."
  type = object({
    requests_cpu    = string
    requests_memory = string
    limits_memory   = string
    pods            = number
    pvcs            = number
    storage         = string
  })
  default = {
    requests_cpu    = "2"
    requests_memory = "3Gi"
    limits_memory   = "6Gi"
    pods            = 16
    pvcs            = 6
    storage         = "12Gi"
  }
}

variable "output_dir" {
  type        = string
  description = "Where per-student access bundles (kubeconfig, registry key) are written. Gitignored; hand out privately."
  default     = "../../out/students"
}
