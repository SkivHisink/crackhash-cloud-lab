output "namespaces" {
  value = { for s, ns in kubernetes_namespace_v1.student : s => ns.metadata[0].name }
}

output "repositories" {
  value = { for k, r in yandex_container_repository.student : k => "cr.${r.name}" }
}

output "bundles_dir" {
  value = abspath(var.output_dir)
}
