# The checker deploys each submission into a fresh namespace chk-<attempt> that the student cannot touch,
# injects failures there and deletes the namespace afterwards.
resource "kubernetes_namespace_v1" "checker" {
  metadata {
    name = "crackhash-checker"
    labels = {
      "crackhash.lab/role"                 = "checker"
      "pod-security.kubernetes.io/enforce" = "restricted"
    }
  }
}

resource "kubernetes_service_account_v1" "checker" {
  metadata {
    name      = "checker"
    namespace = kubernetes_namespace_v1.checker.metadata[0].name
  }
}

# Cluster-wide only what is needed to create/remove check namespaces and grant itself `admin` inside them.
resource "kubernetes_cluster_role_v1" "checker" {
  metadata {
    name = "crackhash-checker"
  }

  rule {
    api_groups = [""]
    resources  = ["namespaces"]
    verbs      = ["get", "list", "watch", "create", "delete", "patch"]
  }

  rule {
    api_groups = [""]
    resources  = ["resourcequotas", "limitranges"]
    verbs      = ["get", "list", "create", "update", "patch", "delete"]
  }

  rule {
    api_groups = ["rbac.authorization.k8s.io"]
    resources  = ["rolebindings"]
    verbs      = ["get", "create", "patch", "delete"] # patch: server-side apply
  }

  rule {
    api_groups     = ["rbac.authorization.k8s.io"]
    resources      = ["clusterroles"]
    verbs          = ["bind"]
    resource_names = ["admin"]
  }
}

resource "kubernetes_cluster_role_binding_v1" "checker" {
  metadata {
    name = "crackhash-checker"
  }

  role_ref {
    api_group = "rbac.authorization.k8s.io"
    kind      = "ClusterRole"
    name      = kubernetes_cluster_role_v1.checker.metadata[0].name
  }

  subject {
    kind      = "ServiceAccount"
    name      = kubernetes_service_account_v1.checker.metadata[0].name
    namespace = kubernetes_namespace_v1.checker.metadata[0].name
  }
}

# Reports bucket credentials: Lockbox → Kubernetes Secret (encrypted in etcd with KMS).
data "yandex_lockbox_secret_version" "checker" {
  secret_id = var.checker_lockbox_secret_id
}

locals {
  checker_s3 = { for e in data.yandex_lockbox_secret_version.checker.entries : e.key => e.text_value }
}

resource "kubernetes_secret_v1" "checker_s3" {
  metadata {
    name      = "checker-s3"
    namespace = kubernetes_namespace_v1.checker.metadata[0].name
  }

  data = {
    S3_ACCESS_KEY = local.checker_s3["S3_ACCESS_KEY"]
    S3_SECRET_KEY = local.checker_s3["S3_SECRET_KEY"]
    S3_BUCKET     = local.checker_s3["S3_BUCKET"]
  }
}

resource "kubernetes_config_map_v1" "checker" {
  metadata {
    name      = "checker-config"
    namespace = kubernetes_namespace_v1.checker.metadata[0].name
  }

  data = {
    REGISTRY_PREFIX = "cr.yandex/${data.yandex_container_registry.this.id}"
  }
}
