# Private subnet for the cluster: nodes have no public addresses, egress (image pulls) goes via a NAT gateway.
resource "yandex_vpc_network" "this" {
  name = "${var.name_prefix}-net"
}

resource "yandex_vpc_gateway" "nat" {
  name = "${var.name_prefix}-nat"
  shared_egress_gateway {}
}

resource "yandex_vpc_route_table" "private" {
  name       = "${var.name_prefix}-private"
  network_id = yandex_vpc_network.this.id

  static_route {
    destination_prefix = "0.0.0.0/0"
    gateway_id         = yandex_vpc_gateway.nat.id
  }
}

resource "yandex_vpc_subnet" "k8s" {
  name           = "${var.name_prefix}-k8s-${var.zone}"
  zone           = var.zone
  network_id     = yandex_vpc_network.this.id
  v4_cidr_blocks = ["10.10.0.0/24"]
  route_table_id = yandex_vpc_route_table.private.id
}

locals {
  pod_cidr     = "10.112.0.0/16"
  service_cidr = "10.96.0.0/16"
}

# Traffic inside the cluster: master <-> nodes, node <-> node, pods and services, health checks.
resource "yandex_vpc_security_group" "k8s_internal" {
  name       = "${var.name_prefix}-k8s-internal"
  network_id = yandex_vpc_network.this.id

  ingress {
    description       = "Master and nodes talk to each other"
    protocol          = "ANY"
    predefined_target = "self_security_group"
    from_port         = 0
    to_port           = 65535
  }

  ingress {
    description    = "Pod and service networks"
    protocol       = "ANY"
    v4_cidr_blocks = [local.pod_cidr, local.service_cidr]
    from_port      = 0
    to_port        = 65535
  }

  ingress {
    description       = "Network load balancer health checks"
    protocol          = "TCP"
    predefined_target = "loadbalancer_healthchecks"
    from_port         = 0
    to_port           = 65535
  }

  ingress {
    description    = "ICMP inside the subnet (diagnostics)"
    protocol       = "ICMP"
    v4_cidr_blocks = yandex_vpc_subnet.k8s.v4_cidr_blocks
  }

  egress {
    description    = "Outbound: registry pulls, Object Storage, updates (through NAT)"
    protocol       = "ANY"
    v4_cidr_blocks = ["0.0.0.0/0"]
    from_port      = 0
    to_port        = 65535
  }
}

# The only public entry point: the Kubernetes API, for kubectl of the teacher and the students.
resource "yandex_vpc_security_group" "k8s_api" {
  name       = "${var.name_prefix}-k8s-api"
  network_id = yandex_vpc_network.this.id

  ingress {
    description    = "Kubernetes API (kubectl)"
    protocol       = "TCP"
    port           = 443
    v4_cidr_blocks = var.api_allowed_cidrs
  }

  ingress {
    description    = "Kubernetes API (kubectl, alternative port)"
    protocol       = "TCP"
    port           = 6443
    v4_cidr_blocks = var.api_allowed_cidrs
  }
}
