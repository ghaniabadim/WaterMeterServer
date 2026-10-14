#!/bin/sh
set -eu

project=aria-sanjesh-mdm-load
repo_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$repo_root"

# Load runs are disposable; clear only this isolated project's database and spool volumes.
docker compose -p "$project" -f docker-compose.test.yml -f docker-compose.load.yml \
    down --volumes --remove-orphans
docker compose -p "$project" -f docker-compose.test.yml -f docker-compose.load.yml \
    up --build --abort-on-container-exit --exit-code-from test-runner
