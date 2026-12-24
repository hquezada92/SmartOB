#!/usr/bin/env bash
set -euo pipefail

BASE_URL="${BASE_URL:-http://localhost:5150}"
EMAIL="${SMARTOB_EMAIL:-tech@demo.smartob.local}"
PASSWORD="${SMARTOB_PASSWORD:-SmartOB!Dev123}"

if command -v k6 >/dev/null 2>&1; then
  exec k6 run "$(dirname "$0")/../loadtest/smoke.k6.js"
fi

echo "==> k6 not found; running lightweight curl smoke check against ${BASE_URL}..."
curl -fsS "${BASE_URL}/health" >/dev/null
curl -fsS "${BASE_URL}/ready" >/dev/null

TOKEN="$(curl -fsS -X POST "${BASE_URL}/api/v1/auth/login" \
  -H "Content-Type: application/json" \
  -d "{\"email\":\"${EMAIL}\",\"password\":\"${PASSWORD}\"}" \
  | python3 -c 'import json,sys; print(json.load(sys.stdin)["accessToken"])')"

for i in $(seq 1 10); do
  curl -fsS "${BASE_URL}/api/v1/orders?page=1&pageSize=10" -H "Authorization: Bearer ${TOKEN}" >/dev/null
  curl -fsS "${BASE_URL}/api/v1/stores?page=1&pageSize=10" -H "Authorization: Bearer ${TOKEN}" >/dev/null
done

echo "==> Smoke check succeeded (10/10 iterations)."
