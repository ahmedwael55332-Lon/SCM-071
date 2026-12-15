using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Grpc.Core;
using Grpc.Net.Client;
using TicketCapacity.Grpc;

AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);

var repoRoot = FindRepoRoot();
var serviceBDll = Path.Combine(repoRoot, "src", "TicketCapacityService", "bin", "Debug", "net9.0", "TicketCapacityService.dll");
var serviceADll = Path.Combine(repoRoot, "src", "BookingService", "bin", "Debug", "net9.0", "BookingService.dll");

if (!File.Exists(serviceBDll) || !File.Exists(serviceADll))
{
    throw new InvalidOperationException("Build the solution before running IntegrationTests.");
}

var usedPorts = new HashSet<int>(
    IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(ep => ep.Port));
var grpcPort = GetFreePort(usedPorts);
var restPort = GetFreePort(usedPorts);
var soapPort = GetFreePort(usedPorts);
var grpcUrl = $"http://127.0.0.1:{grpcPort}";
var restUrl = $"http://127.0.0.1:{restPort}";
var soapUrl = $"http://127.0.0.1:{soapPort}/soap/availability";
var wsUrl = $"ws://127.0.0.1:{restPort}/ws/bookings";

// Ephemeral runtime-only signing key generated per test run (never stored in Git).
var runtimeSigningKey = $"{Guid.NewGuid():N}{Guid.NewGuid():N}";
const string jwtIssuer = "scm-4072-auth";
const string jwtAudience = "scm-4072-api";

var adminToken = CreateJwt("admin-2124071", "Admin", runtimeSigningKey, jwtIssuer, jwtAudience, TimeSpan.FromMinutes(30));
var userToken = CreateJwt("user-2124071", "User", runtimeSigningKey, jwtIssuer, jwtAudience, TimeSpan.FromMinutes(30));

Process? serviceBProc = null;
Process? serviceAProc = null;

var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

