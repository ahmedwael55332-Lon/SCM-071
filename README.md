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
