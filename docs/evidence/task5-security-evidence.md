# Task 5 — API Security Evidence

| Check | Expected | Observed HTTP Status |
| --- | --- | --- |
| `GET /api/resources` (missing token) | `401` | `401` |
| `GET /api/resources` (invalid JWT) | `401` | `401` |
| `GET /api/resources` (expired JWT) | `401` | `401` |
| `GET /api/resources` (wrong issuer) | `401` | `401` |
| `GET /api/resources` (wrong audience) | `401` | `401` |
| `POST /api/bookings` (`User` JWT) | `201` | `201` |
| `PUT /api/bookings/BKG-48C5DA4F` (`User` JWT) | `403` | `403` |
| `DELETE /api/bookings/BKG-48C5DA4F` (`User` JWT) | `403` | `403` |
| `POST /api/reset` (`User` JWT) | `403` | `403` |
| `PUT /api/bookings/BKG-48C5DA4F` (`Admin` JWT) | `200` | `200` |
| `DELETE /api/bookings/BKG-48C5DA4F` (`Admin` JWT) | `200` | `200` |
| `GET /soap/availability?singleWsdl` on external port `5001` | `403` | `403` |
