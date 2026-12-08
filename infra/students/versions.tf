terraform {
  required_version = ">= 1.10"

  required_providers {
    yandex     = { source = "yandex-cloud/yandex", version = ">= 0.140" }
    kubernetes = { source = "hashicorp/kubernetes", version = ">= 2.30" }
    local      = { source = "hashicorp/local", version = ">= 2.5" }
  }

  backend "s3" {
    endpoints                   = { s3 = "https://storage.yandexcloud.net" }
    key                         = "students/terraform.tfstate"
    region                      = "ru-central1"
    skip_region_validation      = true
    skip_credentials_validation = true
    skip_requesting_account_id  = true
    skip_s3_checksum            = true
  }
}

provider "yandex" {
  folder_id = var.folder_id
}

data "yandex_client_config" "me" {}

data "yandex_kubernetes_cluster" "this" {
  name = var.cluster_name
}

data "yandex_container_registry" "this" {
  name = var.registry_name
}

# The teacher's short-lived IAM token is the only credential Terraform uses to talk to the cluster.
provider "kubernetes" {
  host                   = data.yandex_kubernetes_cluster.this.master[0].external_v4_endpoint
  cluster_ca_certificate = data.yandex_kubernetes_cluster.this.master[0].cluster_ca_certificate
  token                  = data.yandex_client_config.me.iam_token
}
