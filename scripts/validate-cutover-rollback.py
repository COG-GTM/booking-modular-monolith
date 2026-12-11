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
    "-f", str(ROOT / "deployments/docker-compose/docker-compose.cutover-validation.yaml"),
    "-p", os.environ["COMPOSE_PROJECT_NAME"],
]
GATEWAY = "http://localhost:" + (os.environ.get("CUTOVER_GATEWAY_PORT") or "5520")


def http(path, *, token=None, form=None, correlation_id=None, status=200):
    headers = {}
    data = None
    if token:
        headers["Authorization"] = f"Bearer {token}"
    if correlation_id:
        headers["correlationId"] = correlation_id
    if form is not None:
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


def flip_flight_cluster(cluster_name):
    env = os.environ.copy()
    env["FLIGHT_ROUTE_CLUSTER"] = cluster_name
    subprocess.run(
        [*COMPOSE, "up", "-d", "--no-deps", "--wait", "--wait-timeout", "60", "gateway"],
        env=env,
        check=True,
    )


def gateway_logs():
    return subprocess.check_output([*COMPOSE, "logs", "--no-color", "gateway"], text=True, timeout=15)


def assert_routed_to(correlation_id, expected_cluster):
    deadline = time.monotonic() + 10
    while time.monotonic() < deadline:
        logs = gateway_logs()
        for line in logs.splitlines():
            if f"correlationId {correlation_id}" in line and f"cluster {expected_cluster}," in line:
                return
        time.sleep(0.3)
    raise AssertionError(f"Expected gateway log for correlationId={correlation_id} to target cluster '{expected_cluster}'.")


class CutoverAndRollbackValidationTest(unittest.TestCase):
    def test_flight_route_cutover_and_rollback(self):
        token = token_for("samh", "Admin@123456")

        # 1. Pre-cutover: flight-api routes to monolith
        pre_corr = uuid.uuid4().hex
        pre_flights = http("/api/v1/flight/get-available-flights", token=token, correlation_id=pre_corr)["flightDtos"]
        self.assertGreater(len(pre_flights), 0)
        assert_routed_to(pre_corr, "monolith")
        print(f"Pre-cutover verified: correlationId={pre_corr} routed to monolith ({len(pre_flights)} flights).", flush=True)

        # 2. Cutover: repoint flight-api to standalone flight cluster (no image rebuild)
        flip_flight_cluster("flight")
        cutover_corr = uuid.uuid4().hex
        cutover_flights = http("/api/v1/flight/get-available-flights", token=token, correlation_id=cutover_corr)["flightDtos"]
        self.assertGreater(len(cutover_flights), 0)
        assert_routed_to(cutover_corr, "flight")
        print(f"Cutover verified: correlationId={cutover_corr} routed to flight ({len(cutover_flights)} flights).", flush=True)

        # 3. Rollback: repoint flight-api back to monolith cluster (no image rebuild)
        flip_flight_cluster("monolith")
        rollback_corr = uuid.uuid4().hex
        rollback_flights = http("/api/v1/flight/get-available-flights", token=token, correlation_id=rollback_corr)["flightDtos"]
        self.assertGreater(len(rollback_flights), 0)
        assert_routed_to(rollback_corr, "monolith")
        print(f"Rollback verified: correlationId={rollback_corr} routed back to monolith ({len(rollback_flights)} flights).", flush=True)


if __name__ == "__main__":
    unittest.main(verbosity=2)
