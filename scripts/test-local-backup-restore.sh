#!/bin/sh
set -eu

test_id="$(date +%s)-$$"
prefix="mdm-local-backup-test-$test_id"
network="$prefix-net"
source_postgres="$prefix-source-postgres"
restore_postgres="$prefix-restore-postgres"
source_db_volume="$prefix-source-db"
source_spool_volume="$prefix-source-spool"
source_firmware_volume="$prefix-source-firmware"
restore_db_volume="$prefix-restore-db"
restore_spool_volume="$prefix-restore-spool"
restore_firmware_volume="$prefix-restore-firmware"
backup_dir=$(mktemp -d "${TMPDIR:-/tmp}/mdm-local-backup-restore.XXXXXX")

cleanup() {
    docker rm -f "$restore_postgres" "$source_postgres" >/dev/null 2>&1 || true
    docker volume rm -f \
        "$source_db_volume" "$source_spool_volume" "$source_firmware_volume" \
        "$restore_db_volume" "$restore_spool_volume" "$restore_firmware_volume" \
        >/dev/null 2>&1 || true
    docker network rm "$network" >/dev/null 2>&1 || true
    rm -rf "$backup_dir"
}
trap cleanup EXIT HUP INT TERM

wait_for_postgres() {
    container=$1
    attempt=0
    # pg_isready can return success while the server is starting even if the
    # requested database has not been created yet. Verify the actual DB instead.
    until docker exec "$container" psql -v ON_ERROR_STOP=1 -At \
        -U mdm_backup_test -d mdm_backup_test -c 'SELECT 1' >/dev/null 2>&1; do
        attempt=$((attempt + 1))
        if [ "$attempt" -ge 30 ]; then
            docker logs "$container"
            return 1
        fi
        sleep 1
    done
}

docker network create "$network" >/dev/null
docker volume create "$source_db_volume" >/dev/null
docker volume create "$source_spool_volume" >/dev/null
docker volume create "$source_firmware_volume" >/dev/null
docker run -d --name "$source_postgres" --network "$network" \
    -e POSTGRES_DB=mdm_backup_test \
    -e POSTGRES_USER=mdm_backup_test \
    -e POSTGRES_PASSWORD=local_backup_test_only \
    -v "$source_db_volume:/var/lib/postgresql/data" \
    postgres:17-alpine >/dev/null
wait_for_postgres "$source_postgres"

docker exec "$source_postgres" psql -v ON_ERROR_STOP=1 -U mdm_backup_test -d mdm_backup_test \
    -c "CREATE TABLE backup_restore_marker (value text PRIMARY KEY); INSERT INTO backup_restore_marker VALUES ('database-marker');" \
    >/dev/null
docker run --rm --network none --entrypoint /bin/sh \
    -v "$source_spool_volume:/spool" -v "$source_firmware_volume:/firmware" \
    postgres:17-alpine -ec 'mkdir -p /spool/reports /firmware/releases && printf "spool-marker\n" > /spool/reports/backup-marker && printf "firmware-marker\n" > /firmware/releases/backup-marker'

# Stop the database container after the logical dump; no application process is running in this fixture.
docker exec "$source_postgres" pg_dump -U mdm_backup_test -d mdm_backup_test >"$backup_dir/database.sql"
test -s "$backup_dir/database.sql"
docker stop "$source_postgres" >/dev/null

docker run --rm --network none --entrypoint /bin/sh \
    -v "$source_spool_volume:/source:ro" -v "$backup_dir:/backup" \
    postgres:17-alpine -ec 'tar -czf /backup/spool.tar.gz -C /source .'
docker run --rm --network none --entrypoint /bin/sh \
    -v "$source_firmware_volume:/source:ro" -v "$backup_dir:/backup" \
    postgres:17-alpine -ec 'tar -czf /backup/firmware.tar.gz -C /source .'
test -s "$backup_dir/spool.tar.gz"
test -s "$backup_dir/firmware.tar.gz"

docker volume create "$restore_db_volume" >/dev/null
docker volume create "$restore_spool_volume" >/dev/null
docker volume create "$restore_firmware_volume" >/dev/null
docker run --rm --network none --entrypoint /bin/sh \
    -v "$restore_spool_volume:/restore" -v "$backup_dir:/backup:ro" \
    postgres:17-alpine -ec 'tar -xzf /backup/spool.tar.gz -C /restore'
docker run --rm --network none --entrypoint /bin/sh \
    -v "$restore_firmware_volume:/restore" -v "$backup_dir:/backup:ro" \
    postgres:17-alpine -ec 'tar -xzf /backup/firmware.tar.gz -C /restore'

docker run -d --name "$restore_postgres" --network "$network" \
    -e POSTGRES_DB=mdm_backup_test \
    -e POSTGRES_USER=mdm_backup_test \
    -e POSTGRES_PASSWORD=local_backup_test_only \
    -v "$restore_db_volume:/var/lib/postgresql/data" \
    postgres:17-alpine >/dev/null
wait_for_postgres "$restore_postgres"
docker exec -i "$restore_postgres" psql -v ON_ERROR_STOP=1 -U mdm_backup_test -d mdm_backup_test \
    <"$backup_dir/database.sql" >/dev/null

database_marker=$(docker exec "$restore_postgres" psql -At -U mdm_backup_test -d mdm_backup_test \
    -c 'SELECT value FROM backup_restore_marker')
spool_marker=$(docker run --rm --network none --entrypoint /bin/sh \
    -v "$restore_spool_volume:/restore:ro" postgres:17-alpine \
    -ec 'cat /restore/reports/backup-marker')
firmware_marker=$(docker run --rm --network none --entrypoint /bin/sh \
    -v "$restore_firmware_volume:/restore:ro" postgres:17-alpine \
    -ec 'cat /restore/releases/backup-marker')

test "$database_marker" = 'database-marker'
test "$spool_marker" = 'spool-marker'
test "$firmware_marker" = 'firmware-marker'
printf '%s\n' 'LOCAL_BACKUP_RESTORE_RESULT database=restored spool=restored firmware=restored'
