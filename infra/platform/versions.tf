terraform {
  required_version = ">= 1.10"

  required_providers {
    yandex = { source = "yandex-cloud/yandex", version = ">= 0.140" }
  }

  # State lives in Object Storage (bucket from infra/bootstrap):
  #   terraform init -backend-config=backend.hcl
  backend "s3" {
    endpoints                   = { s3 = "https://storage.yandexcloud.net" }
    key                         = "platform/terraform.tfstate"
    region                      = "ru-central1"
    skip_region_validation      = true
    skip_credentials_validation = true
    skip_requesting_account_id  = true
    skip_s3_checksum            = true
  }
}

provider "yandex" {
  folder_id = var.folder_id
  zone      = var.zone
}
