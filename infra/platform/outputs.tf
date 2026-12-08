output "cluster_id" {
  value = yandex_kubernetes_cluster.this.id
}

output "cluster_name" {
  value = yandex_kubernetes_cluster.this.name
}

output "registry_id" {
  value = yandex_container_registry.this.id
}

output "registry_url" {
  value = "cr.yandex/${yandex_container_registry.this.id}"
}

output "reports_bucket" {
  value = yandex_storage_bucket.reports.bucket
}

output "checker_lockbox_secret_id" {
  value = yandex_lockbox_secret.checker.id
}

output "kubeconfig_command" {
  description = "Teacher access to the cluster (IAM-based, no static credentials)."
  value       = "yc managed-kubernetes cluster get-credentials ${yandex_kubernetes_cluster.this.name} --external --force"
}
