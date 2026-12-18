# Payment Gateway API (.NET 8)

A production-minded ASP.NET Core 8 Payment Gateway API that enables merchants to process card payments through an acquiring bank simulator, import batches (JSON/CSV), and retrieve or query masked payment details for reconciliation and reporting.

## Table of Contents

- [Architecture Overview](#architecture-overview)
- [Solution Structure](#solution-structure)
- [Prerequisites](#prerequisites)
- [Running Locally](#running-locally)
- [Acquiring Bank Simulator Test Cards](#acquiring-bank-simulator-test-cards)
- [API Reference & Examples](#api-reference--examples)
- [HTTP Headers Reference](#http-headers-reference)
- [Configuration Reference](#configuration-reference)
- [Observability & Operations](#observability--operations)
- [Key Design Considerations & Assumptions](#key-design-considerations--assumptions)
- [Running Tests & Coverage](#running-tests--coverage)
- [Troubleshooting & Tips](#troubleshooting--tips)

---

## Architecture Overview

```mermaid
flowchart LR
    Merchant -->|POST /api/Payments| Middleware["CorrelationId + ExceptionHandler + Cache-Control"]
    Merchant -->|GET /api/Payments| Middleware
    Merchant -->|POST /api/Payments/import| Middleware
    Middleware --> Controller["PaymentsController (Merchant Scoping + Item-Weighted Rate Limiter)"]
    Controller -->|DataAnnotations + PaymentGateway.Common| Validation[Model Validation]
    Controller --> Service[PaymentsService]
    Controller --> BatchService[PaymentBatchService]
    BatchService --> Service
    Service --> Fingerprint["HmacPaymentFingerprintService (Keyed HMAC-SHA256)"]
    Service --> Idempotency["InMemoryIdempotencyStore (Bounded TTL + Ref-Counted Locks)"]
    Service --> Mapper["PaymentMapper (Mapperly)"]
    Service --> Metrics["PaymentMetrics (OpenTelemetry / Prometheus)"]
    Service --> BankClient["BankSimulatorClient (Polly v8 Circuit Breaker + Timeout)"]
    BankClient -->|POST /payments| Bank["Acquiring Bank Simulator :8080"]
    Service --> Repo["PaymentsRepository (Append-Only, Merchant-Scoped)"]
```

## Solution Structure

```text
src/
  PaymentGateway.Api/       - ASP.NET Core 8 Web API (controllers, services, Mapperly mappers, bank client, observability, Swagger)
  PaymentGateway.Common/    - Reusable, business-agnostic validation attributes, RFC 4180 CSV reader, keyed HMAC hashing, pagination, and string helpers
test/
  PaymentGateway.Api.Tests/ - Unit, service, controller, and end-to-end API integration tests (xUnit + Moq)
imposters/
  bank_simulator.ejs        - Mountebank configuration for the acquiring bank simulator
Dockerfile                  - Multi-stage, non-root .NET 8 container image for PaymentGateway.Api
docker-compose.yml          - Runs both the acquiring bank simulator and PaymentGateway.Api
PaymentGateway.sln          - Visual Studio / .NET solution file
```

## Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (or later)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (with Linux containers enabled) — required to run the Mountebank acquiring bank simulator

---

## Running Locally

### Option 1 — Full Stack via Docker Compose (Recommended)

Starts both `bank_simulator` (Mountebank) and `payment_gateway_api` in containers:

```powershell
docker-compose up --build -d
```

- **Swagger UI**: http://localhost:5067/swagger
- **Health (Liveness / Readiness)**: http://localhost:5067/health/live · http://localhost:5067/health/ready
- **Prometheus Metrics**: http://localhost:5067/metrics
- **Mountebank Admin / Imposters**: http://localhost:2525

To stop and remove containers:

```powershell
docker-compose down
```

### Option 2 — Local .NET Run (with Bank Simulator in Docker)

1. Start the acquiring bank simulator:
   ```powershell
   docker-compose up -d bank_simulator
   ```
2. Run the API locally:
   ```powershell
   dotnet run --project src/PaymentGateway.Api
   ```
3. Open Swagger UI at http://localhost:5067/swagger (or https://localhost:7092/swagger).

> **Tip**: If you run the API without starting `bank_simulator`, `/health/live`, Swagger, validation (`400 Rejected`), and read endpoints (`GET /api/Payments*`) still work, while `/health/ready` and valid `POST /api/Payments` calls return `503 Service Unavailable`.

---

## Acquiring Bank Simulator Test Cards

The Mountebank imposter in [`imposters/bank_simulator.ejs`](imposters/bank_simulator.ejs) deterministically simulates bank responses based on the **last digit** of `cardNumber`:

| Card Number Last Digit | Example Card Number | Bank Simulator Response | Gateway API Outcome |
| :--- | :--- | :--- | :--- |
| **Odd** (`1, 3, 5, 7, 9`) | `2222405343248877` | `200 OK` (`authorized: true`, generated GUID `authorization_code`) | `201 Created` (`status: "Authorized"`) |
| **Even non-zero** (`2, 4, 6, 8`) | `2222405343248872` | `200 OK` (`authorized: false`, empty `authorization_code`) | `201 Created` (`status: "Declined"`) |
| **Zero** (`0`) | `2222405343248870` | `503 Service Unavailable` | `503 Service Unavailable` (payment not persisted) |

---

## API Reference & Examples

### Endpoints Overview

| Method | Route | Description | Responses |
| :--- | :--- | :--- | :--- |
| `POST` | `/api/Payments` | Validate & process a single card payment (supports `Idempotency-Key`, `X-Merchant-Id`, and concurrency-safe duplicate protection) | `201 Created`, `200 OK` (replay), `400 Bad Request`, `409 Conflict`, `429 Too Many Requests`, `502 Bad Gateway`, `503 Service Unavailable`, `504 Gateway Timeout` |
| `GET` | `/api/Payments/{id}` | Retrieve masked details of a previously processed payment by GUID (merchant-scoped) | `200 OK`, `400 Bad Request`, `404 Not Found` |
| `GET` | `/api/Payments` | List payments for the caller's merchant scope (newest first) with pagination and filters | `200 OK`, `400 Bad Request` |
| `GET` | `/api/Payments/card/{lastFour}` | List merchant-scoped payments matching a 4-digit card suffix (PCI-DSS safe) with optional filters & pagination | `200 OK`, `400 Bad Request` |
| `POST` | `/api/Payments/import` | Batch import a JSON array of payments (`?failOnError=true\|false`, bounded by `MaxBatchSize`) | `200 OK`, `207 Multi-Status` (mid-batch halt), `400 Bad Request`, `429 Too Many Requests` |
| `POST` | `/api/Payments/import/csv` | Batch import from CSV (`multipart/form-data` or raw `text/csv`, `?failOnError=true\|false`, bounded by `MaxBatchSize`) | `200 OK`, `207 Multi-Status` (mid-batch halt), `400 Bad Request`, `429 Too Many Requests` |
| `GET` | `/health/live` | Liveness probe (process responsiveness) | `200 OK` (`Healthy`) |
| `GET` | `/health/ready` | Readiness probe (acquiring bank simulator reachability, 3s timeout) | `200 OK` (`Healthy`), `503 Service Unavailable` (`Unhealthy`) |
| `GET` | `/metrics` | Prometheus scrape endpoint for OpenTelemetry metrics | `200 OK` |

### Payment Request Validation Rules

| Field | Type | Rules | Example |
| :--- | :--- | :--- | :--- |
| `cardNumber` | `string` | Required, 14–19 numeric digits only (no spaces or dashes) | `"2222405343248877"` |
| `expiryMonth` | `int` | Required (missing field returns a required error), `1`–`12` | `12` |
| `expiryYear` | `int` | Required (missing field returns a required error), `1`–`9999`; combined `(expiryMonth, expiryYear)` must be the current month or in the future | `2028` |
| `currency` | `string` | Required, 3-character ISO 4217 code: `GBP`, `USD`, or `EUR` (case-sensitive uppercase) | `"GBP"` |
| `amount` | `int` | Required (missing field returns a required error), integer `>= 1` in minor currency units (e.g., `1050` = `10.50`) | `1050` |
| `cvv` | `string` | Required, 3–4 numeric digits only | `"123"` |

### 1. Process a Payment (`POST /api/Payments`)

```bash
curl -X POST http://localhost:5067/api/Payments \
  -H "Content-Type: application/json" \
  -H "Idempotency-Key: order-1001" \
  -H "X-Merchant-Id: merchant-acme" \
  -d '{
    "cardNumber": "2222405343248877",
    "expiryMonth": 12,
    "expiryYear": 2028,
    "currency": "GBP",
    "amount": 1050,
    "cvv": "123"
  }'
```

- **Authorized (`201 Created`, odd last digit)** — includes `Location: /api/Payments/{id}`:
  ```json
  {
    "id": "3c6c4a30-60cd-411b-ba5d-883cd5a29105",
    "status": "Authorized",
    "cardNumberLastFour": "8877",
    "expiryMonth": 12,
    "expiryYear": 2028,
    "currency": "GBP",
    "amount": 1050
  }
  ```
- **Declined (`201 Created`, even last digit)** — same shape with `"status": "Declined"` (strictly reflects acquiring bank declines).
- **Idempotent Replay (`200 OK`)** — resending the exact same payload with the same `Idempotency-Key` returns the cached payment with header `X-Idempotent-Replayed: true` without contacting the bank again.
- **Intentional Repeat Purchase (`201 Created`)** — submitting an identical payload with a *new* `Idempotency-Key` explicitly expresses merchant intent and processes a fresh authorization (e.g., two identical coffees).
- **Idempotency Conflict / Duplicate Protection (`409 Conflict`)** — reusing an existing `Idempotency-Key` with a different payload, OR submitting an identical *unkeyed* payment within `PaymentGateway:DuplicateWindowMinutes` (default `5` min) of an `Authorized` payment returns `409 Conflict` without calling the bank or fabricating a fake `Declined` payment:
  ```json
  {
    "message": "A matching authorized payment was recently processed. Supply a unique Idempotency-Key to submit an intentional repeat payment.",
    "correlationId": "a1b2c3d4e5f6"
  }
  ```
- **Rejected (`400 Bad Request`, invalid input)** — bank simulator is not called and no payment is stored:
  ```json
  {
    "status": "Rejected",
    "errors": {
      "Currency": ["The Currency field must be one of the following values: GBP, USD, EUR."]
    },
    "message": "The payment request was rejected due to invalid data.",
    "correlationId": "a1b2c3d4e5f6"
  }
  ```
- **Bank Contract Error (`502 Bad Gateway`)** — returned when the acquiring bank rejects the gateway payload with `4xx` or returns an unreadable body (does not trip the circuit breaker).
- **Bank Unavailable (`503 Service Unavailable`, card ending in `0`, bank `5xx`, or circuit breaker open)**:
  ```json
  {
    "message": "We are currently unable to process your payment. Please try again later.",
    "correlationId": "a1b2c3d4e5f6"
  }
  ```
- **Bank Timeout (`504 Gateway Timeout`)** — returned when the acquiring bank times out. Because the bank may have authorized the charge, any supplied `Idempotency-Key` records an indeterminate state so blind retries return `504` instead of double-charging.

### 2. Query & Filter Payments (`GET /api/Payments` & `GET /api/Payments/card/{lastFour}`)

All read endpoints are scoped to the caller's `X-Merchant-Id` (defaulting to `default` when omitted). Supported query parameters (results are ordered newest first):

| Parameter | Type | Default | Constraints |
| :--- | :--- | :--- | :--- |
| `status` | `string` | *(all)* | `Authorized` or `Declined` |
| `currency` | `string` | *(all)* | 3-character code (e.g. `GBP`, `USD`, `EUR`) |
| `minAmount` | `int` | *(none)* | `>= 0`, must be `<= maxAmount` |
| `maxAmount` | `int` | *(none)* | `>= 0`, must be `>= minAmount` |
| `cardNumberLastFour` | `string` | *(all)* | Exactly 4 numeric digits |
| `page` | `int` | `1` | `>= 1` |
| `pageSize` | `int` | `20` | `1`–`100` |

```bash
# Filter by status, currency, and amount range within a merchant scope
curl -H "X-Merchant-Id: merchant-acme" \
  "http://localhost:5067/api/Payments?status=Authorized&currency=GBP&minAmount=500&page=1&pageSize=10"

# Lookup by card suffix (PCI-DSS safe)
curl -H "X-Merchant-Id: merchant-acme" \
  "http://localhost:5067/api/Payments/card/8877?status=Authorized"
```

### 3. Batch Import — JSON (`POST /api/Payments/import`)

- Bounded by `PaymentGateway:MaxBatchSize` (default `50` items) and item-weighted rate limiting (each item consumes 1 write permit).
- `?failOnError=false` (default): processes valid items with bounded concurrency (`MaxBatchConcurrency`, default `4`) and returns `200 OK` with per-item results.
- `?failOnError=true`:
  - Upfront validation failures abort *before* any bank calls and return `400 Bad Request` (`"aborted": true, "partialCommit": false`).
  - Mid-batch bank failures halt remaining unattempted items while **preserving** all already bank-processed payments (never deleting authorized charges without bank void/reversal support) and return **`207 Multi-Status`** (`"aborted": true, "partialCommit": true`).

```bash
curl -X POST "http://localhost:5067/api/Payments/import?failOnError=false" \
  -H "Content-Type: application/json" \
  -d '[
    { "cardNumber": "2222405343248877", "expiryMonth": 12, "expiryYear": 2028, "currency": "GBP", "amount": 1000, "cvv": "123" },
    { "cardNumber": "2222405343248872", "expiryMonth": 12, "expiryYear": 2028, "currency": "USD", "amount": 2500, "cvv": "456" }
  ]'
```

### 4. Batch Import — CSV (`POST /api/Payments/import/csv`)

Accepts either a `multipart/form-data` file upload (`file`) or a raw `text/csv` request body. The first row must be a header row with 6 columns:

```csv
CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv
2222405343248877,12,2028,GBP,1000,123
2222405343248872,12,2028,USD,2500,456
```

> **PCI-DSS Requirement 3.3 Notice**: Merchants must never persist CVVs at rest (including in stored CSV files) after authorization. The CSV/JSON batch endpoints are provided strictly for transient streaming ingestion or test harnesses; the gateway discards CVVs immediately after forwarding to the acquiring bank and never logs or persists them.

```bash
# Raw text/csv
curl -X POST "http://localhost:5067/api/Payments/import/csv?failOnError=true" \
  -H "Content-Type: text/csv" \
  --data-binary @payments.csv

# Multipart file upload
curl -X POST "http://localhost:5067/api/Payments/import/csv?failOnError=false" \
  -F "file=@payments.csv"
```

---

## HTTP Headers Reference

| Header | Direction | Description |
| :--- | :--- | :--- |
| `Idempotency-Key` | Request (`POST /api/Payments`) | Optional unique merchant key to safely replay identical requests without double-charging, or to submit intentional repeat purchases |
| `X-Merchant-Id` | Request (`/api/Payments*`) | Optional merchant tenant scope (`[a-zA-Z0-9._-]{1,64}`, defaults to `default`). In production, derived from verified JWT/API-key auth claims |
| `X-Idempotent-Replayed` | Response | Set to `true` when returning a cached response for an idempotent replay |
| `X-Correlation-Id` | Request / Response | Optional client-supplied correlation ID (validated against `[a-zA-Z0-9._-]{1,64}`; auto-generated if omitted or invalid); echoed on responses, attached to log scopes, and included in `ApiErrorResponse` |
| `Location` | Response (`201 Created`) | Canonical URL for the created payment (`/api/Payments/{id}`) |
| `Retry-After` | Response (`429`, `503`) | Wait time in seconds when rate-limited (`429`) or when the bank circuit breaker is open (`503`) |
| `Cache-Control` | Response (`/api/Payments*`) | Always set to `no-store` to prevent caching of sensitive payment data |

---

## Configuration Reference

Settings are defined in [`src/PaymentGateway.Api/appsettings.json`](src/PaymentGateway.Api/appsettings.json) and validated on startup (`ValidateOnStart`). Any setting can be overridden via environment variables using double underscores (`__`).

| Setting | Env Var Override | Default | Valid Range / Notes |
| :--- | :--- | :--- | :--- |
| `BankSimulator:BaseUrl` | `BankSimulator__BaseUrl` | `http://localhost:8080` | Valid URL (`http://bank_simulator:8080` in Docker Compose) |
| `BankSimulator:TimeoutSeconds` | `BankSimulator__TimeoutSeconds` | `10` | `1`–`120` seconds per attempt |
| `BankSimulator:CircuitBreakerEnabled` | `BankSimulator__CircuitBreakerEnabled` | `true` | `true` / `false` (disable when testing repeated `...0` 503 cards) |
| `BankSimulator:CircuitBreakerFailureRatio` | `BankSimulator__CircuitBreakerFailureRatio` | `0.5` | `0.1`–`1.0` failure ratio to trip circuit |
| `BankSimulator:CircuitBreakerMinimumThroughput` | `BankSimulator__CircuitBreakerMinimumThroughput` | `5` | `2`–`1000` requests in sampling window |
| `BankSimulator:CircuitBreakerSamplingDurationSeconds` | `BankSimulator__CircuitBreakerSamplingDurationSeconds` | `30` | `5`–`300` seconds |
| `BankSimulator:CircuitBreakerBreakDurationSeconds` | `BankSimulator__CircuitBreakerBreakDurationSeconds` | `15` | `1`–`300` seconds circuit stays open |
| `PaymentGateway:DuplicateWindowMinutes` | `PaymentGateway__DuplicateWindowMinutes` | `5` | `0`–`1440` minutes (`0` disables heuristic duplicate blocking) |
| `PaymentGateway:FingerprintHashKey` | `PaymentGateway__FingerprintHashKey` | *(ephemeral random)* | Secret HMAC-SHA256 key; auto-generates a 256-bit random key per process if omitted |
| `PaymentGateway:IdempotencyTtlMinutes` | `PaymentGateway__IdempotencyTtlMinutes` | `60` | `1`–`10080` minutes before cached idempotency keys expire |
| `PaymentGateway:MaxIdempotencyEntries` | `PaymentGateway__MaxIdempotencyEntries` | `10000` | `100`–`1000000` max cached idempotency entries |
| `PaymentGateway:MaxBatchSize` | `PaymentGateway__MaxBatchSize` | `50` | `1`–`500` max items per JSON/CSV batch import |
| `PaymentGateway:MaxBatchConcurrency` | `PaymentGateway__MaxBatchConcurrency` | `4` | `1`–`16` max concurrent bank calls for `failOnError=false` |
| `PaymentGateway:RateLimitingEnabled` | `PaymentGateway__RateLimitingEnabled` | `true` | `true` / `false` (applies item-weighted quotas per remote IP) |
| `PaymentGateway:RateLimitPermitLimit` | `PaymentGateway__RateLimitPermitLimit` | `100` | `1`–`100000` permits per window |
| `PaymentGateway:RateLimitWindowSeconds` | `PaymentGateway__RateLimitWindowSeconds` | `60` | `1`–`3600` seconds |
| `Swagger:Enabled` | `Swagger__Enabled` | `false` | Always enabled in `Development`; set `true` to expose in `Production` (enabled in Docker Compose) |

---

## Observability & Operations

- **Correlation IDs (`X-Correlation-Id`)**: Accepts a sanitized client-supplied `X-Correlation-Id` (`^[a-zA-Z0-9._-]{1,64}$`, replacing invalid/oversized values with a generated ID), echoes it on responses, attaches it to structured log scopes, and includes it in every `ApiErrorResponse`.
- **Metrics (`System.Diagnostics.Metrics` + Prometheus)**:
  - Meter name: `PaymentGateway.Api`
  - `payments.processed` counter (Prometheus: `payments_processed_total`) tagged by `status` (`authorized`, `declined`, `rejected`, `duplicate_blocked`, `idempotency_conflict`, `bad_gateway`, `unavailable`, `timeout`) and `currency`.
  - `payments.bank_simulator.duration` histogram in ms tagged by `outcome` (`success`, `error`, `bad_gateway`, `timeout`, `circuit_open`).
  - Exposed at `GET /metrics` via `OpenTelemetry.Exporter.Prometheus.AspNetCore` (OpenTelemetry intentionally keeps the pull-based AspNetCore Prometheus exporter in pre-release status with no GA release; in production deployments, pushing metrics via the stable `OpenTelemetry.Exporter.OpenTelemetryProtocol` OTLP exporter to a collector is recommended).
  - Also inspectable locally via:
    ```powershell
    dotnet-counters monitor --name PaymentGateway.Api --counters PaymentGateway.Api
    ```
- **Health Checks**:
  - `GET /health/live` — liveness probe (no external dependencies).
  - `GET /health/ready` — readiness probe verifying acquiring bank simulator connectivity (3s HTTP timeout).
- **Global Exception Handling**: Implemented via .NET 8 `IExceptionHandler` (`GlobalExceptionHandler`) mapping domain/upstream failures to `409`, `499`, `502`, `503`, `504`, and `500` without leaking internal stack traces.

---

## Key Design Considerations & Assumptions

- **Validation & `Rejected` Responses**: Uses ASP.NET Core DataAnnotations plus reusable attributes in `PaymentGateway.Common` (`NumericStringAttribute`, `AllowedStringValuesAttribute`, `FutureMonthYearAttribute`). Numeric request fields (`ExpiryMonth`, `ExpiryYear`, `Amount`) are nullable (`int?`) with `[Required]` + `[Range]` so omitted JSON fields report `"required"` errors rather than range errors. No Luhn check is enforced so simulator test cards reach the bank.
- **Preserving Leading Zeros in `CardNumberLastFour`**: Both the internal `Payment` domain model and API responses (`PostPaymentResponse`, `GetPaymentResponse`) represent `CardNumberLastFour` as a 4-character `string` (e.g., `"0041"` rather than `41`), ensuring leading zeros are never lost.
- **PCI-DSS Safety & Keyed HMAC Fingerprinting**: Full card numbers and CVVs are never persisted or logged. Request fingerprints used for idempotency payload verification and in-memory duplicate detection use **keyed HMAC-SHA256** (`HmacPaymentFingerprintService`, compared in constant time via `CryptographicOperations.FixedTimeEquals`) and are **not** stored on the `Payment` domain record, eliminating offline PAN brute-force risk.
- **Append-Only Payments & Honest Batch Halting**: `PaymentsRepository` is strictly append-only. Because the acquiring bank simulator has no void/reversal endpoint, mid-batch failures under `failOnError=true` never delete already-authorized payments; they halt remaining unattempted items and return `207 Multi-Status` (`Aborted = true`, `PartialCommit = true`). True atomic rollback requires an acquirer reversal/void API or a saga/compensation workflow.
- **Resilience & Fault Tolerance**: `BankSimulatorClient` uses a Polly v8 resilience pipeline (`Microsoft.Extensions.Http.Resilience`) with a per-attempt timeout and configurable circuit breaker (evaluating only `5xx`, `408`, network errors, and timeouts — never `4xx` gateway bugs or client disconnects). `POST /payments` is **intentionally not auto-retried** on timeout or `503` to prevent double-charging. When an idempotent request times out (`504`), its key caches an indeterminate state so blind retries do not double-charge.
  - *Note on Mountebank synthetic `...0` test cards*: Because Mountebank simulates bank `503` via card suffix on a single mock endpoint, 5 consecutive `...0` requests within 30s will trip the global breaker for 15s (`CircuitBreakerEnabled` can be set to `false` for repeated synthetic testing; in production, circuit breakers are isolated per acquirer/BIN).
- **Merchant Tenant Isolation**: All read/write endpoints accept an optional `X-Merchant-Id` header (defaulting to `default`) to isolate data across merchants. In production, this tenant ID would come from an authenticated JWT or API-key claim rather than an untrusted header.
- **Container Packaging & TLS Termination**: Multi-stage [`Dockerfile`](Dockerfile) runs as non-root (`USER $APP_UID`) on port `8080`. HTTPS redirection is intentionally disabled in `Production` containers (`Program.cs`) because TLS is terminated at the reverse proxy/ingress.

---

## Running Tests & Coverage

The test suite uses **xUnit** and **Moq** across unit, service, controller, and automated API integration tests (**no Docker container required**):

```powershell
# Run all tests (unit, service, controller, and multi-endpoint scenarios)
dotnet test PaymentGateway.sln --verbosity normal

# Run only unit tests
dotnet test PaymentGateway.sln --filter "FullyQualifiedName~PaymentGateway.Api.Tests.Unit"

# Run only the end-to-end multi-endpoint scenario tests
dotnet test PaymentGateway.sln --filter "FullyQualifiedName~PaymentScenarioTests"

# Collect code coverage (Cobertura XML via coverlet.collector)
dotnet test PaymentGateway.sln --collect:"XPlat Code Coverage"
```

---

## Troubleshooting & Tips

- **Docker Desktop not running / `bank_simulator` unreachable**: Ensure Docker Desktop is started and switched to **Linux containers**, then run `docker-compose up -d bank_simulator`. Verify Mountebank is responding at http://localhost:2525.
- **HTTPS developer certificate warning**: When running locally with `dotnet run`, you can either trust the dev certificate once (`dotnet dev-certs https --trust`) or use the HTTP endpoint at http://localhost:5067/swagger.
- **Circuit breaker tripped during manual testing**: Sending 5+ failing requests (e.g., cards ending in `0`) within 30 seconds opens the circuit breaker for `15` seconds (`503` with `Retry-After: 15`). Wait for the break duration to elapse, or set `BankSimulator__CircuitBreakerEnabled=false` locally.
- **Hitting rate limits during load/manual tests**: Write endpoints (`POST /api/Payments*`) default to 100 payment permits per 60 seconds per IP (batches consume N permits). Override via `PaymentGateway__RateLimitingEnabled=false` when benchmarking locally.
- **Testing duplicate protection vs. idempotency**: Supplying the same `Idempotency-Key` replays (`200 OK` + `X-Idempotent-Replayed: true`). Supplying a *new* `Idempotency-Key` processes a genuine repeat purchase (`201 Created`). Omitting `Idempotency-Key` with an identical payload within 5 minutes of an `Authorized` payment returns `409 Conflict` without contacting the bank.
