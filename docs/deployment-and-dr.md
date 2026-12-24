# Deployment, Zero-Downtime Migrations & Disaster Recovery

## 1. Recovery Objectives

- **RPO:** <= 24 hours (daily automated dumps; <= 5 minutes when paired with PostgreSQL WAL PITR)
- **RTO:** <= 60 minutes (atomic `pg_restore` + automated post-restore RLS check + S3 DR sync)

## 2. Zero-Downtime Expand-and-Contract Migrations

Runtime containers connect as least-privilege `smartob_app` and **never** auto-migrate. Run migrations pre-deploy as the DB owner (`smartob`):

```bash
# Optional DBA review SQL
./infra/scripts/deploy-migrate.sh --script-only ./migrations-idempotent.sql

# Apply pre-deploy migrations
SMARTOB_DB="Host=...;Database=smartob;Username=smartob;Password=..." \
  ./infra/scripts/deploy-migrate.sh
```

1. **Expand (Release N):** Add nullable columns, new tables (with `ENABLE`/`FORCE` RLS + `TenantId`-leading indexes), or indexes compatible with Release N-1.
2. **Deploy (Release N):** Roll out new API image, wait for `GET /ready` `200 OK`, drain old containers (`stop_grace_period: 30s`).
3. **Contract (Release N+1):** Drop obsolete columns/tables only after Release N-1 is fully retired.
4. **Rollback:** Roll back the application container/route against the expanded schema—never run destructive down-migrations in production.

## 3. Backup & Restore Drills

```bash
# PostgreSQL backup (checksummed; supports GPG_RECIPIENT & BACKUP_S3_URI)
SMARTOB_DB_URL="postgresql://smartob:...@host:5432/smartob" \
  ./infra/scripts/backup-postgres.sh

# PostgreSQL restore + mandatory post-restore RLS & REVOKE UPDATE verification
SMARTOB_DB_URL="postgresql://smartob:...@host:5432/smartob" \
  ./infra/scripts/restore-postgres.sh ./backups/postgres/smartob-YYYYMMDDTHHMMSSZ.dump --confirm

# S3 encrypted blob sync to DR bucket
SOURCE_S3_URI="s3://smartob-uploads" DR_S3_URI="s3://smartob-uploads-dr" \
  ./infra/scripts/backup-storage.sh
```

> **CRITICAL:** Back up `Security:FieldEncryptionKey` in an independent KMS/Secrets Manager separate from PostgreSQL and S3 backups. Without it, encrypted API keys, store credentials, and item photos cannot be decrypted.
