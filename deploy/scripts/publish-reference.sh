#!/usr/bin/env bash
# Builds the reference images, pushes them to the course registry and writes a submission overlay pinned by
# digest — exactly what a student does before handing in Lab 3.
#   deploy/scripts/publish-reference.sh cr.yandex/<registry-id> reference
set -euo pipefail
PREFIX=${1:?registry prefix, e.g. cr.yandex/crp123}
OWNER=${2:-reference}
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
VERSION=$(git -C "$ROOT" describe --always --dirty 2>/dev/null || echo dev)
OVERLAY="$ROOT/deploy/k8s/overlays/submission"

declare -A DIGEST
for app in manager worker; do
  name="$PREFIX/$OWNER/$app:$VERSION"
  docker build --platform linux/amd64 -f "$ROOT/src/CrackHash.${app^}/Dockerfile" \
    --build-arg VERSION="$VERSION" --build-arg COMMIT="$VERSION" -t "$name" "$ROOT"
  docker push "$name"
  DIGEST[$app]=$(docker inspect --format '{{index .RepoDigests 0}}' "$name" | sed 's/.*@//')
done

mkdir -p "$OVERLAY"
cat > "$OVERLAY/kustomization.yaml" <<EOF
# Lab 3 submission: what the checker deploys. Images are pinned by digest.
apiVersion: kustomize.config.k8s.io/v1beta1
kind: Kustomization
resources:
  - ../../base
images:
  - name: crackhash-manager
    newName: $PREFIX/$OWNER/manager
    digest: ${DIGEST[manager]}
  - name: crackhash-worker
    newName: $PREFIX/$OWNER/worker
    digest: ${DIGEST[worker]}
  # Course mirror (deploy/scripts/mirror-images.sh): no dependency on Docker Hub rate limits behind a shared NAT.
  - name: mongo
    newName: $PREFIX/mirror/mongo
  - name: rabbitmq
    newName: $PREFIX/mirror/rabbitmq
EOF
echo "Submission overlay written to $OVERLAY/kustomization.yaml"
