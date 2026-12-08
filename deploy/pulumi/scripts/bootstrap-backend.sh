#!/usr/bin/env bash
# One-time bootstrap for Pulumi self-managed state on Azure Blob Storage + Azure Key Vault KMS.
# Creates one Entra-only Storage Account (ZRS, TLS 1.2+, versioning, soft-delete, network firewall, CanNotDelete lock),
# one container per Pulumi project/environment, and one RBAC-only Key Vault + KMS key for envelope encryption of
# Pulumi secrets in state.
#
# Usage:
#   RG=rg-geoassets-pulumi-state \
#   SA=stgeoassetspulumi \
#   KV=kv-geoassets-pulumi-kms \
#   LOCATION=brazilsouth \
#   ALLOWED_IPS="203.0.113.10/32" \
#   OPERATOR_OBJECT_ID="<entra-object-id>" \
#   deploy/pulumi/scripts/bootstrap-backend.sh
set -euo pipefail

: "${RG:?Set RG (state resource group name)}"
: "${SA:?Set SA (storage account name, 3-24 lowercase alphanumeric)}"
: "${KV:?Set KV (Key Vault name for Pulumi KMS, 3-24 chars)}"
: "${ALLOWED_IPS:?Set ALLOWED_IPS (comma-separated operator/CI IPs or CIDRs)}"
: "${OPERATOR_OBJECT_ID:?Set OPERATOR_OBJECT_ID (Entra object ID of deployer/CI principal)}"
LOCATION="${LOCATION:-brazilsouth}"
KMS_KEY_NAME="${KMS_KEY_NAME:-pulumi-secrets-key}"

az group create --name "$RG" --location "$LOCATION" >/dev/null

az storage account create \
  --name "$SA" \
  --resource-group "$RG" \
  --location "$LOCATION" \
  --sku Standard_ZRS \
  --kind StorageV2 \
  --min-tls-version TLS1_2 \
  --https-only true \
  --allow-blob-public-access false \
  --allow-shared-key-access false \
  --default-action Deny \
  --bypass None >/dev/null

IFS=',' read -ra IPS <<< "$ALLOWED_IPS"
for ip in "${IPS[@]}"; do
  az storage account network-rule add --account-name "$SA" --resource-group "$RG" --ip-address "$ip" >/dev/null
done

az storage account blob-service-properties update \
  --account-name "$SA" \
  --resource-group "$RG" \
  --enable-versioning true \
  --enable-delete-retention true --delete-retention-days 30 \
  --enable-container-delete-retention true --container-delete-retention-days 30 >/dev/null

SA_ID="$(az storage account show --name "$SA" --resource-group "$RG" --query id -o tsv)"

for container in pulumi-infra-shared pulumi-infra-staging pulumi-infra-production pulumi-workloads-staging pulumi-workloads-production; do
  az storage container-rm create --storage-account "$SA" --resource-group "$RG" --name "$container" >/dev/null
  az role assignment create \
    --assignee "$OPERATOR_OBJECT_ID" \
    --role "Storage Blob Data Contributor" \
    --scope "$SA_ID/blobServices/default/containers/$container" >/dev/null
done

az lock create --name state-cannot-delete --lock-type CanNotDelete --resource "$SA_ID" >/dev/null

# Key Vault KMS for Pulumi secrets provider (azurekeyvault://<kv>.vault.azure.net/keys/<key>)
az keyvault create \
  --name "$KV" \
  --resource-group "$RG" \
  --location "$LOCATION" \
  --enable-rbac-authorization true \
  --enable-purge-protection true \
  --retention-days 90 \
  --default-action Deny \
  --bypass None >/dev/null

for ip in "${IPS[@]}"; do
  az keyvault network-rule add --name "$KV" --resource-group "$RG" --ip-address "$ip" >/dev/null
done

KV_ID="$(az keyvault show --name "$KV" --resource-group "$RG" --query id -o tsv)"
az role assignment create \
  --assignee "$OPERATOR_OBJECT_ID" \
  --role "Key Vault Crypto Officer" \
  --scope "$KV_ID" >/dev/null

az lock create --name kms-cannot-delete --lock-type CanNotDelete --resource "$KV_ID" >/dev/null

echo "Waiting 20s for Key Vault RBAC propagation before creating KMS key..."
sleep 20

az keyvault key create \
  --vault-name "$KV" \
  --name "$KMS_KEY_NAME" \
  --kty RSA \
  --size 2048 >/dev/null

cat <<EOF

Bootstrap complete.
Use with Pulumi CLI (Entra auth, no storage keys):

  export AZURE_STORAGE_ACCOUNT="$SA"
  export AZURE_STORAGE_AUTH_MODE="login"
  pulumi login "azblob://pulumi-infra-staging"
  pulumi stack init staging --secrets-provider="azurekeyvault://${KV}.vault.azure.net/keys/${KMS_KEY_NAME}"
EOF
