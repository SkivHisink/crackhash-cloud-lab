# Admission policies (CEL) that close what RBAC cannot express — tested on Kubernetes 1.37:
#  * the checker may manage namespaces, role bindings and quotas only inside chk-*;
#  * pods in student namespaces may only use the student's own repositories, the mirror and official images.
locals {
  registry_prefix = "cr.yandex/${data.yandex_container_registry.this.id}"

  admission_documents = concat(
    split("\n---\n", file("${path.module}/../../deploy/checker/checker-scope-policy.yaml")),
    split("\n---\n", replace(
      file("${path.module}/../../deploy/checker/student-images-policy.yaml.tpl"),
      "$${REGISTRY_PREFIX}",
      local.registry_prefix,
    )),
  )

  admission_objects = {
    for doc in local.admission_documents :
    "${yamldecode(doc).kind}/${yamldecode(doc).metadata.name}" => yamldecode(doc)
  }
}

resource "kubernetes_manifest" "admission" {
  for_each = local.admission_objects
  manifest = each.value
}
