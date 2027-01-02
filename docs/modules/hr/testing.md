---
module: hr
domain: testing
content_type: Reference
status: canonical
updated_on: 2026-12-31
owner: backend-team
audience: humans-and-agents
---

# Validate HR backend changes

## Employment periods and dated policies

Run `EmployeeStatusApi_Tests`, `StaffServiceBookApi_Tests`, `EmployeeIdentityBoundaryApi_Tests`, `EmployeeAccountEmailApi_Tests` and the `HR.Policies` HTTP suite together.
Check that failed rehire setup preserves the old record and that the new login remains disabled until payroll setup and approval succeed.
Verify a group edit changes today's policy without changing the prior period.
Use `Assignment_conflicts_include_visible_staff_beyond_the_directory_sample` to verify that all 101 visible conflicts survive the 100-person directory sample.
Run `EmployeeRehirePostgres_Tests` and `EmployeeIntegrityPostgres_Tests` separately, each with `PAYROLL_TEST_POSTGRES` pointing at its own empty disposable loopback `payroll_tests_*` database.
The rehire test shares one database between two local API hosts and requires one accepted successor and an unchanged archived contact.

Use the SDK in `global.json` from the repository root.
Start with the affected suites below.
Run the broader HTTP suite for shared contracts, permissions and tenant scope.
The in-memory host uses synthetic identities and SQLite.
Verify real authentication, PostgreSQL locks and deployed workers separately.

```sh
dotnet test test/ShikshaMitra.Domain.Tests -c Release --filter 'FullyQualifiedName~.HR.'
dotnet test test/ShikshaMitra.Application.Tests -c Release --filter 'FullyQualifiedName~.HR.'
dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter 'Module=HR&Tier=Critical'
dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter 'Module=HR&Tier!=Smoke'
```

Smoke tests require an approved running host and `APITEST_ENABLE_SMOKE=true`.
For local HR smoke tests, use a trusted loopback HTTPS endpoint and a synthetic school account.
Set `APITEST_TENANT` to the school code for both sign-in and API calls and supply the password privately as described in the [API testing guide](../../common/testing/api-testing-guide.md).
If WSL exhausts inotify instances, prefix the affected command with `DOTNET_USE_POLLING_FILE_WATCHER=1` and rerun the suite.
Run `EmployeeLeaveHalfDaySessionMigration_Tests` alongside `AttendanceRegisterLookupPerformance_Tests` to check that runtime PostgreSQL timestamp settings cannot affect the design-time model.
The migration test isolates the provider and checks the snapshot, upgrade and rollback SQL without connecting to a database.
Report executed, failed and skipped cases separately.
A skipped fixture provides no evidence for that environment.

### Staff history migrations

Run `EmployeeFamilyMemberMigration_Tests`, `UserScopeAppService_BulkAssign_Tests` and `HolidayTypeApi_Tests` for removal and re-creation.
Apply `AllowReaddingStaffAssignmentsAndHolidayTypes` after `AllowReaddingEmployeeFamilyContacts` before enabling re-creation.
Deleted rows retain their audit history.
Before downgrading either migration, check for repeated keys across **all** rows, including deleted ones.
For the newer migration check `AppHolidayTypes(Name, TenantId)` and `AppEmployeeOrganizationAssignments(TenantId, EmployeeId, EducationMediumStageId)`.
For the family migration check `AppEmployeeFamilyMembers(EmployeeId, RelationType)`.
If any key repeats, stop the downgrade and use a forward fix.
The older unique indexes cannot represent the history.
Never purge or rewrite removed records to force a rollback.

### Reconcile opt-in coverage

Capture the Application and HTTP runs with `--filter 'FullyQualifiedName~.HR.|Module=HR' --logger 'trx;LogFileName=hr.trx'`.
Use a distinct results directory for each project and rerun.
Match each `NotExecuted` result by fully qualified method name against the isolated runs and check every expanded theory row for failures.
Keep the original skip counts separate from the number of methods subsequently verified.

- Run `Bug6564_failed_salary_save_rolls_back_staff_and_leaves_application_retryable` with the dedicated `FAMILY_FINANCE_TEST_POSTGRES` cluster on loopback port 55438.
  The [family finance harness](../../../test/ShikshaMitra.Application.Tests/Finance/Mobile/FamilyFinancePostgresHarness.cs) validates the connection and creates a unique database.
- Put HTTP fixtures that share the employee helper defaults in `ApiTestCollection` so parallel hosts cannot replace another school's seeded role or shift.
  Seed the Institute Setup profile for payroll finalization even when payslip preferences already exist.
- Run `Interrupted_worker_process_recovers_persisted_attempt_without_automatic_resend` with `PAYROLL_PROCESS_TEST_POSTGRES`.
  The parent owns the interrupted delivery and runs `Delivery_worker_child` for recovery, explicit retry and duplicate suppression.
  Check the child `worker.trx` files alongside the parent result.

## Required docs checks

