#!/usr/bin/env bash
# Picks free host ports for the local stack and records them in the repository .env file.
# Checks OS listeners (ss -ltn, lsof on macOS) and Docker-published ports.
# A port already stored in the file is kept while it is free or held by this stack's own container.
# Only the *_HOST_PORT lines are written; every other line is preserved and never printed.
# Never stops a process or a container.
#
# Usage: find-free-ports.sh [--env-file PATH]
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
env_file="$script_dir/../../../.env"
max_attempts=50

while [[ $# -gt 0 ]]; do
  case "$1" in
    --env-file) env_file="$2"; shift 2 ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done

keys=(KAFKA_HOST_PORT REDIS_HOST_PORT POSTGRES_HOST_PORT WEB_HOST_PORT KAFKA_UI_HOST_PORT REDIS_UI_HOST_PORT OTEL_GRPC_HOST_PORT PROMETHEUS_HOST_PORT GRAFANA_HOST_PORT JAEGER_UI_HOST_PORT)
candidates=(29092 16379 15432 18080 18081 15540 14317 19090 13000 16686)
containers=(market-terminal-kafka market-terminal-redis market-terminal-postgres market-terminal-web market-terminal-kafka-ui market-terminal-redisinsight market-terminal-otel-collector market-terminal-prometheus market-terminal-grafana market-terminal-jaeger)

listening_ports() {
  if command -v ss >/dev/null 2>&1; then
    ss -ltnH | awk '{print $4}' | sed -E 's/.*:([0-9]+)$/\1/'
  elif command -v lsof >/dev/null 2>&1; then
    lsof -nP -iTCP -sTCP:LISTEN | awk 'NR > 1 {print $9}' | sed -E 's/.*:([0-9]+)$/\1/'
  else
    echo "neither ss nor lsof is available" >&2
    exit 1
  fi
}

# Prints "<container> <port>" for every host port Docker publishes.
docker_ports() {
  if ! command -v docker >/dev/null 2>&1; then
    echo "warning: docker was not found; only OS listeners are checked." >&2
    return 0
  fi
  docker ps --format '{{.Names}}\t{{.Ports}}' | while IFS=$'\t' read -r name published; do
    { grep -oE ':[0-9]+(-[0-9]+)?->' <<<"$published" || true; } | tr -d ':>' | sed 's/-$//' | while read -r range; do
      first="${range%%-*}"
      last="${range##*-}"
      for ((port = first; port <= last; port++)); do
        echo "$name $port"
      done
    done
  done
}

current_value() {
  [[ -f "$env_file" ]] || return 0
  sed -nE "s/^[[:space:]]*$1[[:space:]]*=[[:space:]]*([0-9]+)[[:space:]]*$/\1/p" "$env_file" | tail -n 1
}

docker_list="$(docker_ports)"
taken="$( { listening_ports; awk '{print $2}' <<<"$docker_list"; } | sort -un)"

is_taken() { grep -qx "$1" <<<"$taken"; }
owned_by() { grep -qx "$1 $2" <<<"$docker_list"; }

declare -a chosen=()
reserved=" "
changed=0

for i in "${!keys[@]}"; do
  key="${keys[$i]}"
  current="$(current_value "$key")"
  if [[ -n "$current" && "$reserved" != *" $current "* ]] && { ! is_taken "$current" || owned_by "${containers[$i]}" "$current"; }; then
    port="$current"
  else
    port="${candidates[$i]}"
    attempts=0
    while is_taken "$port" || [[ "$reserved" == *" $port "* ]]; do
      attempts=$((attempts + 1))
      if ((attempts >= max_attempts)); then
        echo "no free port found for $key in ${candidates[$i]}..$port" >&2
        exit 1
      fi
      port=$((port + 1))
    done
  fi
  [[ "$port" == "$current" ]] || changed=1
  chosen[i]="$port"
  reserved+="$port "
done

if ((changed)); then
  umask 077
  touch "$env_file"
  # The copy may hold secrets: keep it next to the (git-ignored) .env and remove it on exit.
  tmp="$(mktemp "$env_file.XXXXXX")"
  trap 'rm -f "$tmp" "$tmp.bak"' EXIT
  cp "$env_file" "$tmp"
  for i in "${!keys[@]}"; do
    key="${keys[$i]}"
    if grep -qE "^[[:space:]]*$key[[:space:]]*=" "$tmp"; then
      sed -i.bak -E "s/^[[:space:]]*$key[[:space:]]*=.*/$key=${chosen[$i]}/" "$tmp" && rm -f "$tmp.bak"
    else
      [[ -s "$tmp" && "$(tail -c 1 "$tmp")" != "" ]] && echo >>"$tmp"
      echo "$key=${chosen[$i]}" >>"$tmp"
    fi
  done
  cat "$tmp" >"$env_file"
  echo "Updated $env_file"
else
  echo "$env_file already holds usable ports; file left untouched."
fi

for i in "${!keys[@]}"; do
  echo "  ${keys[$i]}=${chosen[$i]}"
done
