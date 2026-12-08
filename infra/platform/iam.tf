# Service accounts with the narrowest roles that make each component work.

# Used by the Managed Kubernetes control plane to manage cloud resources for the cluster.
resource "yandex_iam_service_account" "cluster" {
  name        = "${var.name_prefix}-k8s-cluster"
  description = "Managed Kubernetes control plane"
}

resource "yandex_resourcemanager_folder_iam_member" "cluster_agent" {
  folder_id = var.folder_id
  role      = "k8s.clusters.agent"
  member    = "serviceAccount:${yandex_iam_service_account.cluster.id}"
}

resource "yandex_resourcemanager_folder_iam_member" "cluster_public_ip" {
  folder_id = var.folder_id
  role      = "vpc.publicAdmin" # public endpoint of the API server
  member    = "serviceAccount:${yandex_iam_service_account.cluster.id}"
}

# Used by nodes: only pulls images, and only from the course registry (binding in registry.tf).
resource "yandex_iam_service_account" "nodes" {
  name        = "${var.name_prefix}-k8s-nodes"
  description = "Kubernetes nodes: pull images from the course registry"
}

# Used by the checker: writes reports into one bucket (ACL grant in storage.tf), nothing else.
resource "yandex_iam_service_account" "checker" {
  name        = "${var.name_prefix}-checker"
  description = "Uploads check reports to the reports bucket"
}

resource "yandex_iam_service_account_static_access_key" "checker" {
  service_account_id = yandex_iam_service_account.checker.id
  description        = "S3 access for the checker (stored in Lockbox)"
}

# Used by Terraform to create the reports bucket.
resource "yandex_iam_service_account" "storage_admin" {
  name        = "${var.name_prefix}-storage-admin"
  description = "Terraform: manages the reports bucket"
}

resource "yandex_resourcemanager_folder_iam_member" "storage_admin" {
  folder_id = var.folder_id
  role      = "storage.admin" # managing the bucket ACL grant for the checker requires admin, editor is not enough
  member    = "serviceAccount:${yandex_iam_service_account.storage_admin.id}"
}

resource "yandex_iam_service_account_static_access_key" "storage_admin" {
  service_account_id = yandex_iam_service_account.storage_admin.id
  description        = "Terraform: reports bucket management"
}

# Kubernetes Secrets are encrypted in etcd with a cloud KMS key.
resource "yandex_kms_symmetric_key" "k8s_secrets" {
  name              = "${var.name_prefix}-k8s-secrets"
  default_algorithm = "AES_256"
  rotation_period   = "8760h" # yearly
}

resource "yandex_kms_symmetric_key_iam_binding" "cluster_encrypter" {
  symmetric_key_id = yandex_kms_symmetric_key.k8s_secrets.id
  role             = "kms.keys.encrypterDecrypter"
  members          = ["serviceAccount:${yandex_iam_service_account.cluster.id}"]
}