try
{
    Console.WriteLine($"Starting TicketCapacityService on {grpcUrl}...");
    serviceBProc = StartDotnetService(serviceBDll, Path.GetDirectoryName(serviceBDll)!, new Dictionary<string, string>
    {
        ["GrpcPort"] = grpcPort.ToString(),
        ["Logging__LogLevel__Default"] = "Warning"
    });

    Console.WriteLine($"Starting BookingService on {restUrl} (SOAP {soapUrl}, gRPC -> {grpcUrl})...");
    serviceAProc = StartDotnetService(serviceADll, Path.GetDirectoryName(serviceADll)!, new Dictionary<string, string>
    {
        ["RestPort"] = restPort.ToString(),
        ["SoapPort"] = soapPort.ToString(),
        ["TicketCapacityGrpcUrl"] = grpcUrl,
        ["Jwt__SigningKey"] = runtimeSigningKey,
        ["Jwt__Issuer"] = jwtIssuer,
        ["Jwt__Audience"] = jwtAudience,
        ["Logging__LogLevel__Default"] = "Warning"
    });

    using var adminHttp = new HttpClient { BaseAddress = new Uri(restUrl), Timeout = TimeSpan.FromSeconds(10) };
    adminHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

    using var userHttp = new HttpClient { BaseAddress = new Uri(restUrl), Timeout = TimeSpan.FromSeconds(10) };
    userHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userToken);

    using var anonHttp = new HttpClient { BaseAddress = new Uri(restUrl), Timeout = TimeSpan.FromSeconds(10) };

    await WaitForReadyAsync(adminHttp, serviceAProc, serviceBProc);

    using var grpcChannel = GrpcChannel.ForAddress(grpcUrl);
    var grpcClient = new TicketCapacityService.TicketCapacityServiceClient(grpcChannel);

    var passed = 0;

    void AssertTrue(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception($"ASSERTION FAILED: {message}");
        }
    }

    async Task RunTest(string name, Func<Task> body)
    {
        Console.Write($"[TEST] {name}... ");
        await body();
        passed++;
        Console.WriteLine("PASS");
    }

    // 1. Seed data verification
    await RunTest("1. Initial personalized seed data (N=4072: 4072-R1=4092, 4072-R2=4097, 4072-R3=4102)", async () =>
    {
        var resetResp = await adminHttp.PostAsync("/api/reset", null);
        AssertTrue(resetResp.StatusCode == HttpStatusCode.OK, $"Expected 200 on reset, got {resetResp.StatusCode}");

        var resources = await userHttp.GetFromJsonAsync<List<ResourceDto>>("/api/resources", jsonOptions);
        AssertTrue(resources is not null && resources.Count == 3, "Expected 3 seeded resources.");
        var byId = resources!.ToDictionary(r => r.ResourceId);
        AssertTrue(byId["4072-R1"].AvailableCapacity == 4092 && byId["4072-R1"].TotalCapacity == 4092, "4072-R1 capacity mismatch");
        AssertTrue(byId["4072-R2"].AvailableCapacity == 4097 && byId["4072-R2"].TotalCapacity == 4097, "4072-R2 capacity mismatch");
        AssertTrue(byId["4072-R3"].AvailableCapacity == 4102 && byId["4072-R3"].TotalCapacity == 4102, "4072-R3 capacity mismatch");
    });

    // 2. OpenAPI / Swagger verification + export docs/openapi.json
    await RunTest("2. OpenAPI/Swagger JSON served with request/response examples and Bearer security", async () =>
    {
        var swaggerResp = await anonHttp.GetAsync("/swagger/v1/swagger.json");
        AssertTrue(swaggerResp.StatusCode == HttpStatusCode.OK, $"Expected 200 on swagger.json, got {swaggerResp.StatusCode}");
        var swaggerJson = await swaggerResp.Content.ReadAsStringAsync();
        AssertTrue(swaggerJson.Contains("/api/Bookings", StringComparison.Ordinal), "Missing /api/Bookings path in OpenAPI spec");
        AssertTrue(swaggerJson.Contains("4072-R1", StringComparison.Ordinal), "Missing personalized 4072-R1 example in OpenAPI spec");
        AssertTrue(swaggerJson.Contains("Bearer", StringComparison.Ordinal), "Missing Bearer security definition in OpenAPI spec");

        var docsDir = Path.Combine(repoRoot, "docs");
        Directory.CreateDirectory(docsDir);
        var formatted = JsonSerializer.Serialize(JsonDocument.Parse(swaggerJson).RootElement, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(docsDir, "openapi.json"), formatted);
    });

    // 3. REST CRUD + gRPC Reserve / Adjust / Release
    await RunTest("3. REST POST, GET by ID, PUT, DELETE synchronize capacity via gRPC", async () =>
    {
        await adminHttp.PostAsync("/api/reset", null);

        var createResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R1", attendeeName = "Ada Lovelace", seats = 2 });
        AssertTrue(createResp.StatusCode == HttpStatusCode.Created, $"Expected 201 Created, got {createResp.StatusCode}");
        var created = await createResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);
        AssertTrue(created is not null && created.Seats == 2 && created.RemainingCapacity == 4090 && created.Status == "Confirmed", "Created booking mismatch");

        var getResp = await userHttp.GetAsync($"/api/bookings/{created!.Id}");
        AssertTrue(getResp.StatusCode == HttpStatusCode.OK, $"Expected 200 OK on GET by ID, got {getResp.StatusCode}");
        var fetched = await getResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);
        AssertTrue(fetched!.Id == created.Id && fetched.AttendeeName == "Ada Lovelace", "GET by ID mismatch");

        var r1AfterCreate = await userHttp.GetFromJsonAsync<ResourceDto>("/api/resources/4072-R1", jsonOptions);
        AssertTrue(r1AfterCreate!.AvailableCapacity == 4090, $"Expected 4090 available, got {r1AfterCreate.AvailableCapacity}");

        var updateResp = await adminHttp.PutAsJsonAsync($"/api/bookings/{created.Id}", new { resourceId = "4072-R1", attendeeName = "Ada Byron", seats = 3 });
        AssertTrue(updateResp.StatusCode == HttpStatusCode.OK, $"Expected 200 OK on PUT, got {updateResp.StatusCode}");
        var updated = await updateResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);
        AssertTrue(updated!.Seats == 3 && updated.RemainingCapacity == 4089 && updated.AttendeeName == "Ada Byron", "Updated booking mismatch");

        var r1AfterUpdate = await userHttp.GetFromJsonAsync<ResourceDto>("/api/resources/4072-R1", jsonOptions);
        AssertTrue(r1AfterUpdate!.AvailableCapacity == 4089, $"Expected 4089 available, got {r1AfterUpdate.AvailableCapacity}");

        var deleteResp = await adminHttp.DeleteAsync($"/api/bookings/{created.Id}");
        AssertTrue(deleteResp.StatusCode == HttpStatusCode.OK, $"Expected 200 OK on DELETE, got {deleteResp.StatusCode}");
        var deleted = await deleteResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);
        AssertTrue(deleted!.Status == "Cancelled" && deleted.RemainingCapacity == 4092, "Deleted booking mismatch");

        var r1AfterDelete = await userHttp.GetFromJsonAsync<ResourceDto>("/api/resources/4072-R1", jsonOptions);
        AssertTrue(r1AfterDelete!.AvailableCapacity == 4092, $"Expected 4092 available after cancel, got {r1AfterDelete.AvailableCapacity}");
    });

    // 4. Business rule boundaries (1..3 seats per booking)
    await RunTest("4. Business rule boundaries enforced on POST and PUT (max 3 seats; rejected leaves state unchanged)", async () =>
    {
        await adminHttp.PostAsync("/api/reset", null);

        var zeroResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R1", attendeeName = "Bob", seats = 0 });
        AssertTrue(zeroResp.StatusCode == HttpStatusCode.BadRequest, $"Expected 400 for 0 seats, got {zeroResp.StatusCode}");

        var fourResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R1", attendeeName = "Bob", seats = 4 });
        AssertTrue(fourResp.StatusCode == HttpStatusCode.BadRequest, $"Expected 400 for 4 seats, got {fourResp.StatusCode}");

        var r1AfterReject = await userHttp.GetFromJsonAsync<ResourceDto>("/api/resources/4072-R1", jsonOptions);
        AssertTrue(r1AfterReject!.AvailableCapacity == 4092, "Rejected POST changed capacity");

        var validMaxResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R1", attendeeName = "Bob", seats = 3 });
        AssertTrue(validMaxResp.StatusCode == HttpStatusCode.Created, $"Expected 201 for 3 seats, got {validMaxResp.StatusCode}");
        var booking = await validMaxResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);

        var badPutResp = await adminHttp.PutAsJsonAsync($"/api/bookings/{booking!.Id}", new { resourceId = "4072-R1", attendeeName = "Bob", seats = 4 });
        AssertTrue(badPutResp.StatusCode == HttpStatusCode.BadRequest, $"Expected 400 on PUT with 4 seats, got {badPutResp.StatusCode}");

        var unchangedBooking = await userHttp.GetFromJsonAsync<BookingDto>($"/api/bookings/{booking.Id}", jsonOptions);
        var unchangedR1 = await userHttp.GetFromJsonAsync<ResourceDto>("/api/resources/4072-R1", jsonOptions);
        AssertTrue(unchangedBooking!.Seats == 3, "Rejected PUT modified booking seats");
        AssertTrue(unchangedR1!.AvailableCapacity == 4089, "Rejected PUT modified resource capacity");
    });

    // 5. Invalid resource & missing booking IDs
    await RunTest("5. Invalid resource ID and unknown booking ID return 404", async () =>
    {
        var badResourceResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R999", attendeeName = "Eve", seats = 1 });
        AssertTrue(badResourceResp.StatusCode == HttpStatusCode.NotFound, $"Expected 404 for unknown resource, got {badResourceResp.StatusCode}");

        var missingGet = await userHttp.GetAsync("/api/bookings/BKG-MISSING");
        AssertTrue(missingGet.StatusCode == HttpStatusCode.NotFound, $"Expected 404 for missing GET, got {missingGet.StatusCode}");

        var missingPut = await adminHttp.PutAsJsonAsync("/api/bookings/BKG-MISSING", new { attendeeName = "Eve", seats = 1 });
        AssertTrue(missingPut.StatusCode == HttpStatusCode.NotFound, $"Expected 404 for missing PUT, got {missingPut.StatusCode}");

        var missingDelete = await adminHttp.DeleteAsync("/api/bookings/BKG-MISSING");
        AssertTrue(missingDelete.StatusCode == HttpStatusCode.NotFound, $"Expected 404 for missing DELETE, got {missingDelete.StatusCode}");
    });

    // 6. Duplicate release prevention (REST + direct gRPC)
    await RunTest("6. Duplicate release prevented at both REST and gRPC layers", async () =>
    {
        await adminHttp.PostAsync("/api/reset", null);

        var createResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R1", attendeeName = "Grace", seats = 2 });
        var booking = await createResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);

        var firstDelete = await adminHttp.DeleteAsync($"/api/bookings/{booking!.Id}");
        AssertTrue(firstDelete.StatusCode == HttpStatusCode.OK, "First DELETE should succeed");

        var secondDelete = await adminHttp.DeleteAsync($"/api/bookings/{booking.Id}");
        AssertTrue(secondDelete.StatusCode == HttpStatusCode.Conflict, $"Expected 409 on duplicate DELETE, got {secondDelete.StatusCode}");

        var dupGrpcEx = await AssertThrowsRpcException(() =>
            grpcClient.ReleaseCapacityAsync(new ReleaseCapacityRequest
            {
                BookingId = booking.Id,
                ResourceId = "4072-R1"
            }).ResponseAsync);
        AssertTrue(dupGrpcEx.StatusCode == StatusCode.FailedPrecondition, $"Expected FailedPrecondition on duplicate gRPC release, got {dupGrpcEx.StatusCode}");

        var r1 = await userHttp.GetFromJsonAsync<ResourceDto>("/api/resources/4072-R1", jsonOptions);
        AssertTrue(r1!.AvailableCapacity == 4092, $"Expected capacity to remain 4092, got {r1.AvailableCapacity}");
    });

    // 7. Insufficient capacity rejected cleanly without changing state
    await RunTest("7. Insufficient capacity rejected (gRPC and REST) leaving state unchanged", async () =>
    {
        await adminHttp.PostAsync("/api/reset", null);

        var exhaustEx = await AssertThrowsRpcException(() =>
            grpcClient.ReserveCapacityAsync(new ReserveCapacityRequest
            {
                BookingId = "DIRECT-TOO-BIG",
                ResourceId = "4072-R2",
                Seats = 5000
            }).ResponseAsync);
        AssertTrue(exhaustEx.StatusCode == StatusCode.ResourceExhausted, $"Expected ResourceExhausted, got {exhaustEx.StatusCode}");

        await grpcClient.ReserveCapacityAsync(new ReserveCapacityRequest
        {
            BookingId = "DIRECT-FILL-R2",
            ResourceId = "4072-R2",
            Seats = 4096
        });

        var insufficientRest = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R2", attendeeName = "Alan", seats = 2 });
        AssertTrue(insufficientRest.StatusCode == HttpStatusCode.Conflict, $"Expected 409 Conflict for insufficient capacity, got {insufficientRest.StatusCode}");

        var r2AfterReject = await userHttp.GetFromJsonAsync<ResourceDto>("/api/resources/4072-R2", jsonOptions);
        AssertTrue(r2AfterReject!.AvailableCapacity == 1, $"Expected capacity to remain 1, got {r2AfterReject.AvailableCapacity}");

        var oneSeatResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R2", attendeeName = "Alan", seats = 1 });
        AssertTrue(oneSeatResp.StatusCode == HttpStatusCode.Created, $"Expected 201 for last 1 seat, got {oneSeatResp.StatusCode}");
        var lastBooking = await oneSeatResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);

        var putInsufficient = await adminHttp.PutAsJsonAsync($"/api/bookings/{lastBooking!.Id}", new { resourceId = "4072-R2", attendeeName = "Alan", seats = 2 });
        AssertTrue(putInsufficient.StatusCode == HttpStatusCode.Conflict, $"Expected 409 on PUT exceeding capacity, got {putInsufficient.StatusCode}");

        var bookingCheck = await userHttp.GetFromJsonAsync<BookingDto>($"/api/bookings/{lastBooking.Id}", jsonOptions);
        var r2Check = await userHttp.GetFromJsonAsync<ResourceDto>("/api/resources/4072-R2", jsonOptions);
        AssertTrue(bookingCheck!.Seats == 1, "Booking seats changed despite failed PUT");
        AssertTrue(r2Check!.AvailableCapacity == 0, "Resource capacity changed despite failed PUT");
    });

    // 8. gRPC failure leaves Service A state unchanged
    await RunTest("8. gRPC failure (Service B stopped) fails REST calls and leaves state unchanged", async () =>
    {
        await adminHttp.PostAsync("/api/reset", null);

        var createResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R3", attendeeName = "Linus", seats = 1 });
        AssertTrue(createResp.StatusCode == HttpStatusCode.Created, "Setup booking failed");
        var existing = await createResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);

        KillProcess(serviceBProc);
        serviceBProc = null;

        var failedPost = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R3", attendeeName = "ShouldFail", seats = 2 });
        AssertTrue(failedPost.StatusCode == HttpStatusCode.ServiceUnavailable, $"Expected 503 on POST when gRPC down, got {failedPost.StatusCode}");

        var failedPut = await adminHttp.PutAsJsonAsync($"/api/bookings/{existing!.Id}", new { resourceId = "4072-R3", attendeeName = "ShouldFail", seats = 3 });
        AssertTrue(failedPut.StatusCode == HttpStatusCode.ServiceUnavailable, $"Expected 503 on PUT when gRPC down, got {failedPut.StatusCode}");

        var failedDelete = await adminHttp.DeleteAsync($"/api/bookings/{existing.Id}");
        AssertTrue(failedDelete.StatusCode == HttpStatusCode.ServiceUnavailable, $"Expected 503 on DELETE when gRPC down, got {failedDelete.StatusCode}");

        var bookingsList = await userHttp.GetFromJsonAsync<List<BookingDto>>("/api/bookings", jsonOptions);
        AssertTrue(bookingsList!.Count == 1, $"Expected exactly 1 booking, got {bookingsList.Count}");
        AssertTrue(bookingsList[0].Seats == 1 && bookingsList[0].AttendeeName == "Linus" && bookingsList[0].Status == "Confirmed",
            "Existing booking was mutated despite gRPC failure!");

        serviceBProc = StartDotnetService(serviceBDll, Path.GetDirectoryName(serviceBDll)!, new Dictionary<string, string>
        {
            ["GrpcPort"] = grpcPort.ToString(),
            ["Logging__LogLevel__Default"] = "Warning"
        });
        HttpResponseMessage? finalReset = null;
        for (var attempt = 0; attempt < 15; attempt++)
        {
            await Task.Delay(500);
            finalReset = await adminHttp.PostAsync("/api/reset", null);
            if (finalReset.StatusCode == HttpStatusCode.OK)
            {
                break;
            }
        }
        AssertTrue(finalReset is not null && finalReset.StatusCode == HttpStatusCode.OK, "Final reset after Service B restart failed");
    });

    // 9. Task 3: SOAP 1.1 endpoint + WSDL + internal port boundary + SOAP Fault
    await RunTest("9. Task 3: SOAP 1.1 WSDL, gRPC-backed availability reflecting REST booking, and SOAP Fault", async () =>
    {
        await adminHttp.PostAsync("/api/reset", null);

        // External REST port must reject /soap paths (internal-only SOAP)
        var externalSoapResp = await anonHttp.GetAsync("/soap/availability?wsdl");
        AssertTrue(externalSoapResp.StatusCode == HttpStatusCode.Forbidden, $"Expected 403 on external SOAP port, got {externalSoapResp.StatusCode}");

        // Internal SOAP port serves WSDL (use ?singleWsdl for a complete self-contained WSDL)
        using var soapHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var wsdlResp = await soapHttp.GetAsync($"{soapUrl}?singleWsdl");
        AssertTrue(wsdlResp.StatusCode == HttpStatusCode.OK, $"Expected 200 on singleWsdl, got {wsdlResp.StatusCode}");
        var wsdlXml = await wsdlResp.Content.ReadAsStringAsync();
        AssertTrue(wsdlXml.Contains("definitions", StringComparison.Ordinal)
                   && wsdlXml.Contains("GetAvailability", StringComparison.Ordinal)
                   && wsdlXml.Contains("portType", StringComparison.Ordinal)
                   && wsdlXml.Contains("schema", StringComparison.Ordinal),
            "singleWsdl missing expected definitions/portType/schema/GetAvailability operation");

        var docsDir = Path.Combine(repoRoot, "docs");
        Directory.CreateDirectory(docsDir);
        var normalizedWsdl = wsdlXml.Replace($"127.0.0.1:{soapPort}", "localhost:5003", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(docsDir, "availability.wsdl"), XDocument.Parse(normalizedWsdl).ToString());

        // Make a REST booking of 2 seats on 4072-R1 -> 4090 remaining
        var postResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R1", attendeeName = "SOAP Watcher", seats = 2 });
        AssertTrue(postResp.StatusCode == HttpStatusCode.Created, "REST POST setup failed");
        var createdBooking = await postResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);

        // Query SOAP GetAvailability for 4072-R1
        var validSoap = await SendSoapAsync(soapHttp, soapUrl, "4072-R1");
        AssertTrue(validSoap.StatusCode == HttpStatusCode.OK, $"Expected 200 on valid SOAP call, got {validSoap.StatusCode}");
        AssertTrue(validSoap.Body.Contains("<AvailableCapacity>4090</AvailableCapacity>", StringComparison.Ordinal) ||
                   validSoap.Body.Contains(">4090<", StringComparison.Ordinal),
            $"SOAP response did not reflect REST booking capacity 4090: {validSoap.Body}");

        // Query SOAP GetAvailability for invalid resource -> SOAP Fault
        var faultSoap = await SendSoapAsync(soapHttp, soapUrl, "4072-R999");
        AssertTrue(faultSoap.StatusCode == HttpStatusCode.InternalServerError, $"Expected 500 SOAP Fault, got {faultSoap.StatusCode}");
        AssertTrue(faultSoap.Body.Contains("Fault", StringComparison.Ordinal) && faultSoap.Body.Contains("RESOURCE_NOT_FOUND", StringComparison.Ordinal),
            $"Expected SOAP Fault with RESOURCE_NOT_FOUND, got: {faultSoap.Body}");

        // Save Task 3 SOAP response evidence
        var evidenceDir = Path.Combine(docsDir, "evidence");
        Directory.CreateDirectory(evidenceDir);
        var validFormatted = XDocument.Parse(validSoap.Body).ToString();
        var faultFormatted = XDocument.Parse(faultSoap.Body).ToString();
        await File.WriteAllTextAsync(Path.Combine(evidenceDir, "task3-soap-valid-response.xml"), validFormatted);
        await File.WriteAllTextAsync(Path.Combine(evidenceDir, "task3-soap-fault-response.xml"), faultFormatted);

        var evidenceMd = $$"""
            # Task 3 — SOAP 1.1 Evidence

            ## 1. REST Transaction Triggered Before SOAP Call
            - Endpoint: `POST /api/bookings`
            - Request: `{"resourceId":"4072-R1","attendeeName":"SOAP Watcher","seats":2}`
            - Booking ID: `{{createdBooking!.Id}}` (`Status: {{createdBooking.Status}}`, `RemainingCapacity: {{createdBooking.RemainingCapacity}}`)

            ## 2. Valid SOAP 1.1 Response Reflecting REST Transaction (`4072-R1`)
            - Endpoint: `POST /soap/availability` (internal SOAP port `5003`)
            - HTTP Status: `200 OK`

            ```xml
            {{validFormatted}}
            ```

            ## 3. SOAP Fault for Invalid Resource ID (`4072-R999`)
            - Endpoint: `POST /soap/availability` (internal SOAP port `5003`)
            - HTTP Status: `500 InternalServerError`

            ```xml
            {{faultFormatted}}
            ```
            """;
        await File.WriteAllTextAsync(Path.Combine(evidenceDir, "task3-soap-evidence.md"), evidenceMd);
    });

    // 10. Task 4: WebSocket subscription validation + live JSON notifications on same open connection
    await RunTest("10. Task 4: WebSocket JSON subscribe ack/error and live notifications for POST, PUT, DELETE", async () =>
    {
        await adminHttp.PostAsync("/api/reset", null);

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", $"Bearer {userToken}");
        await ws.ConnectAsync(new Uri(wsUrl), CancellationToken.None);

        // Malformed JSON -> error
        await SendWsTextAsync(ws, "{not-valid-json");
        using (var errDoc1 = JsonDocument.Parse(await ReceiveWsTextAsync(ws)))
        {
            AssertTrue(errDoc1.RootElement.GetProperty("type").GetString() == "error", "Expected error on malformed JSON");
            AssertTrue(errDoc1.RootElement.GetProperty("code").GetString() == "INVALID_JSON", "Expected INVALID_JSON");
        }

        // Unknown resource -> error
        await SendWsTextAsync(ws, "{\"action\":\"subscribe\",\"resourceId\":\"4072-R999\"}");
        using (var errDoc2 = JsonDocument.Parse(await ReceiveWsTextAsync(ws)))
        {
            AssertTrue(errDoc2.RootElement.GetProperty("type").GetString() == "error", "Expected error on unknown resource");
            AssertTrue(errDoc2.RootElement.GetProperty("code").GetString() == "INVALID_RESOURCE_ID", "Expected INVALID_RESOURCE_ID");
        }

        // Valid subscription on same open connection -> ack
        await SendWsTextAsync(ws, "{\"action\":\"subscribe\",\"resourceId\":\"4072-R1\"}");
        using (var ackDoc = JsonDocument.Parse(await ReceiveWsTextAsync(ws)))
        {
            AssertTrue(ackDoc.RootElement.GetProperty("type").GetString() == "ack", "Expected ack");
            AssertTrue(ackDoc.RootElement.GetProperty("resourceId").GetString() == "4072-R1", "Expected 4072-R1 in ack");
            AssertTrue(ackDoc.RootElement.GetProperty("availableCapacity").GetInt32() == 4092, "Expected 4092 in ack");
        }

        // Trigger REST POST, PUT, DELETE and assert 3 notifications on the same WebSocket
        var postResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R1", attendeeName = "WS User", seats = 2 });
        var created = await postResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);
        using (var ev1 = JsonDocument.Parse(await ReceiveWsTextAsync(ws)))
        {
            AssertWsEvent(ev1.RootElement, created!.Id, "4072-R1", "BookingCreated", 4090);
        }

        var putResp = await adminHttp.PutAsJsonAsync($"/api/bookings/{created!.Id}", new { resourceId = "4072-R1", attendeeName = "WS User", seats = 3 });
        AssertTrue(putResp.StatusCode == HttpStatusCode.OK, "PUT failed during WS test");
        using (var ev2 = JsonDocument.Parse(await ReceiveWsTextAsync(ws)))
        {
            AssertWsEvent(ev2.RootElement, created.Id, "4072-R1", "BookingUpdated", 4089);
        }

        var delResp = await adminHttp.DeleteAsync($"/api/bookings/{created.Id}");
        AssertTrue(delResp.StatusCode == HttpStatusCode.OK, "DELETE failed during WS test");
        using (var ev3 = JsonDocument.Parse(await ReceiveWsTextAsync(ws)))
        {
            AssertWsEvent(ev3.RootElement, created.Id, "4072-R1", "BookingCancelled", 4092);
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
    });

    // 11. Task 5: JWT validation (signature, expiry, issuer, audience, missing) & Role restriction (403 on PUT/DELETE)
    await RunTest("11. Task 5: JWT validation (missing/invalid/expired/issuer/audience) and Admin-only PUT/DELETE (403)", async () =>
    {
        await adminHttp.PostAsync("/api/reset", null);

        // Missing token on REST -> 401
        var missingRest = await anonHttp.GetAsync("/api/resources");
        AssertTrue(missingRest.StatusCode == HttpStatusCode.Unauthorized, $"Expected 401 on missing token, got {missingRest.StatusCode}");

        // Missing token on WebSocket handshake -> rejected
        var missingWsRejected = false;
        try
        {
            using var wsNoAuth = new ClientWebSocket();
            await wsNoAuth.ConnectAsync(new Uri(wsUrl), CancellationToken.None);
        }
        catch (WebSocketException)
        {
            missingWsRejected = true;
        }
        AssertTrue(missingWsRejected, "Expected WebSocket handshake without JWT to fail");

        // Invalid signature, expired, wrong issuer, wrong audience -> all 401
        var badSigToken = CreateJwt("u", "Admin", "wrong-signing-key-that-is-over-32-bytes-long", jwtIssuer, jwtAudience, TimeSpan.FromMinutes(10));
        var expiredToken = CreateJwt("u", "Admin", runtimeSigningKey, jwtIssuer, jwtAudience, TimeSpan.FromMinutes(-5));
        var badIssuerToken = CreateJwt("u", "Admin", runtimeSigningKey, "wrong-issuer", jwtAudience, TimeSpan.FromMinutes(10));
        var badAudienceToken = CreateJwt("u", "Admin", runtimeSigningKey, jwtIssuer, "wrong-audience", TimeSpan.FromMinutes(10));

        foreach (var (label, tok) in new[]
        {
            ("bad signature", badSigToken),
            ("expired", expiredToken),
            ("wrong issuer", badIssuerToken),
            ("wrong audience", badAudienceToken)
        })
        {
            using var badClient = new HttpClient { BaseAddress = new Uri(restUrl) };
            badClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tok);
            var resp = await badClient.GetAsync("/api/resources");
            AssertTrue(resp.StatusCode == HttpStatusCode.Unauthorized, $"Expected 401 for {label}, got {resp.StatusCode}");

            var wsBadRejected = false;
            try
            {
                using var wsBad = new ClientWebSocket();
                wsBad.Options.SetRequestHeader("Authorization", $"Bearer {tok}");
                await wsBad.ConnectAsync(new Uri(wsUrl), CancellationToken.None);
            }
            catch (WebSocketException)
            {
                wsBadRejected = true;
            }
            AssertTrue(wsBadRejected, $"Expected WebSocket handshake with {label} token to fail");
        }

        // Valid non-admin (User) token: POST & GET succeed, PUT & DELETE & reset return 403 Forbidden
        var createResp = await userHttp.PostAsJsonAsync("/api/bookings", new { resourceId = "4072-R1", attendeeName = "Regular User", seats = 1 });
        AssertTrue(createResp.StatusCode == HttpStatusCode.Created, "User POST should succeed");
        var booking = await createResp.Content.ReadFromJsonAsync<BookingDto>(jsonOptions);

        var userPut = await userHttp.PutAsJsonAsync($"/api/bookings/{booking!.Id}", new { resourceId = "4072-R1", attendeeName = "Regular User", seats = 2 });
        AssertTrue(userPut.StatusCode == HttpStatusCode.Forbidden, $"Expected 403 for User PUT, got {userPut.StatusCode}");

        var userDelete = await userHttp.DeleteAsync($"/api/bookings/{booking.Id}");
        AssertTrue(userDelete.StatusCode == HttpStatusCode.Forbidden, $"Expected 403 for User DELETE, got {userDelete.StatusCode}");

        var userReset = await userHttp.PostAsync("/api/reset", null);
        AssertTrue(userReset.StatusCode == HttpStatusCode.Forbidden, $"Expected 403 for User reset, got {userReset.StatusCode}");

        // Verify state remained unchanged after 403 rejections
        var checkBooking = await userHttp.GetFromJsonAsync<BookingDto>($"/api/bookings/{booking.Id}", jsonOptions);
        var checkR1 = await userHttp.GetFromJsonAsync<ResourceDto>("/api/resources/4072-R1", jsonOptions);
        AssertTrue(checkBooking!.Seats == 1 && checkBooking.Status == "Confirmed", "403 PUT/DELETE modified booking");
        AssertTrue(checkR1!.AvailableCapacity == 4091, "403 PUT/DELETE modified capacity");

        // Admin token succeeds on PUT, DELETE, reset
        var adminPut = await adminHttp.PutAsJsonAsync($"/api/bookings/{booking.Id}", new { resourceId = "4072-R1", attendeeName = "Admin Updated", seats = 2 });
        AssertTrue(adminPut.StatusCode == HttpStatusCode.OK, "Admin PUT should succeed");

        var adminDel = await adminHttp.DeleteAsync($"/api/bookings/{booking.Id}");
        AssertTrue(adminDel.StatusCode == HttpStatusCode.OK, "Admin DELETE should succeed");

        var adminReset = await adminHttp.PostAsync("/api/reset", null);
        AssertTrue(adminReset.StatusCode == HttpStatusCode.OK, "Admin reset should succeed");
    });

    Console.WriteLine();
    Console.WriteLine($"ALL {passed} INTEGRATION TESTS PASSED.");
}
finally
{
    KillProcess(serviceAProc);
    KillProcess(serviceBProc);
}

