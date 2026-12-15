# SCM-4072 — Events: Booking & Ticket Capacity Microservices

- **Student ID**: `2124071`
- **Assignment Number (`N`)**: `4072` (last 4 digits `4071` + 1)
- **Project**: `Events`
- **Service A (Transactions)**: `BookingService` — owns bookings and exposes:
  - REST JSON + OpenAPI/Swagger (`/swagger`) on port `5001` (HTTP/1.1, JWT protected)
  - WebSocket (`/ws/bookings`) on port `5001` (HTTP/1.1, JWT handshake protected)
  - SOAP 1.1 + WSDL (`/soap/availability`) on internal-only port `5003` (HTTP/1.1, CoreWCF)
- **Service B (Availability)**: `TicketCapacityService` — owns ticket capacities and active reservations, exposing internal gRPC on port `5002` (HTTP/2 h2c).
- **Business Rule**: Reserve no more than **3 seats** per booking (`1 <= seats <= 3`).
- **Kubernetes Namespace**: `scm-4072`
- **Container Image Names**: `scm-4072-booking-service`, `scm-4072-ticket-capacity-service`

## Initial Seed Data

Configured in [`assignment-config.json`](./assignment-config.json):

| Resource ID | Event Name | Initial Capacity |
| --- | --- | --- |
| `4072-R1` | Main Hall Event | `4092` (`4072 + 20`) |
| `4072-R2` | Studio Stage Event | `4097` (`4092 + 5`) |
| `4072-R3` | Outdoor Arena Event | `4102` (`4092 + 10`) |

## Project Structure

- [`assignment-config.json`](./assignment-config.json) — Assignment metadata, business rule limits, and initial capacities
- [`Protos/ticket_capacity.proto`](./Protos/ticket_capacity.proto) — Shared proto3 gRPC contract
- [`src/TicketCapacityService`](./src/TicketCapacityService) — Service B (internal gRPC server on port `5002`, HTTP/2)
- [`src/BookingService`](./src/BookingService) — Service A (REST & WebSocket on port `5001`, internal SOAP 1.1 on port `5003`)
- [`clients/SoapClient`](./clients/SoapClient) — Console SOAP 1.1 client demonstrating valid availability query & SOAP Fault
- [`clients/WebSocketClient`](./clients/WebSocketClient) — Persistent console WebSocket client demonstrating live booking event notifications
- [`scripts/generate-token.ps1`](./scripts/generate-token.ps1) — Local JWT generator reading signing secret from `$env:JWT_SIGNING_KEY`
- [`tests/IntegrationTests`](./tests/IntegrationTests) — Automated end-to-end integration tests covering Tasks 1–5
- [`docs/openapi.json`](./docs/openapi.json) — Exported OpenAPI 3.0 specification with request/response examples & Bearer security
- [`docs/availability.wsdl`](./docs/availability.wsdl) — Exported CoreWCF WSDL contract
- [`docs/soap-requests`](./docs/soap-requests) — Executable XML SOAP 1.1 request payloads

## Running Locally

Supply a runtime JWT signing key (at least 32 characters; never commit secrets to Git):

```powershell
$env:JWT_SIGNING_KEY = "replace-with-runtime-secret-at-least-32-chars!"
```

1. **Terminal 1 — Service B** (`TicketCapacityService`, internal HTTP/2 gRPC on `http://localhost:5002`):
   ```powershell
   dotnet run --project src/TicketCapacityService
   ```

2. **Terminal 2 — Service A** (`BookingService`, REST/WS on `http://localhost:5001`, internal SOAP on `http://localhost:5003`):
   ```powershell
   dotnet run --project src/BookingService
   ```

## Token Generation (Task 5)

Generate dummy `User` (non-admin) and `Admin` tokens using [`scripts/generate-token.ps1`](./scripts/generate-token.ps1):

```powershell
$userToken = .\scripts\generate-token.ps1 -Username "user-2124071" -Role User
$adminToken = .\scripts\generate-token.ps1 -Username "admin-2124071" -Role Admin
```

- REST `GET` / `POST` and WebSocket `/ws/bookings` accept any valid JWT (`User` or `Admin`).
- REST `PUT /api/bookings/{id}`, `DELETE /api/bookings/{id}`, and `POST /api/reset` require role `Admin` (a valid `User` token receives HTTP `403 Forbidden`).
- Missing, expired, tampered-signature, wrong-issuer, or wrong-audience tokens receive HTTP `401 Unauthorized`.

