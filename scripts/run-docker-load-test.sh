#!/bin/sh
set -eu

project="aria-sanjesh-mdm-load-$(date -u +%Y%m%d%H%M%S)-$$"
repo_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$repo_root"
export TEST_VOLUME_PREFIX="$project"
resource_stats_file=$(mktemp "${TMPDIR:-/tmp}/mdm-load-resource-stats.XXXXXX")
compose_pid=
sampler_pid=

compose() {
    docker compose -p "$project" -f docker-compose.test.yml -f docker-compose.load.yml "$@"
}

cleanup() {
    status=$?
    trap - EXIT HUP INT TERM
    if [ -n "$sampler_pid" ]; then
        kill "$sampler_pid" 2>/dev/null || true
        wait "$sampler_pid" 2>/dev/null || true
    fi
    if ! compose down --volumes --remove-orphans; then
        printf '%s\n' "WARNING: cleanup failed for isolated Compose project $project" >&2
        [ "$status" -ne 0 ] || status=1
    fi
    rm -f "$resource_stats_file"
    exit "$status"
}
trap cleanup EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM

# Load runs are disposable; clear only this isolated project's database and spool volumes.
compose down --volumes --remove-orphans
compose up --build --abort-on-container-exit --exit-code-from test-runner &
compose_pid=$!

(
    container_ids=
    while kill -0 "$compose_pid" 2>/dev/null; do
        candidate_ids=$(compose ps -q postgres-test worker-test test-runner 2>/dev/null || true)
        if [ -n "$candidate_ids" ]; then
            set -- $candidate_ids
            if [ "$#" -eq 3 ]; then
                container_ids=$candidate_ids
                break
            fi
        fi
        sleep 1
    done
    if [ -n "$container_ids" ]; then
        # IDs come from Docker; splitting into separate positional arguments is intentional.
        # shellcheck disable=SC2086
        exec docker stats --format '{{.Name}},{{.CPUPerc}},{{.MemUsage}}' $container_ids \
            >>"$resource_stats_file" 2>/dev/null
    fi
) &
sampler_pid=$!

if wait "$compose_pid"; then
    compose_status=0
else
    compose_status=$?
fi
compose_pid=
kill "$sampler_pid" 2>/dev/null || true
wait "$sampler_pid" 2>/dev/null || true
sampler_pid=

if [ -s "$resource_stats_file" ]; then
    awk -F, '
        function to_mib(value, number, unit) {
            number = value
            sub(/[[:alpha:]]+$/, "", number)
            unit = value
            sub(/^[0-9.]+/, "", unit)
            if (unit == "GiB") return number * 1024
            if (unit == "MiB") return number
            if (unit == "KiB") return number / 1024
            if (unit == "TiB") return number * 1024 * 1024
            if (unit == "GB") return number * 1000000000 / 1048576
            if (unit == "MB") return number * 1000000 / 1048576
            if (unit == "kB") return number * 1000 / 1048576
            if (unit == "B") return number / 1048576
            return 0
        }
        {
            service = ""
            if ($1 ~ /postgres-test/) service = "postgres"
            else if ($1 ~ /worker-test/) service = "worker"
            else if ($1 ~ /test-runner/) service = "runner"
            if (service == "") next

            cpu = $2
            gsub(/%/, "", cpu)
            split($3, memory, " / ")
            mib = to_mib(memory[1])
            if (!(service in samples) || cpu > peak_cpu[service]) peak_cpu[service] = cpu
            if (!(service in samples) || mib > peak_memory[service]) peak_memory[service] = mib
            samples[service]++
        }
        END {
            for (i = 1; i <= 3; i++) {
                service = (i == 1 ? "runner" : (i == 2 ? "worker" : "postgres"))
                if (service in samples)
                    printf "DOCKER_RESOURCE_PEAK service=%s cpu_percent=%.2f memory_mib=%.1f samples=%d\n", \
                        service, peak_cpu[service], peak_memory[service], samples[service]
            }
        }
    ' "$resource_stats_file"
else
    printf '%s\n' 'DOCKER_RESOURCE_PEAK unavailable: docker stats returned no samples.'
fi

exit "$compose_status"