void AssertWsEvent(JsonElement ev, string expectedTxId, string expectedResourceId, string expectedEventType, int expectedRemaining)
{
    if (ev.GetProperty("type").GetString() != "event")
        throw new Exception($"Expected type=event, got {ev}");
    if (ev.GetProperty("transactionId").GetString() != expectedTxId)
        throw new Exception($"Expected transactionId={expectedTxId}, got {ev}");
    if (ev.GetProperty("resourceId").GetString() != expectedResourceId)
        throw new Exception($"Expected resourceId={expectedResourceId}, got {ev}");
    if (ev.GetProperty("eventType").GetString() != expectedEventType)
        throw new Exception($"Expected eventType={expectedEventType}, got {ev}");
    if (ev.GetProperty("remainingCapacity").GetInt32() != expectedRemaining)
        throw new Exception($"Expected remainingCapacity={expectedRemaining}, got {ev}");
}

static async Task<(HttpStatusCode StatusCode, string Body)> SendSoapAsync(HttpClient http, string endpoint, string resourceId)
{
    var envelope = $"""
        <?xml version="1.0" encoding="utf-8"?>
        <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns:tns="http://scm-4072.local/soap/availability">
          <soapenv:Header/>
          <soapenv:Body>
            <tns:GetAvailability>
              <tns:resourceId>{System.Security.SecurityElement.Escape(resourceId)}</tns:resourceId>
            </tns:GetAvailability>
          </soapenv:Body>
        </soapenv:Envelope>
        """;

    using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
    {
        Content = new StringContent(envelope, Encoding.UTF8, "text/xml")
    };
    req.Headers.Add("SOAPAction", "\"http://scm-4072.local/soap/availability/IAvailabilitySoapService/GetAvailability\"");
    using var resp = await http.SendAsync(req);
    return (resp.StatusCode, await resp.Content.ReadAsStringAsync());
}

