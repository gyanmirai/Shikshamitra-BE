# Preserving expired reports

The Student, Institute and HR retention services run in the school context. A school hold pauses scheduled removal of report files, private manifests, stored HR pages and HR results. It never extends download access. Existing expiry checks still apply. Institute queue recovery continues independently of expired file removal.

The control covers these cleanup services only. It does not prevent other writers, storage lifecycle rules, administrator deletion, backup expiry or actions on previously downloaded copies. A school departure, correction or deletion request must be checked against the restricted case register before any destructive action. Do not terminate the tenant or remove keys while preservation is required.

## Operator procedure

1. Have the privacy owner verify the school, authority, scope and case reference. Record the request and review date in restricted case storage. Do not put names, reasons or case details into application configuration.
2. Pause and drain all retention workers before changing settings. A change cannot interrupt an in-flight blob operation. Preserve the relevant data and audit history in approved restricted storage. Coordinate any independent storage expiry rules with the storage owner.
3. Apply identical server settings to every worker instance and deployment slot. Maintain the complete list of held schools. Do not replace other active holds. Use canonical, comma-separated UUIDs or the exact lowercase value `none`. Do not use an array, blank value or wildcard.
4. Verify the settings on all replicas and confirm the hold on an expired synthetic report before restarting scheduled cleanup. Ensure the file and its manifest or pages remain, the download fails, and a non-held school's expired files follow that school's policy.
5. On release, confirm every overlapping hold has been discharged and obtain documented authorization. Drain the workers, remove only the released school from the hold list and repeat configuration verification. Check cleanup results and exceptions over subsequent cycles. Retain redacted evidence of the decision and results.

| Environment setting | Effect |
|---|---|
| `ReportRetention__HeldSchools` | Listed schools skip report cleanup. A hold takes precedence over transport cleanup. |
| `ReportRetention__TransportCleanupSchools` | Listed schools opt into expired transport PDF and Excel cleanup. Requires an explicit hold list, including `none` when there are no holds. |

When both settings are absent, legacy Student, Admission, HR and Institute cleanup continues and transport files remain excluded. Removing both settings would also remove any configured holds. Protect the configuration separately from code and verify it during deployments and recovery. A malformed UUID, empty entry or missing hold list with transport configured stops deletion for that cycle. Investigate worker failures before resuming.

## Transport rollout

Before opting in, review the school's existing backlog, storage policy, active holds and recovery evidence. Include old files in the review. The shared worker selects at most 100 expired completed jobs per school per cycle across supported report types. It verifies the transport file path against the school, requester, job, generation and extension. It removes the private scope manifest and file, then clears the reference while keeping job history. An unexpected path requires investigation. Never fix it by broadening a deletion prefix.

Run a synthetic PDF and Excel test. Verify that a current file is unaffected, expired downloads remain denied during the hold, an unlisted school retains its transport files, and a second cleanup is harmless. Check the database and private object store separately. Backup copies, offline exports and orphaned objects require separate review.
