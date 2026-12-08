#!/usr/bin/env bash
# Copies third-party images into the course registry once per semester, so that 15+ students do not
# depend on Docker Hub availability and rate limits.
#   deploy/scripts/mirror-images.sh cr.yandex/<registry-id>
set -euo pipefail
PREFIX=${1:?registry prefix, e.g. cr.yandex/crp123}
for image in mongo:8.0 rabbitmq:4.1-management; do
  docker pull --platform linux/amd64 "$image"
  docker tag "$image" "$PREFIX/mirror/$image"
  docker push "$PREFIX/mirror/$image"
done