static async Task SendWsTextAsync(ClientWebSocket ws, string text)
{
    var bytes = Encoding.UTF8.GetBytes(text);
    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
}

static async Task<string> ReceiveWsTextAsync(ClientWebSocket ws)
{
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var buffer = new byte[4096];
    using var ms = new MemoryStream();
    WebSocketReceiveResult result;
    do
    {
        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
        ms.Write(buffer, 0, result.Count);
    } while (!result.EndOfMessage);

    return Encoding.UTF8.GetString(ms.ToArray());
}

static string CreateJwt(string username, string role, string signingKey, string issuer, string audience, TimeSpan lifetime)
{
    static string B64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    var now = DateTimeOffset.UtcNow;
    var header = B64Url(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
    var payloadObj = new Dictionary<string, object>
    {
        ["sub"] = username,
        ["name"] = username,
        ["role"] = role,
        ["iss"] = issuer,
        ["aud"] = audience,
        ["iat"] = now.ToUnixTimeSeconds(),
        ["nbf"] = now.AddMinutes(-1).ToUnixTimeSeconds(),
        ["exp"] = now.Add(lifetime).ToUnixTimeSeconds()
    };
    var payload = B64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payloadObj)));
    var unsigned = $"{header}.{payload}";

    using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(signingKey));
    var sig = B64Url(hmac.ComputeHash(Encoding.UTF8.GetBytes(unsigned)));
    return $"{unsigned}.{sig}";
}

