# Verify protection before changing populated storage

Use a separate record for each environment. Record the school operations lead, deployment operator, incident contact, UTC timestamp, database alias and deployed web, API and worker revisions. Keep the record in restricted operations storage. Exclude connection strings, keys, documents, identifiers and query results containing school data.

## Check deployment history

Run from the backend repository with a preconfigured read-only PostgreSQL service. Confirm the service points to the approved environment before connecting.

```sh
psql -X -v ON_ERROR_STOP=1 -d "service=approved_readonly" -f scripts/deployment/protection-history.sql
```

Replace the service name with the approved alias. The script reads only public."__EFMigrationsHistory". A missing table, access error, non-default schema or timeout leaves status unknown. Investigate missing entries with the migration owner. Never insert history rows to satisfy a check. A recorded entry does not establish that historical data is encrypted or that key versions are recoverable.

## Source inventory for the migration review

These are the stores covered by the migration code. Assign an individual to each owner role. Confirm actual grants, downstream copies, retention and deletion rules separately.

| Owner | Purpose and stores | Acceptance evidence |
|---|---|---|
| Student administration | Identity and family matching in AppStudentIdentityCompliances, StudentFamilyDetails, AppStudentAdditionalDetails | Tenant-specific matching, masked edits and guardian fields |
| Student finance | Account details in StudentBankDetails | Account text retains leading zeros |
| Admissions | AppAdmissionApplicants, AppAdmissionFormFieldValues, AppAdmissionFormSubmissions, AppAdmissionFormChangeHistories, AppAdmissionParentRegistrations | Authorized answer, historical submission and parent proposal reads |
| Records coordinator | AppStudentRecordChanges, AppStudentRecordCustomProfiles | Pending changes open through the approval workflow, history preserved |
| Security operations | AbpAuditLogActions and AbpEntityPropertyChanges | Sensitive values redacted while event metadata survives |
| HR | AppEmployees, AppEmployeePayrollDetails, HR_PayslipDocuments | Identifier lookups, bank details, PDF checksum and facts |
| Payroll | AppEmployeePayrollDetails, HR_EmployeeStatutoryProfileVersions, AppEmployeeStatutoryEnrollments | EPF, UAN, ESIC and null values preserved |
| Payroll reporting | HR_PayrollRunItems, HR_SalarySlips, HR_PayrollPreviewEmployees, HR_PayslipCorrections, HR_ReportRuns, HR_ReportRunPages | Authorized snapshots, corrections and saved pages round-trip |

## Run a synthetic recovery drill

From the backend root, use an existing empty scratch location managed by the workspace cleanup skill. Supply the PostgreSQL binary directory for a single installation containing initdb, pg_ctl, createdb, pg_dump, pg_restore and psql. Run as an ordinary user.

```powershell
python scripts/testing/protection-recovery.py --scratch $scratch --pg-bin 'C:/Program Files/PostgreSQL/18/bin'
```

The runner builds the test project and starts a disposable loopback cluster. Each reduced fixture records unrelated migrations as already applied, exercises its own conversion and restores a logical backup into a newly created database. Existing assertions read the restored data with the same process-local test keys. The runner checks every restored history and rejects skipped tests. The fixture histories cannot prove a full chronological upgrade.

## Production recovery decision

Require an isolated approved restore environment with outbound jobs disabled. Record backup, restore point, key version references, recovery start and finish, recoverable cutoff, target and measured data loss. Have the application owner verify representative authorized reads, school boundaries, document access and reconciliation. Test recovery of historical keys independently. Record cleanup and reviewer sign-off. Hold affected upgrades if any evidence is missing or the agreed targets are missed.

The synthetic drill cannot establish vault recovery, production backup integrity, real-world recovery time, historical approval status or storage confidentiality. Review object storage, exports, logs, device caches, external processors, GPS data and backups separately.

## Upload release prerequisite

Before promoting the API, provision a maintained ClamAV daemon on each replica's loopback interface. The [clamd streaming protocol](https://docs.clamav.net/manual/Usage/ClamdProtocol.html) has no TCP authentication or encryption. Restrict the listener to trusted local processes. The API uses 127.0.0.1 and port 3310 by default. Set UploadScanning__Port for a different port. Development can opt in with UploadScanning__EnableInDevelopment=true. Production and other environments require scanning. Staging temporarily sets `UploadScanning:PauseInStaging` to true because the Windows App Service has no working loopback scanner. This restores uploads without malware scanning in Staging only. Use synthetic documents there. Do not promote this exception to production. After provisioning and checking the listener, set `UploadScanning__PauseInStaging=false` and restart the API before the staging verification below.

1. Ensure signature updates are running. Check freshness, scan limits, stream limits, handling of encrypted archives and alerts for exceeded limits against the largest approved file. Restrict the ASP.NET temporary upload directory to the service identity and use encrypted storage.
2. Run `python scripts/deployment/check-upload-scanner.py` from the same network namespace as the API, with the same port setting. Hold the release if any replica fails. A clean probe alone cannot confirm detection or signature freshness.
3. On staging, validate a normal upload, a vendor-approved test detection and a simulated scanner outage. Expect a successful authorized download, HTTP 422 and HTTP 503 respectively. Confirm rejected batches leave no document. Check alerts by trace ID without collecting file data.
4. Measure representative uploads before promotion. Each API process permits four concurrent scans and a 20-second deadline per multipart request including queue time. This deadline is a failure limit, not a latency target.

The MVC filter inspects multipart form files before the action executes. It does not inspect inline JSON, uploads to external storage, background imports or previously saved files. Inventory those paths separately. No-store headers do not erase previously cached responses or downloaded copies.

## Verify report preservation

Check [school holds and expired report cleanup](report-preservation.md) before any departure, recovery or worker rollout.

## Verify monitoring

Follow the [security monitor runbook](security-signals.md) to verify audit activity, export thresholds, backup results and on-call acknowledgement before release.
