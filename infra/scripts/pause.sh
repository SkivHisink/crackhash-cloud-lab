#!/usr/bin/env bash
# Between classes: stop the cluster. The master and the node VMs stop being billed; disks (node boot disks,
# student PVCs) remain and are billed — that is why check namespaces delete their volumes right away.
#   infra/scripts/pause.sh [cluster-name]
set -euo pipefail
CLUSTER=${1:-crackhash}
yc managed-kubernetes cluster stop --name "$CLUSTER"
yc managed-kubernetes cluster get --name "$CLUSTER" --format json | jq -r '"cluster \(.name): \(.status)"'