Run these from the `Shikshamitra-BE` repo root:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/docs/validate-docs.ps1 -Module hr
git diff --check
```

## Focused test map

Run `EmployeeDirectoryScopeApi_Tests`, `EmployeeListApi_Tests` and `EmployeeOptionsApi_Tests` together for [directory visibility](architecture.md#locate-hr-backend-code).
For a school-wide assignment, check one employee page query and one count on each full page, with no employee self-join.
Revoke the assignment and check both list and picker results on the next request.
Run `EmployeeDirectoryModel_Tests` to compare both fixed models with the full model in either order and verify that tracked directory writes fail.
Check the [two-host sign-in regression](../host-tenants/testing.md#concurrent-sign-ins) to verify that both hosts use the authentication context and preserve the latest sign-in time.
Repeat the following checks on separate fresh hosts, once with an existing bearer token and once immediately after a real password grant.
On a disposable PostgreSQL school, use a real bearer token to check both endpoints after adding an explicit Employee List View denial and again after soft-deleting it.
Expect HTTP 403 while denied and the original authorized rows after removal.
Use the same token to verify account deactivation, school suspension, an unrelated school header, and a second school's employee excluded from both the count and the page.
For [cold startup](../../common/testing/api-performance-diagnostics.md#cold-startup), measure the immediate authenticated page separately from a fresh password grant.

Run [HrReadActivation_Tests](../../../test/ShikshaMitra.HttpApi.Tests/HR/HrReadActivation_Tests.cs) with `ApplicationServiceProxy_Tests` and `RepositoryRegistration_Tests` after changing HR service dependencies.
The activation tests use the host container to catch unrelated workflows and repositories constructed before a read starts, and check that the service interface retains ABP unit of work interception.
Resolve optional dependencies through the current scope so writes retain the same permissions, tenant and transaction.
Time the first request and a repeat on the same host, keeping the page order fixed because services can reuse generated proxy types.
Compare service construction separately from the complete request to catch work that moved into the read itself.
On a fresh host, open Professional Tax and the template component catalog together, then load the template list.
Repeat with the earning and deduction lists visited first.
Verify the [template read store](architecture.md#payroll-dependency-graph) keeps unit of work interception, tenant isolation and cancellation, and that the following list also skips generic template repositories.
For ESI and PF, verify that opening configuration and rule lists skips payroll invalidation, archive checks and eligibility history.
For ESI, check that a disabled preview needs no payroll roster and a configured but empty school still contributes its policies, earnings and treatments to the preview fingerprint.
Run `EsiAttentionApi_Tests` and `EsiPolicyAvailabilityApi_Tests` to compare the ESIC attention response with the saved impact preview for the same school, operator and month.
Check a restricted staff scope, disabled calculation, an empty roster with unclassified earnings, a warning alone, several issues for one employee and a missing salary revision.
The count must match the unfiltered preview summary and the classification flag must match its earning-classification blockers.
Verify that invalid months and missing View permission fail and that an ineffective assigned policy cannot produce a false all-clear.
Measure first and repeat attention reads separately from a full staff review on the same fixture.
Run [CalendarReadActivation_Tests](../../../test/ShikshaMitra.HttpApi.Tests/HR/Calendar/CalendarReadActivation_Tests.cs) alongside calendar audience and group management tests.
School-wide readers skip group resolution, while scoped readers still need the same employee membership rules and exclusions.
Check both the calendar list and item details with scoped access.
Keep the ESI default configuration check on first read and verify that saving settings still protects locked payroll periods.

Use `SeededAttendanceCalendar.WorkingDay` for ordinary attendance tracking scenarios.
Run tests that change school holidays or create overlapping academic years with `IClassFixture<IsolatedHrCalendarTestFactory>` in the API collection.
Each class then gets a separate seeded school and leaves the shared attendance calendar unchanged.

Run `AttendanceRegisterBulkAdjustRequestValidator_Tests`, `AttendanceRegisterApi_Tests`, `TakeAttendanceApi_Tests` and `AttendanceImportLogsApi_Tests` together for attendance corrections.
Verify that missing status cannot mark unrecorded staff present and that explicit punch preservation still accepts a remarks-only change.
For imported punches, verify that edits outside the school date fail without altering either punch.
The [HR contract snapshot](../../../test/ShikshaMitra.HttpApi.Tests/Infrastructure/Safety/HrEndpointContractSnapshotGuard_Tests.cs) reads effective MVC routes from the HTTP test host, including action-only routes and aliases.
Review the HTTP methods, paths, parameter bindings and return types before updating its count or fingerprint.
Keep internal HR application services out of MVC discovery with `[RemoteService(false)]` so callers must use the controller and its permission checks.
Test success with a seeded target and verify persisted state after writes.
For rejected requests assert the status and business error code or validation field.
An injected database failure may deliberately return 500.
In those tests require the exact response, confirm the selected command triggered the exception and verify rollback before retrying.
When a foreign record may be concealed, require 403 or 404 with no record payload and verify that rejected writes left the original unchanged.
Use a registered second school for cross-school requests.
An unknown tenant can return an HTML 404 before the HR endpoint runs.
[HrTestActors](../../../test/ShikshaMitra.HttpApi.Tests/HR/HrTestActors.cs) can create a separate school administrator with verified membership and school-wide scope.
Keep host access checks separate.
For salary slip tests that build payroll previews, create a synthetic tenant with a school address and configure payslip settings before seeding the payroll policy.
The preview checks the tenant record even when a test only reads a draft.
Run [SalarySlipAvailabilityApi_Tests](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/SalarySlipAvailabilityApi_Tests.cs) with finalized and paid slips.
The issuing school can read the frozen document.
The second school's administrator must receive HTTP 404 for the same employee and month on availability, slip details, PDF and both preview aliases.

| Change area | First backend tests |
|---|---|
| Employee profile, family, documents, status, or reporting | `EmployeeListApi_Tests`, `EmployeePersonalInfoApi_Tests`, `FamilyInfoApi_Tests`, `EmployeeCreationFamilyAccessApi_Tests`, `EmployeeFamilyInfoAccess_Tests`, `EmployeeDocumentApi_Tests`, `EmployeeStatusApi_Tests` |
| Concurrent family and work history edits | Run `StaffSectionConcurrencyApi_Tests` for independent edits and unchanged retries, then `StaffSectionConcurrencyPostgres_Tests` with a separate empty loopback `PAYROLL_TEST_POSTGRES` database to verify one winner per concurrent pair. |
| Staff first sign-in | `EmployeeWelcomeApi_Tests` for account setup, replay denial and new sign-in, `EmployeeEmailService_Tests` for message contents and names, `EmployeeWelcomePostCommit_Tests` for school context and `EmployeePersonalInfoAppService_Tests` for duplicate names |
| Staff draft academic permission | `EmployeeCreationFamilyAccessApi_Tests` (academic cases in `EmployeeCreationAcademicPermissionApi_Tests.cs`), `EmployeeAcademicPermissionAccess_Tests`, `UserScopeAppService_BulkAssign_Tests`; global denial, bounded creator assignment, retry, parent/mixed escalation, target substitution, tenant, action and manual-assignment protection, invalid-hierarchy rollback and direct service access |
| Employee profile dashboard | `EmployeeDashboardProjection_Tests`, `EmployeeListApi_Tests.Should_Get_Employee_Dashboard_From_Stored_HR_Data`, and the attendance-only resolver regression in `HrPolicyAppService_Tests` |
| Employee onboarding and public submission | `EmployeeApplication_Tests` for the forward-only terminal state graph and token regeneration, `EmployeeApplicationAppService_Tests` for validation, unique invitation numbers, legacy uploads, atomic scope changes, and deferred effects, `EmployeeOnboardingAcademicScopeAssigner_Tests` for the BulkAssign gate, `EmployeeApplicationUploadPolicy_Tests` for strict-new and legacy-stored MIME behavior, `EmployeePersonalInfoAppService_Tests` for explicit role approval and employee-group audiences, `RolesSeederContributor_Tests` for stable role metadata, `EfCoreSampleAppServiceTests` for identity-role metadata round trips, and `EmployeeApplicationPublicApi_Tests` for multipart validation and upload limits |
| Payroll settings | `SalaryTemplateCalculator_Tests`, `EmployeeCompensationRevision_Tests`, `SalaryTemplateComposerAppService_Tests`, `SalaryTemplateApi_Tests`, `EsiStatutoryCalculator_Tests`, `EsiStatutoryPreviewProjection_Tests`, `EsiStatutoryApi_Tests`, `EarningComponentAppService_Tests` dependency lifecycle tests, `EarningComponentDependencyConcurrency_Tests` two-transaction graph races, `EarningComponentApi_Tests`, `DeductionComponentApi_Tests`, `PfRuleApi_Tests`, `PayElementApi_Tests`, `HrPolicyApi_Tests` |
| Payroll preview, review, lock, or slips | `RunPayrollApi_Tests`, `SalarySlipApi_Tests`, `AttendanceImportLogsApi_Tests` |
| Attendance and imports | `TakeAttendanceApi_Tests`, `AttendanceTrackingApi_Tests`, `AttendanceImportLogsApi_Tests`, `AttendancePolicyEvaluationApi_Tests` |
| Leave policies and requests | `LeavePolicyApi_Tests`, `LeavePolicyAppService_Tests`, `LeaveManagementApi_Tests` |
| Calendar events and holidays | `EventApi_Tests`, `HolidayApi_Tests`, `EventTypeApi_Tests`, `HolidayTypeApi_Tests`, `CalendarViewApi_Tests`, `CalendarAudienceReadApi_Tests`, `CalendarCommunicationApi_Tests` |
| Policy rules and audit | `PolicyAggregateRequiredIds_Tests`, `HrPolicyAppService_Tests`, `PolicyReportRegression_Tests` |
| Reports | `HrReportApi_Tests`, `PolicyReportRegression_Tests`, `EfCoreHrReportExportJobRepository_Tests` |

### Dashboard checks

Set `HR_ATTENDANCE_DASHBOARD_TEST_POSTGRES` to an empty disposable loopback `payroll_tests_*` database.
Run `Dashboard_counts_and_staff_search_should_avoid_full_punch_reads` with the detailed console logger.
The fixture adds 500 staff with five marked days each and checks seven-day totals and one employee's punches.
It reports the first request and 80 subsequent requests per route with four concurrent readers.
It fails if either route fetches the full punch record.

Set `HR_DASHBOARD_OVERVIEWS_TEST_POSTGRES` to another empty disposable loopback `payroll_tests_*` database and run `Dashboard_overviews_should_use_a_fixed_number_of_commands`.
It measures the HR, attendance, payroll and leave team overviews with 500 staff, six months of payslips, a completed calculation and 80 leave requests.
The marked week line repeats the HR overview for a week that holds an attendance mark for every member of staff.
Each line reports the first request, SQL commands, response bytes and 80 later requests with four concurrent readers, and the test fails when a route exceeds its command budget.
The last two lines repeat the HR and attendance overviews after the default payroll policy moves to a calendar that works Saturdays.
They allow 16 more commands, because the register's payroll rule then has to run for one policy and month.
Repeat it on a new database with `HR_DASHBOARD_OVERVIEWS_STAFF=100` to check that command counts do not depend on the number of staff.

Operational dashboard tests cover daily classification, count reconciliation, stable pagination, exact section grants, restricted UserScope, revoked read access, tenant isolation, request validation, and retirement of the combined Main reads.
Run `HRDashboardDailyStatusProjection_Tests` and `HRDashboardApi_Tests` for these contracts.
`HRDashboardApi_Tests.PayrollOverview.cs` checks that the payroll steps add up, match the payroll register and hide amounts by permission.
`LeaveManagementApi_Tests.TeamOverview.cs` checks a manager's team, the exclusion of their own requests, reviewed requests that still wait for a decision and agreement with the HR overview.
`HRDashboardApi_Tests.GroupCalendar.cs` checks that the attendance dashboard and the register agree on a policy group whose two rules are joined by OR.
`HRDashboardHolidayApi_Tests` checks that the register, staff list, attendance dashboard, week and HR overview agree on the days that need a mark.
It covers different attendance and payroll calendars, weekly offs, payroll Saturday rules and holidays, linked school holidays and a payroll policy that cannot be used.
`HRDashboardCalendarReader_Tests` checks that payroll policies are read only when a person's own payroll calendar works their day off, and that a missing policy is looked up once for all staff.
`HRAttendanceDashboardBreakdown_Tests` covers department ordering and the five-name lists.
Run `HRDashboardPreviewFreshness_Tests` to check that automatic refresh and displayed staleness agree at the 24-hour boundary, including the separate five-minute retry delay after a failed refresh.
Module API fixtures cover current module dates independent of historical attendance, restricted onboarding and the unavailability of retired appraisal data.
`HRDashboardRefreshWorker_Tests` injects a queue failure for the first of two synthetic schools and verifies that the worker queues both dashboard previews for the healthy school while recording a failed daily run.
It verifies that the hourly retry can complete the same daily run after recovery and that another tick leaves a completed run alone.
`HRDashboardApi_Tests.PayrollRefresh.cs` exercises payroll job recovery from missing, mismatched, stale and incomplete sources, the retry delay, explicit retries and preservation of the last confirmed payload.
It checks live review and issuance counts, excludes issued staff from open issues and verifies that refresh leaves reviewed and finalized records intact.

### Request validation coverage

`HrFromBodyValidatorCoverageGuard_Tests` checks MVC request types for FluentValidation or DataAnnotations by their compiled type.
Keep stateful validation in the service when the result depends on current records or the order of idempotency checks.
`EsiPolicyArchiveApi_Tests` covers that ordering, and `ProtectionMigrationApi_Tests` verifies the shared preview and apply validation returns the established payroll business error.
`LeavePolicySafetyApi_Tests` checks missing academic years and missing nested assessments before the leave preview workflow starts.
`EmployeeApplicationPublicApi_Tests` checks the maximum status-reason length against the persistence limit.
For unsupported and oversized resumes, require HTTP 400 with `VALIDATION_ERROR` on the resume field.
Check that the tenant's blob count is unchanged and the same invitation remains open for submission.
`EmployeeApplicationFinalizationPostgres_Tests` uses an empty disposable loopback `PAYROLL_TEST_POSTGRES` database for the complete invitation and finalization workflow.
Its invitation scenario pauses the first insert and verifies that a second school can invite the same address while a case-variant request in the first school waits.
It checks the duplicate response and verifies one persisted application per school.

## PostgreSQL isolation

Use a fresh disposable database on loopback for each fixture and each independent race scenario.
For `PayslipCorrectionEvidenceApi_Tests`, run the two PostgreSQL methods separately with `PAYROLL_PAYSLIP_CORRECTION_EVIDENCE_TEST_POSTGRES` set to a different empty `payroll_tests_*` database for each run.
Each method starts its own API host and creates its own schema.
Check the fixture's database name guard and schema setup before connecting.
Supply connection strings through the approved secret store.
Never reuse a populated database, reset a school, or enable real email delivery.
For a specific test, locate its environment variable and database guard in the owning test class or factory.

```sh
git grep -n -E 'TEST_POSTGRES|GetEnvironmentVariable' -- 'test/*/HR/**/*.cs'
```

| Area | Fixture selection |
| --- | --- |
| Setup and reports | `HR_SETUP_TEST_POSTGRES` and `HR_REPORTING_TEST_POSTGRES` |
| Work shifts | `SHIFT_TEST_POSTGRES` |
| Statutory settings | `ESI_HISTORICAL_TEST_POSTGRES` and `PAYROLL_TEST_POSTGRES` |
| Registration and lock | `PAYROLL_REGISTRATION_TEST_POSTGRES` and `PAYROLL_WORKFLOW_TEST_POSTGRES` |
| Payslip corrections and delivery | Use the exact `PAYROLL_PAYSLIP_*_TEST_POSTGRES` guard for each class |
| Settlement and lock ordering | Run each `PAYROLL_SETTLEMENT_*` and lock-first fixture on an independent database |
| Appraisals | `TEACHER_PILOT_TEST_POSTGRES` and `PERFORMANCE_MIGRATION_TEST_POSTGRES` |

### Calendar history

Run `CalendarHistoryApi_Tests` for the default SQLite checks.
Set `PAYROLL_TEST_POSTGRES` to a separate empty loopback `payroll_tests_*` database for `CalendarHistoryPostgres_Tests`.
The PostgreSQL fixture verifies that 2,000 expired meetings in the editor's standard format are filtered before schedule and audience loading.
Legacy layouts fall back to application parsing.
Compare the projected candidate count separately from the two-caller response time.

### Attendance register capacity

Set `HR_ATTENDANCE_REGISTER_CAPACITY_TEST_POSTGRES` to a dedicated empty loopback `payroll_tests_*` database and run `Measures_both_grouped_register_routes_at_normal_and_maximum_page_size` with the detailed console logger.
The test exercises direct and filtered generic staff-summary responses with synthetic staff and verifies that the lists omit day details.
It compares the generic table summary with the authorized register before header filtering and checks direct search totals against the seeded working days.
Grouped requests load locks once per employee and month and process daily rows in employee batches.
It checks the full date range when one employee is expanded and records first-request time, warm percentiles, response bytes and PostgreSQL command counts.
The mixed phase starts four in-process requests together in each of 20 rounds, using 31-day and 367-day windows on both routes with a page size of 50.
Each response must succeed and match the seeded row counts and attendance totals.
Compare the per-route warm p95 with the 1,000 ms target and check the combined EF command count per round.
The fixture uses synthetic authentication and defaults to eight marked days per employee.
For a dense history of 110,000 attendance records, use a fresh disposable database and set `HR_ATTENDANCE_REGISTER_DENSE=1` to seed 220 marked days for each of 500 employees.
The command observer verifies that summaries omit detailed punch evidence and that expanding an employee retrieves it.
Use the mixed school test below for concurrent corrections and measure browser latency separately.

#### Sustained attendance reads

Set `HR_ATTENDANCE_REGISTER_LOAD_TEST_POSTGRES` to a separate empty loopback `payroll_tests_*` database for each run.
Set `HR_ATTENDANCE_REGISTER_LOAD_STAFF` to `500` (default) or `1000` to seed 110,000 or 220,000 punches.
Keep the connection string private.

```bash
dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter "FullyQualifiedName~Measures_sustained_register_load" --logger "console;verbosity=detailed"
```

Verify that one test ran with no skips.
Eight in-process workers use a shared synthetic tenant identity and alternate direct search, filtered table pages and expanded employee days over 31 and 367 days.
Each worker starts its next request after validating the previous response.
The [load test](../../../test/ShikshaMitra.HttpApi.Tests/HR/AttendanceAndLeaves/AttendanceRegisterPostgresCapacity_Tests.Load.cs) reports the first request separately, then 40 samples per combination across rotating pages and employees.
Each initial summary request must aggregate attendance in PostgreSQL and must leave the seeded staff outside EF change tracking.
Run the [calendar fallback test](../../../test/ShikshaMitra.Application.Tests/HR/AttendanceAndLeaves/AttendanceRegisterLookupPerformance_Tests.cs) to check that the register and export each read their staff batch once, including ranges with holidays.
Disabling tracking on the register repository alone does not affect a separate repository in the holiday reader.
Keep the register's calendar batch open through both holiday resolution and daily classification.
The 65-person fallback case requires one year lookup, one assignment lookup and one check for a missing default policy.
The concurrent phase checks the combined count of grouped attendance reads because EF command diagnostics span the process.
The test fails on HTTP, payload or timeout errors.
Check warm p95 below 1,000 ms separately for every combination before accepting latency.
Only successful requests contribute to latency percentiles, and p99 at this sample size is the maximum.
Use [server timing diagnostics](../../common/testing/api-performance-diagnostics.md) to interpret the database and connection timings.
This stress profile excludes network, real token validation, browser rendering, other tenants and concurrent writes.

#### Concurrent attendance corrections across schools

Set `HR_ATTENDANCE_REGISTER_MIXED_TEST_POSTGRES` to a new empty loopback `payroll_tests_*` database.
Run `dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter "FullyQualifiedName~Measures_register_reads_during_corrections" --logger "console;verbosity=detailed"` and verify one test ran without skips.
The [mixed workload](../../../test/ShikshaMitra.HttpApi.Tests/HR/AttendanceAndLeaves/AttendanceRegisterPostgresCapacity_Tests.Mixed.cs) gives two synthetic schools the same staff names, codes and dates but distinct identities and records.
Each school has 500 employees with 220 recorded days each.
Each of 20 rounds starts eight in-process HTTP requests, four per school.
They cover annual pages, monthly pages filtered by present status and editable payroll, a single day of employee detail and a correction to that day's remarks that preserves both punches.
The test checks scope, totals, pagination, accepted corrections and the final saved remark in each school.
Review first requests separately and compare the 40 warm samples per route with the one-second p95 target.
Set `HR_ATTENDANCE_REGISTER_SUSTAINED=1` for 100 rounds, or 200 warm samples per route, on another empty database.
Compare the first request database and connection timings with the full response before attributing cold latency to SQL.
The host initializes the register and payroll service graphs without reading any school data.
After the measured rounds, two writers in each school simultaneously edit the same employee day.
Both corrections must succeed, and the saved row must retain one of that school's remarks, present status and the original hours.
This fixture uses synthetic authentication and does not cover network latency or changes to paid time.

### HR release checks

The [test school](../../../test/ShikshaMitra.TestBase/ShikshaMitraTestBaseModule.cs) requests academic years starting in 2025 and 2026 alongside the rolling sample years.
These years cover the fixed attendance and payroll scenarios on both sides of 1 June 2026.
Run the PostgreSQL unpaid-leave review in UTC and a time zone west of UTC to check that June 30 stays covered.
Use `PayrollApprovedLeaveResolver_Tests` for inclusive date overlap, half-day units and employee filtering.

Run the HR release checks and the suites in the [security regression workflow](../../../.github/workflows/security-regression.yml) locally before merging HR work.
The [backend deployment workflow](../../../.github/workflows/deploy.yml) does not run either set of checks.
Staging migration and deployment require a manual run on main after the [deployment regression gate](#deployment-regression-gate) passes.
The [HR check script](../../../scripts/deployment/check-hr-release.sh) checks employee and onboarding permissions, attendance, appraisal access, payroll calculations, section review, direct payslip guards, worker recovery and concurrent closes.
The script also runs the [Finance boundary check](../../../test/ShikshaMitra.HttpApi.Tests/Infrastructure/Safety/HrPayrollFinanceBoundary_Tests.cs), endpoint inventory, report access after revocation and the payroll register reconciliation.
Separate databases cover payment exceptions, corrections, four settlement boundaries, first-use leave notifications, overlapping leave requests, staff integrity and rehire.
The onboarding, encashment and mixed close checks each use a dedicated fresh school database.
[PayrollMixedClose_Tests](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/PayrollMixedClose_Tests.cs) compares two fixed expected salaries with recovery and manual withholding through preview, lock, retry, payslips, one-row payment pages and full selection.
Keep the independent school acceptance step even when synthetic amounts reconcile.
The workflow checks exercise application finalization, upload policy, leave preview, wage classification and settlement identity.
Run the separate Bug6564 rollback check on its dedicated cluster.
Preserve the existing unit-of-work connection between the identity and employee contexts so that the employee insert sees the new user before the salary failure and both records roll back.
Run the HR domain tests separately for leave allocation, payroll chains, PF bases and ESI calculation.
The script reports a failed check for missing results, skipped tests or failures.
For a local run, build Application.Tests and HttpApi.Tests in Release and supply `PGHOST=127.0.0.1`, `PGUSER`, `PGPASSWORD` and optionally `PGPORT` for a disposable PostgreSQL instance with database creation rights.
Run `bash scripts/deployment/check-hr-release.sh` from the repository root with the PostgreSQL client, Python 3 and pinned SDK available.
Every run creates separate fresh databases and leaves disposal to the owner of the instance.
For tests that issue payslips, use `PayrollTestHelper.CreatePayrollBankForMonthAsync` to fund the school account for the payroll month.
Keep the same account on overlapping close requests and receipt retries.
The funding regression checks rejection of missing and insufficient accounts, then verifies one debit and one additional expense after a successful lock and replay.
[Two monthly closes](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/PayrollCloseReconciliation_Tests.Finance.cs) compare the predetermined net, the latest issued document, the linked expense and the remaining bank balance.
One transfer is confirmed twice with the same key and the other remains pending.
Both months must have exactly one expense.
If the first close fails before the payslip insert, inspect its HTTP response before investigating lock contention.
The concurrent payroll test sends five matching preview requests per school for the same month.
It checks schools with 1,000 and 275 employees, including every preview and register page, foreign run denials and an out-of-range register page.
Use the TRX output from the preview suite to compare p50, p95 and p99 across the six endpoints and both staff counts.

### School payroll acceptance

Keep synthetic fixture results separate from the school's approval of its policies, tax examples and role assignments.
Use two disposable schools with different staff, approvers and funded bank accounts.
Record the month, role, expected result, actual result and owner decision without copying payroll data into test logs.
Never initiate external transfers for these checks.

| Check | Evidence required |
| --- | --- |
| Independent amounts | Agree expected gross, attendance, deductions, employer contributions and net before calculation. Include a joiner, leaver, rehire, salary revision, paid half day, unpaid leave and holiday. |
| Authority | Exercise scoped HR, a section reviewer, the principal, alternate, Accounts and a staff member. Revoke access after review or report creation and repeat the read, decision and download. Check the other school separately. |
| Contention and replay | Overlap first and repeat leave requests with attendance edits and payroll review. Require a single accepted write, a business conflict for the duplicate and no stale issuance. Retry a lost close response with the same bank and key. |
| Tax years | Repeat the final covered and first uncovered months. Require an explicit decision or supported adjustment for each uncovered employee, including increased corrected earnings. |
| Payment | Reconcile issued amounts to the register, retained document and bank expense. Edit a bank account without changing its last digits. Repeat an authorized export and prove no payment was recorded. |
| Exceptions | Reconcile a confirmed, returned, uncertain and incorrectly referenced transfer. Have a different authorized reviewer resolve each hold and repeat the resolution. Verify the original evidence and expense still exist exactly once. |
| Correction | Reissue an unpaid amount, reconcile the signed difference and settle a paid difference in an open period. Stop a net-changing reissue with missing expense or bank links. |

Hold any unexplained difference for HR and Accounts.
For former staff without another payable month, record an owner and an authorized external settlement decision before treating the matter as closed.
Do not manufacture a payable month or a withholding amount to clear a blocker.

### Payroll approval regression

Run the pending-batch regression in `PayrollApprovalPostgres_Tests` with a fresh `PAYROLL_APPROVAL_TEST_POSTGRES` database.
Verify the compact roster on the current assignment and the principal's full combined batch.
Check that a different section, the submitter and an outdated version cannot open the picker.
The [combined review test](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/PayrollCombinedPostgres_Tests.cs) also checks that the response omits net pay.

Run the settings and submission domain tests with `dotnet test test/ShikshaMitra.Domain.Tests --filter 'FullyQualifiedName~PayrollApprovalSettings_Tests|FullyQualifiedName~PayrollSectionReview_Tests'`.
For each HTTP fixture, set the named connection variable securely to a separate new empty loopback PostgreSQL database named `payroll_tests_*`.
Run `dotnet test test/ShikshaMitra.HttpApi.Tests --filter 'FullyQualifiedName~PayrollCombinedPostgres_Tests'` with the fixture name from the table.
The final round submits both section decisions concurrently and retries the same principal command in parallel.
Verify a single principal request for that round, one final notification and one issued payslip per employee.
Check that the fixture ran without skips.
Each issuance fixture uses a funded synthetic school bank account for its payroll year.

`PayrollApprovalPostgres_Tests` compares summary and list reads before and after adding 80 historical decisions with equal timestamps and one incomplete batch.
The incomplete batch stays hidden and each read adds at most ten SELECTs for the second chunk.
Verify a link to a decision on the third page and a 25-row staff response from a 500-person batch.
Both approval page routes accept a zero-based offset and a size from 1 to 100 with a default of 25.
`PayrollCombinedPostgres_Tests` checks section and principal counts, corrections, the summary permission, salary redaction, reviewer role removal and finalizing two staff from a one-row view.

`PayrollSectionReviewerApi_Tests` checks the stage academic year, exact scope and membership removal.
On a fresh loopback PostgreSQL database, `PayrollSectionReviewPostgres_Tests` compares intercepted reads for two and twenty role members split evenly across two sections.
Only matching reviewers should appear and the larger role should add at most one SELECT under the test permission checker.

| Fixture | Connection variable | Checks |
|---|---|---|
| `PayrollCombinedPostgres_Tests` | `PAYROLL_COMBINED_TEST_POSTGRES` | Two sections, unassigned staff classification, salary redaction, blocked direct lock and policy replacement, independent alternate approval, targeted returns, reviewer attribution, notification timing and exact finalization retry |
| `PayrollSectionReviewPostgres_Tests` | `PAYROLL_SECTION_REVIEW_TEST_POSTGRES` | Section-only membership, scope, notices, independent finalization with and without an override reason, rollback and issuance |
| `PayrollApprovalPostgres_Tests` | `PAYROLL_APPROVAL_TEST_POSTGRES` | Principal approval, rollback, replay and review sheet access |
| `PayslipCorrectionApprovalApi_Tests` | `PAYROLL_CORRECTION_APPROVAL_TEST_POSTGRES` | Alternate assignment and persistence, pause, version conflicts, multi-section choices and correction independence |
| `PayslipCorrectionAmounts_Tests` | `PAYROLL_CORRECTION_AMOUNTS_TEST_POSTGRES` | One-off amounts and TDS before and after payment, ESI recalculation, payroll expense and balance, access, retry and simultaneous payment |

### Cross-process payroll and attendance

Set `PAYROLL_MULTIPROCESS_POSTGRES` securely to a fresh empty loopback database named `payroll_tests_*`.
On Linux use a short private temporary directory for both processes because the named pipe uses a Unix socket path under `TMPDIR`.
Run `dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter "FullyQualifiedName~PayrollMultiProcess_Tests" --logger "console;verbosity=detailed"` from the backend root and verify one test passed without skips.
The [coordinator](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/PayrollMultiProcess_Tests.cs) starts a separate test process with the same PostgreSQL database and temporary employee encryption keys.
Each process runs its own ASP.NET Core test host with synthetic authentication.
The [scenario](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/PayrollMultiProcessScenario.cs) races preview requests in two schools, runs a worker on each host, and checks foreign preview denial.
Each of 200 rounds per host requests a rotating page from schools with 1,000 and 275 staff while correcting the same staff attendance record in a third school.
Both processes must reject the stale lock after one changes paid attendance on a reviewed row.
Both hosts submit and retry the same reviewed payroll command, check that further corrections are blocked and verify one receipt, one finalized salary slip and one issued document.
Compare first requests separately from the 400 warm samples per route and school, using the one-second p95 interactive target.
Measurements include the full HTTP response and exclude network transport and real token validation.

### Durable payroll PostgreSQL tests

Use two separate, empty PostgreSQL databases on loopback, each with a name beginning `payroll_tests_`.
Supply their connection strings securely through `PAYROLL_TEST_POSTGRES` and `PAYROLL_WORKFLOW_TEST_POSTGRES`.
The test factories create tables and FullDemo fixtures but never drop, reset, or truncate an existing database.
An already initialized database causes setup to fail, so use fresh disposable databases for each invocation.
These model-created databases test PostgreSQL behavior, not migration upgrade paths.

```powershell
dotnet test test/ShikshaMitra.HttpApi.Tests --filter 'FullyQualifiedName~PayrollPreviewPostgres_Tests|FullyQualifiedName~RunPayrollApi_Tests'
```

`PayrollPreviewPostgres_Tests` covers ten-request deduplication, generation-wide summaries, attendance edits during calculation, stale review and lock rejection, owner-checked lease release and renewal, database-error propagation, abandoned attempts, and bounded retries.
The first-preview regression verifies that a stale staff scope cannot create the ESIC baseline and that an authorized run commits it before capturing its input revision, then reuses it through retry and refresh.
The abandoned-attempt and first-preview cases also check the [worker outcome fields](workflows.md#payroll-preview-worker-timings) for successful, stale, retry and exhausted attempts.
Replaying a terminal success or failure must leave the number of committed outcomes unchanged.
An injected database failure with a throwing log provider checks the retry, the restricted diagnostic fields and W3C trace continuity.
Its performance fixture expands synthetic seeded compensation to 50 and 1,000 scoped employees, executes the real worker, and measures 100 requests per endpoint with four concurrent requests after warmup.
After the rows-only and full register correctness checks, measure the compact register with `includePreview=true` first in the interactive benchmark.
For a slow first page, inspect the page, count and summary plans on a disposable database before refreshing statistics.
Verify that working rows reuse the eligible roster for the selected run without repeatedly scanning staff.
Issued rows still use the full authorized staff query so that a change in eligibility cannot hide an existing payslip.
Each added employee has an effective shift and a full month of canonical school-local punches, with approved half-day leave and matching afternoon punches for every tenth new employee.
The test checks persisted correction evidence, including the approved half-day, and logs worker SELECT counts from the asynchronous EF interceptor.
Settings and academic-year reads must stay at one and two respectively across roster sizes.
The remaining SELECT count includes elapsed-time progress reports.
The fixture adds a deduction for one of 1,000 staff and runs the worker again, checking the changed line, an unaffected net payment, frozen attendance evidence and final employee count.
This recalculation reads shifts once and adjustments twice when no late deductions change.
The run update budget allows start, the final count, completion and one intermediate update per elapsed second.
The late-arrival workflow regression also checks unchanged lines, a changed amount, removal with a manual adjustment present and restoration of the original line ID.
Set `PAYROLL_DIRECT_LOCK_ROSTER=1` on the isolated performance fixture to review and lock a draft and then 51 fresh salary slips from this synthetic roster.
The second lock crosses the 50-person save boundary.
The fixture first changes the last snapshot's original concurrency stamp during the second save.
Check that the failed close leaves the first 50 reviews untouched and creates no payslips, delivery records, receipts or expenses.
Retry the same operation and read the final review stamps, linked bank, expense total and draft identifier in a fresh context.
Keep the verified snapshots and slips tracked through the batch save so the concurrency check still applies without per-person repository updates.
The test separates salary slip, document and input revision reads from total worker commands, repeats each request and checks one document per person, frozen pay, PDF digest and correction roots.
It verifies that a synthetic employee's complete month and approved compensation are read without tracking attendance, revision or line entities.
For a timing comparison, use matching Release builds, processor counts and disposable databases, swap CPU groups between repeats and keep other builds off those groups.
The worker timing excludes fixture setup and request measurements.
The 1,000-employee month follows the 50-employee month in the same test process, so only the first month includes initial worker startup.
Require 50 employees within 15 seconds, 1,000 within 60 seconds, and p95 below one second for preview reuse, status, employee pages, opening register rows and the full register.
For a local capacity run, use a fresh disposable loopback database in `PAYROLL_TEST_POSTGRES` and run only the performance fixture.
The opt-in extension adds October with 5,000 employees and November with 10,000 after the standard gates.
It keeps the one-second interactive budget and scales the worker ceiling at 60 seconds per 1,000 employees.

```bash
PAYROLL_LARGE_ROSTER=1 dotnet test test/ShikshaMitra.HttpApi.Tests -c Release \
  --filter 'FullyQualifiedName~PayrollPreviewPostgres_Tests.Performance_gates_for_50_and_1000' \
  --logger 'console;verbosity=detailed'
