#!/usr/bin/env bash
set -euo pipefail

root="$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel)"
export COMPOSE_PROJECT_NAME="booking-cutover-$(date +%s)-$$"
export CUTOVER_GATEWAY_PORT="${CUTOVER_GATEWAY_PORT:-5520}"
compose=(docker compose -f "$root/deployments/docker-compose/docker-compose.cutover-validation.yaml")

select_image() {
    local variable="$1" image="$2" mirror="$3" selected="${!1:-}"
    if [[ -z "$selected" ]]; then
        if docker pull "$image"; then
            selected="$image"
        else
            docker pull "$mirror"
            selected="$mirror"
        fi
    fi
    export "$variable=$selected"
}

select_image E2E_POSTGRES_IMAGE postgres:16 mirror.gcr.io/library/postgres:16
select_image E2E_MONGO_IMAGE mongo:7 mirror.gcr.io/library/mongo:7
select_image E2E_RABBITMQ_IMAGE rabbitmq:3.13-management mirror.gcr.io/library/rabbitmq:3.13-management
select_image E2E_EVENTSTORE_IMAGE eventstore/eventstore:latest mirror.gcr.io/eventstore/eventstore:latest

cleanup() {
    local result=$?
    if (( result != 0 )); then
        "${compose[@]}" ps --all >&2 || true
        "${compose[@]}" logs --no-color --tail 80 >&2 || true
    fi
    "${compose[@]}" down --volumes --remove-orphans || true
    exit "$result"
}

trap cleanup EXIT
FLIGHT_ROUTE_CLUSTER=monolith "${compose[@]}" --parallel 2 up --build --wait --wait-timeout 240
python3 "$root/scripts/validate-cutover-rollback.py"
