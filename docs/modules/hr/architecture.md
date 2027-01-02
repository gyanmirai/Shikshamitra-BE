---
module: hr
domain: architecture
content_type: Reference
status: canonical
updated_on: 2027-01-02
owner: backend-team
audience: humans-and-agents
---

# Locate HR backend code

Start with `EmployeeBasicInfoInput` and `EmployeeBasicInfoValidator` for shared employee fields.
`EmployeeManager.Creation.cs` and `EmployeeManager.Update.cs` own the distinct write paths.
`PayrollComponentMapping` handles calculation bases and apply modes for earnings and deductions.
Contracts define data transfer objects, application services orchestrate workflows, domain objects enforce business rules, and EF Core owns persistence.

Employee directory reads apply visibility and filters, page in the database, then project display scalars through `EmployeeSearchProjection.Summary` before materialization.
[EmployeeDirectoryDbContext](../../../src/ShikshaMitra.EntityFrameworkCore/EntityFrameworkCore/EmployeeDirectoryDbContext.cs) owns read-only staff and scope queries.
Use the same provider for an employee query and its assignment subquery so the database can enforce visibility before paging.
Business queries such as HR notification recipients join staff to the generic user and role repositories on the main context.
[AuthenticationDbContext](../../../src/ShikshaMitra.EntityFrameworkCore/EntityFrameworkCore/AuthenticationDbContext.cs) serves identity and login checks independently of staff reads.
Both contexts use the same school connection and unit of work as the main application context, which owns migrations.
The directory and picker use [EmployeeSearchVisibilityService](../../../src/ShikshaMitra.Application/HR/Employees/Search/EmployeeSearchVisibilityService.cs) after the Staff View check.
When the signed-in school matches the current school, an active account with a current school-wide user or role assignment can read that school's non-deleted staff without loading the reporting tree.
All other cases use the existing scope resolver for administrator, inherited, stage and self visibility.
A short first page or a nonempty short final page determines the exact total without a separate count.
Full pages and empty pages past the first still query the total.
The reader resolves effective shifts for the returned staff on the school date without joining the static shift reference.
This avoids loading employee documents, work experience, bank details, and complete role or shift entities for directory rows.
Organization names are enriched in a batch for the returned page, with the existing tenant and UserScope filters preserved.

Onboarding list reads count and page the existing tenant-filtered application query, then select `EmployeeApplicationListProjection.Item` before materialization. Only summary scalars and work-assignment arrays are read; personal/family/additional JSON snapshots, work history, tokens and the tracked application graph are excluded. Display formatting runs over those projected values. Detail/public/finalization readers retain their full snapshots and existing authorization paths.

The staff profile ID reader keeps the existing employee-access check, then projects only the existing details contract and enriches organization labels. It avoids a second detailed employee read and discarded family rows; the authorization check retains its own required data access. Document reads likewise keep existing authorization, use targeted scalar metadata for the selected document or checklist definition page, and leave mutation-oriented managers unchanged.

Attendance register lock lookup projects requested distinct lock dates in one query and reuses that result for page rows and summaries. Central holiday overlap is filtered before materialization. Report history authorizes its already-loaded run entities through the same tenant/owner, captured-access and interrupted-work recovery checks used by direct ID reads; it does not introduce an authorization cache.

Attendance import preview and confirmation share the tenant-qualified cache key and staff eligibility projection.
Confirmation rechecks scope and staleness under the payroll write fence, then loads full attendance entities only for the validated replacement IDs.
Preview, confirmation and whole-day integrations lock employee rows in one ordered statement under the school fence.
They load policy inputs and shifts by school date, lazily read earlier late punches and carry earlier rows forward in date order.
Confirmation rebuilds these inputs independently of preview.
It synchronizes attendance-owned timetable blocks for every confirmed row, including full-day absences and replacements with Present.
It leaves blocks from other sources intact.

Device submissions commit raw events before trying to post pairs.
The pairing transaction checks for existing marks under the school and employee locks and shares its day data and locks with the integration writer.
Marks, import rows, receipts and event outcomes commit together for each successful posting transaction.
Retry with the same event IDs after a failure between commits.

For a single valid event, the receipt transaction reads the employee login link, existing provider reference and presence of another punch together under the school lock.
The peer check uses the stored school date on replay and considers all providers so conflicting punches still reach review.
After acquiring the school lock again, posting looks up the target event, its peers and the operator's employee link together.
Three rows are sufficient to rule out a unique pair.
The employee lock and the later self-action check still guard the actual mark.
Under that lock, the posting query reads current staff and dated shifts and checks for an existing mark and later complete punches in the same month.
Only a single-date device insert with no later complete punches can omit the follow-up search for late penalties.
Attendance pages check assignment candidates with the school year and load unambiguous defaults with their work calendars.
Missing or duplicate defaults use the normal resolver to preserve validation errors.

