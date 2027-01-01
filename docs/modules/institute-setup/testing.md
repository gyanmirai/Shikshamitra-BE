---
module: institute-setup
domain: testing
content_type: Troubleshooting
status: canonical
updated_on: 2027-01-01
owner: backend-team
audience: humans-and-agents
---

# Validate Institute Setup backend changes

TL;DR: run the docs validator for documentation changes and targeted Tenant Settings or Academic tests for behavior changes.

## Report downloads and school holds

Run the [report incident drill](../../../scripts/deployment/report-incident-drill.md) with synthetic accounts. The [concurrent download tests](../../../test/ShikshaMitra.HttpApi.Tests/TenantSettings/InstituteReportApi_Tests.ConcurrentDownload.cs) pause after storage opens the report stream. Revoke the job, suspend the owner, change their division or remove the source permission in separate cases. Each request must return 403 without an attachment. The permission case uses the test grant header. Verify real role propagation separately in staging.

For both ordinary and revoked reports, confirm that expiry prevents download while a school hold preserves the original bytes. Removing the hold and running cleanup must remove both the stored file and its job reference. Already delivered copies still require the incident procedure.

## Academic date synchronization

Run `dotnet test test/ShikshaMitra.Application.Tests --filter "FullyQualifiedName~AcademicCalendarInstituteDates_Tests|FullyQualifiedName~EducationBoardIntegration_Tests|FullyQualifiedName~AcademicCalendarStatistics_Tests"`.

The regressions cover board-date extension, repair on an unchanged-date save, May-to-June summer vacation persistence, archived and other-board calendar preservation, structured calendar auditing, inherited year-date changes, custom board ranges and rejection of a shrink that excludes active entries. Weekend generation applies only to the added dates and must preserve existing entries and removed historical weekends. No database migration is required.

## Performance and migration regressions

`AcademicSetupPagingApi_Tests` covers scope-before-pagination, accurate totals, hidden-record detail denial, complete selected-year hierarchy without banner bytes, foreign-room rejection and ambiguous legacy room names.
`RoomTransportApi_Tests`, `RoomPerformance_Tests` and `DivisionOccupancyQuery_Tests` cover multipart/binary transport, rollback, bounded related-name queries, server filters, floor capacity and SQL occupancy aggregation.
The report API regressions cover unrelated catalogue reads, bounded SQL previews/history, pending statuses, principal reuse, Unicode semantics, lease recovery and conditional branding reads without blob retrieval.
History search coverage includes the displayed `Pending` fallback, rendered English dates, date/time aliases, raw ISO timestamps, historical browser timezone offsets and invalid timezone rejection. The compatibility scan must project timestamps and IDs without loading saved requests or file bytes.
Use isolated artifacts and one compiler at a time on memory-constrained hosts.
SQL command counts are local regression evidence; they are not deployed latency measurements.

Apply `20261027051506_ImproveInstituteSetupPerformance` before deploying the updated backend.
It adds report type/lease metadata and the division room reference, backfills tenant-owned GUIDs or unique exact names, and preserves ambiguous legacy labels.
Validate Up and Down only on a new disposable PostgreSQL database and verify unrelated sentinel data remains intact.
Set `INSTITUTE_PERFORMANCE_TEST_POSTGRES` to a loopback PostgreSQL administrator connection, then run the HTTP test project with filter `InstitutePerformancePostgres_Tests`. The fixture creates a unique `institute_perf_tests_*` database, verifies backfills, the restrictive room foreign key, production PostgreSQL feature filters and rollback preservation, then removes only its own database.
The target model and snapshot restore metadata for two Admission Application Numbering entities already created by `20261022053630_AddAdmissionApplicationNumbering`; this migration does not create or drop those unrelated tables. Verify `dotnet ef migrations has-pending-model-changes` with the matching EF tool version before rollout.
Rooms Management has focused domain layout and direct-call authorization coverage.

## Reports

`InstituteReportApi_Tests.ModuleReports.cs` covers tenant/deletion-safe document/file counts, category filtering, real CSV generation, exact source grants, signature denial, scoped identity listing/counts and source/scope revocation on downloads. `InstituteReportModuleRules_Tests` covers new catalogue validation and shared identity read/management scope behavior. Also run `SchoolIdentityAuthorization_Tests` after changing the shared scope policy.

`InstituteReportCalculation_Tests` covers same-day, fractional, overnight, equal-time and rounded duration values, numeric filter/sort behavior and rejection of unsupported calculations. `InstituteReportApi_Tests.CalculatedColumns.cs` covers AI plan/approval, same-day and overnight preview values, actual PDF/Excel/CSV generation, Excel/CSV column contents and numeric filtering.

