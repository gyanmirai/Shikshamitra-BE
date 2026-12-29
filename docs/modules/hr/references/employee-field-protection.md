---
module: hr
domain: employees
content_type: Reference
status: canonical
updated_on: 2026-12-23
owner: backend-team
audience: humans-and-agents
---

# Protect employee identifiers and bank details

## Configure the application and workers

Supply these process environment variables from the approved secret store before converting, creating or reading protected employee data.
Configure every API replica, background worker, database migrator and any process that seeds employees with the same key set for that database.
Never put key material in source, local logs, migration scripts, connection strings or the database.

| Variable | Value |
|---|---|
| `SHIKSHAMITRA_HR_ACTIVE_KEY` | Decimal encryption key ID from 1 through 255 |
| `SHIKSHAMITRA_HR_KEY_1` | Base64 encoding of 32 cryptographically random bytes for ID 1 |
| `SHIKSHAMITRA_HR_LOOKUP_KEY` | Independent Base64 encoding of 32 cryptographically random bytes shared by all writers and readers |

Use the corresponding numeric suffix for each other ID.
Keep the lookup key stable for the life of the database.
Changing it requires a coordinated rebuild and verification of both unique indexes before accepting writes.
Restore the original keys with backups.
A missing or invalid key stops access to protected fields, including full employee reads.
Schema creation and host-only setup do not require the keys.
Runtime reads and writes use protected storage exclusively.

## Upgrade populated HR storage

The `ProtectEmployeeDataAndScopePayrollMonths` migration uses the normal database migrator to convert existing protected fields and backfill identifier lookups within its PostgreSQL transaction. It validates original payslip PDF checksums and verifies the encrypted values before completing. A conversion or schema failure rolls back the migration transaction.

Before an upgrade of populated storage, arrange a coordinated maintenance window, verify the database backup and stop every old API and worker process that can use the database. Verify that the migrator and the application have the same approved HR protection keys, then confirm `ShikshaMitra:Deployment:HrProtectionMaintenanceConfirmed` for the dedicated maintenance migrator invocation. Keep the old processes stopped until the matching application deployment is ready. The normal online deployment pipeline uses the default unconfirmed setting and stops before changing populated HR storage.

Rehearse the upgrade on representative populated test storage and verify staff identity matching, nullable bank fields and existing issued document checksums before reopening the school. Retain the backup and matching keys. A populated protected database cannot be downgraded through the schema migration; recovery after a committed upgrade requires the coordinated backup restoration procedure.

## Upgrade statutory identifiers and payroll evidence

`ProtectHrStatutoryIdentifiers` covers payroll EPF and UAN plus historical PF, UAN and ESI profile values.
`ProtectHrPayrollEvidence` covers ESI enrollment, payroll items and slips, including the complete statutory application payload.
It also converts saved preview rows, both sides of payslip corrections and saved reporting results and pages.
This includes earlier JSON with embedded PF or UAN even where the current writer omits those keys.
Each conversion uses the existing HR keys and authenticates the tenant and field.

For populated data follow the same offline procedure above.
Verify a recoverable backup and the key set, then stop every writer and reader before starting DbMigrator.
Set `ShikshaMitra:Deployment:HrStatutoryProtectionMaintenanceConfirmed` only for this invocation.
If the earlier employee protection migration is also pending, confirm that maintenance step separately.
The checkpoints validate the converted values and row counts in their migration transactions.
A failure stops the upgrade.
Keep traffic stopped, inspect migration history and resolve the cause before retrying.
Never mark a migration applied by hand or restore an old binary against converted storage.
After success remove the confirmation, deploy matching workers and API, and verify historical payroll, correction and report reads before reopening.
Previously downloaded exports and backups remain subject to their original retention and access controls.

## Rotate encryption keys

1. Add a new, unused key ID and secret to every process while keeping the old ID active.
2. Restart the processes, then verify all replicas can read a synthetic record encrypted using the new ID.
3. Switch the active ID on each replica and restart it.
4. Keep previous keys available until every dependent record and retained backup has been replaced or expired.
   Changing the active ID does not rewrite old records.

## Storage boundaries

[EmployeeFieldProtection](../../../../src/ShikshaMitra.EntityFrameworkCore/HR/Employees/EmployeeFieldProtection.cs) uses [AES-GCM](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.aesgcm.encrypt?view=net-10.0) with a random 12-byte nonce and 16-byte tag per value.
The authenticated scope includes the current ABP tenant, field, format version and key ID.
Enter the owning tenant scope before reading or writing a protected entity, including in a job.
A ciphertext cannot be opened under a different school or field.
Same-field ciphertext substitution within one school is outside this binding.
Payroll details and components use their employee relationship for tenant and soft-deletion filtering.
The host and other schools cannot read or select those rows for deletion through the employee payroll repositories.

| Store | Protected values |
|---|---|
| Employee | PAN, Aadhaar and all five embedded bank fields |
| Employee payroll details | Bank, branch, account holder, account number and IFSC |
| Issued payslip | Serialized presentation facts and original PDF bytes |

PAN and Aadhaar duplicate checks use separate tenant-scoped HMAC-SHA256 lookup values.
The filtered unique indexes exclude deleted employees and enforce uniqueness across concurrent database writers.
Use tracked EF writes so the save hook updates the lookups in the same transaction.
Avoid direct SQL updates, bulk writes that bypass EF and equality searches on ciphertext.
Sensitive staff action parameters are omitted from the ABP audit trail while action metadata is retained.
This control covers existing values converted by the coordinated upgrade and subsequent writes. User-uploaded documents, free text, external downloads and other modules remain outside this field-protection scope.

## Verify

Run the focused suites with the repository SDK.
The test host uses disposable process-local keys for its isolated databases.

```powershell
dotnet test test/ShikshaMitra.EntityFrameworkCore.Tests -c Release --filter FullyQualifiedName~EmployeeFieldProtection_Tests
dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter "FullyQualifiedName~EmployeeSensitiveStorageApi_Tests|FullyQualifiedName~EmployeePersonalInfoApi_Tests|FullyQualifiedName~EmployeePayrollApi_Tests|FullyQualifiedName~PublicEmployeeApplicationLogProtection_Tests"
```

The `EmployeeProtectionMigration_Tests` fixture uses a fresh disposable loopback PostgreSQL database supplied through `HR_PROTECTION_MIGRATION_TEST_POSTGRES`. It verifies the maintenance gate, transaction rollback and successful conversion with synthetic records.

See [HR testing](../testing.md) for PostgreSQL payroll and reporting fixtures.
