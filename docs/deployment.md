# Инструкция по развёртыванию

Все команды выполняются из корня репозитория в bash (Linux, macOS или Git Bash в Windows).

## 0. Что нужно

- Yandex Cloud CLI `yc`, авторизованный под преподавателем (`yc init`), каталог курса.
- Terraform ≥ 1.10, kubectl, Docker, jq.
- Провайдеры Terraform ставятся с зеркала Yandex Cloud: `export TF_CLI_CONFIG_FILE=$PWD/infra/terraform.rc`.

```bash
export YC_TOKEN=$(yc iam create-token)
export YC_CLOUD_ID=$(yc config get cloud-id)
export YC_FOLDER_ID=$(yc config get folder-id)
export TF_CLI_CONFIG_FILE=$PWD/infra/terraform.rc
```

## 1. Бакет для состояния Terraform (один раз)

```bash
terraform -chdir=infra/bootstrap init
terraform -chdir=infra/bootstrap apply -var folder_id=$YC_FOLDER_ID
(umask 077 && terraform -chdir=infra/bootstrap output -raw backend_config > infra/platform/backend.hcl \
  && cp infra/platform/backend.hcl infra/students/backend.hcl)
```

Файлы `backend.hcl` содержат ключ к бакету состояния, а состояние — токены студентов и ключи реестра. Поэтому файлы создаются с правами только для владельца (`umask 077`), в git не попадают, а работать с Terraform нужно на личной, а не общей машине.

## 2. Платформа: сеть, кластер, реестр, отчёты (один раз за семестр)

```bash
cp infra/platform/terraform.tfvars.example infra/platform/terraform.tfvars   # заполнить folder_id и api_allowed_cidrs
terraform -chdir=infra/platform init -backend-config=backend.hcl
terraform -chdir=infra/platform apply
yc managed-kubernetes cluster get-credentials crackhash --external --force
deploy/scripts/mirror-images.sh $(terraform -chdir=infra/platform output -raw registry_url)
```

Создаётся: VPC с приватной подсетью и NAT, группы безопасности (наружу открыт только API Kubernetes для `api_allowed_cidrs`), зональный кластер Managed Kubernetes с Calico и шифрованием Secrets ключом KMS, группа прерываемых узлов с автомасштабированием, Container Registry, приватный бакет отчётов с автоудалением, Lockbox-секрет проверяльщика. Время создания — около 10 минут.

В `api_allowed_cidrs` нужен адрес, с которого Yandex Cloud видит ваши запросы. За VPN он может отличаться от адреса, который показывают зарубежные сервисы вроде ifconfig.me. Признак ошибки: `kubectl` падает по таймауту при здоровом кластере. Узнать точный адрес можно публичной облачной функцией, которая возвращает `event.requestContext.identity.sourceIp`.

Квоты дисков — главное ограничение. Тома MongoDB и RabbitMQ (8 ГБ на один стенд, у студента и у каждой попытки проверки) создаются на сетевых HDD, а у учебного облака лимит HDD — около 100 ГБ на зону. Поэтому загрузочные диски узлов вынесены на SSD (отдельная квота), и весь HDD-лимит остаётся под тома стендов: это около 12 стендов одновременно. Если автомасштабирование не добавляет узлы, причина ищется в `yc compute instance-group list-instances <id группы>`, например `RESOURCE_EXHAUSTED ... network-hdd`. Для группы из 15 студентов квоту HDD нужно заранее увеличить до 200 ГБ.

## 3. Пространства студентов (перед занятием с группой)

```bash
cp infra/students/terraform.tfvars.example infra/students/terraform.tfvars
# students = ["s01", ..., "s15"], checker_lockbox_secret_id = <output платформы>
terraform -chdir=infra/students init -backend-config=backend.hcl
terraform -chdir=infra/students apply
```

В `out/students/sNN/` появляются личные архивы студентов: `kubeconfig`, `registry-key.json`, `README.txt`. Передавайте их только личным каналом.

Этим же шагом ставятся политики допуска (ValidatingAdmissionPolicy, CEL): проверяльщик управляет только namespace `chk-*`, а в пространствах студентов поды запускаются только из своих репозиториев, зеркала и официальных образов MongoDB/RabbitMQ.

## 4. Эталон и проверяющая система

```bash
REG=$(terraform -chdir=infra/platform output -raw registry_url)
deploy/scripts/publish-reference.sh $REG reference          # образы эталона по digest + MongoDB/RabbitMQ из зеркала курса
docker build -f src/CrackHash.Checker/Dockerfile -t $REG/checker:1.3 . && docker push $REG/checker:1.3
sed "s|\${CHECKER_IMAGE}|$REG/checker:1.3|" deploy/checker/janitor.yaml | kubectl apply -f -   # уборщик зависших попыток
```

Контрольный прогон эталона (все сценарии должны быть PASS):

```bash
CHECKER_IMAGE=$REG/checker:1.3 deploy/checker/run-check.sh --student reference \
  --repo https://<публичный репозиторий решения>.git --commit $(git rev-parse HEAD)
```

Без публичного репозитория эталон проверяется из рабочей копии: манифесты рендерятся локально и передаются в Job через ConfigMap.

```bash
CHECKER_IMAGE=$REG/checker:1.3 deploy/checker/run-check.sh --student reference --local deploy/k8s/overlays/submission
```

Отрицательный контроль — та же проверка на версии с учебной поломкой. Каждая поломка обязана провалить свой сценарий:

```bash
CHECKER_IMAGE=$REG/checker:1.3 deploy/checker/run-check.sh --student reference --local deploy/k8s/overlays/faulty-autoack  # FAIL worker_killed
CHECKER_IMAGE=$REG/checker:1.3 deploy/checker/run-check.sh --student reference --local deploy/k8s/overlays/faulty-w1       # FAIL majority_unavailable
```

## 5. Проверка работы студента

```bash
CHECKER_IMAGE=$REG/checker:1.3 deploy/checker/run-check.sh --student s07 \
  --repo https://git.example/s07/crackhash.git --commit 3f2c1ab
```

Скрипт запускает Job в namespace `crackhash-checker`, показывает ход проверки и печатает ссылку на отчёт (HTML и JSON в бакете отчётов, ссылка действует 7 дней).

## 6. Между занятиями и в конце семестра

```bash
infra/scripts/pause.sh     # остановить кластер: мастер и узлы не тарифицируются
infra/scripts/resume.sh    # запустить перед занятием
terraform -chdir=infra/students destroy   # конец семестра: отозвать доступы, удалить namespace и ключи
infra/scripts/purge-registry.sh           # удалить образы: реестр с образами не удаляется и тарифицируется
terraform -chdir=infra/platform destroy   # удалить платформу (бакет отчётов удаляется вместе с содержимым)
```

## Локальная разработка без облака

```bash
docker compose -f deploy/compose/lab1/docker-compose.yml up --build -d     # ЛР 1
docker compose -f deploy/compose/lab2/docker-compose.yml up --build -d     # ЛР 2
deploy/compose/lab2/drills.sh                                               # 5 сценариев отказа ЛР 2

kind create cluster --config deploy/k8s/kind-cluster.yaml                   # ЛР 3 в kind
deploy/k8s/gen-secrets.sh > deploy/k8s/overlays/local/secrets.env
kubectl apply -f deploy/checker/local-rbac.yaml -f deploy/checker/checker-scope-policy.yaml
deploy/checker/run-check.sh --student reference --local deploy/k8s/overlays/local
```
