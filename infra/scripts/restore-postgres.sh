#!/usr/bin/env bash
set -euo pipefail

DUMP_FILE="${1:-}"
CONFIRM="${2:-}"

if [[ -z "${DUMP_FILE}" || "${CONFIRM}" != "--confirm" ]]; then
  echo "Usage: SMARTOB_DB_URL=postgresql://... $0 <backup.dump> --confirm" >&2
  exit 1
fi

: "${SMARTOB_DB_URL:?SMARTOB_DB_URL (owner postgresql:// URL) must be set}"

if [[ -f "${DUMP_FILE}.sha256" ]]; then
  echo "==> Verifying SHA-256 checksum..."
  sha256sum -c "${DUMP_FILE}.sha256"
fi

echo "==> Restoring database atomically from ${DUMP_FILE}..."
pg_restore --clean --if-exists --no-owner --single-transaction -d "${SMARTOB_DB_URL}" "${DUMP_FILE}"

echo "==> Re-asserting smartob_app grants and verifying ENABLE + FORCE RLS on all tenant tables..."
psql "${SMARTOB_DB_URL}" -v ON_ERROR_STOP=1 <<'SQL'
DO $$
DECLARE
  t text;
  rls_enabled bool;
  rls_forced bool;
BEGIN
  FOREACH t IN ARRAY ARRAY[
    'ai_provider_configs',
    'store_configs',
    'orders',
    'order_items',
    'product_matches',
    'audit_logs',
    'outbox_messages'
  ]
  LOOP
    SELECT c.relrowsecurity, c.relforcerowsecurity
      INTO rls_enabled, rls_forced
      FROM pg_class c
      JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE n.nspname = 'public' AND c.relname = t;

    IF NOT COALESCE(rls_enabled, false) OR NOT COALESCE(rls_forced, false) THEN
      RAISE EXCEPTION 'Post-restore RLS check failed for table % (enabled=%, forced=%)', t, rls_enabled, rls_forced;
    END IF;
  END LOOP;

  IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'smartob_app') THEN
    GRANT USAGE ON SCHEMA public TO smartob_app;
    GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO smartob_app;
    GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO smartob_app;
    REVOKE UPDATE ON audit_logs FROM smartob_app;
  END IF;
END $$;
SQL

echo "==> Restore and post-restore RLS verification passed."
