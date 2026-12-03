#!/bin/sh
# Backup -> restore -> verify exercise (runs INSIDE the postgres container; read-only on the source).
# Proves: a logical backup of the authoritative store restores to an isolated database with identical row counts and
# identical financial totals. The same verification query is used after an RDS PITR/snapshot restore (runbook).
set -e
SRC=${SRC:-journeyos}; DST=${DST:-journeyos_restore_drill}; U=${PGUSER:-journeyos}
t0=$(date +%s)
pg_dump -U "$U" -d "$SRC" -Fc -Z 6 -f /tmp/drill.dump
t1=$(date +%s)
psql -U "$U" -d postgres -qc "DROP DATABASE IF EXISTS $DST" -c "CREATE DATABASE $DST"
pg_restore -U "$U" -d "$DST" --no-owner --exit-on-error /tmp/drill.dump
t2=$(date +%s)
Q="select string_agg(t||'='||n, ' ' order by t) from (
  select 'tables' t, count(*)::text n from information_schema.tables where table_schema='public'
  union all select 'migrations', count(*)::text from \"__EFMigrationsHistory\"
  union all select 'last_migration', max(\"MigrationId\") from \"__EFMigrationsHistory\"
  union all select 'tenants', count(*)::text from tenants
  union all select 'bookings', count(*)::text from bookings
  union all select 'booking_passengers', count(*)::text from booking_passengers
  union all select 'seat_allocations', count(*)::text from seat_allocations
  union all select 'sum_total_fare', coalesce(sum(total_fare),0)::text from bookings
  union all select 'outbox', count(*)::text from outbox_messages
) x"
a=$(psql -U "$U" -d "$SRC" -Atc "$Q"); b=$(psql -U "$U" -d "$DST" -Atc "$Q")
echo "dump_bytes=$(stat -c %s /tmp/drill.dump) dump_s=$((t1-t0)) restore_s=$((t2-t1))"
echo "source : $a"
echo "restore: $b"
psql -U "$U" -d postgres -qc "DROP DATABASE $DST"; rm -f /tmp/drill.dump
[ "$a" = "$b" ] && echo "RESTORE_VERIFIED" || { echo "RESTORE_MISMATCH"; exit 1; }
