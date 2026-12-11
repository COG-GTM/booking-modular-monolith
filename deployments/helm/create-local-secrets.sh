#!/usr/bin/env bash
set -euo pipefail

context=${1:?Usage: bash create-local-secrets.sh KUBECTL_CONTEXT}
directory=$(dirname "${BASH_SOURCE[0]}")
kube=(kubectl --context "$context")
namespace=booking-services

"${kube[@]}" apply -f "$directory/namespace.yaml"
kube+=(-n "$namespace")
names=(booking-postgres-runtime booking-rabbitmq-runtime booking-identity-runtime
  booking-flight-runtime booking-passenger-runtime booking-booking-runtime)
existing=$("${kube[@]}" get secrets "${names[@]}" --ignore-not-found -o name)
if [[ -n "$existing" ]]; then
  if [[ $(wc -l <<<"$existing") -eq ${#names[@]} ]]; then
    echo "Local runtime Secrets already exist; leaving them unchanged."
    exit 0
  fi
  echo "Only some runtime Secrets exist. Restore the matching Secrets or use a fresh local cluster." >&2
  exit 1
fi

postgres=$(openssl rand -hex 24)
rabbitmq=$(openssl rand -hex 24)
identity=$(openssl rand -hex 24)
flight=$(openssl rand -hex 24)
passenger=$(openssl rand -hex 24)
booking=$(openssl rand -hex 24)

secret() {
  local name=$1
  shift
  printf '%s\n' "$@" | "${kube[@]}" create secret generic "$name" --from-env-file=/dev/stdin
}

secret booking-postgres-runtime POSTGRES_USER=postgres "POSTGRES_PASSWORD=$postgres" \
  "IDENTITY_DB_PASSWORD=$identity" "FLIGHT_DB_PASSWORD=$flight" \
  "PASSENGER_DB_PASSWORD=$passenger" "BOOKING_DB_PASSWORD=$booking"
secret booking-rabbitmq-runtime RABBITMQ_DEFAULT_USER=booking "RABBITMQ_DEFAULT_PASS=$rabbitmq"

rabbit=(RabbitMqOptions__HostName=rabbitmq RabbitMqOptions__UserName=booking "RabbitMqOptions__Password=$rabbitmq")
amqp="ConnectionStrings__rabbitmq=amqp://booking:$rabbitmq@rabbitmq:5672/"
mongo=MongoOptions__ConnectionString=mongodb://mongo:27017
secret booking-identity-runtime "${rabbit[@]}" \
  "PostgresOptions__ConnectionStrings__Identity=Host=postgres;Database=identity_service;Username=identity_service_user;Password=$identity"
secret booking-flight-runtime "$mongo" "$amqp" \
  "PostgresOptions__ConnectionStrings__Flight=Host=postgres;Database=flight_service;Username=flight_service_user;Password=$flight"
secret booking-passenger-runtime "${rabbit[@]}" "$mongo" \
  "PostgresOptions__ConnectionStrings__Passenger=Host=postgres;Database=passenger_service;Username=passenger_service_user;Password=$passenger"
secret booking-booking-runtime "ConnectionStrings__mongo=mongodb://mongo:27017" "$amqp" \
  "ConnectionStrings__booking-persist-message=Host=postgres;Database=booking_host_outbox;Username=booking_host_user;Password=$booking" \
  'EventStoreOptions__ConnectionString=esdb://eventstore:2113?tls=false'
