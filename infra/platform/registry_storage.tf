# Container Registry: students push into their own repositories (infra/students), nodes only pull.
resource "yandex_container_registry" "this" {
  name = var.name_prefix
}

resource "yandex_container_registry_iam_binding" "nodes_puller" {
  registry_id = yandex_container_registry.this.id
  role        = "container-registry.images.puller"
  members     = ["serviceAccount:${yandex_iam_service_account.nodes.id}"]
}

# Reports bucket: private, the checker may only write and read reports; old reports expire.
resource "yandex_storage_bucket" "reports" {
  bucket_prefix = "${var.name_prefix}-reports-"
  access_key    = yandex_iam_service_account_static_access_key.storage_admin.access_key
  secret_key    = yandex_iam_service_account_static_access_key.storage_admin.secret_key
  max_size      = 5368709120 # 5 GiB hard cap
  force_destroy = true       # end of semester: `terraform destroy` removes the reports too, nothing keeps billing

  grant {
    id          = yandex_iam_service_account.checker.id
    type        = "CanonicalUser"
    permissions = ["READ", "WRITE"]
  }

  lifecycle_rule {
    id      = "expire-reports"
    enabled = true
    expiration {
      days = var.report_retention_days
    }
  }

  depends_on = [yandex_resourcemanager_folder_iam_member.storage_admin]
}

# The checker's S3 key never appears in manifests: it is kept in Lockbox and copied into the
# checker namespace by infra/students.
resource "yandex_lockbox_secret" "checker" {
  name        = "${var.name_prefix}-checker"
  description = "S3 credentials of the checker (reports bucket)"
}

resource "yandex_lockbox_secret_version" "checker" {
  secret_id = yandex_lockbox_secret.checker.id

  entries {
    key        = "S3_ACCESS_KEY"
    text_value = yandex_iam_service_account_static_access_key.checker.access_key
  }

  entries {
    key        = "S3_SECRET_KEY"
    text_value = yandex_iam_service_account_static_access_key.checker.secret_key
  }

  entries {
    key        = "S3_BUCKET"
    text_value = yandex_storage_bucket.reports.bucket
  }
}
