#!/usr/bin/env bash
set -euo pipefail

: "${SOURCE_S3_URI:?SOURCE_S3_URI (e.g. s3://smartob-uploads) must be set}"
: "${DR_S3_URI:?DR_S3_URI (e.g. s3://smartob-uploads-dr) must be set}"

echo "==> Syncing encrypted object-storage blobs from ${SOURCE_S3_URI} to ${DR_S3_URI}..."
aws s3 sync "${SOURCE_S3_URI}" "${DR_S3_URI}" --only-show-errors

echo "==> Storage sync complete."
echo "REMINDER: Ensure Security:FieldEncryptionKey is backed up independently in KMS/Vault."