## Testing SOAP & WebSocket Clients (Tasks 3 & 4)

- **SOAP 1.1 Client** (internal port `5003`):
  ```powershell
  dotnet run --project clients/SoapClient
  ```
  Or send raw XML directly with `curl.exe`:
  ```powershell
  curl.exe -s -X POST http://localhost:5003/soap/availability -H "Content-Type: text/xml; charset=utf-8" -H 'SOAPAction: "http://scm-4072.local/soap/availability/IAvailabilitySoapService/GetAvailability"' --data-binary "@docs/soap-requests/get-availability.xml"
  curl.exe -s -X POST http://localhost:5003/soap/availability -H "Content-Type: text/xml; charset=utf-8" -H 'SOAPAction: "http://scm-4072.local/soap/availability/IAvailabilitySoapService/GetAvailability"' --data-binary "@docs/soap-requests/get-availability-invalid.xml"
  ```
  *(Accessing `/soap/*` on external port `5001` is blocked with HTTP `403`.)*

- **WebSocket Console Client**:
  ```powershell
  dotnet run --project clients/WebSocketClient -- --url ws://localhost:5001/ws/bookings --resource 4072-R1 --token $userToken
  ```
  Keep this client open, then run REST `POST`, `PUT`, and `DELETE` requests against `/api/bookings` on `4072-R1` to observe live JSON notifications on the same open connection.

## Automated Integration Tests (Tasks 1–5)

Stop any manually running instances, then build and run the full 11-test suite:

```powershell
dotnet build SCM-4072.sln
dotnet run --project tests/IntegrationTests --no-build
```

## Quick Local Run Helper

To start both services locally in one step (auto-generates a runtime `JWT_SIGNING_KEY` if none is set):

```powershell
.\scripts\run-local.ps1
```

## Dependencies & Runtime Versions

- **.NET SDK**: `9.0` (tested on `9.0.321` / `11.0.101`, target framework `net9.0`)
- **Packages**:
  - `CoreWCF.Http` / `CoreWCF.Primitives` `1.8.0`
  - `Grpc.AspNetCore` / `Grpc.Net.ClientFactory` / `Grpc.Tools` `2.67.0`
  - `Google.Protobuf` `3.29.1`
  - `Microsoft.AspNetCore.Authentication.JwtBearer` `9.0.0`
  - `Microsoft.IdentityModel.JsonWebTokens` `8.13.0`
  - `Swashbuckle.AspNetCore` `6.6.2`
- **Container / Cluster tools**: Docker Desktop (`docker.exe`, `kubectl.exe`), optional `kind`

## Docker & Kubernetes Deployment (Task 6)

> **Note (Windows PowerShell):** If an empty file at `C:\Windows\system32\docker` shadows `docker.exe`, invoke `docker.exe` (or `& "C:\Program Files\Docker\Docker\resources\bin\docker.exe"`), which [`scripts/verify-docker.ps1`](./scripts/verify-docker.ps1) and [`scripts/ci-cd.ps1`](./scripts/ci-cd.ps1) handle automatically.

1. **Build and verify Docker containers (Task 6a)**:
   ```powershell
   docker.exe build -f src/TicketCapacityService/Dockerfile -t scm-4072-ticket-capacity-service:v1.0.0 .
   docker.exe build -f src/BookingService/Dockerfile -t scm-4072-booking-service:v1.0.0 .
   .\scripts\verify-docker.ps1
   ```

2. **Deploy to Kubernetes (`scm-4072` namespace, Task 6b)**:
   ```powershell
   kubectl apply -f k8s/00-namespace.yaml
   kubectl create secret generic scm-4072-jwt-secret -n scm-4072 --from-literal=jwt-signing-key="$env:JWT_SIGNING_KEY" --dry-run=client -o yaml | kubectl apply -f -
   kubectl apply -f k8s/02-ticket-capacity.yaml
   kubectl apply -f k8s/03-booking.yaml
   kubectl get all -n scm-4072
   ```
   Internal-only SOAP port-forward:
   ```powershell
   kubectl port-forward -n scm-4072 svc/booking-service-soap 5003:5003
   ```
   Demonstrate rolling update / pod replacement:
   ```powershell
   kubectl rollout restart deployment/booking-service -n scm-4072
   kubectl rollout status deployment/booking-service -n scm-4072
   ```

