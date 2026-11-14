#!/bin/sh
set -eu

repo_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$repo_root"

project="aria-mdm-isolated-$(date -u +%Y%m%d%H%M%S)-$$"
compose_file=docker-compose.test.yml

compose() {
    TEST_VOLUME_PREFIX="$project" docker compose -p "$project" -f "$compose_file" "$@"
}

cleanup() {
    status=$?
    trap - EXIT HUP INT TERM
    if ! compose down --volumes --remove-orphans; then
        printf '%s\n' "WARNING: cleanup failed for isolated Compose project $project" >&2
        [ "$status" -ne 0 ] || status=1
    fi
    exit "$status"
}

trap cleanup EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM

printf 'Running isolated Docker test suite: project=%s\n' "$project"
compose up --build --abort-on-container-exit --exit-code-from test-runner
