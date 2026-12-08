#!/usr/bin/env bash
# Before a class or a checking window: start the cluster and refresh the teacher's kubeconfig.
#   infra/scripts/resume.sh [cluster-name]
set -euo pipefail
CLUSTER=${1:-crackhash}
yc managed-kubernetes cluster start --name "$CLUSTER"
yc managed-kubernetes cluster get-credentials --name "$CLUSTER" --external --force
kubectl wait --for=condition=Ready nodes --all --timeout=600s
kubectl get nodes -o wide