For grouped attendance with `includeDays=false`, the first eligible request uses the regular EF model if it is ready or selects the smaller summary model for the lifetime of the host.
Only the model choice is shared.
On multicore hosts [startup preparation](../../../src/ShikshaMitra.HttpApi.Host/Diagnostics/HrReadActivationWarmup.cs) builds the register model alongside the regular model, independently of the salary editor.
Single-core hosts keep the sequential model preparation after the listener starts.
Activation prepares the school access and register services before the larger editor dependency graphs.
After the listener starts on multicore hosts, MVC prepares the session, year list, scope hierarchy and grouped register action descriptors and binders without invoking them.
The summary runs in a read-only unit of work with the same school and soft-delete filters.
Each request checks current access and resolves the authorized roster before computing totals or paging.
For school-wide summaries and single-employee expansions without a single stage filter, the [register lookup](../../../src/ShikshaMitra.Application/HR/AttendanceAndLeaves/AttendanceRegister/AttendanceRegisterLookupReader.cs) checks assigned stages against the selected year through their visible medium and board in one directory query.
The same query returns stage labels for those assignments so the page can display them without another lookup.
Once live access and requested stages are verified, these year-scoped school-wide reads use the register context for employee and assignment projections.
Restricted requests still use the HR scope query and its assignment filters.
Staff without a matching stage remain eligible for the unfiltered roster, and a punch can supply a stage only if it still matches the live assignments and filters.
After the summary model is selected, expanding a single employee reuses its read-only mappings for attendance, approved leave and dated shifts.
With request phase diagnostics enabled, only a GET to the grouped register adds the [attendance intervals](../../../src/ShikshaMitra.Application/HR/AttendanceAndLeaves/AttendanceRegister/RegisterReadDiagnostics.cs) to Server-Timing.
Each att- duration runs from the preceding recorded boundary, with entry measured from API request timing start.
They overlap the app and database totals.
An omitted phase has no separate measurement.
No employee, permission, school, policy or filter values are recorded.
The expansion checks live access again and reads the current school time zone.
In the register's read-only unit, an active unrestricted assignment for the current school covers the entire reporting hierarchy.
Without that proof the register resolves full user scope.
The [detail policy reader](../../../src/ShikshaMitra.EntityFrameworkCore/HR/AttendanceAndLeaves/EfCoreAttendanceRegisterPolicyReader.cs) can check one employee when the school has a verified shared holiday calendar or the requested dates contain no published school holiday or included calendar override.
It requires one covering year and one active default attendance policy with an active calendar in that year.
The check includes every active group assignment and every direct assignment for the selected employee through payroll month end.
When all those assignments use the default attendance policy ID, the register reads its weekly schedule and timing rules directly.
With shared holidays and competing policies, the register uses the authorized roster entry to evaluate dated assignments.
It reads the assigned groups' rule-based employee rules, the selected employee's membership and later membership changes, including changes after the register period.
The same dated membership and assignment precedence used for capture select each day's policy and weekly schedule.
Ambiguous defaults, invalid references or competing policies without shared holidays retain the full resolver.
No policy or employee result is reused across requests.
Whole-roster detail, detail before model selection, ungrouped requests and calls inside a transaction retain the regular context.
The [register reader](../../../src/ShikshaMitra.Application/HR/AttendanceAndLeaves/AttendanceRegister/AttendanceRegisterReader.Grouped.cs) resolves the timing service only for detailed rows.
Shared summaries avoid constructing the dated capture resolver unless an incomplete present mark needs an individual decision.
Stage labels alone do not activate the fallback holiday reader or its employee repository.
The [calendar plans](../../../src/ShikshaMitra.EntityFrameworkCore/HR/AttendanceAndLeaves/EfCoreAttendanceSummaryCalendarReader.cs) include assigned policies and linked or snapshot holidays.
On the compact model, plan preparation also translates the selected employee, full punch and policy queries with placeholders.
Preparation never reads school data.

The summary checks for one covering school year through payroll month end and unambiguous active defaults for attendance, payroll and leave.
Attendance and payroll must share an active default calendar without payroll overrides.
The [grouped register calendar reader](../../../src/ShikshaMitra.EntityFrameworkCore/HR/AttendanceAndLeaves/EfCoreAttendanceSummaryCalendarReader.cs) checks each distinct combination of assigned policies, including assignments that apply for only part of the period through payroll month end.
An explicit leave policy must be active in the same school and year.
The calendar check verifies this in the assignment query without loading leave rules.
Attendance and payroll calendars must be active, agree on every requested holiday date and name and have no applicable payroll override.
If capture modes differ, the summary still resolves incomplete present marks by employee and punch date.
A moved or excluded holiday suppresses the original date only on the calendar that defines the override.
The comparison runs on each summary request after roster authorization.
It reads only the assigned policy fields needed to compare calendars, check overrides and validate weekly schedules.
For staff eligible throughout the period, the summary counts shared holidays and day locks once per month.
Employees requiring daily filtering retain their own holiday rows.
Other configurations use the existing resolver, including its validation of incomplete policy data.

`AttendanceLockReader` serves register and write checks without loading report calendars or stage names.
The payroll check reads finalized slips, locked snapshots and day locks together, preserving payroll, future-date and day-lock error order.
The write guard still checks staff holidays on every posting.
The pair writer checks for a payroll workday exception only when the attendance calendar marks the date off.
Late history and absence windows load only when needed, while a Present mark still checks for timetable blocks to cancel.
After commit, a one-event submission can return its terminal applied receipt once the caller's school and access have been rechecked.
Mutable results and multi-event submissions still read back the ledger.

