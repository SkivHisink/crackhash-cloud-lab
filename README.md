# CrackHash Cloud Lab

Облачный стенд с автоматической проверкой отказоустойчивости для лабораторных работ CrackHash
по дисциплине «Распределённые информационные системы» (Yandex Cloud, Managed Kubernetes).

| Что | Где |
|---|---|
| Задание ЛР 3 «CrackHash в Kubernetes» для студентов | [docs/lab3-kubernetes.md](docs/lab3-kubernetes.md) |
| Карточка занятия | [docs/lesson-card.md](docs/lesson-card.md) |
| Инструкция по развёртыванию | [docs/deployment.md](docs/deployment.md) |
| ТЗ на распространение на поток из 8 групп | [docs/scaling-spec.md](docs/scaling-spec.md) |
| Эталонная реализация ЛР 1–3 (C#/.NET 10) | [src/](src/) — `CrackHash.Manager`, `CrackHash.Worker`, `CrackHash.Core`, `CrackHash.Messaging` |
| Проверяющая система | [src/CrackHash.Checker](src/CrackHash.Checker), запуск — [deploy/checker](deploy/checker) |
| Инфраструктура как код | [infra/](infra/) — `bootstrap` (бакет состояния), `platform` (сеть, кластер, реестр, отчёты), `students` (пространства студентов, политики) |
| Манифесты ЛР 3 (эталон) | [deploy/k8s](deploy/k8s) |
| ЛР 1 / ЛР 2 в docker-compose и сценарии отказов ЛР 2 | [deploy/compose](deploy/compose) |

## Как это работает

1. Преподаватель разворачивает платформу Terraform-ом и выдаёт каждому студенту namespace `lab-sNN` (по псевдониму), kubeconfig и личные репозитории образов.
2. Студент разворачивает свою систему в своём namespace и сдаёт ссылку на репозиторий и хеш коммита.
3. Проверяющая система (Job в кластере) разворачивает этот коммит в чистом namespace `chk-*` со свежими паролями, проверяет манифесты, устраивает 9 отказов и сохраняет отчёт (HTML + JSON) в Object Storage.
4. Учебные «поломки» эталона (`CrackHash__Faults__*`) служат отрицательным контролем: каждая проваливает свой сценарий.

## Сборка и тесты

```bash
dotnet build CrackHash.slnx
dotnet test CrackHash.slnx
```
