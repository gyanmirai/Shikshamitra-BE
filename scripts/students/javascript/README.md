# ShikshaMitra student CSV migration (JavaScript)

Node.js 22 or later and PostgreSQL are required. The importer is designed for the DDVS legacy report, including its organization and class naming scheme. Its default command profiles the CSV. A database preview executes the actual migration transaction and then rolls it back.

## 1. Install and review the CSV

Run PowerShell from `Shikshamitra-BE/scripts/students/javascript`.

Install the dependencies and open the environment file. If `.env` is missing, copy `.env.example` to `.env` first.

```powershell
npm ci
notepad .env
```

Set `MIGRATION_CSV_PATH` to your CSV file and keep `MIGRATION_MODE=profile`. Save the file and run the importer.

```powershell
npm start
```

The CSV filename says 2025–26. Its `Batch` column contains 2026–2027, which controls the target year. New academic years use June 1 through May 31. The actual start and end dates of a matching existing academic year are preserved.

Each run writes its own folder under `MIGRATION_REPORT_DIR`, which defaults to `migration-reports/`. The CSV itself stays at its supplied location.

| File             | Contents                                                                                                                  |
| ---------------- | ------------------------------------------------------------------------------------------------------------------------- |
| `preflight.json` | Source SHA-256, row counts, academic paths, population by column, column treatment, duplicate groups and row-level issues |
| `problems.csv`   | CSV record number, severity, issue code, field and database constraint when available                                     |
| `events.ndjson`  | Live, timestamped event for each created/reused academic entity, staged/skipped/failed student and batch progress         |
| `summary.json`   | Run outcome and aggregate counts                                                                                          |

CSV record numbering starts at 2, including the header as record 1. Multiline quoted cells are parsed as one record. Identifiers, names, addresses, contact numbers and financial details are excluded from the output logs. Use the source CSV record number to review the underlying data.

## 2. Rehearse against PostgreSQL

Obtain the correct target database, tenant UUID and active built-in tenant admin user UUID from the school administrator. Use a migration-authorized database account and a database with the current backend EF migrations installed, including `20261228190000_AddVerifiedStudentMigrationAccess`. The backend serving the school must also support verified migration access. A preview performs real writes inside a serializable transaction, obtains the existing tenant GR advisory lock and rolls everything back. Schedule it when the target is quiet.

All settings are stored in `.env`, which is ignored by Git. Fill in the target connection details and UUIDs.

| Setting                                                               | Purpose                                                                           |
| --------------------------------------------------------------------- | --------------------------------------------------------------------------------- |
| `MIGRATION_CSV_PATH`                                                  | Path to the original CSV                                                          |
| `PGHOST`, `PGPORT`, `PGDATABASE`, `PGUSER`, `PGPASSWORD`, `PGSSLMODE` | PostgreSQL connection settings                                                    |
| `STUDENT_IMPORT_DSN`                                                  | Optional PostgreSQL URI, with URL-encoded credentials                             |
| `MIGRATION_DATABASE`                                                  | Optional expected database name when it differs from or is absent in `PGDATABASE` |
| `MIGRATION_TENANT_ID`                                                 | Target tenant UUID                                                                |
| `MIGRATION_OPERATOR_ID`                                               | Active built-in tenant admin user UUID                                            |
| `MIGRATION_MODE`                                                      | `profile`, `preview`, or `apply`                                                  |
| `MIGRATION_ACCEPT_ISSUES`                                             | Acknowledgement of data warnings (`true` or `false`)                              |
| `MIGRATION_VERBOSE`                                                   | Individual student progress (`true` or `false`)                                   |
| `MIGRATION_BATCH_SIZE`                                                | Write batch size from 1 to 250                                                    |
| `MIGRATION_REPORT_DIR`                                                | Directory for per-run reports                                                     |

Use a trusted TLS configuration for hosted PostgreSQL. With a local disposable PostgreSQL server, `PGSSLMODE=disable` can be used when TLS is unavailable. Set `MIGRATION_MODE=preview` in `.env` and save it.

```powershell
npm start
```

