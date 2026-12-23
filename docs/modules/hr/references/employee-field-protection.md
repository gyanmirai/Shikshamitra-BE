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

Use a fresh database and supply these process environment variables from the approved secret store before creating or reading employees.
Configure every API replica, background worker and any process that seeds employees with the same key set for that database.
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
There is no plaintext fallback or conversion of historical data.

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
This control does not cover user-uploaded documents, free text, external downloads, other modules or data already stored.

## Verify

Run the focused suites with the repository SDK.
The test host uses disposable process-local keys for its isolated databases.

```powershell
dotnet test test/ShikshaMitra.EntityFrameworkCore.Tests -c Release --filter FullyQualifiedName~EmployeeFieldProtection_Tests
dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter "FullyQualifiedName~EmployeeSensitiveStorageApi_Tests|FullyQualifiedName~EmployeePersonalInfoApi_Tests|FullyQualifiedName~EmployeePayrollApi_Tests|FullyQualifiedName~PublicEmployeeApplicationLogProtection_Tests"
```

See [HR testing](../testing.md) for PostgreSQL payroll and reporting fixtures.