3. **Automated CI/CD Pipeline (Task 6c)**:
   - Local PowerShell pipeline (writes log to `docs/evidence/task6-cicd-execution.log`):
     ```powershell
     .\scripts\ci-cd.ps1
     ```
   - Jenkins declarative pipeline: [`Jenkinsfile`](./Jenkinsfile)

## Step-by-Step Walkthrough (Trying Tasks 1–7)

### Step 1 — Start Both Services & Generate Tokens (Tasks 1, 2 & 5)
1. **Terminal 1** — start `TicketCapacityService` (`5002`) and `BookingService` (`5001`, `5003`):
   ```powershell
   $env:JWT_SIGNING_KEY = "my-local-test-signing-key-at-least-32-chars!"
   .\scripts\run-local.ps1
   ```
2. **Terminal 2** — set the same runtime key and generate `User` and `Admin` tokens:
   ```powershell
   $env:JWT_SIGNING_KEY = "my-local-test-signing-key-at-least-32-chars!"
   $userToken  = .\scripts\generate-token.ps1 -Username "user-2124071" -Role User
   $adminToken = .\scripts\generate-token.ps1 -Username "admin-2124071" -Role Admin
   $userHeaders  = @{ Authorization = "Bearer $userToken" }
   $adminHeaders = @{ Authorization = "Bearer $adminToken" }
   ```

### Step 2 — Try the REST API, Swagger & Business Rule (Task 1)
1. Open `http://localhost:5001/swagger` in a browser, click **Authorize**, and paste `$userToken` (or `$adminToken` for `PUT`/`DELETE`/`reset`).
2. Or run in **Terminal 2**:
   ```powershell
   # Verify initial seed data (4092, 4097, 4102)
   Invoke-RestMethod -Uri "http://localhost:5001/api/resources" -Headers $userHeaders

   # Verify business rule enforcement (4 seats rejected with HTTP 400)
   try { Invoke-RestMethod -Method Post -Uri "http://localhost:5001/api/bookings" -Headers $userHeaders -ContentType "application/json" -Body '{"resourceId":"4072-R1","attendeeName":"Demo User","seats":4}' } catch { $_.Exception.Response.StatusCode }

   # Create a valid booking (2 seats -> HTTP 201, remainingCapacity = 4090 via gRPC)
   $booking = Invoke-RestMethod -Method Post -Uri "http://localhost:5001/api/bookings" -Headers $userHeaders -ContentType "application/json" -Body '{"resourceId":"4072-R1","attendeeName":"Demo User","seats":2}'
   $booking

   # Get booking by ID (HTTP 200)
   Invoke-RestMethod -Uri "http://localhost:5001/api/bookings/$($booking.id)" -Headers $userHeaders
   ```

### Step 3 — Try the WebSocket Live Notifications (Task 4)
1. **Terminal 3** — connect the console client to `ws://localhost:5001/ws/bookings` and subscribe to `4072-R1`:
   ```powershell
   $env:JWT_SIGNING_KEY = "my-local-test-signing-key-at-least-32-chars!"
   $userToken = .\scripts\generate-token.ps1 -Username "user-2124071" -Role User
   dotnet run --project clients/WebSocketClient -- --url ws://localhost:5001/ws/bookings --resource 4072-R1 --token $userToken
   ```
2. Leave Terminal 3 open, then run `POST`, `PUT` (`Admin`), and `DELETE` (`Admin`) in **Terminal 2** to see `BookingCreated`, `BookingUpdated`, and `BookingCancelled` JSON events appear on the same open connection:
   ```powershell
   $b2 = Invoke-RestMethod -Method Post -Uri "http://localhost:5001/api/bookings" -Headers $userHeaders -ContentType "application/json" -Body '{"resourceId":"4072-R1","attendeeName":"WS Demo","seats":1}'
   Invoke-RestMethod -Method Put -Uri "http://localhost:5001/api/bookings/$($b2.id)" -Headers $adminHeaders -ContentType "application/json" -Body '{"resourceId":"4072-R1","attendeeName":"WS Demo","seats":3}'
   Invoke-RestMethod -Method Delete -Uri "http://localhost:5001/api/bookings/$($b2.id)" -Headers $adminHeaders
   ```

### Step 4 — Try the SOAP 1.1 Endpoint & Fault Handling (Task 3)
1. With the booking from Step 2 still active (`4072-R1` at `4090`), run the SOAP client:
   ```powershell
   dotnet run --project clients/SoapClient
   ```
   - Returns `200 OK` with `<AvailableCapacity>4090</AvailableCapacity>` for `4072-R1`.
   - Returns `500 InternalServerError` SOAP Fault (`RESOURCE_NOT_FOUND`) for `4072-R999`.
