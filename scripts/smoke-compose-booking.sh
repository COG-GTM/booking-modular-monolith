#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."
project_name=${COMPOSE_PROJECT_NAME:-booking-services}
compose=(docker compose -p "$project_name" -f deployments/docker-compose/docker-compose.infrastructure.yaml
  -f deployments/docker-compose/docker-compose.services.yaml)
gateway=http://localhost:5100
eventstore=http://localhost:2113
if [[ -n ${BOOKING_SMOKE_KUBE_CONTEXT:-} ]]; then
  : "${BOOKING_SMOKE_GATEWAY_URL:?Set BOOKING_SMOKE_GATEWAY_URL to the Kubernetes ingress origin}"
  gateway=${BOOKING_SMOKE_GATEWAY_URL%/}
  kube=(kubectl --context "$BOOKING_SMOKE_KUBE_CONTEXT" -n booking-services)
  eventstore=http://localhost:12113
fi
flight=3c5c0000-97c6-fc34-2eb9-08db322230c9
run_id="ab503-$(date +%s)-${RANDOM}"
printf -v passport 'AB%04X%04X' "$RANDOM" "$RANDOM"

json() { curl --ipv4 --noproxy localhost --fail-with-body --silent --show-error --max-time 10 "$@"; }

retry() {
  local result
  for ((attempt = 0; attempt < 60; attempt++)); do
    if result=$("$@"); then
      printf '%s\n' "$result"
      return
    fi
    sleep 2
  done
  printf '%s\n' "$result" >&2
  return 1
}

if [[ -n ${BOOKING_SMOKE_KUBE_CONTEXT:-} ]]; then
  "${kube[@]}" rollout status deployment/gateway --timeout=60s
elif ! "${compose[@]}" ps --format json booking_gateway | jq -es '
  any(.[]; .Service == "booking_gateway" and .State == "running" and .Health == "healthy"
    and any(.Publishers[]?; .URL == "127.0.0.1" and .TargetPort == 80 and .PublishedPort == 5100
      and .Protocol == "tcp"))' >/dev/null; then
  echo "Expected the standalone gateway in project '$project_name' to be healthy and published on 127.0.0.1:5100." >&2
  exit 1
fi

json "$gateway/gateway/health" | jq -Rer 'select(. == "Healthy")'
json "$gateway/health/ready" | jq -Re 'select(. == "Healthy")' >/dev/null
echo 'Gateway readiness: Healthy'
json "$gateway/.well-known/openid-configuration" |
  jq -e --arg gateway "$gateway" '.issuer == $gateway and .token_endpoint == ($gateway + "/connect/token")' >/dev/null

token=$(json "$gateway/connect/token" -u client:secret \
  --data-urlencode grant_type=password --data-urlencode username=samh \
  --data-urlencode 'password=Admin@123456' --data-urlencode scope=booking-modular-monolith | jq -er .access_token)
auth=(-H "Authorization: Bearer $token" -H 'Content-Type: application/json')
echo 'Identity: discovery and password grant through gateway'

registration=$(jq -n --arg run "$run_id" --arg passport "$passport" \
  '{firstName:"Compose",lastName:"Smoke",username:$run,email:($run+"@example.com"),
    password:"BookingSmoke123!",confirmPassword:"BookingSmoke123!",passportNumber:$passport}')
json "${auth[@]}" -d "$registration" "$gateway/api/v1/identity/register-user" |
  jq -e --arg passport "$passport" '.passportNumber == $passport' >/dev/null

passenger_registration=$(jq -n --arg passport "$passport" '{passportNumber:$passport,passengerType:1,age:30}')
complete_registration() {
  curl --ipv4 --noproxy localhost --silent --show-error --max-time 10 "${auth[@]}" -d "$passenger_registration" \
    "$gateway/api/v1/passenger/complete-registration" | jq -er '.passengerDto.id // empty'
}
passenger=$(retry complete_registration)
passenger_projected() {
  curl --ipv4 --noproxy localhost --silent --show-error --max-time 10 "${auth[@]}" \
    "$gateway/api/v1/passenger/$passenger" |
    jq -e --arg id "$passenger" --arg passport "$passport" \
      '.passengerDto | .id == $id and .passportNumber == $passport and .age == 30'
}
retry passenger_projected >/dev/null
echo "Passenger: registered through Identity, delivered via RabbitMQ and completed through gateway ($passenger)"

json "${auth[@]}" "$gateway/api/v1/flight/$flight" >/dev/null
available_seats_projected() {
  json "${auth[@]}" "$gateway/api/v1/flight/get-available-seats/$flight" |
    jq -e '(.seatDtos // []) | length > 0'
}
retry available_seats_projected >/dev/null
booking=$(jq -n --arg flight "$flight" --arg passenger "$passenger" --arg run "$run_id" \
  '{flightId:$flight,passengerId:$passenger,description:$run}')
json "${auth[@]}" -d "$booking" "$gateway/api/v1/booking" | jq -e '.id | type == "number"'
echo 'Booking: created through gateway using the standalone gRPC services'

find_projection() {
  local -a exec_mongo=("${compose[@]}" exec -T mongo)
  if [[ -n ${BOOKING_SMOKE_KUBE_CONTEXT:-} ]]; then
    exec_mongo=("${kube[@]}" exec statefulset/mongo --)
  fi
  "${exec_mongo[@]}" mongosh booking_host_read --quiet --eval \
    "const row = db.booking.findOne({'trip.description': '$run_id'}); if (!row) quit(1); print(row.bookId.toString())"
}
book_id=$(retry find_projection)
echo "Mongo: found Booking projection $book_id"

json "$eventstore/streams/Booking-$book_id/0" -H 'Accept: application/vnd.eventstore.atom+json' |
  jq -e '.content.eventType | endswith("_BookingCreatedDomainEvent")' >/dev/null
echo "EventStoreDB: found BookingCreatedDomainEvent in Booking-$book_id"
