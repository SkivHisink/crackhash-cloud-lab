# Each student pushes only into cr.yandex/<registry>/<student>/{manager,worker}.
# The checker accepts only images from these repositories, so a submission cannot reuse someone else's build.
locals {
  student_repos = merge([
    for s in var.students : {
      for image in ["manager", "worker"] : "${s}/${image}" => { student = s, image = image }
    }
  ]...)
}

resource "yandex_container_repository" "student" {
  for_each = local.student_repos
  name     = "${data.yandex_container_registry.this.id}/${each.key}"
}

resource "yandex_iam_service_account" "pusher" {
  for_each    = local.students
  name        = "crackhash-push-${each.key}"
  description = "Pushes images of student ${each.key} (own repositories only)"
}

resource "yandex_container_repository_iam_binding" "pusher" {
  for_each      = local.student_repos
  repository_id = yandex_container_repository.student[each.key].id
  role          = "container-registry.images.pusher"
  members       = ["serviceAccount:${yandex_iam_service_account.pusher[each.value.student].id}"]
}

resource "yandex_iam_service_account_key" "pusher" {
  for_each           = local.students
  service_account_id = yandex_iam_service_account.pusher[each.key].id
  description        = "docker login -u json_key --password-stdin cr.yandex < registry-key.json"
  key_algorithm      = "RSA_2048"
}

resource "local_sensitive_file" "registry_key" {
  for_each        = local.students
  filename        = "${var.output_dir}/${each.key}/registry-key.json"
  file_permission = "0600"
  content = jsonencode({
    id                 = yandex_iam_service_account_key.pusher[each.key].id
    service_account_id = yandex_iam_service_account_key.pusher[each.key].service_account_id
    created_at         = yandex_iam_service_account_key.pusher[each.key].created_at
    key_algorithm      = yandex_iam_service_account_key.pusher[each.key].key_algorithm
    public_key         = yandex_iam_service_account_key.pusher[each.key].public_key
    private_key        = yandex_iam_service_account_key.pusher[each.key].private_key
  })
}

resource "local_file" "student_readme" {
  for_each        = local.students
  filename        = "${var.output_dir}/${each.key}/README.txt"
  file_permission = "0644"
  content         = <<-EOT
    CrackHash Lab 3 — access for ${each.key}

    Your namespace: lab-${each.key}
    Your image repositories:
      cr.yandex/${data.yandex_container_registry.this.id}/${each.key}/manager
      cr.yandex/${data.yandex_container_registry.this.id}/${each.key}/worker

    1) kubectl:  export KUBECONFIG=$PWD/kubeconfig && kubectl get pods
    2) registry: docker login --username json_key --password-stdin cr.yandex < registry-key.json
    3) Do not share these files and never commit them: they are your personal credentials.
  EOT
}