Run focused tests with `dotnet test test/ShikshaMitra.Application.Tests --filter FullyQualifiedName~InstituteReportRules`, `dotnet test test/ShikshaMitra.Domain.Tests --filter FullyQualifiedName~InstituteReportJob`, and `dotnet test test/ShikshaMitra.HttpApi.Tests --filter FullyQualifiedName~InstituteReportApi`. Use a separate `--artifacts-path` when a running host locks outputs.

Rules tests cover catalogue/field validation, academic prerequisites, numeric filtering/sorting, scope projection and approval tampering. Run `dotnet test test/ShikshaMitra.Application.Tests --filter FullyQualifiedName~InstituteReportResponse` for independent provider parsing and class-count grouping. Domain tests cover export lifecycle. HTTP tests use disposable SQLite with synthetic authentication/permissions and a deterministic scope service; they cover real tenant-owned queries, scoped previews, requester ownership, background execution and PDF/Excel/CSV contents. The exact single-division prompt is tested through planning, preview and CSV generation; ZAI empty, truncated and malformed responses must use Institute Setup errors, and its request must disable thinking. PostgreSQL migration checks and live provider/staging acceptance remain separate deployment evidence. The [frontend testing guide](../../../../Shikshamitra-FE/docs/institute-setup/testing.md#reports) owns browser evidence.

## School Documents

| Scope | Command |
| --- | --- |
| File signatures, size/count limits, details and concurrency | `dotnet test test/ShikshaMitra.Domain.Tests --filter FullyQualifiedName~SchoolDocuments_Tests --artifacts-path .artifacts/school-documents-build` |
| Direct application-call authorization | `dotnet test test/ShikshaMitra.Application.Tests --filter FullyQualifiedName~SchoolDocumentAuthorization_Tests --artifacts-path .artifacts/school-documents-build` |
| Real HTTP CRUD/files, permissions, tenant isolation, retention and rollback | `dotnet test test/ShikshaMitra.HttpApi.Tests --filter FullyQualifiedName~SchoolDocumentsApi_Tests --artifacts-path .artifacts/school-documents-build` |
| Persisted audit activity without attachment bytes and private file delivery | `dotnet test test/ShikshaMitra.HttpApi.Tests --filter FullyQualifiedName~SchoolDocumentUploadAuditApi_Tests --artifacts-path .artifacts/school-documents-build` |
| PostgreSQL migration, real blob rollback, concurrent saves and retained bytes | `dotnet test test/ShikshaMitra.HttpApi.Tests --filter FullyQualifiedName~SchoolDocumentsPostgresApi_Tests --artifacts-path .artifacts/school-documents-build` |
| Browser bridge | `dotnet run --project scripts/testing/school-documents-bridge/SchoolDocumentsBridge.csproj --artifacts-path .artifacts/school-documents-build --no-launch-profile` |

The PostgreSQL case requires `SCHOOL_DOCUMENTS_TEST_POSTGRES` pointing to a **new** loopback `school_documents_tests_*` database. The fixture refuses existing databases and non-loopback hosts, creates the test database itself, validates additive Up and destructive Down against unrelated sentinel data, then removes only its owned disposable database. It never migrates a school database. Without the variable, the PostgreSQL case is explicitly skipped.

The bridge listens only at `http://127.0.0.1:4394`, uses synthetic test authentication/permissions and the real HTTP pipeline with fresh in-memory SQLite. Pair it with the [frontend fixture](../../../../Shikshamitra-FE/docs/institute-setup/testing.md#school-documents). Its labelled failure switches simulate transport failure for UI retry tests; API tests separately verify real transactional rollback. Stop both bridge and frontend fixture when finished. Test logs, SQL and browser screenshots belong in ignored artifacts directories.

Release requires applying `20261021052944_AddSchoolDocuments` before exposing the new route, explicitly assigning View/Add/Delete and independent navigation visibility, and validating file access with the intended school roles. Do not reseed existing grants to enable this feature.

## Room layout and features

| Check | Command |
| --- | --- |
| Unequal columns, zero layouts, restored totals, bounds and feature normalization | `dotnet test test/ShikshaMitra.Domain.Tests --filter FullyQualifiedName~RoomLayout_Tests` |
| Zero-seat layouts, stale totals and legacy seating fallback | `dotnet test test/ShikshaMitra.Domain.Tests --filter FullyQualifiedName~RoomSeatingLayout_Tests` |
| Zero-value JSON/multipart create, update, reload and positive restoration | `dotnet test test/ShikshaMitra.HttpApi.Tests --filter FullyQualifiedName~RoomZeroLayoutApi_Tests` |
| Read/write room and catalogue policy enforcement | `dotnet test test/ShikshaMitra.Application.Tests --filter FullyQualifiedName~RoomAuthorization_Tests` |

The layout and seating cases live in `test/ShikshaMitra.Domain.Tests/TenantSettings/RoomLayout_Tests.cs` and `test/ShikshaMitra.Domain.Tests/TenantSettings/RoomSeatingLayout_Tests.cs`.
`test/ShikshaMitra.HttpApi.Tests/TenantSettings/RoomZeroLayoutApi_Tests.cs` exercises both transports through the real HTTP pipeline with disposable SQLite and synthetic tenant authentication.
These checks cover the [room layout contract](./api.md#rooms-management-endpoint-families); they do not establish deployed acceptance.

The room migration script and EF model consistency were checked locally. Applying its seed SQL and verifying tenant isolation against a disposable PostgreSQL database remain release checks; no disposable PostgreSQL connection was verified. These focused tests do not establish deployed persistence.

### Building floor capacity

Run `dotnet test test/ShikshaMitra.HttpApi.Tests --filter "FullyQualifiedName~BuildingRoomCapacityApi_Tests|FullyQualifiedName~RoomTransportApi_Tests" --artifacts-path .artifacts/room-capacity-validation` for the HTTP capacity and room-command regressions.
Run `dotnet test test/ShikshaMitra.HttpApi.Tests --filter RoomTemplateHistoryApi_Tests --artifacts-path .artifacts/room-history` for room deletion with active or archived lecture slot references and the unreferenced room control.
`BuildingRoomCapacityApi_Tests` uses disposable SQLite and the production HTTP pipeline with development exception details and stack traces disabled.
It also verifies independent View, Add, and Delete grants, successful Add-only responses, and tenant isolation at the Building endpoints.
`BuildingAuthorization_Tests` verifies the exact action check before any storage access from a direct application-service call.
It covers occupied floor name, number, capacity and removal restrictions, HTTP 400 ProblemDetails with floor context, unchanged saved building and floor values after rejection, first-floor protection, and editing after deleting the last assigned room.
These tests establish local API behavior; they do not validate deployed staging data or PostgreSQL row-lock concurrency.
The [frontend testing guide](../../../../Shikshamitra-FE/docs/institute-setup/testing.md) owns inline validation and browser evidence.

## Initial setup checks

| Scope | Command |
| --- | --- |
| State invariants | `dotnet test test/ShikshaMitra.Domain.Tests/ShikshaMitra.Domain.Tests.csproj --filter InitialSetupProgress_Tests --artifacts-path .artifacts/initial-setup-build` |
| HTTP integration | `dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter InitialSetupApi_Tests --artifacts-path .artifacts/initial-setup-build` |
| Host provisioning regression | `dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter HostTenantApi_Tests --artifacts-path .artifacts/initial-setup-build` |
| Model consistency | `dotnet ef migrations has-pending-model-changes --project src/ShikshaMitra.EntityFrameworkCore --startup-project src/ShikshaMitra.DbMigrator --configuration InitialSetup` |

HTTP checks exercise real services and persistence: new-school provisioning, reload, stale drafts, confirmed steps, staff retry, review edits, idempotent completion, denied writes, masked reads, anonymous/host denial and cross-school year selection.
The clean setup fixture avoids unrelated demo-data initialization.

Host tenant regressions also read the list after deactivation and reactivation, with and without a status filter.
They verify saved status, institute names, detail responses, concurrency protection, audit history and blocked school access.

Validate generated migration UP and DOWN scripts on a disposable PostgreSQL database before deployment.
Include explicit legacy completion, legacy partial progress, operational schools without markers, blank schools, mixed-tenant branches and deleted tenants.
Confirm rollback preserves all old school records.
Do not run a fixture or rollback against a live school database.
The [frontend testing page](../../../../Shikshamitra-FE/docs/initial-setup/testing.md) owns wizard and browser checks.

## Academic field formatting

Run `dotnet test test/ShikshaMitra.Domain.Tests --filter FullyQualifiedName~AcademicNameFormatter_Tests` for all case modes, literal Default input, Unicode words, and invalid-mode handling.
Run `dotnet test test/ShikshaMitra.Application.Tests --filter FullyQualifiedName~AcademicFieldFormattingAuthorization_Tests` for exact read/write permissions and host denial on direct calls.
Run `dotnet test test/ShikshaMitra.HttpApi.Tests --filter FullyQualifiedName~FieldFormattingApi_Tests` for the formatting routes, default rules, tenant isolation, permissions, updates to saved and new records, and atomic collision rejection.
These HTTP checks use disposable SQLite and synthetic authentication; deployed-school acceptance remains separate.
`InitialSetupApi_Tests.FieldFormatting.cs` covers repeated raw structure drafts after saved names have been reformatted. Changes to age and strength reuse the existing records.
`AcademicFieldFormattingApi_Tests` also verifies Uppercase settings round trips, creation at all four mutable levels, stability on repeated saves, and rejection of mode 5 and nondefault board rules.
`AcademicNamePreviewApi_Tests` covers authoritative Unicode previews including accented letters, Greek, sharp S and whitespace-preserving Uppercase, literal Default and empty inputs, invalid modes and bounds, View permission, host denial, and unchanged settings.
`AcademicNamePreviewAuthorization_Tests` checks the same authorization/tenant boundary on direct calls and verifies preview works without settings storage.
The [frontend testing guide](../../../../Shikshamitra-FE/docs/institute-setup/testing.md) owns the popover and live-preview browser checks.

## Academic hierarchy order

Run `dotnet test test/ShikshaMitra.Application.Tests --filter "FullyQualifiedName~AcademicChildOrder|FullyQualifiedName~AcademicStageOrder"` for persisted stage/class/division sequences, default lists/lookups, append behavior, invalid sibling sets and scoped authorization.
HTTP coverage belongs in `AcademicOrderApi_Tests` and `AcademicStageOrderApi_Tests`; run `dotnet test test/ShikshaMitra.HttpApi.Tests --filter "FullyQualifiedName~AcademicOrderApi_Tests|FullyQualifiedName~AcademicStageOrderApi_Tests"` for real route binding, permissions, isolation and response order.
Use isolated build outputs if another host holds assemblies open.
Check EF model consistency and inspect generated migration SQL; apply UP/DOWN only to a disposable PostgreSQL database before deployment.
The production-screen [frontend fixture](../../../../Shikshamitra-FE/docs/institute-setup/testing.md#academic-setup-regressions) covers browser persistence, cancellation and responsive controls against the disposable SQLite API bridge.
These local checks do not establish deployed acceptance or PostgreSQL migration execution.

Run `dotnet test test/ShikshaMitra.EntityFrameworkCore.Tests --filter AcademicStageOrderRepairMigration_Tests` for additive repair discovery, target-model consistency, stage-only operations and data-preserving rollback.
For PostgreSQL repair verification, use disposable fixtures with both a missing stage column and existing saved positions; verify tenant/medium creation-order backfill, repeat execution and unchanged record data.
On 2026-10-26, the compiled repair SQL passed both cases against session-local PostgreSQL temporary tables, with every transaction rolled back and the persistent stage schema unchanged. This verifies repair behavior without applying the migration to school data.

## Documentation checks

Run this command after editing active Institute Setup docs.

```powershell
powershell -ExecutionPolicy Bypass -File scripts/docs/validate-docs.ps1 -Module institute-setup
```

## Focused backend tests

### Floor room limits

Run `dotnet test test/ShikshaMitra.Application.Tests/ShikshaMitra.Application.Tests.csproj --filter "FullyQualifiedName~RoomFloorCapacity_Tests|FullyQualifiedName~RoomSearch_Tests|FullyQualifiedName~RoomAuthorization_Tests|FullyQualifiedName~RoomImagePersistence_Tests" --artifacts-path .artifacts/room-capacity-tests`.
The capacity regressions cover full-floor creation, rejected room moves with the original assignment retained, editing an existing room on a full floor, configuring an unused floor, building response counts, and cross-tenant room placement and building deletion.
The application harness uses disposable SQLite and disables transactions; it validates business behavior and tenant boundaries but does not execute the PostgreSQL building-row lock.
Simultaneous PostgreSQL room saves and building limit changes require separate disposable-database concurrency evidence before claiming that race coverage.
On 2026-10-26, the focused set passed 25 tests with zero failures/skips using the command above plus `--no-restore -p:RunAnalyzers=false`; existing compiler warnings remain.

Use these tests as the first validation set when Rooms Management affects Tenant Settings or scheduling.

| Risk area | Command |
|---|---|
| Tenant authorization | `dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter TenantAuthorizationApi_Tests` |
| Academic room references | `dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter LectureSlotRoomApi_Tests` |
| Tenant Settings application behavior | `dotnet test test/ShikshaMitra.Application.Tests/ShikshaMitra.Application.Tests.csproj --filter TenantSettings` |

## Source checks

Use these checks when docs or routes change.

```powershell
rg -n "api/institute-setup|RoomsManagement|RoomController|BuildingController" src test docs/modules/institute-setup
git diff --check
```

## Add coverage when needed

Add or update tests when a change affects these areas.

| Change | Expected coverage |
|---|---|
| Building, floor, or room type relationship | Application test |
| Room payload or validation | HTTP API test |
| Delete behavior | Integration test with downstream references |
| Timetable or exam room impact | Academic HTTP API test |

## Academic Setup validation checks

Run `dotnet test test/ShikshaMitra.HttpApi.Tests --filter FullyQualifiedName~AcademicYearWriteApi_Tests` for exact year write grants, tenant-wide creation scope, whole-year edit and delete scope, and school ownership.
The default fixture uses disposable SQLite.
Set `ACADEMIC_YEAR_WRITE_TEST_POSTGRES` to a fresh, empty loopback `academic_tests_write_*` database to exercise the same HTTP scenarios on PostgreSQL.

Run `dotnet test test/ShikshaMitra.HttpApi.Tests --filter "FullyQualifiedName~DivisionCreationApi_Tests|FullyQualifiedName~AcademicSetupValidationApi_Tests" --artifacts-path .artifacts/division-regression` for division/standard duplicate responses, whitespace/case normalization, literal names, self edits, failed rename persistence, tenant filtering and optional-room persistence. These tests use disposable SQLite through the production HTTP pipeline; they do not establish PostgreSQL deployment acceptance or simultaneous-request uniqueness.

Run `dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter AcademicSetupValidationApi_Tests --artifacts-path .artifacts/academic-setup-validation`. The disposable SQLite HTTP tests cover exact/case/padded duplicates, rejected rename persistence, self-edits, different stages, literal SQL wildcard characters, and preserved room allocations after an update omits the field.

Run `dotnet test test/ShikshaMitra.Application.Tests/ShikshaMitra.Application.Tests.csproj --filter "FullyQualifiedName~StandardAppService_Tests|FullyQualifiedName~DivisionOnboardingIntegration_Tests" --artifacts-path .artifacts/academic-setup-validation` for existing shift-reference and room-free onboarding regressions.

Run `dotnet test test/ShikshaMitra.HttpApi.Tests --filter FullyQualifiedName~AcademicSetupPagingApi_Tests` for room-capacity derivation, same-year conflicts across standards, room picker availability and reuse across years. The HTTP tests use SQLite. The room assignment lock runs on PostgreSQL.

The browser bridge starts with `dotnet run --project test/browser/academic-setup/AcademicSetupBrowser.csproj --artifacts-path .artifacts/academic-setup-validation`. It binds only `127.0.0.1:4392` and uses production ABP endpoints with test authentication, synthetic tenant-wide scope, seeded rooms and disposable SQLite. Start it from this repository root, then follow the [frontend checks](../../../../Shikshamitra-FE/docs/institute-setup/testing.md). Stop the owned servers after testing.

## Shift isolation checks

| Scope | Command |
| --- | --- |
| Repository/service tenant boundary, assignment validation, times and deletion dependencies | `dotnet test test/ShikshaMitra.Application.Tests --filter "FullyQualifiedName~ShiftTenant\|FullyQualifiedName~ShiftManagementAppService_Tests\|FullyQualifiedName~StandardAppService_Tests" --artifacts-path .artifacts/shift-isolation` |
| HTTP creation, forged tenant payload/header, foreign CRUD, standard assignment and anonymous denial | `dotnet test test/ShikshaMitra.HttpApi.Tests --filter ShiftTenantApi_Tests --artifacts-path .artifacts/shift-http` |
| Active and archived class assignments prevent shift deletion with the same error | `dotnet test test/ShikshaMitra.HttpApi.Tests --filter SchoolShiftHistoryApi_Tests --artifacts-path .artifacts/shift-http` |
| Class creation and shift deletion in both commit orders, with optional-shift creation as a control | Set `SCHOOL_SHIFT_WRITE_TEST_POSTGRES` to a fresh empty loopback `academic_tests_shift_write_*` database, then run the HTTP test project with filter `SchoolShiftWritePostgresApi_Tests` |
| PostgreSQL migration preservation and rollback | Set `SHIFT_TEST_POSTGRES` to a new loopback `shift_isolation_tests_*` database connection, then run the HTTP test project with filter `ShiftTenantPostgresMigration_Tests` |
| Disposable real-backend browser bridge | `dotnet run --project test/browser/shift-isolation/ShiftIsolation.csproj --artifacts-path .artifacts/shift-browser-build` |

The bridge listens only on `127.0.0.1:4391`, uses the production HTTP pipeline with test authentication and an isolated SQLite database, and seeds synthetic schools. It disables live background workers and seeding. Stop it after testing. The [frontend testing guide](../../../../Shikshamitra-FE/docs/institute-setup/testing.md) owns grid, dropdown and session-switch evidence. These local checks do not prove a deployment or actual QA data repair.

## School Identity checks

Organization coverage in `SchoolIdentityIntegration_Tests.Organization.cs` verifies image persistence, inheritance/reset, independent siblings, preview/history, document retention, parent validation, scope denial and idempotent legacy banner import. Run `dotnet test test/ShikshaMitra.Application.Tests --filter FullyQualifiedName~SchoolIdentity`.

Run `dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter "FullyQualifiedName~School_identity|FullyQualifiedName~Invented_school_identity" --artifacts-path .artifacts/school-identity-permissions/build` for the four-action role/user catalogue, inherited grants and overrides, atomic rejection of invented Delete grants, and HTTP 405 for profile deletion. These checks use the disposable HTTP test factory; they do not change school permissions.

| Scope | Command |
| --- | --- |
| Domain inheritance and image validation | `dotnet test test/ShikshaMitra.Domain.Tests/ShikshaMitra.Domain.Tests.csproj --filter SchoolIdentity --artifacts-path .artifacts/school-identity-build` |
| Configuration, scope, copy, retention and document layouts | `dotnet test test/ShikshaMitra.Application.Tests/ShikshaMitra.Application.Tests.csproj --filter "FullyQualifiedName~SchoolIdentity\|FullyQualifiedName~StudentIdCardPdfLayout\|FullyQualifiedName~StudentCertificatePdfRenderer\|FullyQualifiedName~StudentRecordActionAuthorization" --artifacts-path .artifacts/school-identity-build` |
| Host build without disturbing a debugger | `dotnet build src/ShikshaMitra.HttpApi.Host/ShikshaMitra.HttpApi.Host.csproj --artifacts-path .artifacts/school-identity-build` |
| Real PostgreSQL HTTP and migration acceptance | Set `SCHOOL_IDENTITY_TEST_POSTGRES` to a fresh loopback `school_identity_tests_*` connection, then run `dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter SchoolIdentityPostgresApi_Tests --artifacts-path .artifacts/school-identity-build` |

Tests must distinguish exact-action denial from tenant and UserScope denial. Include mismatched medium parents, stale saves, signature redaction, independent overrides, omission/reset, cross-year copies without file duplication, preserved legacy custom values and immutable reprints.

Cleanup coverage checks the age cutoff, conditional single-claim behavior, retained-file exclusion and contention between cleanup and retention. Real PostgreSQL HTTP/migration acceptance must use a disposable database and preserve all pre-existing tables. Never apply a rollback to a live school database.

The PostgreSQL factory refuses existing databases and non-loopback hosts. It verifies both migration directions, preserves sentinel rows in the three unrelated legacy tables, checks simultaneous first saves and updates, and drops only the database it created. The HTTP fixture's permission checker supports allowed/denied request headers; real permission-provider regressions remain a separate security gate.

`Record_ID_issuance_is_idempotent_snapshot_is_frozen_and_reprint_and_void_are_audited` and `Record_certificate_snapshots_idempotency_and_leaving_exit_are_enforced` exercise real issuance and reprints after school defaults change. Legacy-import tests check idempotency, original-byte preservation and configured-default protection. Staff preview tests check current shared assets and omission.

The [frontend testing guide](../../../../Shikshamitra-FE/docs/institute-setup/testing.md) owns browser evidence. Stored test output is evidence of only the cases it actually exercises, not a claim that every suite or deployment has passed.

## Independent catalogue regression

Run EmployeeWorkShiftApi_Tests alongside ShiftTenantApi_Tests to verify independent catalogues and exact action authorization.
Confirm class shift selection and Institute Setup shift reports still use school records only.
