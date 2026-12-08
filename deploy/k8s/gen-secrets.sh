#!/usr/bin/env bash
# Prints a fresh set of secrets in env-file format. Hex passwords are safe inside a MongoDB URI.
#   deploy/k8s/gen-secrets.sh > deploy/k8s/overlays/local/secrets.env
set -euo pipefail
hex() { head -c "$1" /dev/urandom | od -An -tx1 | tr -d ' \n'; }
echo "RABBIT_PASSWORD=$(hex 16)"
echo "MONGO_ROOT_USERNAME=root"
echo "MONGO_ROOT_PASSWORD=$(hex 16)"
echo "MONGO_APP_PASSWORD=$(hex 16)"
echo "MONGO_KEYFILE=$(head -c 756 /dev/urandom | base64 | tr -d '\n')"
