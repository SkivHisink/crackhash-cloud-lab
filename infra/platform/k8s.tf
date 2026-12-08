resource "yandex_kubernetes_cluster" "this" {
  name                    = var.name_prefix
  description             = "Distributed systems course: student namespaces for Lab 3 and the checker"
  network_id              = yandex_vpc_network.this.id
  service_account_id      = yandex_iam_service_account.cluster.id
  node_service_account_id = yandex_iam_service_account.nodes.id
  release_channel         = "REGULAR"
  network_policy_provider = "CALICO" # NetworkPolicy isolates student namespaces from each other
  cluster_ipv4_ranges     = [local.pod_cidr]
  service_ipv4_range      = local.service_cidr

  master {
    version   = var.k8s_version
    public_ip = true

    zonal {
      zone      = var.zone
      subnet_id = yandex_vpc_subnet.k8s.id
    }

    security_group_ids = [
      yandex_vpc_security_group.k8s_internal.id,
      yandex_vpc_security_group.k8s_api.id,
    ]

    maintenance_policy {
      auto_upgrade = true
      maintenance_window {
        day        = "sunday"
        start_time = "03:00"
        duration   = "3h"
      }
    }
  }

  kms_provider {
    key_id = yandex_kms_symmetric_key.k8s_secrets.id
  }

  depends_on = [
    yandex_resourcemanager_folder_iam_member.cluster_agent,
    yandex_resourcemanager_folder_iam_member.cluster_public_ip,
    yandex_container_registry_iam_binding.nodes_puller,
    yandex_kms_symmetric_key_iam_binding.cluster_encrypter,
  ]
}

resource "yandex_kubernetes_node_group" "workers" {
  cluster_id = yandex_kubernetes_cluster.this.id
  name       = "${var.name_prefix}-workers"
  version    = var.k8s_version

  instance_template {
    platform_id = "standard-v3"

    network_interface {
      nat                = false # no public IPs on nodes
      subnet_ids         = [yandex_vpc_subnet.k8s.id]
      security_group_ids = [yandex_vpc_security_group.k8s_internal.id]
    }

    resources {
      cores         = var.nodes.cores
      memory        = var.nodes.memory_gb
      core_fraction = var.nodes.core_fraction
    }

    boot_disk {
      type = var.nodes.disk_type
      size = var.nodes.disk_size_gb
    }

    scheduling_policy {
      preemptible = var.nodes.preemptible
    }

    container_runtime {
      type = "containerd"
    }
  }

  scale_policy {
    auto_scale {
      min     = var.nodes.min
      max     = var.nodes.max
      initial = var.nodes.initial
    }
  }

  allocation_policy {
    location {
      zone = var.zone
    }
  }

  maintenance_policy {
    auto_upgrade = true
    auto_repair  = true
    maintenance_window {
      day        = "sunday"
      start_time = "03:00"
      duration   = "3h"
    }
  }
}