static async Task<RpcException> AssertThrowsRpcException(Func<Task> action)
{
    try
    {
        await action();
    }
    catch (RpcException ex)
    {
        return ex;
    }

    throw new Exception("Expected RpcException, but call succeeded.");
}

static async Task WaitForReadyAsync(HttpClient http, Process procA, Process procB)
{
    for (var i = 0; i < 40; i++)
    {
        if (procA.HasExited)
        {
            throw new InvalidOperationException($"BookingService exited early with code {procA.ExitCode}");
        }
        if (procB.HasExited)
        {
            throw new InvalidOperationException($"TicketCapacityService exited early with code {procB.ExitCode}");
        }

        try
        {
            var resp = await http.GetAsync("/api/resources");
            if (resp.IsSuccessStatusCode)
            {
                return;
            }
            if (i % 10 == 9)
            {
                var wwwAuth = string.Join("; ", resp.Headers.WwwAuthenticate.Select(h => h.ToString()));
                Console.WriteLine($"[WaitForReady attempt {i + 1}] HTTP {(int)resp.StatusCode} {resp.StatusCode} | WWW-Authenticate: {wwwAuth}");
            }
        }
        catch (Exception ex)
        {
            if (i % 10 == 9)
            {
                Console.WriteLine($"[WaitForReady attempt {i + 1}] {ex.GetType().Name}: {ex.Message}");
            }
        }
        await Task.Delay(250);
    }

    throw new TimeoutException("Services did not become ready in time.");
}

