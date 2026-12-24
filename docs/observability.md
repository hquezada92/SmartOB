# Observability & Telemetry

## 1. Middleware Pipeline Order

1. `CorrelationIdMiddleware` (outermost)
2. `UseExceptionHandler()` (RFC 7807 `ProblemDetails` with correlation ID)
3. HTTPS redirection + HSTS (non-Development) + `SecurityHeadersMiddleware` + Rate Limiter + CORS
4. `UseAuthentication()`
5. `TenantTelemetryMiddleware` (enriches scopes/traces with opaque UUIDs only)
6. `UseAuthorization()`

## 2. Correlation IDs

- Incoming `X-Correlation-ID` is sanitized to `[A-Za-z0-9._-]`, max 64 characters.
- Invalid or missing headers fall back to `Activity.Current?.TraceId` or `HttpContext.TraceIdentifier`.
- Assigned to `HttpContext.TraceIdentifier`, echoed on response `X-Correlation-ID`, tagged on `Activity.Current` (`smartob.correlation_id`), and recorded in `audit_logs.CorrelationId`.

## 3. Native Diagnostics Catalog

| Type | Name | Tags / Notes |
|---|---|---|
| `ActivitySource` | `SmartOB.Application` | Spans: `CQRS <RequestName>` |
| `Counter<long>` | `smartob.cqrs.requests` | `request_name`, `outcome` (`success`, `failure`, `exception`) |
| `Histogram<double>` | `smartob.cqrs.request.duration` | Unit `ms`; slow requests >= 500 ms log warning |

## 4. PII-Safety Rules

- Never attach emails, names, API keys, store credentials, filenames, or payloads to logs, spans, or metrics.
- `TenantTelemetryMiddleware` attaches only `TenantId` (UUID or `"platform"`) and `ActorUserId` (UUID).

## 5. Health & Readiness Probes

- `GET /health` (anonymous): Liveness probe (`200 OK`, no DB dependency).
- `GET /ready` (anonymous): Readiness probe running `DatabaseHealthCheck` (`200 OK` or `503 Service Unavailable`).
- Both return structured JSON (`status`, `totalDurationMs`, `checks`) without stack traces or connection strings.

## 6. OpenTelemetry Configuration

```json
{
  "Observability": {
    "ServiceName": "SmartOB.Api",
    "OtlpEndpoint": "",
    "ConsoleExporter": false,
    "JsonConsoleLogs": false
  }
}
```
