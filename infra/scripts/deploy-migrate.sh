#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "${REPO_ROOT}/backend"

dotnet ef --version >/dev/null 2>&1 || dotnet tool restore >/dev/null

echo "==> Checking for pending EF Core model changes..."
dotnet ef migrations has-pending-model-changes \
  --project src/SmartOB.Infrastructure \
  --startup-project src/SmartOB.Api

if [[ "${1:-}" == "--script-only" ]]; then
  OUT_FILE="${2:-./migrations-idempotent.sql}"
  echo "==> Generating idempotent SQL script at ${OUT_FILE}..."
  dotnet ef migrations script --idempotent \
    --project src/SmartOB.Infrastructure \
    --startup-project src/SmartOB.Api \
    --output "${OUT_FILE}"
  exit 0
fi

: "${SMARTOB_DB:?SMARTOB_DB (DB owner connection string) must be set}"
export ConnectionStrings__SmartOB="${SMARTOB_DB}"

echo "==> Applying migrations to PostgreSQL..."
dotnet ef database update \
  --project src/SmartOB.Infrastructure \
  --startup-project src/SmartOB.Api

echo "==> Migrations applied successfully."
