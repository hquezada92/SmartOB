#!/usr/bin/env bash
set -euo pipefail

: "${SMARTOB_DB_URL:?SMARTOB_DB_URL (postgresql://owner:pwd@host:5432/smartob) must be set}"
BACKUP_DIR="${BACKUP_DIR:-./backups/postgres}"
RETENTION_DAYS="${RETENTION_DAYS:-14}"
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
OUT_FILE="${BACKUP_DIR}/smartob-${STAMP}.dump"

mkdir -p "${BACKUP_DIR}"

echo "==> Dumping PostgreSQL database to ${OUT_FILE}..."
pg_dump -Fc --no-acl "${SMARTOB_DB_URL}" -f "${OUT_FILE}"
chmod 0600 "${OUT_FILE}"

sha256sum "${OUT_FILE}" > "${OUT_FILE}.sha256"

if [[ -n "${GPG_RECIPIENT:-}" ]]; then
  echo "==> Encrypting dump for GPG recipient ${GPG_RECIPIENT}..."
  gpg --batch --yes --recipient "${GPG_RECIPIENT}" --encrypt "${OUT_FILE}"
  rm -f "${OUT_FILE}"
  OUT_FILE="${OUT_FILE}.gpg"
  sha256sum "${OUT_FILE}" > "${OUT_FILE}.sha256"
fi

if [[ -n "${BACKUP_S3_URI:-}" ]]; then
  echo "==> Uploading backup to ${BACKUP_S3_URI}..."
  aws s3 cp "${OUT_FILE}" "${BACKUP_S3_URI%/}/$(basename "${OUT_FILE}")"
  aws s3 cp "${OUT_FILE}.sha256" "${BACKUP_S3_URI%/}/$(basename "${OUT_FILE}.sha256")"
fi

find "${BACKUP_DIR}" -type f -mtime +"${RETENTION_DAYS}" -delete
echo "==> Backup completed: ${OUT_FILE}"
