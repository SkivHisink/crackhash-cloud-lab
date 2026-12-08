variable "folder_id" {
  type        = string
  description = "Cloud folder of the course."
}

variable "zone" {
  type    = string
  default = "ru-central1-a"
}

variable "name_prefix" {
  type    = string
  default = "crackhash"
}

variable "api_allowed_cidrs" {
  type        = list(string)
  description = "Who may reach the Kubernetes API (teacher and university NAT addresses). Narrow it down for real use."
  default     = ["0.0.0.0/0"]
}

variable "k8s_version" {
  type        = string
  description = "Kubernetes version; null = default version of the release channel."
  default     = null
}

variable "nodes" {
  description = "Worker node group. One group of identical nodes keeps the cost model simple."
  type = object({
    cores         = number
    memory_gb     = number
    core_fraction = number
    disk_type     = string
    disk_size_gb  = number
    preemptible   = bool
    min           = number
    max           = number
    initial       = number
  })
  default = {
    cores         = 4
    memory_gb     = 8
    core_fraction = 100
    disk_type     = "network-ssd" # node disks on SSD: the zonal network-hdd quota stays for student volumes (PVCs)
    disk_size_gb  = 32
    preemptible   = true # ~3x cheaper; stateful pods survive node loss thanks to PVCs and the replica set
    min           = 1
    max           = 4
    initial       = 1
  }
}

variable "report_retention_days" {
  type        = number
  description = "Check reports are deleted automatically after this many days."
  default     = 60
}