2. Verify `/soap/*` is blocked on external port `5001`:
   ```powershell
   curl.exe -i "http://localhost:5001/soap/availability?singleWsdl"
   ```

### Step 5 — Try JWT & Role-Based Security (Task 5)
```powershell
# Missing token -> 401 Unauthorized
curl.exe -i http://localhost:5001/api/resources

# Non-admin (User) token on PUT -> 403 Forbidden
try { Invoke-RestMethod -Method Put -Uri "http://localhost:5001/api/bookings/$($booking.id)" -Headers $userHeaders -ContentType "application/json" -Body '{"resourceId":"4072-R1","attendeeName":"Demo User","seats":3}' } catch { $_.Exception.Response.StatusCode }

# Admin PUT and DELETE -> 200 OK, then reset seed data
Invoke-RestMethod -Method Put -Uri "http://localhost:5001/api/bookings/$($booking.id)" -Headers $adminHeaders -ContentType "application/json" -Body '{"resourceId":"4072-R1","attendeeName":"Demo User","seats":3}'
Invoke-RestMethod -Method Delete -Uri "http://localhost:5001/api/bookings/$($booking.id)" -Headers $adminHeaders
Invoke-RestMethod -Method Post -Uri "http://localhost:5001/api/reset" -Headers $adminHeaders
```
*(Stop Terminal 1 `run-local.ps1` and Terminal 3 `WebSocketClient` with `Ctrl+C` before running Step 6.)*

### Step 6 — Try Docker, Kubernetes & Automated Tests (Tasks 6 & 7a)
```powershell
# 1. Automated 11-test suite (Tasks 1-5 & 7a)
dotnet build SCM-4072.sln
dotnet run --project tests/IntegrationTests --no-build

# 2. Docker container build & interservice REST/gRPC/SOAP verification (Task 6a)
.\scripts\verify-docker.ps1

# 3. Full CI/CD pipeline: build -> test -> Docker images -> Kubernetes deploy (Tasks 6b & 6c)
.\scripts\ci-cd.ps1

# 4. Inspect Kubernetes resources, demonstrate rolling update, and port-forward internal SOAP
kubectl get all -n scm-4072
kubectl rollout restart deployment/booking-service -n scm-4072
kubectl rollout status deployment/booking-service -n scm-4072
kubectl port-forward -n scm-4072 svc/booking-service-soap 15003:5003
```
*(While `port-forward` is running, query cluster SOAP from another terminal: `dotnet run --project clients/SoapClient -- http://localhost:15003/soap/availability`.)*

## Saved Evidence Logs

- [`docs/evidence/task3-soap-evidence.md`](./docs/evidence/task3-soap-evidence.md) — SOAP 1.1 valid response & Fault XML
- [`docs/evidence/task4-websocket-evidence.md`](./docs/evidence/task4-websocket-evidence.md) — WebSocket console client subscription & live notifications
- [`docs/evidence/task5-security-evidence.md`](./docs/evidence/task5-security-evidence.md) — JWT rejection (`401`), role restriction (`403`), and internal SOAP boundary (`403`)
- [`docs/evidence/task6-docker-verification.log`](./docs/evidence/task6-docker-verification.log) — Docker container build & interservice verification log
- [`docs/evidence/task6-k8s-evidence.log`](./docs/evidence/task6-k8s-evidence.log) — Kubernetes rolling update & `kubectl port-forward` verification log
- [`docs/evidence/task6-cicd-execution.log`](./docs/evidence/task6-cicd-execution.log) — Automated CI/CD pipeline execution log
- [`docs/evidence/task7-integration-tests.log`](./docs/evidence/task7-integration-tests.log) — Full 11-test integration suite output

## Sources of External Code

All application, client, test, manifest, and pipeline files in this repository are original implementation work for assignment `SCM-4072`, built using official open-source SDKs/packages (`ASP.NET Core`, `Grpc.AspNetCore`, `Google.Protobuf`, `CoreWCF`, `Microsoft.AspNetCore.Authentication.JwtBearer`, and `Swashbuckle.AspNetCore`) and official Microsoft container base images (`mcr.microsoft.com/dotnet/sdk:9.0` and `mcr.microsoft.com/dotnet/aspnet:9.0`).