The terminal shows a CSV overview, warning categories with example record numbers, created academic entities and a running progress bar. `MIGRATION_VERBOSE=true` displays every student's CSV record, academic placement and status. Set it to `false` to show batch progress and errors with fewer lines. The complete row-level JSON log updates live in `events.ndjson`, including generated student IDs, and `problems.csv` lists every affected record. A staged student becomes permanent only when an apply command commits successfully.

## 3. Apply the migration

Review the preview's report and take a target database backup. Set `MIGRATION_MODE=apply` and `MIGRATION_ACCEPT_ISSUES=true` in `.env`, then save and run the same command.

```powershell
npm start
```

`MIGRATION_ACCEPT_ISSUES=true` acknowledges the reported source warnings, including unsupported categories, duplicate/invalid identifiers, possible duplicate student profiles and absent roll numbers. Blocking source or database errors terminate the run. Failed database batches are split to identify individual bad records; all the writes from that run are rolled back if any student fails. The same command may safely be rerun after corrections. Return `MIGRATION_MODE` to `preview` after completing the import.

You can also override the mode for a single run while keeping your settings in `.env`.

```powershell
npm start -- --mode profile
npm start -- --mode preview
npm start -- --mode apply --accept-issues
```

## Data mapping

| Source                                                                                             | Target                                                                                                                                                                                   |
| -------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Batch`, `Organization`, `ClassName`, `DivisionName`                                               | Academic year → CBSE/GSEB board → English/Gujarati medium → stage → class → division. Existing entities are reused within the target tenant and hierarchy. Missing entities are created. |
| Organization + Code                                                                                | Stable UUID v5 migration identity, compatible with the earlier DDVS Python import. Identical codes in separate organizations remain separate.                                            |
| Student names, DOB, gender, admission category, caste, religion, language, nationality, birthplace | Student and additional details                                                                                                                                                           |
| Parent, student and emergency contacts, addresses, parent profiles                                 | Contact, family and communication details                                                                                                                                                |
| Valid Aadhaar/PEN/APAAR, RTE category                                                              | Existing legacy student identifier fields, plus unverified PEN/APAAR and RTE identity compliance                                                                                         |
| Bank details, medical details, previous school                                                     | Corresponding student-owned detail records where populated                                                                                                                               |
| Active/Left, roll, admission date                                                                  | Academic enrollment, active or inactive status, historical exit status record                                                                                                            |
| Student code and original source history                                                           | Legacy migration provenance in Student extra properties; the source CSV remains the evidence for invalid sensitive identifiers and source-only fields                                    |

The importer follows published GR rules and their sequence cursor when available. For missing rules it creates default board- or section-scoped numbering rules consistent with the persisted GR uniqueness policy. Existing rule conflicts, ambiguous academic matches and identity conflicts require review. An existing active roll conflict is recorded and the incoming roll is left unset. Existing division capacity can increase within the 500-student limit and assigned room capacity. A room-capacity conflict rolls back the import for review.

New students imported by an active tenant admin receive an audited `MigrationVerified` historical-entry record in the same transaction as the student and enrollment. This grants Student Records eligibility and global search visibility under the normal tenant, user scope and identity-field masking rules. The record stores the administrator, verification time, source SHA-256 and CSV record number. Existing pending or approved historical requests are preserved on replay, and the summary reports how many skipped students still require review. Ordinary historical review requests still require an independent reviewer. Source data does not establish a new admissions workflow, issued certificate, verified identity, contact consent, fee transaction, portal account or credential email. The script retains legacy-only history without inventing these records.

The script validates tenant and operator, the declared database name, the required schema and current GR functions. Its SQL uses parameterized values, tenant-scoped queries, audit columns, and the database's existing constraints. Existing migrated student profiles are verified and reused on replay, preserving any later school edits. A changed source hash is recorded for review. New records that match existing non-migrated students by name and birth date are blocked for review instead of being merged automatically.

## Validation

```powershell
npm test
```

The unit tests cover legacy student UUIDs, academic organization resolution, duplicate/roll detection, and historical enrollment mapping. Run the database preview on your target before applying.