static Process StartDotnetService(string dllPath, string workingDir, Dictionary<string, string> envVars)
{
    var name = Path.GetFileNameWithoutExtension(dllPath);
    var psi = new ProcessStartInfo("dotnet", $"\"{dllPath}\"")
    {
        WorkingDirectory = workingDir,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true
    };
    foreach (var kv in envVars)
    {
        psi.Environment[kv.Key] = kv.Value;
    }

    var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {dllPath}");
    proc.OutputDataReceived += (_, e) => { if (e.Data is not null) Console.WriteLine($"[{name}] {e.Data}"); };
    proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine($"[{name} ERR] {e.Data}"); };
    proc.BeginOutputReadLine();
    proc.BeginErrorReadLine();
    return proc;
}

static void KillProcess(Process? proc)
{
    if (proc is null) return;
    try
    {
        if (!proc.HasExited)
        {
            proc.Kill(entireProcessTree: true);
            proc.WaitForExit(3000);
        }
    }
    catch
    {
        // Ignore cleanup errors
    }
    finally
    {
        proc.Dispose();
    }
}

static int GetFreePort(HashSet<int> reservedPorts)
{
    while (true)
    {
        using var listener = new TcpListener(IPAddress.IPv6Any, 0);
        listener.Server.DualMode = true;
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        if (reservedPorts.Add(port))
        {
            return port;
        }
    }
}

static string FindRepoRoot()
{
    foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SCM-4072.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
    }
    throw new DirectoryNotFoundException("Could not locate SCM-4072.sln");
}

sealed record BookingDto(string Id, string ResourceId, string AttendeeName, int Seats, string Status, int RemainingCapacity);
sealed record ResourceDto(string ResourceId, string Name, int TotalCapacity, int AvailableCapacity);
