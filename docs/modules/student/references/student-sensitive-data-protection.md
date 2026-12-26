---
module: student
domain: sensitive-data
content_type: Reference
status: canonical
updated_on: 2026-12-24
owner: backend-team
audience: humans-and-agents
---

# Student identifier and bank data protection

Student Aadhaar matching uses tenant-scoped HMAC-SHA256 with a separate lookup key. Student Aadhaar ciphertext, legacy Student Aadhaar and PAN, father/mother/guardian Aadhaar and student bank account numbers use versioned AES-GCM encryption with a random nonce and authenticated school and field scope. Admission applicant extras, field answers and submitted evidence, parent proposals, form history, custom profile values and record-change snapshots also use protected storage. Profile responses mask identifier fields; a matching masked echo during an unrelated edit preserves the original value.

Student ABP audit action parameters and sensitive entity-property values are redacted while action metadata is retained. The migration redacts corresponding historical values.

## Configure keys

Supply process environment variables from the approved external secret store to every API replica, worker, database migrator and student seeder.

| Variable | Value |
|---|---|
| `SHIKSHAMITRA_STUDENT_ACTIVE_KEY` | Decimal encryption key ID from 1 through 255 |
| `SHIKSHAMITRA_STUDENT_KEY_1` | Base64-encoded 32 random bytes for ID 1 |
| `SHIKSHAMITRA_STUDENT_LOOKUP_KEY` | Independent Base64-encoded 32 random bytes |

Use the corresponding numeric suffix for other key IDs. Keep the lookup key stable for the database; rotating it requires a coordinated lookup rebuild. Retain previous encryption keys to read old ciphertext. Missing or invalid keys fail closed. Restore matching keys with backups. Keep keys outside source, database rows and logs.

## Convert existing records

The `20261224180000_ProtectStudentSensitiveData` migration widens protected columns, removes the unused bank account lookup index, encrypts existing values, converts legacy Aadhaar ciphertext with its original ABP string-encryption configuration, and rebuilds the keyed lookups. Conversion failures roll back the migration transaction.

For populated storage, verify backups, provision protection keys and the original legacy encryption configuration, stop old API and worker processes and confirm `ShikshaMitra:Deployment:StudentProtectionMaintenanceConfirmed` during the dedicated migrator run. Verify converted identifiers, masked edits, form evidence and pending Records changes before reopening the application. A committed upgrade requires coordinated backup and matching key restoration for rollback. Retained backups and external exports may contain historical clear values and require restricted storage.

### Staging deployment

The manual Backend main checks and staging deployment workflow on `main` accepts the `student_protection_maintenance` and `student_protection_backup_reference` inputs for the populated-storage cutover.

1. Rehearse the migration against an isolated restored staging backup and verify that all data can be read with the intended keys and original ABP encryption configuration.
2. Provision the same persistent `SHIKSHAMITRA_STUDENT_KEY_1` and `SHIKSHAMITRA_STUDENT_LOOKUP_KEY` values in GitHub Actions secrets and the Azure App Service and worker environment. The staging workflow uses active key ID 1 for this initial rollout. Securely retain the keys and verify a recoverable staging backup.
3. Stop independent workers and other database writers. Select `student_protection_maintenance` and supply the verified backup reference when dispatching the workflow. It validates the secrets, pauses the staging API, runs DbMigrator with seeding disabled and maintenance confirmed, deploys the matching API and resumes staging on success.
4. Verify API startup, student record counts, protected identifier access and the affected workflows. Leave the maintenance option unchecked for subsequent routine deployments.

If a maintenance run fails after pausing staging, determine which migrations committed before resuming service. Keep existing keys and the backup available and retry with the coordinated maintenance option or restore the verified backup with the matching application and keys.

## Verify

Run Student field-protection, student authorization and PostgreSQL migration tests using synthetic fixtures. The PostgreSQL migration test accepts a fresh disposable loopback database named `student_protection_tests_*` via `STUDENT_PROTECTION_TEST_POSTGRES`. Test hosts generate disposable process-local Student keys.

Local verification on PostgreSQL 18.6 passed all four focused tests. The disposable legacy-schema fixture covers maintenance denial, complete rollback for an unrecoverable legacy lookup, successful retry, student and all three parent/guardian Aadhaar fields, PAN, bank account numbers including leading zeros, tenant-bound keyed lookups, preserved nulls, historical audit redaction, and an idempotent migration rerun. The existing school database and production deployment require their own coordinated migration rehearsal and acceptance checks.