```

The concurrent school test exercises duplicate starts, separate workers and cross-school access to the same payroll month.
TestServer exercises PostgreSQL with synthetic authentication and does not measure deployed network or sign-in latency.
Local timings are diagnostic evidence; repeat these gates on the documented staging infrastructure before release.

`RunPayrollApi_Tests` uses `PAYROLL_WORKFLOW_TEST_POSTGRES` and the start/status/result-page contracts, with the reviewed generation explicitly supplied for mutations.
Without the corresponding environment variable, these PostgreSQL tests are skipped, not passed.
The release runner must provide both variables and verify nonzero executed test counts.
An Application Control assembly-load failure may appear as no matching tests with a zero process exit code; treat that as blocked validation, never a pass.

Run `PayrollCloseReconciliation_Tests` alone with a fresh disposable loopback `payroll_tests_*` database in `PAYROLL_REGISTRATION_TEST_POSTGRES`.
It pauses one HTTP close inside payslip issuance until the competing request has retried the same school and month lease.
It checks exact retries, competing operation IDs, two months of ESI and professional tax, advance recovery, receipt visibility, frozen PDF hashes and capture-only email delivery.

Run `FinalSettlementPayroll_Tests` alone with a separate empty loopback `payroll_tests_*` database in `PAYROLL_REHIRE_TEST_POSTGRES`.
It locks a settlement in a month after the exit and checks that only the settlement is paid.
`AttendanceManualCorrectionApi_Tests` covers the manual correction choice in manual attendance, the register, device punches and imports.
Run `LeaveEncashmentPayroll_Tests` alone with a separate empty loopback `payroll_tests_*` database in `PAYROLL_WORKFLOW_TEST_POSTGRES`.
It exercises the year-end preview, repeated finalization, single system adjustment and issued net pay with a future salary revision.
Run `LeaveYearEndSettlementWorkflow_Tests` for missing approved salary, stale review, carry-forward and blocked payroll cases.

Salary-slip fixtures must create effective compensation revisions before calculating permanent earnings.

### Staff appraisal checks

Run `HrUserScopeCertificationGuardrail_Tests` and `HrUserScopeAccess_Tests` in Application.Tests.
Reviewer assignments resolve scopes in one batch through `HrUserScopeAccessService`.
For a restricted reviewer, verify that the subject has a permitted stage in the cycle year even when a board wildcard applies.
Run `StaffAppraisal_Tests` in Domain.Tests and `AppraisalApi_Tests` in HttpApi.Tests alongside the existing pilot and permission consistency suites.
Check denial after revocation, cross-school IDs, draft confidentiality, revision conflicts, weighted scoring and independent resolution.
Set `TEACHER_PILOT_TEST_POSTGRES` to a migrated, disposable loopback database named `teacher_pilot_tests_*` for the concurrency and latency cases.
The fixture creates synthetic schools and persists test records.
On an empty test database, migrate through `20261215120000_AddRoomFloorSortOrder`, apply `20261217014611_AddFormalStaffAppraisals`, reverse to the preceding migration and reapply before loading data.
Never reverse the migration on a populated school because it drops both appraisal tables.
Run `dotnet test test/ShikshaMitra.HttpApi.Tests --filter FullyQualifiedName~AppraisalApi_Tests --logger "console;verbosity=detailed"`.
The concurrency case synchronizes competing SQL writes and requires one success, one HTTP 409, a single committed history and no payroll input revision change.
The load case launches 100-person cycles, then searches and pages 2,300 reviews with four concurrent readers.
Race two additions for the same 101st employee and verify one success, one conflict and 101 distinct reviews.
Compare the SQL command count for 100 staff across ten reviewers against one reviewer with equivalent stage restrictions.
Check that departed subjects retain read-only history without appearing in pending work.
It also measures deadline aggregation and the multi-year report.
Apply the full chain including `20261217041441_CompletePerformanceManagement` before running these tests.
Run `PerformanceMigration_Tests` with `PERFORMANCE_MIGRATION_TEST_POSTGRES` pointing to a fresh, empty loopback `teacher_pilot_tests_*` database.
It upgrades from `AddFormalStaffAppraisals` with and without the old tenant-only index and verifies the unique school-year index after each path.
A missing obsolete index is safe to ignore, but conflicting school-year records must still stop the upgrade.
Each endpoint has a first call, two warmups and 20 measured requests, including HTTP response consumption.
Use the printed command counts and latency percentiles to investigate p95 at or above 1,000 ms.
The test host uses synthetic authentication and real database grants.
Verify OpenIddict login separately with the [frontend authenticated workflow](../../../../Shikshamitra-FE/docs/hr/testing.md).
Grant school permissions deliberately and verify with separate accounts for the subject, reviewer, publisher and resolver.

### Staff development checks

For first use without configuration, self-directed growth and CPD reporting coverage, run `TeacherPerformancePilotApi_Tests`.
The pilot context evaluates the eight actions together against the current principal and uses one school-local year for cohort and staff checks.
The next request must reject a disabled account even if the previous context read succeeded.
The school roster case checks mixed-board enrolment, partial attendance, identical replay, independent review, signed evidence, tenant boundaries and a formula-safe inspection workbook.
The personal routes case checks own attendance, access without payroll operator rights, issued replacement PDF selection and denial for an unlinked or foreign identity.
Run the same fixture with `TEACHER_PILOT_TEST_POSTGRES` pointing to a migrated disposable loopback `teacher_pilot_tests_*` database to exercise production persistence and locks.

Run `TeacherPerformancePilot_Tests` for growth transitions and CPD credit and reversal invariants.
Run `PerformanceLegacyOutcomeAuthorization_Tests` for the exact confidential grant.
Run `TeacherPerformancePilotApi_Tests` for real direct grants and user denials, named mentor reassignment, restricted evidence, CPD reconciliation, pause and retired endpoints.
The environment checks cover synthetic cohort access and writes for the designated Staging tenant, rejection of another configured school, and rejection in Production.
Set `TEACHER_PILOT_TEST_POSTGRES` only for a migrated disposable loopback database named `teacher_pilot_tests_*` to exercise the same API suite on PostgreSQL.
The PostgreSQL cases verify simultaneous first saves, authorization in a second school, and atomic rollback of a change and command receipt when the audit write fails.
Rehearse the migration from the immediately preceding release with the standard EF migration runner and verify the resulting schema against the HTTP workflows.
Rehearse the reverse only before inserting pilot records in the disposable database.
After live writes exist, preserve pilot data during rollback and use the application pause or deployment rollback with the additive schema retained.
Complete role-specific browser checks before live activation.
View permission without employee scope must fail through HTTP before any review or evidence is serialized.

## Attendance delivery and report measurements

Run `AttendanceDeviceEventApi_Tests` and `AutomatedNotificationsApi_Tests` through the HTTP test host.
Run `AttendanceDevicePostgres_Tests`, `AttendanceMailPostgres_Tests`, `AttendanceHistoryPostgres_Tests` and `Concurrent_school_device_bursts` separately with a different empty loopback `payroll_tests_*` database in `PAYROLL_TEST_POSTGRES` for each selection.
Use only the synthetic loopback SMTP capture in the mail fixture.
Run `AttendanceMailQueue_Tests` and `AttendanceMailState_Tests` for payload validation, startup limits, cancellation and retry rules.
The mail fixture replaces the [queue adapter](architecture.md#staff-attendance-email-queue) on a publisher host with a recording queue.
Verify that a full queue pauses scheduling, a later pass respects the configured budget and publication alone leaves the retry pending.
Simulate a school-specific timeout and drop another school's accepted batch to check that polling recovers pending work.
Replay the same batch on two consumers and check that the mailbox receives one copy.
Check provider acceptance, transient and permanent rejection, cancellation and duplicate claims independently of the history screen.
Verify that two workers serve the smaller school while older messages remain in the larger school and that the next window reaches school 101.
The history fixture checks pending items oldest first and failed items newest first at four concurrent readers over 10,000 school messages and 1,000 messages in another school.
Use two hosts and record first requests and warmups separately from the 200 warm samples per filter.
Set `PerformanceDiagnostics__IncludeRequestPhases=true` to separate authentication, endpoint and database timings.
Verify that 100 unreachable recipients with an enabled rule settle without individual address reads and that the eligible email reaches loopback SMTP only once.
Check split punches, retries and the queue after a successful pair.
Compare the device burst SQL and lock counts for concurrent schools, a simultaneous duplicate submission and extra punches after posting.
The default uses ten paired rounds.
Set `HR_ATTENDANCE_DEVICE_SUSTAINED=1` for 100 rounds with 551 staff per school and 200 warm observations per direction.

For the [device checkout test](../../../test/ShikshaMitra.HttpApi.Tests/HR/AttendanceAndLeaves/AttendanceRegisterPostgresCapacity_Tests.Checkout.cs), set `PAYROLL_TEST_POSTGRES` to another empty loopback `payroll_tests_*` database.
Run only this selection in the test process so the EF observer counts only its commands.
Use the same fixture, GC mode, CPU allocation and database connection limits on the baseline and change, with a fresh database each time.

```bash
DOTNET_gcServer=1 dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter 'FullyQualifiedName~Multi_school_device_checkout' --logger 'console;verbosity=detailed'
```

Two in-process hosts share 20 synthetic schools with 551 employees each.
After arrivals and a separate warmup, one and two simulated gates per school each target one person every two seconds.
Compare five-person checkouts for 5, 10 and 20 concurrent schools, including 600 requests at 20 schools.
The 50-person device batches replay through the opposite host and must retain event and batch IDs, applied history and timetable consistency.
Set `HR_ATTENDANCE_DEVICE_OVERLOAD=1` to add five waves of 20 requests 150 ms apart without waiting for earlier replies.
Report this overload separately from paced traffic.
On another empty database set `HR_ATTENDANCE_DEVICE_GATES=100` for a separate gate simulation with 100 schools of 50 employees, ten rounds per gate configuration and five-person replays.
This mode skips the synchronized and overload scenarios.
On a separate empty database set `HR_ATTENDANCE_DEVICE_GATES=3` to measure individual checkouts against two hosts with 20 schools of 500 staff.
After five single-person warmup rounds, run ten rounds at one, two and three gates per school, each gate targeting one person every two seconds.
The test then synchronizes three checkouts per school for ten rounds and verifies stable replay IDs across hosts.
Use `HR_ATTENDANCE_DEVICE_GATES=compare` on a separate empty database to run three readers before two, then three readers at the two-reader rate, one reader and the synchronized waves.
The matched phase uses a three-second interval per reader for 20 punches per second across the same 20 schools.
This controls the offered rate but keeps each reader on its original host.
Compare the per-school range, retries and scheduled p95 as well as the HTTP p95.
The final single-person cycle counts commands separately for a new arrival, a pending replay, a departure that posts attendance and an applied replay.
Use `AttendanceDeviceEventApi_Tests` for multiple readers, conflicting references, self-action, clock changes and extra punches after posting.
Review complete HTTP p50, p95 and p99, the per-school p95 range, maximum dispatch lag, errors, timeouts, successful punches per second, SQL per request, staff locks, process allocations and GC pauses.
With server GC, run a separate allocation comparison using `DOTNET_GCDynamicAdaptationMode=0` for both builds.
The process allocation counter moved backwards during an adaptive run, so the fixture omits per-phase allocation estimates by default on server GC.
Fixed-heap runs include both hosts and the load generator and can have different pause and latency behavior.
Keep those results separate from ordinary runtime timings.
GC overlap records the process pause counter change during each checkout, including any paced retry delay.
Concurrent requests can overlap the same pause, so never sum those samples.
School lock statement p95 times each payroll revision upsert including database work and any waiting.
EF commit timings measure completed transactions across the test process, including both receipt and posting for an ordinary checkout.
The lock and commit percentiles describe individual operations and cannot be added to each other or to request percentiles.
Compare commit spikes with PostgreSQL transaction log waits and host CPU, memory and I/O pressure before drawing conclusions about reader counts.
Use PostgreSQL lock logs on the disposable cluster to distinguish waits from execution and record admission delays separately when profiling.
Synchronized rounds wait for all replies.
Each paced gate waits only for its own previous reply and honors `Retry-After` on 429 or 503 for up to three retries of the original event.
Scheduled p95 includes dispatch lag and retry time.
Check that lag, retry counts and successful throughput before assuming the offered rate was sustained.
Record synthetic authentication, shared runtime and background contention as limits when interpreting the one-second p95 target.

Run `Attendance_workbook_batches_staff_checks_and_preserves_confirmed_rows` alone with a separate empty loopback `PAYROLL_TEST_POSTGRES`.
It sends an Excel workbook through preview and confirmation, rejects reused preview tokens, then checks a 100-person whole-day integration in another school.
Compare command counts separately for preview, confirmation and the integration.
Run `AttendanceImportApi_Tests` to check that a confirmed file absence blocks the teacher and replacing it with Present clears that block.
Run `AttendanceDeviceAdmission_Tests` for queue limits, FIFO admission, cancellation and permit recovery.
The two-host PostgreSQL device test injects a database capacity error after event receipt and retries on the other host.
It also verifies that an ordinary checkout creates one entry writer and one pair writer without activating late-penalty reconciliation.
The arrival and applied replay require none of these services.
For an on-time working day, the activation check expects one staff holiday reader and no register lookup reader or absence window resolver across arrival, checkout and replay.
The late arrival also resolves the holiday reader used to check earlier work.
Run `AttendanceRegisterLookupPerformance_Tests` to verify the shared payroll and day-lock query, lock precedence and register calendar reads.
Use `AttendanceSchoolClockApi_Tests` for grace periods and backdated penalties and `AttendanceImportApi_Tests` for timetable updates after file imports.
An ordinary staff session should not construct the student portal enforcement service for any of these requests.
Run `StudentPortalLoginApi_Tests` for the corresponding portal session restrictions.
When profiling saves, use `LibraryReceivingEvidenceIntegrity_Tests` to verify detection of implicit edits and restoration of the original EF change tracking setting on both success and rejection.

Run `Completed_insights_count_corrections_and_plans_without_reading_private_evidence` with a freshly migrated loopback `teacher_pilot_tests_*` database in `TEACHER_PILOT_TEST_POSTGRES`.
The test covers 2,300 completed appraisals including 1,150 corrected ratings and completed plans.
Collect cold and warm timings separately and check that the insights queries select no narrative evidence or workflow JSON.
Run `Onboarding_column_pages_should_bound_application_reads_as_the_school_grows` with an empty disposable loopback `reporting_tests_*` database in `HR_REPORTING_TEST_POSTGRES`.
The fixture checks 500, 2,000 and 10,000 synthetic applications at two concurrent HTTP requests, including deep pages.
Use detailed console output to compare elapsed milliseconds, average process allocations and reads touching the applications table.
The eligible population, filtered count and requested page should take at most three application reads per request.
Run `HrOperationalTableQuery_UnitTests`, `HrOperationalTableQueryApi_Tests` and `EmployeeOnboardingPermissionApi_Tests` for comparison semantics, workbook parity, tenant isolation and school scope.

Run `Filtered_page_should_bound_allocations_and_preserve_stable_ties_across_batches` with a separate disposable `reporting_tests_*` database in `HR_REPORTING_TEST_POSTGRES`.
It checks filtered paging over 10,000 rows and compares all 6,666 matching codes in both sorted and source order in the downloaded workbooks.
It verifies that EF tracks at most ten output pages at a save and that an interruption on the second batch rolls back the first.
Set `HR_REPORTING_WIDE=1` for 60,000 source rows and 40,000 matches across six exported columns.
This variant forces collection before the job and at the first output save to sample the managed heap delta.
Use detailed console logging to measure source reads, elapsed time and process allocations.
Run `HrReportingSortedExport_Tests` and `HrReportingWorkbook_Tests` in the application project to verify on-demand projection, typed ties across sorted batches and large workbook round trips.
Distinguish total allocations from live heap samples and peak process memory.

### Investigating slow device commits

Run `PayrollSchoolLockPostgres_Tests` with its own empty loopback `PAYROLL_TEST_POSTGRES`.
It checks initial insertion, competing writers, rollback and whether the school row was replaced for device and payroll callers.
After the timed gate runs, the single-person cycle compares the school row version and the payroll month revision before and after arrival, posting and replays.
Only posting should change the month revision.

Keep synchronous commit, full-page writes and fsync enabled.
On a disposable PostgreSQL 18 cluster, sample [wait events](https://www.postgresql.org/docs/18/monitoring-stats.html) and compare WAL writes and fsync time in `pg_stat_io` with `track_wal_io_timing` enabled.
Record checkpoint times and disk queue depth on the same timeline.
Compare server-side COMMIT durations with the client measurements.
Run a small independent logged insert and commit on another connection, both before and during the HTTP workload.
Compare with a separate scratch file flush on the same filesystem to identify shared storage delays.
Keep SQL text, parameters, identities and connection strings out of the results.

Use `pg_stat_statements` deltas scoped to the disposable database to compare calls, affected rows, WAL records, full-page images and WAL bytes for the school lock.
Separate the lock from real revision changes and separate seeding and warmup from timed requests.
On an existing school, zero rows updated by the device lock is expected.
A row lock can still generate WAL, and fewer WAL bytes do not guarantee a faster storage flush.

### HR event notification checks

The first payroll close can create missing school notification defaults inside its transaction.
Resolving the payslip template schema must not construct delivery adapters or schedulers for other modules.
Run the [HR catalogue checks](../../../test/ShikshaMitra.Application.Tests/HR/Notifications/HrNotificationCatalogue_Tests.cs) and the [academic source checks](../../../test/ShikshaMitra.Application.Tests/Academic/Notifications/AcademicNotificationSourceCoverage_Tests.cs) when changing this path.
Keep the live source and recipient checks when recording a notification.
When adding a source, declare its immutable event keys once and register the source in [NotificationSourceRegistration](../../../src/ShikshaMitra.Application/Communication/Notifications/NotificationSourceRegistration.cs).
The [registration tests](../../../test/ShikshaMitra.Application.Tests/Communication/Notifications/NotificationSourceRegistration_Tests.cs) check that discovery needs no business services and that each selected source loads in the current scope.
Run `PayrollCloseReconciliation_Tests` on a fresh host and compare the first and second `payroll.payslip.notification.capture.duration` samples.
This histogram on the `ShikshaMitra.HR.Payroll` meter measures seconds spent writing an issuance or correction notification after recipient selection, including failed attempts.
An exact retry must return its existing receipt without another capture.
Keep the full request duration separate because it also includes review, issuance and reconciliation.

Exercise concurrent first actions and rollback before initializing rules.
Check school isolation, filtered history totals, a rejected attendance retry and refusal of uncertain or stale requests.
Verify that concurrent test email requests with one request ID produce one loopback message and observe the operator cooldown.

Run `HrNotificationDeliveryApi_Tests` with `HR_NOTIFICATION_TEST_POSTGRES` set to its own empty loopback `payroll_tests_*` database.
The fixture uses stored permission grants, runs delivery without a signed-in user and captures email on loopback SMTP.
It covers recipients, another school, missing scope, exited and disabled staff, rollback, retries, disabled events, email opt-in and the leave reminder.
The settings cases check all-event initialization, overlapping edits, stale-batch rollback, removed rules, invalid channels and one accepted email across two worker passes.
On a provisioned school, the full catalogue uses one template metadata query and at most 18 intercepted EF commands for an in-app save.
The command budget excludes direct database locks and first-time provisioning.
An unavailable template must reject the entire batch.
The bulk case compares the SQL commands for 100 and 1,000 issued payslips.
Run `HrNotificationCatalogue_Tests` in the application test project to check the wording and allowed variables for every event.
The public application case also submits the real form and rolls it back when its notice cannot be stored.
The leave, appraisal and payroll suites check that each business action records its notice once.
The application test host does not open transactions, so wrap an action that records a notice in `WithTransactionalUnitOfWorkAsync`.
Filter captured notices by source ID when a test shares its school with others.

### Payment contract and query regression

[SalaryPaymentContract_Tests](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/SalaryPaymentContract_Tests.cs) uses the application MVC serializer and rejects unknown fields or changed outcome codes in the [versioned examples](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/salary-payments.v1.json).
Use synthetic values only.
Run `node scripts/hr/sync-salary-payment-contract.mjs --check` in the sibling frontend checkout.
Regenerate with `--write` only after reviewing the contract on both sides.
Run the frontend salary payment contract test and TypeScript checks against that generated file.

Set `SALARY_PAYMENT_BENCHMARK=1` for 50 pairs of simultaneous reads at each of 100, 500 and 1,000 staff.
Check the 25-row response, command and row bounds, monthly totals, filtered exports, independent actor and selection checks before interpreting timings.
Measure ordinary and masked-column queries separately.
Compare percentiles under similar load and retain the slower runs.

### Salary payment checks

Run `SalaryPaymentPostgres_Tests` with `PAYROLL_SALARY_PAYMENT_TEST_POSTGRES` set to its own empty loopback `payroll_tests_*` database.
It covers permissions, another school, sheet contents, audit events, retries, competing requests and 1,000 copied payslips in addition to six staff.
Changing account digits while retaining the same last four must invalidate the prior review.
Also compare the overview before a returned transfer, while it is under review and after independent resolution.
The issued expense must remain unchanged throughout.
Set `SALARY_PAYMENT_ARTIFACTS` to a private folder to keep the synthetic workbook for a visual check.
Run `SalaryPaymentRules_Tests` in the application test project for the bank detail rules.

### Attendance export regression

Run `Export_preserves_school_clocks_and_gives_other_schools_a_turn` with `HR_ATTENDANCE_EXPORT_TEST_POSTGRES` set to a separate empty loopback `payroll_tests_*` database.
The fixture uses two synthetic schools, overlapping staff codes, different owners, a custom weekend and a 280-day period.
It checks queue admission, cancellation, the next school's turn, isolation, summary counts, nine detail columns, descending staff codes, ascending dates and school-local punches.
The grouped detail read must return punch evidence without attaching attendance entities to the change tracker.
For warm comparisons, prime summary, expanded days, job status and file download separately before measuring each route.
Compare process CPU, allocated bytes and response percentiles with identical data and concurrency.
Keep workbook validation outside the timed requests and check the last page for stale rows or cells.
Set `HR_ATTENDANCE_EXPORT_WIDE=1` for 200 staff, 40,000 marked days and 56,000 eligible staff-dates before the Present filter.
Use a new database for each run.
For [cold startup measurements](../../common/testing/api-performance-diagnostics.md#cold-startup), start fresh processes for the first sorted download, the first grouped register read and the first worker job.
Use a previously generated file for the download and a warmed submitting API for the worker test.
Include model construction in process costs even when the host reports ready earlier.
Run `StartupModel_Tests` against the concrete context to cover ABP extra property conversion, school filters and key generation.
Run `ApiRequestTiming_Tests` to check service activation, scope disposal and timing.
Check that the PostgreSQL listener scans on subscription and wakes again on a committed submission.
The test logs dispatch time separately from workbook assertions.
Run `Workbook_blocks_rollback_together_and_expire_with_the_run` with the disposable reporting database above to check rollback, detached blocks and retention.
It forces a PostgreSQL serialization failure at commit after writing the workbook, checks for leftover blocks before retry and verifies the second attempt publishes one complete file.
It also checks for one database read per block, rejection of another school and failure on a missing block.
Keep the default ABP PostgreSQL provider in reporting fixtures.
Set the disposable connection through ABP options and register interceptors with `PreConfigure` so the blob context can reuse the report transaction.
Measure download response headers and completion separately on both the direct report and table routes.
Compare repeated requests without forced collections and record allocated bytes separately from process working set.
When measuring API memory during queue tests, repeat with a separate worker and record each host independently.
For a queue comparison, start one and then two worker hosts on the same disposable database.
Submit four large jobs from one school followed by a small job from another while reading the second school's grouped register.
Check per-school overlap, waiting time, read latency, active connections and saved file contents separately.
Measure process memory in a separate worker when comparing resource use, since the test host also seeds data and opens the workbook.

### Device checkout SQL breakdown

Use the warm five-person checkout above with one school-wide operator, five distinct staff, one school date, default policies, a shared linked calendar, on-time punches and mail disabled.
The counts below compare [the previous checkout](https://github.com/gyanmirai/Shikshamitra-BE/pull/1139) with the same path after reducing repeated reads.
Numbers in the first column are EF command ordinals from a separate trace with one request in flight.
Each command can contain several SQL statements.
Transaction control and time spent waiting before a command starts are outside this count.

| Previous commands | Purpose | Before | After |
| --- | --- | ---: | ---: |
| 1, 2 | Check active tenant and caller account | 2 | 2 |
| 3-5, 14-16, 49-51 | Check operator roles, reporting hierarchy and grants at receipt, posting and final read | 9 | 4 |
| 6-8, 17-19 | Lock the school, read the revision, verify shared routing and HR availability in each write transaction | 6 | 4 |
| 9, 26 | Read the school time zone at receipt and posting | 2 | 2 |
| 10-13 | Match staff IDs and login links, find duplicate event IDs, save raw events, identify days with peers | 4 | 4 |
| 20-25, 41 | Exclude self, read peer punches, lock staff in order, protect existing marks, load staff and shifts, recheck self | 7 | 6 |
| 27-34 | Resolve school year, groups, membership history, assignments and payroll, attendance, leave and work calendar policies | 8 | 6 |
| 35-40 | Check calendar overrides and central holidays, salary slips and payroll snapshots, day locks and independent school holidays | 6 | 4 |
| 42-45 | Check the integration receipt, approved leave, later punches for penalties and timetable availability | 4 | 4 |
| 46-48 | Advance the payroll month revision, check notification rules and flush related writes | 3 | 3 |
| 52 | Read the committed receipts for the caller's school | 1 | 1 |
| Total | Complete HTTP request | 52 | 40 |

Command 12 inserted five raw events.
Command 48 grouped five attendance inserts, ten event updates, one batch and five audit rows.
The operator check now also runs against current grants inside the posting workflow after locking staff.
Direct or role-based whole-school grants avoid loading the reporting tree.
Admins and inherited or narrower scopes still go through full resolution when that check does not succeed.
The two school locks remain, with no separate reads of unused revision values.
The second self check uses staff loaded without tracking under the employee locks.
Each time zone read now requests only that setting.
When no active assignment could apply on that date, the attendance writer skips group and history reads.
Dated group or employee assignments can require an additional candidate check and full resolution.
The calendar check now covers one date, including moved and excluded overrides, and the payroll lookup combines both lock sources with locked snapshots taking priority.
Multiple dates, calendars, exceptions, late adjustments, configured delivery and retries can all change the count.

Run `AttendanceRegisterLookupPerformance_Tests`, `Attendance_page_matches_detailed_resolution` and `PermissionConsistencyApi_Tests` for the lock, calendar, policy and grant cases.
Keep diagnostics separate from timings and avoid recording SQL parameters, school data or operator IDs.

### Single-person checkout

The reader or connector supplies an employee ID after matching the person.
The single-person test measures the full HTTP request through committed attendance and the last permission check.
For the same on-time checkout, [#1144](https://github.com/gyanmirai/Shikshamitra-BE/pull/1144) reduced the original 41 commands to 36.
After [#1151](https://github.com/gyanmirai/Shikshamitra-BE/pull/1151) the PostgreSQL test host uses the application's split-query configuration.
The baseline at `9851b2a83` issued four additional commands for two school routing reads, employee documents and leave rules.
This also took a warm pending replay from seven to eight commands, exceeding its original budget.
[#1153](https://github.com/gyanmirai/Shikshamitra-BE/pull/1153) aligned the budgets with that baseline.
The optimized path now allows at most 30 commands for a completed checkout, nine for an unpaired punch and seven for its warmed replay.
The sustained five-person departure check again requires fewer than 44 commands per request on average.

| Commands at `37de0a755` | Work in order | At `9851b2a83` | Current |
| --- | --- | ---: | ---: |
| 1-3 | Check school activity, user account and school-wide access | 3 | 3 |
| 4-6 | Lock school, check HR availability and database routing, read school time zone | 4 | 3 |
| 7-8 | Check employee, operator link, prior reference and peer, then store the raw punch | 2 | 2 |
| 9-11 | Recheck access, acquire posting lock and verify school availability and routing again | 4 | 3 |
| 12-13 | Match event and peers, exclude self and lock employee | 2 | 2 |
| 14-16, 31 | Check existing mark, load employee snapshot and dated shift, check later punches | 5 | 1 |
| 17 | Verify school time zone again | 1 | 1 |
| 18-19 | Resolve school year and check for policy assignments | 2 | 1 |
| 20-23 | Read default payroll, attendance and leave policies, rules and shared work calendar | 5 | 2 |
| 24-25 | Check calendar exceptions and recheck the operator grant under lock | 2 | 2 |
| 26-27 | Check finalized slips, locked payroll snapshots and day locks | 2 | 1 |
| 28-30 | Check school holidays, integration receipt and approved leave | 3 | 3 |
| 32-34 | Read timetable availability, advance payroll revision and check notification settings | 3 | 3 |
| 35 | Save one mark, both event outcomes, one import batch and one audit row | 1 | 1 |
| 36 | Verify caller access before returning the applied receipt | 1 | 1 |
| Total | One paired checkout | 40 | 29 |

Each school check reads the single tenant and its database routes together.
The locked employee query retains the required school role without reading documents or unrelated personal fields.
Use `Excess_punches_stay_in_review_while_complete_pairs_apply_once` to check the projection and the ambiguous-pair and replay outcomes.
Leave rules load only with active defaults for the selected year.
Missing shifts, existing marks, employee or group policies, later complete punches and enabled notifications can change the count.
Run the attendance page cases in `HrPolicyAppService_Tests`, `AttendanceRegisterLookupPerformance_Tests`, `AttendanceDeviceEventApi_Tests`, `AttendanceSchoolClockApi_Tests` and the PostgreSQL device and school availability tests.

The receipt read combines the employee login, prior reference and presence of a peer on the recorded school date.
Posting reads the requested event, its peers and operator relationship together under the school lock.
Only a committed applied result can omit the final ledger read.
An unpaired first punch used eight commands, and a warm retry of a lone pending or already applied punch used seven.
The payroll write guard reads published school holidays and included calendar ranges together.
Only candidate days need staff and policy resolution.
Run `Ordinary_workday_checks_both_holiday_sources_once_without_loading_staff_or_policies` alongside the calendar fallback and shared holiday tests.
Keep school and host admission waits separate from SQL execution when comparing simultaneous requests.
To distinguish school lock contention from load, repeat the same synchronized traffic with each school's readers on one host and then split them across both hosts.

## Payroll calculations and delivery

Run `EmployeePayrollApi_Tests` for the permission matrix and masked reads, and `PayrollContractBoundary_Tests` for decimal serialization and overlapping ranges across jurisdictions.
Use `SalarySummaryApi_Tests` for preview and saved-state parity and `SalaryTemplatePreviewProof_Tests` for separate service providers sharing an encrypted key ring.
The `ProtectEmployeeDataAndScopePayrollMonths` migration requires empty employee, payroll detail and issued document tables in both directions.
Use a fresh disposable database for migration tests.

### CTC protection checks

Run `PayrollSalaryProtectionTests` for period proration, PF rounding, ESIC coverage, one-time amounts, and unsolvable earning allocations.
Run the protection migration cases in `CompensationRevisionApi_Tests` for direct-service authorization, signed preview, stale revisions, locked payroll, and idempotent apply.
Run `Ctc_protection_rebalances_partial_month_after_pf_change_and_requires_fresh_review` against a disposable loopback PostgreSQL database through `PAYROLL_WORKFLOW_TEST_POSTGRES`.

### Final calculation audit matrix

| Scenario | Permanent regression coverage |
| --- | --- |
| Monthly salary and CTC, including the INR 10,000 examples | SalaryTemplateCalculator_Tests |
| Twelve CTC budgets, with and without PF, crossed with zero, one, half-month and full attendance | SalaryTemplateCalculator_Tests.Ctc_boundaries_reconcile_with_payroll_and_never_exceed_monthly_budget |
| Full-month quote reconciles with actual payroll; school cost never exceeds the monthly budget | SalaryTemplateCalculator_Tests |
| Standard/disability ceilings, employee-share exemption including one paisa above the boundary, exclusion add-back and rounding | EsiStatutoryCalculator_Tests |
| Generated overtime with ESIC on/off, above-ceiling employees and exclusion add-back | SalarySlipAppService_Tests and EsiStatutoryCalculator_Tests |
| Custom earning names cannot impersonate generated overtime | EsiStatutoryCalculator_Tests |
| Manual earning adjustments can be classified; other tenants, months and deductions stay outside the catalog | EsiPayrollWorkflowApi_Tests |
| Readiness summaries report the same genuine blockers as locking; missing identifiers remain non-blocking with calculated contributions | PayrollReadinessProjector_Tests and EsiPayrollWorkflowApi_Tests |
| Whole-month exceptions, leap years, invalid ranges and continuity period boundaries | EsiCorrectness_Tests and EsiStatutoryCalculator_Tests |
| Current/future recalculation, retries, stale edits and immutable earlier/locked payroll | EsiConfigurationResolution_Tests and EsiConfigurationPostgres_Tests |
| Earlier finalization, later calculation and locking overlap in both transaction orderings | EsiPayrollWorkflowPostgres_Tests |

Gross-based component fixtures must leave their component dependency ID empty.
Do not weaken the validator to accept contradictory gross and component-based dependencies.

Check authorization at HTTP and direct service boundaries.
Exercise stale previews, exact retries, concurrent lock and settlement, correction history, partial delivery and a revoked requester.
Verify that only one committed issuance exists and that sensitive data stays out of logs.
Use capture-only transport for delivery tests.
See [payslip acceptance](references/payslip-design.md) for artifact, evidence and delivery requirements.

## Deployment regression gate

Check `SecurityReleaseWorkflow_Tests` when reviewing the release gate.
The deployment contract expects the security and HR checks to run locally and staging deployment to stay manual.
Main-branch pushes only build and publish the Release output.
The manual staging run repeats the build before migration and deployment, so confirm the local security, HR and startup regression results first.
Run the startup regression tests with `dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter "FullyQualifiedName~OpenIddictCertificateStore_Tests"`.
For populated HR protection upgrades, complete the [coordinated migration procedure](references/employee-field-protection.md#upgrade-populated-hr-storage) before starting the normal manual staging deployment. The migrator retains its maintenance safeguard.
Deployment must stop if an unknown non-empty migration history cannot be reconciled with the current baseline.
The migration bridge accepts only the validated legacy baseline and verifies the required baseline tables and folded admission fields before adding the current baseline alias.
The default leave-policy migration fails if duplicate active defaults already exist and then installs the tenant-and-academic-year uniqueness guard.

Attendance time-only values are stored as a stable zero-offset wall clock.
Payroll late-arrival grace comparisons use the recorded school clock when available.
Historical records without a school clock use the UTC projection of the zero-offset wall clock.
Run the AttendanceSchoolClockApi_Tests and LeaveManagementApi_Tests HTTP suites under both UTC and Asia/Kolkata.
Verify the same arrival, penalty and date validation for clock-only, dated, offset and midnight-crossing punches.
Verify that stale or ambiguous account links deny access to requests, balances, exports and cancellations.
`PayrollLateArrivalOffset_Tests` covers zero, positive, and negative reader offsets at and immediately after the grace boundary; `RunPayrollApi_Tests` verifies the persisted PostgreSQL workflow and obsolete unlocked-row cleanup.
Payroll overtime calculations use the canonical UTC wall-clock projection so the result cannot change with the host machine time zone or daylight-saving offset.
`AttendanceRegisterAdjustmentMapper_Tests` and `PayrollRunItemPreview_Tests` are mandatory deployment tests for this contract.

## Acceptance gates

Each HR change should satisfy these gates:

| Gate | Pass condition |
|---|---|
| Product behavior | [product.md](./product.md) still matches the shipped behavior |
| API behavior | [api.md](./api.md) names the changed endpoint family, permission, and partial status |
| Architecture | [architecture.md](./architecture.md) still points to the correct source ownership |
| Workflow | [workflows.md](./workflows.md) describes the end-to-end effect |
| Tests | Focused tests prove the changed behavior or the handoff names the remaining risk |
| Docs | HR docs validation passes |

Use [frontend validation](https://github.com/gyanmirai/Shikshamitra-FE/blob/main/docs/hr/testing.md) for signed-in routes and permission checks.
Record outstanding provider, migration, worker and browser checks with the release evidence.

## Local payslip browser verification

Use three new disposable loopback `payroll_tests_*` PostgreSQL databases, one per sequence below.
Point `PAYROLL_PROCESS_TEST_POSTGRES` at the current sequence's database for all browser fixture modes.
Run each [browser fixture](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/PayslipBrowserFixture_Tests.cs) mode in its own process by setting `PAYSLIP_BROWSER_FIXTURE` and filtering `dotnet test test/ShikshaMitra.HttpApi.Tests -c Release` to the corresponding method.
Keep credentials, PDF captures and JSON reports in a private ignored directory.
Use trusted localhost HTTPS, payroll preview workers, automatic email off and capture-only transport.

For each document or matrix database, generate two independent, disposable 32-byte random keys and encode each in Base64.
Set `PAYSLIP_BROWSER_HR_KEY` and `PAYSLIP_BROWSER_LOOKUP_KEY` for the seed test and every subsequent fixture process for that database.
Set `PAYSLIP_BROWSER_FIXTURE=seed-browser` for the seed test, then switch to the indicated mode for each fixture.
Run the local API with [employee field protection](./references/employee-field-protection.md) key ID 1 and the same encryption and lookup values respectively.
Keep the keys out of the frontend and discard them with the disposable database.
Ordinary test runs generate new keys per process and cannot reopen the protected records from a separate seed process.

1. On the empty migration database, run `verify-runtime-migration-guard` alone.
   Run the strict design-time snapshot check in a separate process using `MigrationHistoryPreservation_Tests.Certificate_design_migration_generates_additive_scripts_and_matches_current_model` in `ShikshaMitra.EntityFrameworkCore.Tests`.
2. On the document database, point `PAYROLL_REGISTRATION_TEST_POSTGRES` there and run `PayslipDocumentApi_Tests` to issue the paid source.
   Set `PAYSLIP_WORKER_CHILD_ARTIFACTS` to the capture directory and run `prepare-history-employee`, then `prepare-settlement-target`.
   Run `create-synthetic-identity` with `PAYSLIP_BROWSER_FIXTURE_OUTPUT` pointing to a new private file.
   Run `prepare-synthetic-login-client` with a unique `PAYSLIP_BROWSER_CLIENT_ID` prefixed by `payslip-browser-client-` and a random `PAYSLIP_BROWSER_CLIENT_SECRET` of at least 32 characters.
   Sign in to the local app with that client and identity and check delivery history for the second employee.
   On the paid `Test_PayslipDocument_` employee, issue two document replacements to reach revision 4 and correct one present working day to full-day leave.
   Recalculate, review and apply the settlement to the next month, then recalculate that month's payroll and review and lock only this employee.
   Set `PAYSLIP_BROWSER_VERIFY_OUTPUT` to a new report path and run `verify-settlement-result`.
3. On the matrix database, point `PAYROLL_PAYSLIP_MATRIX_TEST_POSTGRES` there and run `PayslipDocumentPayrollMatrix_Tests`.
   Repeat the synthetic identity and client setup with separate outputs and sign in against this database.
   Record payment for `Test_PayslipMatrix_partial_`, restore its unpaid working day to present and apply the reviewed arrears to the next month before adding target attendance.
   Set `PAYSLIP_BROWSER_SETTLEMENT_EMPLOYEE` to that employee's ID and `PAYSLIP_BROWSER_SETTLEMENT_MONTH` to the target `yyyy-MM`, then run `prepare-settlement-attendance` exactly once.

## HR review regression checks

Run `EmployeeIntegrityPostgres_Tests` and `PolicyWritesPostgres_Tests` separately, each with its own empty loopback `PAYROLL_TEST_POSTGRES` database named `payroll_tests_*`.
Concurrent reporting changes must keep the hierarchy acyclic and duplicate PAN and Aadhaar saves must return a validation error.
Use `ReportingManagerApi_Tests` to check that the next request sees a committed transfer without waiting for a cache timeout.
Competing policy assignments must produce one accepted save.
Check that moving an assignment or retiring a competing override includes locked months lost from the previous coverage.
Run `CalendarPayrollImpactApi_Tests` to check unrelated holiday edits, stable holiday IDs and locked dates.

Run `EmployeeUploadQuotaPostgres_Tests` against its own empty disposable loopback `PAYROLL_TEST_POSTGRES` database.
Two test hosts share an address and must reject two of 32 simultaneous invalid submissions.
Use a separate empty database for `EmployeeApplicationFinalizationPostgres_Tests`.
Check the fragment and token header, no-store responses, invalid and duplicate submissions and audit parameter removal.

Run `Concurrent_device_submissions_share_one_receipt_and_keep_timetable_in_sync` with a fresh loopback `payroll_tests_*` database in `HR_ATTENDANCE_DEVICE_TEST_POSTGRES`.
Verify duplicate device submissions cannot undo an intervening correction.
Run `LeaveYearEndSettlementPreviewWorker_Tests` with an invalid school time zone and an isolated preview failure.
Verify other schools and years continue independently and the next pass can retry the failure.

For `Bulk_attendance_reuses_staff_and_policy_reads_and_locks_the_shift_set_once`, set `HR_ATTENDANCE_BULK_TEST_POSTGRES` to an empty disposable loopback database named `payroll_tests_*`.
Use a fresh database for each run.
The HTTP request saves late arrivals for 100 employees and checks the saved count, bounded staff and policy reads and a single employee lock query.
Compare SQL counts and elapsed time separately.

Test administrator self-edits with and without a reason, non-administrator edits, and operator imports that include the caller.
Correct an earlier late arrival and verify the later penalty changes or the full operation rolls back when a dependent day is locked.
Check that revealing a full bank account generates an audit event without any account values.
Use an ineffective ESIC policy for one employee and verify the other employee remains reviewable.
Run `HrReportingPostgres_Tests` on a separate disposable database to exercise missing pages, cross-page downloads and expired file removal.

Use a new disposable loopback database for each PostgreSQL class.
Use a payroll operator whose login is independent of the staff being reviewed.
Review a mixed batch with one unmarked scheduled day and confirm that no row changes.
Enter an explicit presence or absence for the missing day, recalculate, then review and lock.
An approved leave replaces only the units it covers.
A scheduled half-day with half a day of unpaid leave must deduct half a unit with or without a mark.
A calendar or manual basis credits rest days once and deducts scheduled shortfalls.
When all scheduled units are explicitly absent or unpaid, no base salary accrues for rest days.
For partial employment, the base is proportional to employed calendar days before subtracting shortfalls.
Corrections use the employment window captured at issue.

Compare a linked calendar with an explicit exclusion and a manual calendar.
A new central holiday should affect linked calendars unless overridden.
If a central closure is still required by a payroll calendar, align the calendar before generating payroll.
Check the same dates with manual, file and device attendance.
Approve and cancel leave spanning a locked payroll month and verify both requests fail without changing the balance.

Edit the PF code STD-PF and check that hyphens are accepted.
Check the effective capped schedule and reject unavailable rules and nonstandard caps below the statutory ceiling.
See [Ministry of Labour FAQ 121](https://www.labour.gov.in/static/uploads/2026/11/da640b1558a315e81e22ce5ac12f463f.pdf#page=25).
Use `PfWagePeriod_Tests` for the first-time, existing capped and existing higher-wage transition examples.
Run `SalaryTdsCalculator_Tests` and `RunPayrollApi_Tests.Salary_Tds_rejects_incorrect_amounts_and_duplicate_monthly_postings` to check tax boundaries, final-month reconciliation and server verification.
Run `SalaryTdsReview_Tests` and `RunPayrollApi_Tests.Missing_tds_blocks_locking_until_tds_is_added_or_a_reason_is_recorded` to check the salary estimate, the lock block and both ways to clear it.
Run `PublicEmployeeApplicationLogProtection_Tests` to check adjustment audit redaction.

Change an account through the payroll contract, details and profile routes.
Verify one employee_bank event per actual change, with no full account, routing, holder, branch or bank values in the audit.
Only a school-wide payroll auditor with salary structure read access should retrieve the event.

## Payroll protection, school dates and report streaming

Run `HrStatutoryProtectionMigration_Tests` with `HR_STATUTORY_MIGRATION_TEST_POSTGRES` set to a new disposable loopback database named `payroll_tests_*`.
Verify rejection without maintenance confirmation, rollback of a failed conversion and tenant-bound round trips before enabling the upgrade.
Use separate disposable databases for `RunPayrollApi_Tests` with `PAYROLL_WORKFLOW_TEST_POSTGRES` and `HrReportingPostgres_Tests` with `HR_REPORTING_TEST_POSTGRES`.
The former exercises a synthetic revision and year rollover.
The latter checks stable results, paging, exports and retention.
`HrReportingStream_Tests` covers the population ceiling, stable external merges and cancellation.
`HrSchoolClock_Tests` checks two school time zones at one UTC instant and rejection of invalid settings.
