# Attendance row security pilot

**Decision — defer deployment.** Keep explicit server-side school filters, action permissions, record scope and guardian relationship checks. The pilot evaluates one extra database check. It cannot establish the identity of the school or enforce division, student or guardian permissions. A login that can issue arbitrary SQL can set its own custom setting.

## Run on synthetic data

From the backend repository, use a writable temporary directory and a local PostgreSQL installation with server and client tools. Run as a normal user. The runner starts a fresh loopback cluster with temporary credentials and shuts it down after the test. It accepts no application connection string.

```sh
python3 scripts/testing/protection-recovery.py --pg-bin "$(pg_config --bindir)" --scratch "$TMPDIR" --rls-only
```

Set `TMPDIR` to an existing directory first. On Windows, pass the PostgreSQL bin directory and scratch directory as quoted paths. The read-only security workflow uses `--ci-release` after building the EF test project. Leave out `--rls-only` to run the existing protected-data restore drills separately.

## Scope

The fixture applies the EF migrations to an empty database. It copies the attendance entry columns and indexes into a pilot table without the foreign keys, then seeds 30,000 entries per school. A disposable owner manages schema changes. Two separate database logins represent the application and a read-only worker. None receives superuser or row security bypass privileges.

The policy uses a transaction-local school ID and requires it for reads and writes. Missing or cleared context yields no rows. The application pool has a single physical connection so switching schools exercises reuse. The test verifies server process identity, commit, rollback, a rejected change of school, an out-of-scope delete, allowed updates, concurrent worker reads, denied worker writes and a schema change with forced owner filtering.

The baseline and policy runs both filter by school and date. Each includes opening a pooled connection, a transaction, a count and commit. The policy run adds the school context round trip. Ten warmups precede 100 alternating measurements per run. Results measure one database operation at concurrency one. Machine load, caching and run order affect the comparison.

## Local results on 31 December 2026

PostgreSQL 18 on Windows passed the isolation fixture with no skipped cases. Both runs returned 1,000 entries per query. Times below are in milliseconds.

| Configuration | p50 | p95 | p99 | Errors |
|---|---:|---:|---:|---:|
| Explicit school and date filters | 1.02 | 1.33 | 1.63 | 0 |
| Same filters plus row security and transaction-local context | 1.40 | 2.04 | 2.09 | 0 |

The observed p95 difference was 0.71 ms. The pilot did not exercise ABP request or job lifecycles, production connection settings or HTTP latency.

## Staging decision

1. Use synthetic schools and separate migration, application and worker identities. Confirm actual grants and table ownership. Route each school operation through an explicit transaction on the connection that runs the query. Derive the ID from authenticated server context. Test reads that normally run without transactions.
2. Run real attendance lists, changes, dashboard totals and reports. Alternate schools under parallel traffic. Check cancellation, retries, failed writes, pooled reuse, suspended accounts and worker school changes. Compare record IDs and totals against approved fixtures. Keep host queries without school context empty.
3. Rehearse schema migration, backfill, backup and restore. Forced owner filtering can hide rows from maintenance operations. Compare independent per-school totals before and after. Keep maintenance credentials out of the app.
4. Compare complete HTTP p50, p95, p99, error rates and timeouts at representative load with the current application baseline. Hold adoption for any disclosure, missing legitimate result, missed worker operation, incomplete restore or interactive p95 at or above 1,000 ms. Revert the staging experiment to the prior isolated snapshot if needed.

See the PostgreSQL documentation for [row security](https://www.postgresql.org/docs/current/ddl-rowsecurity.html) and [transaction-local settings](https://www.postgresql.org/docs/current/sql-set.html), and the Npgsql [pool reset behavior](https://www.npgsql.org/doc/performance.html).
