# Task 4 — WebSocket Console Client Evidence

- Endpoint: `ws://localhost:5001/ws/bookings` (authenticated with `User` JWT)
- Subscribed resource: `4072-R1`
- Triggered REST operations on the same open connection: `POST /api/bookings` (`BKG-0FD60327`), `PUT /api/bookings/BKG-0FD60327`, `DELETE /api/bookings/BKG-0FD60327`

```text
Connecting to ws://localhost:5001/ws/bookings ...
Connected. Subscribing to resource '4072-R1'...
[16:24:02] {"type":"ack","action":"subscribe","resourceId":"4072-R1","availableCapacity":4092,"message":"Subscribed to resource \u00274072-R1\u0027."}
[16:24:02] {"type":"event","transactionId":"BKG-0FD60327","resourceId":"4072-R1","eventType":"BookingCreated","remainingCapacity":4090,"seats":2,"status":"Confirmed","timestampUtc":"2026-12-15T14:24:02.7957381\u002B00:00"}
[16:24:03] {"type":"event","transactionId":"BKG-0FD60327","resourceId":"4072-R1","eventType":"BookingUpdated","remainingCapacity":4089,"seats":3,"status":"Confirmed","timestampUtc":"2026-12-15T14:24:03.2577358\u002B00:00"}
[16:24:03] {"type":"event","transactionId":"BKG-0FD60327","resourceId":"4072-R1","eventType":"BookingCancelled","remainingCapacity":4092,"seats":3,"status":"Cancelled","timestampUtc":"2026-12-15T14:24:03.6807294\u002B00:00"}
```
