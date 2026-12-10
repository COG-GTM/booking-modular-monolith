import json
import os
import subprocess
import time
import unittest
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
COMPOSE = [
    "docker", "compose",
    "-f", str(ROOT / "deployments/docker-compose/docker-compose.e2e.yaml"),
    "-p", os.environ["COMPOSE_PROJECT_NAME"],
]
GATEWAY = "http://localhost:" + (os.environ.get("E2E_GATEWAY_PORT") or "5510")


def http(path, *, body=None, token=None, form=None, status=200):
    headers = {}
    data = None
    if token:
        headers["Authorization"] = f"Bearer {token}"
    if body is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(body).encode()
    elif form is not None:
        headers["Content-Type"] = "application/x-www-form-urlencoded"
        data = urllib.parse.urlencode(form).encode()
    req = urllib.request.Request(GATEWAY + path, data=data, headers=headers)
    try:
        response = urllib.request.urlopen(req, timeout=15)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        payload = response.read().decode()
        if response.status != status:
            # The token endpoint may return credentials in a success response.
            details = "" if path == "/connect/token" else f": {payload}"
            raise AssertionError(f"{path}: expected HTTP {status}, got {response.status}{details}")
        return json.loads(payload) if payload and response.headers.get_content_type() == "application/json" else None


def token_for(username, password):
    return http("/connect/token", form={
        "grant_type": "password",
        "client_id": "client",
        "client_secret": "secret",
        "username": username,
        "password": password,
        "scope": "booking-modular-monolith",
    })["access_token"]


def mongo_document(database, collection, query, projection):
    command = f"JSON.stringify(db.{collection}.findOne({json.dumps(query)}, {json.dumps(projection)}))"
    return json.loads(subprocess.check_output(
        [*COMPOSE, "exec", "-T", "mongo", "mongosh", "--quiet", database, "--eval", command],
        text=True,
        timeout=15,
    ))


def eventually(label, lookup, timeout=45):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        result = lookup()
        if result:
            return result
        time.sleep(0.5)
    raise AssertionError(f"Timed out waiting for {label}")


class CrossServiceBookingTest(unittest.TestCase):
    def test_register_user_and_book_a_flight_through_gateway(self):
        discovery = http("/.well-known/openid-configuration")
        self.assertEqual(GATEWAY, discovery["issuer"])
        admin = token_for("samh", "Admin@123456")

        suffix = uuid.uuid4().hex[:12]
        username = f"booking-{suffix}"
        passport = f"E2E{suffix[:7]}"
        password = "BookingE2e123!"
        registration = "/api/v1/identity/register-user"
        request = {
            "firstName": "Cross-Service",
            "lastName": "Passenger",
            "username": username,
            "email": f"{username}@example.com",
            "password": password,
            "confirmPassword": password,
            "passportNumber": passport,
        }
        http(registration, body=request, status=401)
        user = http(registration, body=request, token=admin)
        self.assertEqual(username, user["username"])
        passenger_token = token_for(username, password)

        passenger_projection = eventually("Passenger's UserCreated projection from RabbitMQ", lambda: mongo_document(
            "passenger_service_read", "passenger", {"passportNumber": passport},
            {"_id": 0, "passengerId": 1},
        ))
        passenger_id = str(uuid.UUID(passenger_projection["passengerId"]))
        passenger = http(f"/api/v1/passenger/{passenger_id}", token=passenger_token)["passengerDto"]
        self.assertEqual(passport, passenger["passportNumber"])
        self.assertEqual("Cross-Service Passenger", passenger["name"])
        print("Identity registration produced a Passenger record via RabbitMQ.", flush=True)

        flights = http("/api/v1/flight/get-available-flights", token=passenger_token)["flightDtos"]
        flight = next(flight for flight in flights if flight["flightNumber"] == "BD467")
        flight_id = flight["id"]
        availability = f"/api/v1/flight/get-available-seats/{flight_id}"
        seats_before = {seat["seatNumber"] for seat in http(availability, token=passenger_token)["seatDtos"]}
        self.assertGreater(len(seats_before), 1)

        description = f"Cross-service booking {suffix}"
        request = {"passengerId": passenger_id, "flightId": flight_id, "description": description}
        http("/api/v1/booking", body=request, status=401)
        created = http("/api/v1/booking", body=request, token=passenger_token)
        self.assertIsInstance(created["id"], int)

        booking = eventually("Booking's EventStoreDB projection", lambda: mongo_document(
            "booking_host_read", "booking", {"trip.description": description},
            {"_id": 0, "passengerInfo.name": 1, "trip.flightNumber": 1, "trip.seatNumber": 1},
        ))
        self.assertEqual(passenger["name"], booking["passengerInfo"]["name"])
        self.assertEqual(flight["flightNumber"], booking["trip"]["flightNumber"])
        reserved_seat = booking["trip"]["seatNumber"]
        self.assertIn(reserved_seat, seats_before)

        def remaining_seats():
            seats = http(availability, token=passenger_token)["seatDtos"]
            remaining = {seat["seatNumber"] for seat in seats}
            return remaining if reserved_seat not in remaining else None

        seats_after = eventually("Flight's seat reservation projection", remaining_seats)
        self.assertEqual(seats_before - {reserved_seat}, seats_after)
        print("Booking called Flight and Passenger over gRPC, persisted its event, and reserved the Flight seat.", flush=True)


if __name__ == "__main__":
    unittest.main(verbosity=2)
