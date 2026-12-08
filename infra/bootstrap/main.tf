# Step 0 (once per cloud folder): the Object Storage bucket that keeps Terraform state of the platform.
# Local state on purpose — this tiny module only creates the bucket and its access key.
#   terraform -chdir=infra/bootstrap init && terraform -chdir=infra/bootstrap apply -var folder_id=...
#   terraform -chdir=infra/bootstrap output -raw backend_config > infra/platform/backend.hcl   (gitignored)
terraform {
  required_version = ">= 1.10"
  required_providers {
    yandex = { source = "yandex-cloud/yandex", version = ">= 0.140" }
  }
}

provider "yandex" {
  folder_id = var.folder_id
}

variable "folder_id" {
  type        = string
  description = "Cloud folder for the course (from `yc config get folder-id`)."
}

variable "name_prefix" {
  type    = string
  default = "crackhash"
}

resource "yandex_iam_service_account" "tfstate" {
  name        = "${var.name_prefix}-tfstate"
  description = "Reads/writes Terraform state only"
}

resource "yandex_resourcemanager_folder_iam_member" "tfstate_storage" {
  folder_id = var.folder_id
  role      = "storage.editor"
  member    = "serviceAccount:${yandex_iam_service_account.tfstate.id}"
}

resource "yandex_iam_service_account_static_access_key" "tfstate" {
  service_account_id = yandex_iam_service_account.tfstate.id
  description        = "S3 backend for Terraform state"
}

# Created with the teacher's IAM token: enabling versioning needs storage.admin,
# while the state service account only reads and writes objects (storage.editor).
resource "yandex_storage_bucket" "tfstate" {
  bucket_prefix = "${var.name_prefix}-tfstate-"
  folder_id     = var.folder_id # required when the bucket is created with a user IAM token
  max_size      = 1073741824    # 1 GiB is plenty for state files

  versioning {
    enabled = true # every apply keeps the previous state version: recoverable mistakes
  }

  depends_on = [yandex_resourcemanager_folder_iam_member.tfstate_storage]
}

output "backend_config" {
  description = "Partial S3 backend configuration for infra/platform and infra/students."
  sensitive   = true
  value       = <<-EOT
    bucket     = "${yandex_storage_bucket.tfstate.bucket}"
    access_key = "${yandex_iam_service_account_static_access_key.tfstate.access_key}"
    secret_key = "${yandex_iam_service_account_static_access_key.tfstate.secret_key}"
  EOT
}