The host admits authenticated device writes before tenant resolution and reservation of the request unit of work.
The authenticated school claim selects a queue only.
Tenant activity, account checks, permissions and HR scope still apply after admission.
Each API process admits one device write per school, with eight waiting per school, then up to `Attendance:DeviceConcurrency` active writes across schools (default 12), with 64 waiting for host capacity.
Both queues use oldest-first admission and share a three-second wait budget.
Waiting consumes no attendance transaction or employee lock.
These limits apply independently on each host.
Budget database connections across all hosts, workers and non-device traffic before raising the limit.
The database fences still serialize competing writers across hosts.
For device receipts and posting at PostgreSQL Read Committed, the school revision upsert creates a missing row or locks the existing row without replacing it.
PostgreSQL evaluates the [conflict update condition](https://www.postgresql.org/docs/18/sql-insert.html#SQL-ON-CONFLICT) after locking the row.
Keep the conflict update for other callers and isolation levels.
For example, changing payroll approval settings must replace the row so a waiting Repeatable Read submission detects its stale snapshot.
Posting a mark still advances the corresponding payroll month revision in the same transaction.

For a single valid device punch the school-locked receipt lookup checks for another event on that staff day before insertion.
The receipt transaction saves its new row at completion.
Batch receipts flush new rows before querying which days have multiple events.
Both paths commit raw events before attempting attendance in a separate transaction.
Device posting passes its locked day to the integration writer.
The locked employee snapshot keeps the school, login, employment dates, status and all inputs used by employee group rules.
Keep the required role join scoped to the employee's school and resolve the shift from the dated assignment.
The device read excludes the optional current shift, documents, bank details and identity numbers.
The integration writer loads days itself only for file imports.
It runs late-penalty reconciliation for files and for device days with later punches.
Resolve editor, stage and leave services when the corresponding checks run.
Each authorization check still reads current access.

Payroll previews calculate asynchronously and keep versioned results.
The monthly register, preview start and status resolve current eligibility from the same narrow lifecycle projection.
The worker loads attendance, reviews and approved compensation as read-only inputs so payroll writes do not revisit a month of unchanged source records.
For payroll and year-end settlements the latest approved revision is selected by employee, effective month and revision number.
The employee lookup uses the existing tenant and employee index and excludes future revisions.
Interactive salary template previews project a single approved revision in the database using the same ordering.
Only after selecting that row does the calculator compare the quote, template version, ESI assignment and overrides to decide whether to reuse the saved gross.
An older matching quote cannot replace a newer approved change.
If the employee has no statutory profile for that month, the preview reuses the selected revision's PF setting.
PF membership still considers prior approved and superseded revisions, projecting only employee IDs and calculation snapshots for that check.
New snapshots enter the existing unit of work as a batch, while updates retain the locked and reviewed row checks.
Page reads project only the review and lock fields from the mutable snapshot alongside each versioned result.
The register pages saved facts first and loads only details from the sources present on that page.
Its `rowsOnly=true` mode returns saved staff identity, payable days, net pay, and locked state in `registerRows`.
This mode uses the same scope, criteria, and pagination and skips the detailed evidence and total count queries.
Issued history and salary documents do not recompute payroll.
A staff salary estimate is a live read of effective compensation and statutory setup, not an issued result.


## HR entry and academic selection

The HR header reads academic year metadata alongside the signed-in user's scope hierarchy with `yearsOnly=true`.
This projection retains the full hierarchy's year IDs after tenant, user and access checks and returns no child grants.
Board and medium choices still require the full hierarchy.
The register can return the latest preview and the last completed register from one scoped eligibility calculation.
See the [HR API contract](api.md) for the distinction between current and completed payroll.

## Trace changes across workflows

| Change | Start here | Check before release |
| --- | --- | --- |
| Staff visibility | `EmployeeSearchReader` applies visibility and filters before projection and paging. | Compare directory, import and payroll membership for the same actor and date. |
| Attendance import | `AttendanceImportConfirmWorkflow` checks preview ownership, scope and payroll locks before writing. | Revoke an assignment after preview and confirm the write fails. |
| Leave approval | `LeaveRequestActionWorkflow` checks the actor, working days and remaining balance before invalidating unlocked payroll reviews. | Recalculate the affected employees and reject the stale review. |
| Monthly payroll | `PayrollPreviewRunAppService` reads the register and starts work for `PayrollPreviewBackgroundJob`. | Check the input revision, employee scope and month lease before publication. |
| Direct lock | `PayrollLockReceipts` binds the operation to tenant, actor and request fingerprint. | Retry the identical request and reject reuse with different evidence. |
| Staff development | `ProfessionalManagementAppService` owns template and cycle entry points, with reviews and contributions together in `.Reviews.cs`. | Check review access before reading observations, adding evidence or saving an outcome. |

See [workflow rules](./workflows.md) for user actions and [release checks](./testing.md#hr-release-checks) for executable coverage.

## Layer map

Use this table to find the right source path:

| Layer | Path | Responsibility |
|---|---|---|
| Contracts | `src/ShikshaMitra.Application.Contracts/HR/**` | Data transfer objects, app-service interfaces, validators, and contract enums |
| Application | `src/ShikshaMitra.Application/HR/**` | Workflow orchestration, authorization checks, projections, exports, PDFs, and events |
| Domain | `src/ShikshaMitra.Domain/HR/**` | Aggregates, entities, managers, services, repositories, and invariants |
| Shared domain | `src/ShikshaMitra.Domain.Shared/HR/**` | Shared enums, constants, error codes, and event transfer objects |
| EF Core | `src/ShikshaMitra.EntityFrameworkCore/HR/**` | Entity configuration, repositories, query implementations, and migrations |
| HTTP API | `src/ShikshaMitra.HttpApi/Controllers/HR/**` | Thin controllers and HTTP-facing contract mapping |
| Tests | `test/ShikshaMitra.*.Tests/HR/**` | Domain, application, API, and smoke coverage |

## Domain subsystems

HR source paths are organized by subsystem:

| Subsystem | Main source area | Owns |
|---|---|---|
| Dashboard | `HR/Dashboard` | Scoped operational module reader, separate staff reader, shared daily classification, batch calendar resolution, and separate attendance/payroll previews |
| Employees | `HR/Employees` | Employee aggregate, profile, documents, status, reporting, payroll details, and search |
| Attendance and leaves | `HR/AttendanceAndLeaves` | Attendance facts, leave requests, leave policies, evaluation runs, and leave balances |
| Payroll | `HR/Payroll` | Payroll settings, salary structures, payroll run, attendance imports, and salary slips |
| Calendar | `HR/Calendar` | HR events, holidays, event types, holiday types, and calendar views |
| Policies | `HR/Policies` | Work calendar, attendance policy, payroll policy, assignments, impact, versions, and audit |
| Formal staff appraisals | `HR/ProfessionalManagement/AppraisalAccess`, `AppraisalAppService`, `AppraisalCycle`, `StaffAppraisal` | Tenant-qualified cycle key, pinned staff and account IDs, revision concurrency, immutable rubric and original ratings, action history |
| Staff development | `HR/ProfessionalManagement/TeacherPerformancePilot*` | Annual development records, optional coaching and CPD with exact grants, canonical employee scope, tenant-qualified records and current participant checks |
| Reports | `HR/Reports` | Report catalog, options, preview, export, and history |

The HR source files group related workflows such as payroll review and issuance, captured report results, and onboarding finalization.
Related partial files keep the same service registration and authorization boundary.
Dashboard requests take one timestamp from the application clock for the selected school date and generated timestamp.
Operational dashboards project only the employee fields needed for workforce counts, group rules, eligibility and staff display.
The overview can reuse that authorized population for its seven-day window, applying joining and exit dates separately from today's workforce count.
It also takes the month's payroll staff from that population, because both start from the same scoped staff query and apply the same payroll month rule.
Without staff access it reads the payroll staff separately.
The overview's permission and administrator checks share one live role read that ends with the request.
For the selected year, the overview verifies current setup access and reads the saved status only if its revision and expiry are valid.
Only an explicit setup check needs the full year, role, shift, policy and payroll configuration readers.
The [dashboard query](../../../src/ShikshaMitra.EntityFrameworkCore/HR/Dashboard/EfCoreHRDashboardQuery.cs) reads policies and work calendars without tracking and groups onboarding statuses in SQL.
Attendance-only requests still obtain their own scoped population.
The dashboard calendar reads years with their active attendance and payroll policies in one query, and the calendars of those policies with their holidays in another.
It loads groups only for active group assignments that apply between the first requested date and the end of the last payroll month, with just the staff rules and staff members that decide membership.
`StaffHolidayReader` holds the rule that payroll can keep a day off open, and the attendance register and the dashboard calendar both use it.
The dashboard calendar asks it only about people whose own payroll calendar works a day that their attendance calendar has off, so other requests load no payroll rules.
Those reads depend on the number of payroll policies and months involved, not on the number of staff.
`PayrollCycleReader` supplies the staff counts of the HR overview and the payroll overview, so both pages place each person in the same step.
It counts the calculated rows in SQL by issue codes, review and submission, and never loads saved calculation JSON.
Only `PayrollOverviewAppService` reads amounts, after checking the permission for each one.
`LeaveTeamOverviewReader` supplies the leave figures of both overviews from the leave list's staff scopes.
It counts pending and reviewed requests as waiting for a decision, like the undecided leave check before payroll locks.
Only the team page also reads the waiting list and the staff count.
Attendance and leave read approved leave separately, because attendance follows the staff scope and leave follows the leave list's scopes.
The team overview endpoint has its own small service, because building the leave request workflows took longer than the read itself.
Attendance departments and staff lists come from the rows already classified for the selected date and add no query.
The request-local attendance assignment index checks direct assignments before eligible groups and resolves ties by priority, latest effective date and then ascending ID.
The daily staff page reuses the same shift snapshot for filtering and display.
Manual attendance reads load the scoped day without constructing save or payroll write services.
Saves, imports and day locks retain their existing write checks.
Name, staff code, teaching and department filters narrow the scoped staff before shift, stage and attendance reads.
The two dashboards and daily staff page project only the attendance fields used for classification, duplicate resolution and displayed punches.
They retain the most recently changed mark per employee and day, break ties by ascending ID and flag conflicting statuses.
Slow overview section warnings record the section name and elapsed milliseconds without staff details or filters.
Queries that explicitly require a tenant predicate use the tenant ID captured for that operation.

## Staff attendance email queue

The attendance transaction writes eligible messages to `NotificationInfo` through `ShikshaMitraDbContext.AttendanceMail.cs`.
The caller waits for the database commit only.
With background workers enabled, `AttendanceMailWorker` rotates through schools and offers bounded batches to `IAttendanceMailQueue`.
The built-in adapter runs the consumer on the background worker and awaits completion, keeping PostgreSQL as the only durable queue.

| Per worker setting | Default | Range | Controls |
| --- | ---: | ---: | --- |
| `AttendanceMail__MaxMessagesPerPass` | 100 | 1 to 100 | Total requested claims across all schools per pass |
| `AttendanceMail__MaxConcurrency` | 4 | 1 to 4 | Concurrent queue calls and, with the built-in adapter, concurrent deliveries |

Invalid limits fail startup.
Each batch requests up to ten rows for one school due by a UTC cutoff.
`AttendanceMailBatchHandler` opens a fresh scope, applies the school and caps the cutoff at the consumer's current time.
`AttendanceMailDispatcher` owns eligibility, claim and [delivery outcomes](api.md#staff-attendance-email).
Database claims remain authoritative when two consumers receive the same batch.

### Connecting a broker later

Register a thread-safe `IAttendanceMailQueue` implementation in place of the local adapter and route received batches to `AttendanceMailBatchHandler.HandleAsync`.
Use a trusted, access-controlled queue and serialize only `SchoolId`, `CutoffUtc` and `Limit`.
Keep the database poller for recovery and bound or coalesce outstanding requests per school because polling can request the same pending work again.
Return false when the queue is full so the scheduler stops offering new batches and waits 15 seconds before polling again.
Already running batches may finish.
Queue acceptance leaves the delivery status unchanged until a consumer claims the work.
Limit consumer concurrency separately and acknowledge after the handler completes.
An expired send with unknown provider acceptance requires manual review.

## Implementation rules

Follow these rules when changing HR:

| Rule | Why it matters |
|---|---|
| Keep controllers thin | Business behavior belongs in application services or domain services |
| Keep domain rules server-side | Frontend validation cannot protect data integrity |
| Enforce permissions on the backend | Hidden UI controls do not secure APIs |
| Preserve tenant isolation | HR data must not leak across schools |
| Use transactions for coupled writes | Employee, attendance, leave, and payroll updates must not partially apply |
| Serialize earning-component dependency mutations | A tenant-level PostgreSQL transaction advisory lock protects the active acyclic graph across application instances |
| Keep payroll snapshots auditable | Salary slips must explain the policy basis used at lock time |
| Capture immutable report results | Background generation materializes tenant-owned row chunks inside a repeatable-read transaction; pagination and exports use only those chunks |
| Update docs with behavior changes | HR docs are part of the handoff contract |

## Payroll precision and review scope

Payroll amounts remain decimal through the register, correction, settlement and salary slip contracts.
Pay element amounts use two decimal places and percentages use six.
Monthly tax reads group effective rules by jurisdiction once per batch and resolve them using each approved salary revision.

Attendance and adjustment changes affect the employee’s payroll month within the current school.
Shared payroll inputs still require recalculation.
On successful publication, [review continuity](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollReviewContinuity.cs) checks the source school, academic year, scope and calculation version.
It compares protected evidence over the employee, register, daily attendance, correction basis and bank details before retaining the reviewer and timestamp.
Missing or changed evidence requires a fresh review.
A new preview alone never submits, approves or locks payroll.

### Monthly register and issuance

Request `compact=true&includePreview=true` for the table and the current scoped calculation in one request.
An active or failed run can differ from the successful run supplying the rows.
Progress, command retries and explicit run links still use the status endpoint.
When a calculation clears a prior review in the same scope and year, it records the affected identities on the published run.
Only currently visible and pending rows contribute to the review-again count.
A new review removes that person from the count without changing the stored calculation.

Review commands resolve only their own workflow.
Direct locking uses the snapshots already checked by the preview guard for initial preconditions.
It still verifies live submission evidence before requesting [Finance funding](../finance/architecture.md#category-and-bank-routing) and issuing payslips.

### Combined approval cycles

[Approval settings](../../../src/ShikshaMitra.Domain/HR/Payroll/RunPayroll/Aggregates/PayrollApprovalSettings.cs) store the school mode and section routes, with the optional alternate in the existing aggregate extra properties.
[Approval history](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollSubmissionHistory.cs) loads matching batch rows together.
The [reader](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollSubmissionReader.cs) applies current role, scope and evidence checks and supplies the review sheet.
[Command receipts](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollSubmissionJournal.cs) recheck the current reader before returning stored decisions.
Neither operation constructs the [issuance service](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollSubmissionIssuance.cs).
[Routing](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollSubmissionRouting.cs) creates a consolidated submission and its section submissions under the payroll lock.
The cycle identifier, selected sections, review evidence and returned employee identifiers use the existing submission extra properties.
[Review decisions](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollSubmissionCycles.cs) move existing employee claims to the consolidated submission as sections clear.
Resubmission replaces the waiting submission, preserving the cycle history and checking employee evidence and section assignments before reusing completed reviews.
The final approver must approve current evidence before issuance.
Upgrade every API and worker reading approval settings before enabling the combined mode, so all instances enforce the new states.

### Multiple API and worker instances

Use the same [employee encryption keys](references/employee-field-protection.md) and ASP.NET Core Data Protection key ring on every replica.
Template previews, review continuity, review sheets and submission evidence must be readable on a different worker.
Set `DataProtection__SharedDirectory` to the absolute path of an existing shared, access-controlled directory and `DataProtection__ApplicationName` to the same environment-specific name on every replica.
Use `DataProtection__CertificatePath` for an absolute path to the same private RSA certificate in PFX format on each machine, with `DataProtection__CertificatePassword` from the secret store.
Keep the certificate outside the shared directory.
Back up the keys and certificate separately and retain decryption capability during rotation.
A partial configuration prevents startup.
Without these settings ASP.NET Core uses its normal single-host defaults.
See [Microsoft key storage guidance](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview).

## Notification capture during HR writes

[HrNotificationRuntime](../../../src/ShikshaMitra.Application/HR/Notifications/HrNotificationRuntime.cs) uses the HR catalogue with the shared notification planner and writer.
This avoids constructing other modules' event catalogues and schedulers under the school lock.
First-use template validation uses the same HR definitions as settings.
Default creation, leave submission and notification capture still commit or roll back together.
Register each new HR source once in the [shared routes](../../../src/ShikshaMitra.Application/Communication/Notifications/NotificationSourceRegistration.cs).
[Catalogue tests](../../../test/ShikshaMitra.Application.Tests/HR/Notifications/HrNotificationCatalogue_Tests.cs) check that every HR event has one route.
Only the selected source is constructed in the current scope.

## Payroll calculation and funding

[PayrollSnapshotRefresher](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollSnapshotRefresher.cs) coordinates publication, including the revision check.
[PayrollSnapshotCalculator](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollSnapshotCalculator.cs) composes the period inputs, compensation, attendance and adjustment decisions, row construction and retained evidence.
Use the same calculation path for reviewed previews and approval decisions.
The [approved leave resolver](../../../src/ShikshaMitra.Domain/HR/Payroll/Services/PayrollApprovedLeaveResolver.cs) clips approved leave to the inclusive first and last calendar dates of the payroll month.
The repository filters and projects the stored `StartDateOnly` and `EndDateOnly` values so the host time zone cannot move a leave day into another date or month.
[PayrollFinanceFunding](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollFinanceFunding.cs) maps school context, public funding options and the links on an issued slip to [Finance's versioned contract](../finance/architecture.md#payroll-funding).
Both direct and principal issuance obtain authorization before generating documents.
A direct run posts only the net of the issued subset, while an independent approval requires the complete batch.
Reissuing an unpaid linked slip adjusts the original expense by the signed difference.
If the bank or expense link is missing, keep the old slip in force until Accounts can reconcile it.
Recording a transfer is separate from booking that expense.
[Month coverage](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollMonthCoverageReader.cs) keeps the original issuance locked while a transfer is under review.
The overview uses the same scoped settlement rows for counts and amounts.
Held amounts stay in issued net and are excluded from both confirmed payments and new payment instructions.
Counts-only dashboard reads omit net salary, and the prior five trend months use one grouped database query.

## Workflow ownership

The employee application service authorizes the entry point and delegates to an invitation, submission, file or finalization operation.
The invitation store serializes invitation changes and the access checks bind each submission to its school and application.
Finalization writes the employee, policy assignments and salary within the same unit of work.
Keep welcome messages and other deferred effects behind successful completion.
A retry reads the finalization receipt instead of provisioning a second employee.

Leave settlement reads and calculations cannot depend on posting.
The calculator resolves balances and entitlements, then the domain allocation rule splits carry-forward, encashment and lapse.
Scope the read batch to the resolver that actually serves each staff lookup.
Opening a cache on another transient instance will repeat policy queries inside the payroll lock.
The draft store owns persistence and the workflow checks current evidence and independent review before the poster writes leave movements.

Payroll submission history, creation and decisions are separate operations.
The transaction owner serializes by payroll month.
The decision path checks current authority, request evidence and expected version before changing a pending batch.
Only the issuance path can fund and lock it.
Keep the authorization check ahead of replay.
Opening a summary or paging staff cannot initiate a decision or limit its coverage.
The [return roster](../../../src/ShikshaMitra.Application/HR/Payroll/RunPayroll/PayrollReturnRosterReader.cs) verifies one whole batch and reuses its evidence to project staff and section labels.
The operator receives no amounts or attendance details from this read.
The return command still verifies current authority, version and evidence under the month lock.
The [ownership tests](../../../test/ShikshaMitra.HttpApi.Tests/Infrastructure/Safety/HrWorkflowOwnership_Tests.cs) count constructor inputs and deferred services across complete types, including partial declarations.

The preview job retains the principal, lease and transaction boundary.
The attempt checks, publication and progress or failure reporting have independent owners.
The lock workflow checks authority and handles receipts before preparation and issuance.
Preparing a lock cannot commit funding.
The correction service keeps authorization and transactional interception on its endpoints.
History reads require neither a calculator nor the funding graph.
Reissue and settlement share one calculator and load the original evidence through the source reader.

### Evidence for calculations and corrections

Resolve wage treatment at the beginning of the pay month for salary templates, impact previews and payroll.
Keep the effective rows for preview fingerprinting before overlaying a draft.
An editable template has no approved salary revision.
The template composer therefore requires an effective school treatment for each earning.
Selecting Basic in a draft cannot classify it or use a later month to clear an earlier review.
Respect explicit component references and approved Basic or DA semantics when resolving dependencies.
Freeze the classification version, semantic type, treatment and component or source identity on newly calculated lines.
A correction must retain the original earning treatment even if the current component has changed.
Paid settlements compare the recurring component, temporary adjustment or statutory scheme rather than matching display text.
Ambiguous evidence requires review.
Only unversioned withholding history may use the historical deduction name as evidence.

### Salary payment reads

Resolve authorized current documents, status and month totals under one consistent snapshot.
The provider query reads the last exception separately from the last confirmed transfer.
An open dispute belongs in review even if a previous transfer was recorded.
Apply normal filters, ordering, a deterministic tie break and pagination before hydrating bank and correction details.
Explicit protected-column criteria require scanning matching candidates to compare masked values.
Keep those comparisons separate from ordinary page reads.
For an export with protected criteria, reuse the ordered matching IDs only within the same serializable capture for this school, operator and query.
Recheck the current permission and staff scope before releasing the result.
Workbook selection and recording always recheck the currently authorized documents under the payroll lock.

## Payroll dependency graph

The [salary template read store](../../../src/ShikshaMitra.EntityFrameworkCore/HR/Payroll/Templates/EfCoreSalaryTemplateReadStore.cs) reads the component catalog and template lists in the current ABP unit of work with tenant filters and no tracking.
The [application service](../../../src/ShikshaMitra.Application/HR/Payroll/Templates/SalaryTemplateAppService.Queries.cs) checks permission before resolving the store and owns the mapping and setup rules.
Keep tracked template and version repositories available for writes and detailed reads.
Earning component and Professional Tax lists skip the mutation workflow and payroll invalidation dependencies.

Salary history evaluates readiness against the scoped revisions and lines already read, using the school date and live ESIC rules.
The activation check skips account changes, settlement and library clearance services.
Status changes still recheck readiness under the lifecycle lock.
The [ESIC configuration resolver](../../../src/ShikshaMitra.Domain/HR/Payroll/Statutory/Services/EsiPayrollConfigurationResolver.cs) reads the school's ordered history without tracking for settings and selects only the latest active version effective by the requested month for calculations.
The effective version stays tracked so a same-month save can supersede it in the current transaction.
An empty result triggers a check for existing configuration before creating the default under the payroll revision lock.
A month before the school's first version therefore stays unconfigured.
The ESIC preview shares the month's compensation and statutory profiles across eligibility and enrollment checks.
Staff attention uses the same eligibility rules and saved calculation inputs with scoped employee IDs, omitting employee rows, totals and preview fingerprinting.
The [compensation reader](../../../src/ShikshaMitra.EntityFrameworkCore/HR/Payroll/Compensation/EfCorePayrollCompensationReadStore.cs) selects the latest approved revision effective for that month and reads temporary additions only for those employees.
Gross pay reads use the same revision selection.
The [statutory read store](../../../src/ShikshaMitra.EntityFrameworkCore/HR/Payroll/Statutory/EfCorePayrollStatutoryReadStore.cs) selects contribution evidence from prior slips, locked payroll and applied corrections without loading unrelated documents or bank data.
Approval summaries check current access to the complete batch and resolve the detail reader only when needed.
Reading payslip settings leaves upload, PDF generation and payroll revision locks to the actions that require them.
The [host](../../../src/ShikshaMitra.HttpApi.Host/Diagnostics/HrReadActivationWarmup.cs) prepares the register timing reader directly after the Library services in a disposable scope.
The manual attendance service loads on demand and reads capture rules without constructing the full payroll policy resolver.
Salary editor and statutory service preparation follows register timing on multicore hosts and runs after admissions on single-core hosts.
This prepares proxy types without running any school operation, retaining employee data or blocking readiness.
On multi-core hosts the regular EF model also prepares thirteen asynchronous statutory query plans, including configuration history, effective version selection and contribution continuity, and four compensation plans for history, approved revisions, lines and temporary components.
The [salary editor GET actions](../../../src/ShikshaMitra.HttpApi/Controllers/HR/SalaryEditorReadAttribute.cs) opt into a separate nontransactional unit of work with [read-only mappings](../../../src/ShikshaMitra.EntityFrameworkCore/EntityFrameworkCore/DbContextPartials/ShikshaMitraDbContext.SalaryEditor.cs).
Those mappings reuse the staff directory, payroll configurations and tenant filters and reject changes.
Write actions continue to use the regular context.
After the host starts, the editor model prepares the same payroll plans on multi-core hosts plus the active salary template list, [staff details](../../../src/ShikshaMitra.Application/HR/Employees/PersonalInfo/EmployeeProfileProjection.cs) and [employee access projection](../../../src/ShikshaMitra.EntityFrameworkCore/HR/Employees/EfCoreEmployeeRepository.TenantIdentity.cs).
The host initializes the editor response contracts with MVC's serializer settings using an empty staff DTO.
Staff scope and activation checks read identity, ownership, status and joining date fields while retaining live permission, tenant and stage checks.
Activation uses the effective compensation plan and shares the enrollment read between profile and ESIC resolution.
The statutory profile editor selects only the distinct locked and issued months when determining the next editable month.
Preparation disposes the query enumerators before reading a row, and the request supplies the current school, month and scoped employee IDs.
Measure [API startup](../../common/testing/api-performance-diagnostics.md#application-startup-and-metadata), editor visits immediately after sign-in, saved sessions after restart and repeat visits separately.

Active earning-component dependencies are a tenant-scoped acyclic graph.
Create, update, activate, deactivate, and confirmed delete operations serialize graph validation and persistence with one PostgreSQL transaction advisory lock per tenant.
Read [ADR-005](../../architecture/decisions/005-earning-component-dependency-serialization.md) before changing earning-component dependency validation or mutation boundaries.

## Policy architecture

Work calendar policy, attendance policy, payroll policy, and policy assignment share a common resolution model.
Read [references/policy-architecture.md](./references/policy-architecture.md) before changing payroll basis, attendance expectation, holiday impact, or employee policy override behavior.

## Permission mapping

Backend permission constants are canonical.
Read [references/permissions.md](./references/permissions.md) before changing frontend permission names or adding server authorization.

## Non-canonical material

Do not restore generated contract exports or old planning docs under `docs/`.
Use current source paths and the six canonical module pages instead.

## Enrollment and salary document evidence

`EmployeeStatutoryProfileVersion` is the audited, tenant-owned effective enrollment aggregate.
`EmployeeStatutoryProfileResolver` batches profile reads and retains legacy read projections.
`PayrollSchemeApplication.Decide` is shared by quotes and payroll to distinguish reference amounts from applied amounts.
`EmployeeStatutoryProfileAppService` serializes changes through the existing payroll fence and invalidates only unlocked affected evidence.
`PayrollSalaryDocumentRowReader` joins scoped issued facts and optional draft snapshots without loading PDF bytes or recalculating history.
`PayslipLogoService` validates tenant blob references and decoded PNG/JPEG images.
`PayslipIssuanceService` freezes presentation evidence and batches employee/bank reads during locking.
Payroll lock reads slips and reviewed snapshots only for the authorized employee selection under the existing month fence.
The payroll activity trail records partial issuance separately and includes the preview run ID with the generated, skipped, and failed counts.
The preview run ID also appears in the payroll lock log scope for support correlation.
The PayrollEnrollmentAndSalaryDocuments migration backfills only known identifiers and flags, preserves legacy payloads and adds leave/presentation evidence.
Its operations exclude unrelated retired tables and the student custom-profile table already owned by its earlier migration.

## Shared table capture

HR table exports remain inside the modular monolith and reuse domain readers, current database principals, report run pages, document rendering and retention.
See [the export reference](./references/hr-table-exports.md).

## Work shift ownership

EmployeeWorkShift and EmployeeShiftAssignment live under HR/WorkShifts across the DDD layers.
The domain assignment manager owns transactional schedule changes and protects recorded attendance and payroll.
EmployeeShiftResolver owns date-aware batched resolution and the ShikshaMitra.HR.Reporting.TimeZone setting.
EmployeeWorkSchedule supplies per-date payroll inputs.
EmployeeShiftWriteFence serializes attendance evaluation with assignment changes through the PostgreSQL employee row.

HR_WorkShifts and HR_EmployeeShiftAssignments are independent of academic_ShiftManagements.
The employee ShiftId column is retained as an internal onboarding/migration baseline reference to HR_WorkShifts, never the authority for dated attendance.
PostgreSQL excludes overlapping nondeleted assignment ranges.
Migration mapping is explicit through LegacySchoolShiftId; identical UUID values across independent tables do not establish a relationship.
## Identity-card rendering

`src/ShikshaMitra.Application/Common/IdentityCards/` owns neutral canvas models, JSON schema validation, physical A4/card geometry, SVG media/text and page composition. `HR/Employees/ICards/` retains employee field/flag policy, selection and asset authorization; its PDF composer supplies authorized values to the shared renderer. The Student Records adapter uses the same physical geometry without importing HR field policy. Shared error codes live in `src/ShikshaMitra.Domain.Shared/Common/IdentityCards/`.

## School dates and salary tax schedules

`HrSchoolClock` resolves `ShikshaMitra.HR.Reporting.TimeZone` in the active school for each operation.
The default is Asia/Kolkata.
Invalid configured zones stop date-sensitive work.
Store audit timestamps as instants and compare business dates using the school calendar.

`HR_SalaryTdsRules` contains national schedules for the resident, salary-only default regime.
The initial migration carries forward the approved 2026-27 calculator parameters.
A payroll owner must review each new schedule and its boundary examples before publication.
Publish a new row through controlled database change management with a new UUID, the April start year in `TaxYear`, a positive unique `Version` for that year and a first-of-month `EffectiveFrom`.
Preserve existing rows.
The latest applicable start month wins, then the highest version.
Use `ScheduleJson` with numeric `StandardDeduction`, `RebateThreshold`, `MaximumAnnualSalary`, `CessRate` and ordered `Bands` of `From` and `Rate`.
Amounts are rupees and rates are fractions.
Start at zero and increase each lower bound strictly.
Missing or malformed schedules require manual review.
Verify the first and last month, band edges, rebate and upper limit through the preview API before authorizing payroll.
Recheck open drafts and existing manual decisions when publishing a revision.
Calculated adjustments and corrections retain the selected schedule and calculation evidence.
Other regimes, declarations and surcharge cases still require verified manual decisions.
