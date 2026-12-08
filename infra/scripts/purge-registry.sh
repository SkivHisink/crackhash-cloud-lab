#!/usr/bin/env bash
# End of semester, before `terraform destroy` of the platform: a registry with images cannot be deleted,
# and stored images are billed. Deletes every image of the course registry.
#   infra/scripts/purge-registry.sh [registry-name]
set -euo pipefail
REGISTRY=${1:-crackhash}
REGISTRY_ID=$(yc container registry get --name "$REGISTRY" --format json | jq -r .id)
yc container image list --registry-id "$REGISTRY_ID" --format json | jq -r '.[].id' | while read -r image; do
  yc container image delete "$image" >/dev/null && echo "deleted $image"
done
echo "registry $REGISTRY is empty"
