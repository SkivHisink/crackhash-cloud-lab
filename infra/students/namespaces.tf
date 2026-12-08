# One isolated namespace per student: quota, limits, default-deny networking, namespace-only RBAC.
locals {
  students = toset(var.students)
}

resource "kubernetes_namespace_v1" "student" {
  for_each = local.students

  metadata {
    name = "lab-${each.key}"
    labels = {
      "crackhash.lab/role"                         = "student"
      "crackhash.lab/student"                      = each.key
      "pod-security.kubernetes.io/enforce"         = "restricted"
      "pod-security.kubernetes.io/enforce-version" = "latest"
    }
  }
}

resource "kubernetes_resource_quota_v1" "student" {
  for_each = local.students

  metadata {
    name      = "student-quota"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }

  spec {
    hard = {
      "requests.cpu"           = var.quota.requests_cpu
      "requests.memory"        = var.quota.requests_memory
      "limits.memory"          = var.quota.limits_memory
      "pods"                   = var.quota.pods
      "persistentvolumeclaims" = var.quota.pvcs
      "requests.storage"       = var.quota.storage
      "services.loadbalancers" = 0 # nothing is exposed to the internet
      "services.nodeports"     = 0
    }
  }
}

resource "kubernetes_limit_range_v1" "student" {
  for_each = local.students

  metadata {
    name      = "student-defaults"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }

  spec {
    limit {
      type = "Container"
      default_request = {
        cpu    = "50m"
        memory = "64Mi"
      }
      default = {
        memory = "256Mi"
      }
      max = {
        cpu    = "2"
        memory = "2Gi"
      }
    }
  }
}

# --- networking: deny everything, then allow only what the lab needs

resource "kubernetes_network_policy_v1" "default_deny" {
  for_each = local.students

  metadata {
    name      = "default-deny"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }

  spec {
    pod_selector {}
    policy_types = ["Ingress", "Egress"]
  }
}

resource "kubernetes_network_policy_v1" "same_namespace" {
  for_each = local.students

  metadata {
    name      = "allow-same-namespace"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }

  spec {
    pod_selector {}
    policy_types = ["Ingress", "Egress"]

    ingress {
      from {
        pod_selector {}
      }
    }

    egress {
      to {
        pod_selector {}
      }
    }
  }
}

resource "kubernetes_network_policy_v1" "dns" {
  for_each = local.students

  metadata {
    name      = "allow-dns"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }

  spec {
    pod_selector {}
    policy_types = ["Egress"]

    egress {
      to {
        namespace_selector {
          match_labels = { "kubernetes.io/metadata.name" = "kube-system" }
        }
        pod_selector {
          match_labels = { "k8s-app" = "kube-dns" }
        }
      }
      ports {
        port     = "53"
        protocol = "UDP"
      }
      ports {
        port     = "53"
        protocol = "TCP"
      }
    }
  }
}

resource "kubernetes_network_policy_v1" "from_checker" {
  for_each = local.students

  metadata {
    name      = "allow-from-checker"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }

  spec {
    pod_selector {}
    policy_types = ["Ingress"]

    ingress {
      from {
        namespace_selector {
          match_labels = { "crackhash.lab/role" = "checker" }
        }
      }
    }
  }
}

# --- access: a ServiceAccount whose rights end at the namespace boundary

resource "kubernetes_service_account_v1" "student" {
  for_each = local.students

  metadata {
    name      = "student"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }
}

resource "kubernetes_role_v1" "student" {
  for_each = local.students

  metadata {
    name      = "student"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }

  rule {
    api_groups = [""]
    resources  = ["pods", "pods/log", "pods/exec", "pods/portforward", "services", "endpoints", "configmaps", "secrets", "persistentvolumeclaims"]
    verbs      = ["get", "list", "watch", "create", "update", "patch", "delete", "deletecollection"]
  }

  rule {
    api_groups = [""]
    resources  = ["events", "resourcequotas", "limitranges", "serviceaccounts"]
    verbs      = ["get", "list", "watch"] # quotas and limits are visible but not editable
  }

  rule {
    api_groups = ["apps"]
    resources  = ["deployments", "deployments/scale", "statefulsets", "statefulsets/scale", "replicasets", "controllerrevisions"]
    verbs      = ["get", "list", "watch", "create", "update", "patch", "delete", "deletecollection"]
  }

  rule {
    api_groups = ["autoscaling"]
    resources  = ["horizontalpodautoscalers"]
    verbs      = ["get", "list", "watch", "create", "update", "patch", "delete"]
  }

  rule {
    api_groups = ["policy"]
    resources  = ["poddisruptionbudgets"]
    verbs      = ["get", "list", "watch", "create", "update", "patch", "delete"]
  }

  rule {
    api_groups = ["batch"]
    resources  = ["jobs", "cronjobs"]
    verbs      = ["get", "list", "watch", "create", "update", "patch", "delete"]
  }

  rule {
    api_groups = ["networking.k8s.io"]
    resources  = ["networkpolicies"]
    verbs      = ["get", "list", "watch"] # platform policies cannot be removed by the student
  }

  rule {
    api_groups = ["metrics.k8s.io"]
    resources  = ["pods"]
    verbs      = ["get", "list"] # kubectl top
  }
}

resource "kubernetes_role_binding_v1" "student" {
  for_each = local.students

  metadata {
    name      = "student"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }

  role_ref {
    api_group = "rbac.authorization.k8s.io"
    kind      = "Role"
    name      = kubernetes_role_v1.student[each.key].metadata[0].name
  }

  subject {
    kind      = "ServiceAccount"
    name      = kubernetes_service_account_v1.student[each.key].metadata[0].name
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
  }
}

# Token lives until the secret is deleted: `terraform destroy` at the end of the semester revokes all access.
resource "kubernetes_secret_v1" "student_token" {
  for_each = local.students

  metadata {
    name      = "student-token"
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
    annotations = {
      "kubernetes.io/service-account.name" = kubernetes_service_account_v1.student[each.key].metadata[0].name
    }
  }

  type                           = "kubernetes.io/service-account-token"
  wait_for_service_account_token = true
}

resource "local_sensitive_file" "kubeconfig" {
  for_each = local.students

  filename        = "${var.output_dir}/${each.key}/kubeconfig"
  file_permission = "0600"
  content = templatefile("${path.module}/kubeconfig.tftpl", {
    server    = data.yandex_kubernetes_cluster.this.master[0].external_v4_endpoint
    ca_data   = base64encode(data.yandex_kubernetes_cluster.this.master[0].cluster_ca_certificate)
    student   = each.key
    namespace = kubernetes_namespace_v1.student[each.key].metadata[0].name
    token     = kubernetes_secret_v1.student_token[each.key].data["token"]
  })
}
