# Security monitoring and escalation

Run one cycle per school and a separate cycle for the host from a restricted operations runner. The monitor prints only signal names. Route them through the runner's existing alert channel. Use a restricted job alias for routing. Keep the school ID, connection details, backup metadata and actor lookup inside the operations boundary.

## Configure the runner

Use Python 3.10 or later and a PostgreSQL 17 or 18 client. Configure a dedicated read-only PostgreSQL service with certificate verification, a private credential file or managed authentication and a bounded connection timeout. Set `PGSERVICE` to its alias. Do not put credentials in the command, repository or job output.

A central monitoring principal needs database connection, schema usage and SELECT on just these columns. Do not use an application, migration or administrator account.

| Table in public | Columns |
|---|---|
| AbpAuditLogs | Id, TenantId, UserId, ExecutionTime, HttpStatusCode |
| AbpAuditLogActions | TenantId, AuditLogId, ServiceName, MethodName |
| HR_AuditEvents | TenantId, ActorUserId, Action, OccurredAt |

These columns include internal identifiers. Limit this identity to the trusted operations runner. The scope filter is a query parameter, not a database authorization boundary. Never give the central identity to school operators. Use database-enforced isolation for delegated access. Verify the identity cannot read payloads, parameters or file contents, modify records or bypass row security.

Set the following variables through the environment-specific scheduler. The examples illustrate a synthetic drill. The operations owner must choose thresholds and coverage for each environment.

| Setting | Example | Meaning |
|---|---|---|
| MONITOR_SCOPE | host | A school UUID or the literal host. Host includes only records without a tenant. |
| MONITOR_WINDOW_MINUTES | 10 | Rolling observation window using the database clock. Schedule more often than the window and allow for delayed commits. |
| MONITOR_EXPORT_LIMIT | 3 | Alert when one actor reaches this many recorded releases within one scope and window. |
| MONITOR_BACKUP_FILE | /run/monitor/last-backup.json | Private, read-only local file maintained by the backup job adapter for this database. |
| MONITOR_BACKUP_MAX_MINUTES | 90 | Maximum age of the last completed attempt, using the runner clock. |

The backup adapter should atomically replace the file after **every** completed attempt, including failures. Read the actual backup provider result. Never refresh the timestamp on polling or create a success record merely because a job started. Restrict writes to the adapter. Use UTC and exactly two fields, for example `{"status":"failed","completed_utc":"2026-01-01T00:00:00Z"}`. Allowed statuses are `success` and `failed`. A successful backup still requires a separate restore rehearsal.

Run `python3 scripts/deployment/check-security-signals.py`. The database transaction is read-only. Each query has an eight-second statement timeout. Set an independent scheduler timeout and missing-run alarm. Deduplicate overlapping alerts by runner alias and signal while preserving first observation and acknowledgement times.

## Respond to a cycle

Exit 0 means no configured condition fired. Exit 1 means one or more alerts. Exit 2 means at least one source could not be evaluated. Process every returned signal on either nonzero exit. Treat any other exit, malformed output or missed cycle as a monitoring outage.

| Signal | Initial response |
|---|---|
| privilege_activity | Check permission, role, user or scope write attempts against the approved change record. Verify outcome in restricted audit storage. Attempts may include failed writes and ordinary profile edits. |
| export_burst | Check the affected actor's release history and authorized purpose in restricted storage. Follow the [report drill](report-incident-drill.md) for suspected misdelivery. |
| unattributed_export | Investigate the release path and missing attribution. Preserve evidence. |
| audit_silent | Verify expected activity and logging delivery. A quiet school can trigger this. Use an approved synthetic audited operation in staging to distinguish inactivity from loss. |
| backup_failed or backup_stale | Verify provider history and the last usable recovery point. Escalate to the backup owner and hold destructive migrations. |
| audit_check_unavailable or backup_check_unavailable | Check configuration, permissions, connectivity, clock synchronization and the backup adapter. Keep the incident open until a fresh cycle succeeds. |

The monitor counts explicit Student, Transport and HR releases, leave settlement exports and selected successful document controller actions. It excludes generation and denied document requests. It cannot observe unlogged activity, direct database changes, an individual missing event among other traffic, offline copies or storage access outside these paths. A file release does not prove receipt. Confirm actual controller names, audit retention and coverage after upgrades. Audit silence checks the primary ABP log only. Monitor the restricted log destination and backup system independently.

## Evidence before enabling alerts

Run the isolated drill with `python3 scripts/testing/protection-recovery.py --pg-bin "$(pg_config --bindir)" --scratch "$RUNNER_TEMP" --signals-only` using a disposable runner directory. It creates a private loopback database, synthetic rows and a column-limited role. No school database or notification channel is used.

The same drill verifies aggregate MFA coverage for host and school accounts, deleted and suspended accounts, role membership across school boundaries, and denial of direct email reads and account writes by the observer role.

In staging, verify the runner against real migrated tables and synthetic users. Exercise a role edit, controlled download burst, quiet window and simulated backup failure. Confirm the intended on-call owner receives and acknowledges each alert. Record the runner alias, UTC start, detection, acknowledgement, containment, recovery, evidence reference and any follow-up owner and deadline. Test the missing-run alarm separately. Keep live delivery and recovery marked unverified until that evidence exists.
