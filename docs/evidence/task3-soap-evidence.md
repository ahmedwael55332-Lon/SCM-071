# Task 3 — SOAP 1.1 Evidence

## 1. REST Transaction Triggered Before SOAP Call
- Endpoint: `POST /api/bookings`
- Request: `{"resourceId":"4072-R1","attendeeName":"SOAP Watcher","seats":2}`
- Booking ID: `BKG-DB4A0309` (`Status: Confirmed`, `RemainingCapacity: 4090`)

## 2. Valid SOAP 1.1 Response Reflecting REST Transaction (`4072-R1`)
- Endpoint: `POST /soap/availability` (internal SOAP port `5003`)
- HTTP Status: `200 OK`

```xml
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
  <s:Body>
    <GetAvailabilityResponse xmlns="http://scm-4072.local/soap/availability">
      <GetAvailabilityResult xmlns:i="http://www.w3.org/2001/XMLSchema-instance">
        <ResourceId>4072-R1</ResourceId>
        <Name>Main Hall Event</Name>
        <TotalCapacity>4092</TotalCapacity>
        <AvailableCapacity>4090</AvailableCapacity>
        <QueriedAtUtc>2026-12-15T14:07:48.6111008+00:00</QueriedAtUtc>
      </GetAvailabilityResult>
    </GetAvailabilityResponse>
  </s:Body>
</s:Envelope>
```

## 3. SOAP Fault for Invalid Resource ID (`4072-R999`)
- Endpoint: `POST /soap/availability` (internal SOAP port `5003`)
- HTTP Status: `500 InternalServerError`

```xml
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
  <s:Body>
    <s:Fault>
      <faultcode>s:Client</faultcode>
      <faultstring xml:lang="en-US">Resource '4072-R999' was not found.</faultstring>
      <detail>
        <AvailabilityFault xmlns="http://scm-4072.local/soap/availability" xmlns:i="http://www.w3.org/2001/XMLSchema-instance">
          <Code>RESOURCE_NOT_FOUND</Code>
          <Message>Resource '4072-R999' was not found.</Message>
        </AvailabilityFault>
      </detail>
    </s:Fault>
  </s:Body>
</s:Envelope>
```