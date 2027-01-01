---
module: hr
domain: workflows
content_type: Reference
status: canonical
updated_on: 2026-12-27
owner: backend-team
audience: humans-and-agents
---

# Trace HR backend workflows

## Staff welcome email login

Staff creation and application finalization issue a short sign-in name using up to eight ASCII letters from the first name and a random suffix.
Names without ASCII letters use the prefix `emp`.
The sign-in name is independent of employee code allocation and remains unchanged after an account email correction.
Existing accounts retain their sign-in names and the [account email rules](api.md) still apply.
New staff accounts have no password until the owner follows a single-use, expiring setup link.
The welcome email includes the sign-in name and school code.
The setup token travels in a URL fragment so it stays out of HTTP requests for the page.
Use Forgot password with the school code and registered email to recover an expired link.

`EmployeeEmailService` resolves the current tenant's school code through `ITenantStore` and builds an absolute application login link from `App:ClientUrl`.
The HTML email includes a Login to ShikshaMitra button, a copyable URL and the HTML-encoded school code.
The frontend accepts the editable `organization` query parameter as the school-code prefill.

Deferred staff-creation effects restore the tenant captured when the callback was registered before uploading the optional profile picture, publishing the creation event and rendering the welcome email after unit-of-work completion. The callback then restores its caller's tenant context. A fake-sender regression exercises a different ambient tenant at completion and verifies the creating school's login link.

`App:ClientUrl` must use HTTPS outside loopback and point to an application root without user information, query or fragment.
Missing or invalid configuration or an unresolved tenant school code stops delivery and logs the failure.
The login URL contains no password or login credentials.
Sending the welcome email does not activate staff.
The creation flows log the staff ID and submission outcome without the recipient, setup token or provider error text.
Submission means the configured sender accepted the request.
It does not establish inbox delivery.
If submission fails, keep the committed account and use Forgot password with the correct school code and registered email.
Do not repeat staff creation to retry delivery.

TL;DR: use this page to understand how HR actions move through employees, attendance, leave, policies, payroll, and reports.
Each workflow points to the API and testing pages that validate it.

## School CPD rollout and inspection

Deploy the database changes and backend before the updated frontend.
Staff with active school access and personal development permissions can start their own annual records without a mentor or administrator setup.
The current academic year uses school dates in India Standard Time.
If a school wants custom dates and worksheet references, configure them before the first staff record.
The workspace uses the tenant as the school boundary and a board, academic year and verified staff date range for training eligibility.
Setup operators can enrol staff singly or by school staff code, including eligible historical staff and staff without sign-ins.
School CPD retains earlier personal claims for reconciliation.
Unsubmitted personal drafts stay visible only to the claimant and do not contribute to duplicate previews or workbook counts.
Attribute legacy records only after confirming the applicable period.
The inspection workbook shows the count of unresolved legacy rows in the academic year and date range.
Finalize that reconciliation before relying on the workbook for external reporting.
Schools with CPD periods use the workspace for any new CPD writes, with prior data retained if the new workspace is disabled.

For a school-run workshop, add confirmed attendees, identify those covered by the signed roster and record any individual duration that differs from the workshop duration.
Possible duplicates and outside-population rows appear in the preview, with unmatched rows omitted from the save.
An exact activity identity counts once per employee in the school.
A reviewer can inspect a separately identified similar event before granting credit.
Authorized attestation can credit other attendees when the school accepts signed evidence.
External claims, disputed entries and the coordinator's own credit require an independent decision.
A duty nomination is included as a school follow-up fact with source and interval.
The school handles attendance, leave, and salary treatment through its existing process.
The inspection workbook includes supporting rows and exceptions for school-controlled reconciliation.

## Employee workflows

Employee workflows create and maintain staff records:

| Workflow | Main steps | Validation focus |
|---|---|---|
| Employee onboarding | Validate the submitted application, create the identity user and employee aggregate, assign an explicitly onboarding-approved Employee-audience role compatible with the employee group, apply policy defaults and teaching scope, save the initial salary and statutory settings, finalize in one unit of work, and run profile, event, and welcome-email effects after commit | Terminal application status, Category and Family Caste, duplicate contact data, role approval and employee-group audiences, BulkAssign permission for teaching scope, tenant scope, academic hierarchy, rollback, generated employee code, and deferred effects |
| Employee profile update | Update personal, family, additional, work experience, payroll, reporting, and academic data | Round-trip persistence, date validation, bank validation, manager validity, and role compatibility when the role or employee group changes |
| Employee status change | Submit target status and remarks, then persist transition and audit metadata | Required remarks, blocked transitions, idempotent same-status behavior, and payroll or attendance eligibility impact |
| Employee documents | Upload, list, download, replace, and delete configured document types | File size, file type, magic bytes, blob storage, and tenant scope |

### Temporary inactivity

Use Staff Status to mark a suspended or long-absent person Inactive.
Reassign active direct reports first.
The change turns off sign-in and ends open sessions immediately, and it keeps the person's access scopes.
Marking the person Active again turns sign-in back on with the same password and access.
Someone marked Inactive before this rule applied keeps a working login until HR saves Inactive again with a different effective date.
New hires stay able to set up and use their login while they wait for activation.

### Permanent exit and return

Reassign active direct reports before closing employment.
Use Staff Status to mark a person Left or Retired.
The permanent exit closes the linked login and records the last day in the service book atomically.
Open loans, equipment and settlement checks do not delay revocation.
Record returns through Library and review equipment and settlement separately in the former employee's service book.
A restricted Library count remains unknown.
Review evidence records a decision only and does not post a payment or return an item.

Before confirming, the exit shows attendance and leave after the last day and months whose locked or paid salary runs past it.
Attendance after the last day stays as evidence.
Pending and approved leave wholly after the last day is cancelled, and leave that crosses it ends on that day.
Leave days in a locked month stay on the record until a second person approves the balance credit.
Leave in a settled leave year, or with an earlier credit, stays unchanged for separate review.
Leave never blocks an exit.

Use an exit correction for a wrong date or an exit entered by mistake.
It needs a reason and approval by a second person with payroll lock permission.
Undoing an exit returns the person to their status before it and keeps their login off until an administrator turns it on.
Someone who left before activation goes back to waiting for activation.
Changing or undoing an exit reverses the leave balance credits it created, except in a settled leave year.
Access scopes and cancelled or shortened leave are not restored automatically.
A returning person cannot approve through an earlier login what they started with a later one.
Clearance reviews recorded before an undone exit do not count toward a later one.
Neither correction is available once a return has been recorded.

### Final settlement

After a permanent exit, a payroll operator can add unused leave, notice and other dues or recoveries to the leaver's last pay.
The settlement joins the exit month's payroll, or the next open month within 12 months when the exit month is locked.
A month after the exit pays only the settlement, with no salary, attendance, PF or professional tax for days not worked.
Leave and notice days use the same daily rate as leave encashment.
The agreed notice in the service book is a suggestion only, and the operator chooses whether to deduct it, pay it or leave it.
Decide pending leave first because it changes the unused days.
The amounts become payroll adjustments and follow the school's usual review, TDS check, approval and lock.
A recovery larger than the pay leaves a negative net pay, which blocks the lock until the settlement is changed.
An open settlement can be changed or withdrawn until its payroll locks, and further dues then need a new settlement in a later month.
Correcting or undoing an exit withdraws an open settlement.
A locked one stays as paid, so recover or add any difference by hand.
Gratuity is not calculated and can be entered as a named due.

For a return, start a new employment from the last closed record in the same school.
Supply an assignable role and initial shift and complete fresh payroll setup.
The prior employee retains their personal details, access history and clearance tasks.
When the returning person uses the same email, only the disabled identity's login email moves to a reserved non-deliverable address.
The new account remains disabled until an authorized operator activates the new record.
Activation schedules the welcome message after commit.
Do not reuse an earlier credential, direct scope grant, salary or status.

## Attendance workflows

The HR attendance register resolves the employee's continuous assigned shift for each date.
For staff assigned to multiple stages, the register shows a recorded stage only when it is within the reader's scope and the selected filters.
Otherwise it uses an accessible assigned stage when available.
Expanded days retain the names of their respective authorized stages.
On reopening the register, it reads the latest scoped punches and approved leave to calculate expected work, scheduled overlap and full missed time above the applicable grace.
A missing or unverifiable punch leaves the total unknown.
The register preserves accepted school-local clocks separately from historical timestamps.
The single, bulk and confirmed import-log correction paths accept independent Keep, Replace and Clear operations for accepted punches.
An existing remarks-only change preserves payroll facts and the accepted attendance evidence.

New schools use canonical timed punches and shift-relative half days as standard HR behavior.
Set up the school's effective time zone and dated employee shifts before recording shift-dependent attendance or leave.
Authorized hosts can pause attendance and employee leave writes per school through [Host Tenant Management](../host-tenants/workflows.md#pause-or-resume-hr-writes).
Approved leave hours, accepted punches and issued payroll evidence stay available under the existing permissions.

Attendance workflows create payroll-relevant facts:

| Workflow | Main steps | Validation focus |
|---|---|---|
| Manual attendance | Select date, update employee statuses, save day facts, and optionally lock day | Lock behavior, scoped employee set, status mapping, and payroll preview invalidation |
| Attendance tracking | Query date-wise or employee-wise attendance and grouped register rows | Pagination, date range, scope filtering, and adjustment behavior |
| Attendance import | Preview file, classify rows, confirm rows, and create batch audit records | Header parsing, employee matching, single payroll month, warnings, and batch status |
| Automated attendance run | Read automated run rows, update row state, and lock or unlock batch | Device-run audit, row replacement, batch lock, and payroll log mirror |

Manual attendance reads, saves and new day locks reject dates after today in the school time zone (default Asia/Kolkata) with `HR:Attendance:020305`.
Authorized operators can still unlock a previously locked future day.

Manual attendance saves synchronize attendance-owned teacher unavailability inside the authorized, employee-scoped save workflow. The synchronization service uses a unit of work and preserves overlapping records from other sources. An authorized HR operator does not need the administrator role to persist this derived fact. Present cancels only attendance-owned unavailability; it does not cancel substitution duties.
The HR quick-substitution workflow uses the existing Academic APIs: affected periods require Timetable Management View and are filtered by UserScope; creation requires Timetable Management Add at the application-service boundary and validates the target scope and current substitute/room conflicts. Attendance permission alone does not grant assignment authority. Teacher conflicts recognize both employee IDs and linked user IDs in published timetable slots.

### Manual corrections

The attendance policy's manual correction choice controls edits by hand to saved attendance.
When it is off, saved statuses and times stay as recorded in manual attendance, the register and file imports.
Staff on device capture are then marked only by the device.
Staff on manual capture can still receive their first mark for a day, and remarks stay editable.
Turn the choice on in the policy that covers the date to correct a mistake.

### Attendance file confirmation

The file preview accepts CSV and XLSX and classifies rows as add, replace, or skip.
Preview writes a read-only audit batch and leaves attendance facts unchanged.
The server derives the payroll month from the file dates and checks the normalized filename against confirmed batches for that tenant and month.
An abandoned preview leaves the filename available for a new upload.
Confirmation rechecks uniqueness under the payroll write fence and rejects the entire import if an affected attendance record, capture mode, or staff eligibility changed after preview.

## Leave workflows

Shift-relative half-day requests use one choice of First half or Second half.
HR reviews the exact leave hours and remaining work hours before approving, and Academic uses those saved hours.
A later shift change preserves the approved interval and can require attendance review before payroll lock.
Pending legacy half-day requests retain their existing approval flow.

Leave workflows use policy rules and affect payroll:

| Workflow | Main steps | Validation focus |
|---|---|---|
| Leave policy setup | Configure paid and unpaid rule buckets for an academic year | Required paid type, finite or unlimited balance, half-day rules, and duplicate rules |
| Leave request | Submit date range, paid type, reason, and optional attachment | Balance validation, date validation, overlap checks, and employee eligibility |
| Leave approval | Approver accepts or rejects request and updates balance or status | Authorization, approver chain, rejection reason, and payroll impact |
| Leave center | Show balances, history, and request state for one employee | Accrued days, remaining days, unlimited unpaid display, and negative-balance rules |
| Year-end settlement | Preview unused paid leave, carry eligible days forward, and post eligible encashment to payroll on finalization | Pending leave, target policy, payroll basis and gross, payroll lock, and duplicate posting |

Submission and leave actions take the tenant payroll write lock followed by the employee write lock.
Automatic and manual approval both clear the employee's unlocked, unissued payroll snapshots and associated reviews for the months covered by the request.
Pending requests leave those reviews intact.
New requests require active staff.
Submission and approval check the entire date range against the joining date and the inclusive last employment day, even for unlimited or negative-balance rules.
The creation date is the fallback when the joining date is missing.
Approval recalculates working days and leaves the request unchanged if the range contains no working time.
If older requests overlap, reject or cancel the duplicate before approving the remaining request.
For previously approved overlaps, follow [historical leave reconciliation](#historical-leave-reconciliation) before correcting any records.
Pending requests appear separately from used days.
Approval rechecks the available balance after any competing transaction commits.
When someone returns before approved leave ends, end the leave early instead of cancelling it.
Leave days in open payroll months are removed and return to the balance.
Leave days in a locked month stay on the record until a second person approves the balance credit, and any pay change needs a payslip correction.
See the [leave API](api.md) for the date, lock and settlement rules.

Policy assignment confirmation binds the reviewer, tenant, target, selected assignment version and proposed changes to the reviewed impact.
Changing the proposal or editing an assignment after preview requires a fresh review when confirmation is required.
Run `LeaveRequestConcurrencyPostgres_Tests` with `PAYROLL_TEST_POSTGRES` pointing to a dedicated empty loopback `payroll_tests_*` database to verify these workflows through HTTP.

### Year-end preview retries

The scheduled worker uses the school's local date for year-end preview eligibility.
A failure in one school or academic year leaves the other previews able to run.
Review the failed scope and retry on the next scheduled pass.
The preview does not finalize settlement.

### Historical leave reconciliation

Use a verified read-only connection to the current schema and a school UUID authorized for a whole-school HR and payroll review.
Direct SQL runs outside application permission checks.
Run the [overlap report](../../../scripts/hr/leave-overlaps.sql) once per school and start with counts only.

```sh
psql -X -v tenant_id="$SCHOOL_UUID" -v report=summary -f scripts/hr/leave-overlaps.sql
```

Keep the database reference, run time, counts and school owner's decision in restricted records.
Share only aggregate counts outside the review.
A missing school, incomplete schema, timeout or unexpectedly empty population requires investigation before sign-off.
Each invocation uses a separate read-only snapshot, so compare counts again before acting on results.

| Report | Review |
| --- | --- |
| `summary` | Check the total approvals examined, overlapping pairs, distinct affected requests and staff. Half days, missing paid type or nonpositive units, protected payroll and finalized year-end flags count affected requests and can overlap. |
| `pairs` (default) | Match both request numbers to the employee. Group linked pairs before reviewing the inclusive shared dates. Check working days, holidays, shifts and half-day sessions. Two different halves can share a date without duplicating working time. |
| `evidence` | Review each affected request once. Compare saved units with all approved usage for that employee by policy and paid type, then by rule. Check accrued entitlement, carry-in and the Leave Center balance separately. Review locked snapshot months, finalized or paid slips across the whole request, and finalized year-end items for its source rule. |

Paid type 0 means paid and 1 means unpaid.
If the approval snapshot has no paid type, check the applicable rule and the original payroll evidence.
Legacy sessions 1 and 2 mean morning and afternoon, while shift halves 1 and 2 mean first and second.
Do not add repeated usage totals or infer a monetary adjustment from an overlap.
Record each decision as distinct time, confirmed duplicate or unresolved, with the school owner's approval and evidence.
Use authorized correction workflows, preserve locked records and issued documents, and escalate unsupported cases for a separate audited repair.
Recheck balances, payroll and year-end carry or encashment against the decision and rerun the report.
Retain an explanation for each remaining pair.

On Ubuntu with PostgreSQL and `postgresql-common`, run [the disposable fixture](../../../scripts/hr/test-leave-overlaps.sh) using `bash scripts/hr/test-leave-overlaps.sh`.

### Leave encashment

Encashment requires a valid basis for the affected payroll month.
The daily amount uses the gross on the latest approved compensation revision effective for the posting month, divided by that month’s payroll basis days.
A later revision number wins when the effective months match.
Temporary earnings and legacy recurring components do not determine this amount.
A missing or nonpositive approved gross blocks the settlement with `payroll_gross_missing`.
A missing manual basis blocks the settlement with `payroll_basis_missing` and no adjustment is posted.
The affected payroll policy must be corrected before refreshing and finalizing the settlement.
Finalization compares the supplied review token against the saved preview and the recalculated staff outcomes under the tenant's payroll write lock.
If either check fails, the operator must refresh and review the settlement before any posting takes place.
Locked payroll months appear as blockers in the preview and are checked again before posting.
Draft previews and refreshes preserve the active payroll input revision.
Finalizing settlement items advances the revision so payroll recalculates with the posted outcomes.

## Payroll workflows

A payroll operator cannot change their own compensation, salary structure, payroll profile, statutory enrollment or statutory overrides.
The same restriction applies to adjustments, reviews, submission, section approval, issuance, payment and payslip corrections.
The server checks the selected employee records against the signed-in user's account in the current school and rejects the whole batch if any record belongs to that user.
Route that employee separately to another authorized operator and choose an independent approver for their batch.
The submitter cannot finalize the same payroll batch, even when it contains only other employees. Withdraw and resubmit any pending self-assigned batch to route it to an independent approver.

Payroll lock blocks affected selected employees when the register reports an approved leave coverage conflict.
The lock, submission and approval dialogs also name selected staff whose leave for the month is still pending or reviewed.
This warning is a live read, so a staff request never makes payroll stale and does not stop the lock.
Leave for a locked month can no longer be approved, so decide it first.
Issuance uses the reviewed snapshot and preserves required version 2 attendance evidence with the original document.
Version 2 correction can restore either original punch independently and recalculates from the frozen source-month attendance inputs.
Command receipts retain the originally committed result for exact authorized retries.

### Payroll approval and section review

1. A school-wide workflow manager chooses the [approval policy](product.md#payroll-approval-choices), assigns one role per participating section and selects the principal and optional alternate where required.
   Saving records the reason and version in the school’s audit trail.
   Resolve or withdraw all open batches before replacing the policy.
2. HR reviews the current preview and submits the selected staff for the month and academic year.
   For multiple matching sections HR explicitly chooses one eligible section for that employee.
   An unavailable reviewer blocks submission.
3. In the combined workflow, reviewers work in parallel on their own sections.
   Neither the submitter nor the assigned final approver can serve as the section reviewer.
   The [review-only permission](references/permissions.md#exact-payroll-and-esi-actions) exposes attendance and payable days without salary amounts.
   Non-teaching staff with no section assignment for the year remain in the consolidated submission and require only principal approval.
4. The last required review automatically sends the consolidated submission to the principal.
   The authorized alternate takes that assignment if the principal submitted payroll or cannot cover the full selection, including their own pay.
   If neither person is eligible HR must correct the assignment or split the selection.
   The school’s [notification rules](#hr-notifications) control delivery.
5. Either reviewer can return staff with a reason.
   HR corrects, recalculates as needed, reviews and resubmits the returned staff.
   The combined workflow retains completed reviews only for unchanged employees with matching evidence and section assignments.
   Outstanding reviews and changed evidence require fresh review.
   If the final approver changes, send any staff previously reviewed by that person for independent review again.
   Closing the old batch on resubmission preserves the principal's original return reason, identity and time.
6. Principal approval finalizes the submitted employees together.
   In the combined workflow, only finalization produces the payroll approval notification.
   In the combined workflow HR cannot override an incomplete review, lock directly or self-finalize.
   A pending or returned review in section-only mode can still be overridden by authorized HR with an audited reason.

See the [register and approval contract](api.md#payroll-register-and-approval) for commands, status values and retry rules.

### Staff scope for monthly reads

The payroll worker resolves eligible staff before querying locked snapshots, prior net pay and current issued slips.
The database filters these reads by employee ID within the tenant and month.
Review and unreview load tracked snapshots and review markers for the authorized targets only.
Submission reconciles finalized slip counts and net pay for the submitted staff before it invalidates the next month.
The preview's month-wide generation flag still checks whether any finalized or paid slip exists in the tenant for that month.
This existence check does not change the staff visible in scoped results.

### Payroll review activity

Review and unreview update the active payroll review marker and append an activity event for actual transitions in the same transaction.
Events retain their preview reference and remain visible after a replacement preview supersedes the active review.
The school-wide activity feed requires Run Payroll ViewAudit and school-wide HR scope.
Section review resolves staff assignments using the stage, medium, board, and academic-year keys needed for scope checks.
The monthly list filters by exact payroll month and academic year, and review events contain no staff identifiers or payroll amounts.
New lock events use the canonical payroll month, and the activity feed uses the recorded year and month to recover lock events written with other date formats.
The previous successful preview stays current during a same-input refresh until its replacement completes.
At that point only the latest successful preview for the same scope and input revision can authorize review or locking.
Review or remove review for up to 500 explicitly selected staff per request.
Attendance, manual adjustments and single-month approved leave changes advance only that school and month's revision.
Shared inputs such as compensation rules and leave spanning several months still invalidate the school's previews.
The worker checks both revisions again under database locks before publishing.
During recalculation an unlocked review retains its original reviewer and time only when the calculation version, academic year, staff scope and protected employee evidence still match.
The evidence includes the persisted payroll row, attendance basis, employee identity and bank details.
Changed or unverifiable evidence requires fresh review.
Approval batches, receipts and issued slips stay bound to their original evidence.

### Calculation release and PF remediation

Worked attendance and approved paid leave add together, capped at the scheduled day capacity remaining after approved unpaid leave.
Calendar and employment-date eligibility still apply.
PF uses recurring eligible Basic, or recurring eligible Basic plus DA when the assigned rule requires it.
Basic semantic classification and recognized Basic names remain supported.
Temporary payments and monthly adjustments never provide the PF wage basis.
The former gross/total-earnings fallback is intentionally removed.
Missing eligible components produce the blocking `PF_WAGE_BASIS_REQUIRED` issue while preview remains available.
Eligible components with zero earned wages produce zero employee and employer PF and retain the rule metadata.
Update the affected salary structure to match its assigned PF rule, then run a fresh preview and review before locking or finalizing.
The same blocker applies to correction approval.

New previews store [`PayrollPreviewRun.CurrentCalculationVersion`](../../../src/ShikshaMitra.Domain/HR/Payroll/RunPayroll/Aggregates/PayrollPreviewRun.cs) in `ExtraProperties`.
An absent version is `0`.
Version `4` selects Professional Tax and usable PF rules on the first day of the payroll month across salary previews and payroll.
A rule that starts after day one first applies in a later payroll month if it remains effective then.
Version `3` counts approved unpaid leave as attendance evidence while preserving its zero payable units.
Obsolete queued/running previews are superseded, and old completed previews cannot be reused, reviewed, or locked as current payroll.
A replacement preview requires review of the new generation.
This uses existing storage and does not require a schema migration.

Internal draft freshness checks and direct finalization refresh changed employer contribution lines/totals, statutory evidence, and compensation evidence through the existing snapshot writer.
Public payslip reads retain their issued-document requirement; an unlocked preview does not expose a draft payslip.
The slip identity and document invalidation behavior are preserved.
Finalized and paid slips remain immutable.
Historical underpayments or already issued slips require the existing correction workflow and are not rewritten automatically.

Payroll workflows depend on employee, attendance, leave, and policy data:

| Workflow | Main steps | Validation focus |
|---|---|---|
| Payroll setup | Create earning, deduction, provident fund, professional-tax, ESI establishment, salary-template, pay element, and payroll policy records | Tenant scope, effective dates, active status, statutory wage classification, same-tenant active dependency targets, acyclic earning dependencies, template gross reconciliation, and destructive-change impact |
| Compensation revision | Quote recurring salary, calculate, save directly, and resolve by effective month | Template version, effective statutory rules, controlled overrides, idempotency, concurrency, locked payroll, and immutable effective snapshots |
| One-time components | Assign temporary earning or deduction lines to employees | Active components, amount ranges, applicable month, and reload consistency |
| Payroll preview | Resolve the effective revision, append one-time lines, read attendance and leave facts, compute basis days, and calculate gross, deductions, net pay, and employer cost | Month format, effective compensation readiness, policy basis, proration, statutory provenance, blocking protected-target drift, and cached preview freshness |
| Payroll review | Mark rows reviewed and add adjustments before lock | Permission checks, row state, audit, and adjustment totals |
| Payroll lock | Finalize selected rows and create salary slip snapshots | Idempotency, already locked rows, snapshot basis, and error reporting |
| Salary slip | Read slip data or PDF for employee and month | Locked snapshot existence, totals, policy basis, and PDF access |

The salary builder preserves full-month earnings for Monthly salary or solves earnings plus employer contributions within Monthly cost to school (CTC).
The solver partitions professional-tax slabs and ESI coverage boundaries and evaluates the same statutory calculators used by payroll.
It calculates Basic and other earnings, assigns the balancing earning, calculates employee deductions, and returns employer-funded contributions separately.
Salary Template settings opens one table of Active, Needs setup, and Archived templates.
Selecting an editable row opens its URL-backed editor directly in edit mode.
Create and Save changes require a complete valid template and atomically create the active immutable version.
Saving an existing template creates version N+1 and marks version N as Replaced for future assignments only.
Existing employee compensation stays pinned to the version used when salary was saved.
New employees are created Inactive.
Application finalization requires a validated salary and saves its approved compensation revision, statutory profile, employee, identity, and application status in one transaction.
A failed salary save rolls back finalization; retries after a lost response return the existing finalized employee without creating another revision.
The tenant payroll fence serializes finalization with compensation saves.
Direct employee creation retains its separate salary setup flow.
Salary setup preselects the school default template, its quote defaults and PF defaults, and the employee joining month.
The administrator calculates the salary and saves it directly as an effective immutable compensation revision.
Saving another salary for the same month supersedes the older effective revision, while a future-effective revision remains scheduled.
The revision records effective month, template, quote, permitted overrides, and statutory provenance.
Employee activation is a separate action and uses the server activation-readiness check.
The readiness check requires a valid effective revision covering the later of the joining month or current payroll month.
Pending registration is a warning and does not block activation when the salary and calculation rules are otherwise valid.
HR can save registration details while the employee is inactive using the existing scoped enrollment endpoint.
Readiness recalculates eligibility from saved earnings and applicable ESIC configuration, so off mode and employees outside coverage do not require a number.
Later template changes do not replace saved compensation or its selected ESIC policy.
Monthly payroll resolves the policy version for its month; protected employer cost is recalculated using the saved source template and overrides.
One-time earnings and deductions remain separate employee salary components and do not become revision lines.
ESIC uses the school-level default-on configuration without an activation journey.
Save applies directly to current and future unlocked payroll with a concurrency stamp and idempotency key.
School registration facts may be completed independently of salary calculation.
The optional employee table projects the complete scoped population with server paging and attention filters.
Internally managed ESIC resolves the employee effective salary revision and its selected policy, even when the template has no ESIC row.
Externally managed assignments omit both contributions.
ESI coverage above the entry ceiling continues only through the recorded contribution-period end or an audited override.
Derive continuity from prior finalized or paid payslips in the same contribution period, including when their payroll snapshots remain unlocked.
Use locked snapshot evidence only where that employee-month has no finalized or paid payslip; drafts do not establish continuity.
PwD employer-share relief applies only to the PwD wage-ceiling category with a recorded start date and disability evidence.
The employee contribution remains a deduction, while an eligible employer share is recorded as government funded and excluded from employer cost.
Users with override approval permission can review immutable exception history and add a dated exception with a mandatory reason and optional evidence reference.

Finalized and Paid salary slips are both immutable payroll facts and both block attendance, policy, component, preview-refresh, and month-lock changes that would invalidate their snapshots.
An exiting employee remains eligible for the final employment month and is excluded from following months unless a [final settlement](#final-settlement) is paid there.
Payroll and correction preparation filter attendance and approved leave using the existing inclusive employment lifecycle boundary.
This prevents retained post-exit punches, overtime and paid leave from increasing earned pay after a retroactive exit.
Source attendance and leave records remain intact, and locked or issued payroll stays immutable.
Each payroll row records the last employment day it covers, and an older row without one counts as the full month.
A payslip correction ends pay at the recorded last day even when the original evidence covered the whole month.
When the last day falls before the paid month, the corrected pay is zero.
It cannot add days beyond the original evidence, so a later corrected last day or an undone exit needs a payroll adjustment for the extra days.

A returning person's payroll cannot lock while an earlier employment record has pay for the same days (`PREVIOUS_EMPLOYMENT_PAY_OVERLAP`).
Correct the earlier payslip, then calculate again.
Applying or settling that correction clears the returning record's unlocked calculation for the month.
An earlier payslip already marked paid cannot be corrected this way because recovery needs a later payroll month, which a leaver does not normally have.
The returning person's payroll stays blocked for that month until the overlap is resolved.
An exit and return in the same month add `SAME_MONTH_REHIRE_REVIEW` to both records because PF and professional tax could each apply a monthly limit twice.
That warning does not block the lock.

## Policy workflows

Policy workflows resolve effective behavior for employees:

| Workflow | Main steps | Validation focus |
|---|---|---|
| Work calendar policy | Define academic-year calendar and weekly-off behavior | Years 1900 through 2100, at least one working day, holiday sync mode, and default behavior |
| Attendance policy | Define punch, missing punch, late, early, overtime, and holiday work rules | Evaluation results and holiday behavior. The holiday work choice is saved but not applied to pay |
| Payroll policy | Define day calculation, Saturday units, manual month days, and payroll holiday overrides | Payroll basis days and locked-month safety |
| Policy assignment | Assign policy to employee or group with effective dates and priority | Overlap detection, specificity, priority, and preview explanation |
| Policy versioning | Compare, restore, clone, archive, and audit policy versions | Immutable snapshots, semantic holiday changes, readable weekly-off days, and restore-as-draft behavior |

Attendance policies support overtime at `1.5x` or `2.0x` after the configured minimum minutes.
Choose the multiplier appropriate to the employee's policy.
The API rejects `flat` because the policy has no fixed payout amount.

Archived work-calendar, attendance, payroll, and leave policies release their name for reuse while active and draft records remain protected by tenant- and academic-year-scoped unique indexes.
Current and archived policy workspaces use independent server-side search, count, and pagination so accumulated history cannot hide live policies.
Leave policies are restored as drafts, and restoration stops with the standard duplicate-name error if a current policy has reused the archived name.
Normal leave-policy create and update calls reject Archived status, and only the separately authorized archive workflow may archive a current policy.
Leave archive rejects active same-tenant, same-year assignment references whose end date is today or later, including future-start assignments and open-ended ranges.
The existing default-policy requirement remains independent; historical ended or inactive assignments and referenced rule identities are retained without reassignment.
Archive and assignment-reference creation/update acquire the existing tenant payroll-input fence before the tenant-scoped PostgreSQL policy-row lock, then recheck references or policy usability before writing. This order matches onboarding and ordinary HR saves; a failed fence cannot fall through to a row lock.
The archive business error is `ShikshaMitra:LeavePolicyHasActiveAssignments` and reports the reference count; it does not disclose another tenant's assignments or replace the policy automatically.

## Reports and notifications

Reports and notifications expose HR data outside operational screens:

| Workflow | Main steps | Validation focus |
|---|---|---|
| Report templates | Create a private definition or publish a school revision | Build/ManageTemplates permissions, fixed rules, optimistic concurrency, and source access |
| Generate report | Choose declared dates/staff and queue a captured run | Canonical domain calculations, complete-population filtering, snapshot consistency, cancellation, and tenant isolation |
| View/download result | Read captured rows or prepare Excel/PDF | Private ownership, current source/record access, seven-day expiry, and unchanged historical bytes |
| Attendance notification history | Read existing delivery records in the current school | Require Notification View and school-wide access for list and detail. A foreign-school ID returns the same 404 as a missing record. |

See [HR reporting workspace](./references/reporting-workspace.md) for actors, states, exceptions, interfaces, and the controlled cleanup procedure.
Generation never changes a template and downloads never reread HR source records.

### HR notifications

HR records its events on the school's shared notification queue, so they appear in the same inbox as other modules.
Each notice is stored in the transaction that saves the business change, so a rollback leaves no notice.
An exact retry of the same change does not create a second notice.

| Event | Recipients | Opens |
|---|---|---|
| Leave submitted, or still waiting two days before it starts | Reporting managers above the employee and school administrators who can approve it | The request in Leave Center approvals |
| Leave approved, rejected or cancelled by someone else | The employee | The request in My Leave |
| Leave credit waiting for review | People who can review the credit | The request in Leave Center approvals |
| Leave credit approved or declined | The employee | The request in My Leave |
| Payroll sent for approval | The payroll approver, or the reviewers of each section | The batch in Run Payroll |
| Payroll approved or returned | The person who submitted it | The batch in Run Payroll |
| Payslip issued or corrected | The employee | My Payslips |
| Payslip correction ready for a second person | The payroll approver | The employee's payslip for that month |
| Exit correction waiting for a decision | People who can decide it | The employee's service book |
| Exit correction decided | The person who requested it | The employee's service book |
| Staff application submitted through the public form | School-wide staff who can read onboarding applications | The application |
| Appraisal published | The employee | The published review |

The server checks the active login, employment, permission and staff scope of each recipient again before delivery.
It never notifies the person who performed the action, and self-approval rules apply when it selects approvers.
A notice that is no longer relevant when the queue reaches it, such as a request already decided, is dropped.
The wording contains names, dates and months only.
It never contains amounts, bank or identity details, reasons, attachments or appraisal outcomes.

Every event is on in the app by default, and email is off until the school turns it on for that event.
The first eligible HR action, the first settings change or the background worker adds the default rules and wording.
An action that creates its own defaults records the notice in the same transaction.
A school can review and save several changes together.
A stale version prevents every change in that request and requires a fresh review.
See [delivery channel setup](references/notification-channels.md) for email requirements and preparation for WhatsApp and SMS.
Setup does not backfill earlier events or restore a disabled or removed rule.
Issued and corrected payslips have no email choice here because [payslip delivery](#issued-payslip-documents-and-delivery) already sends one.
The leave reminder is sent once at 08:00 school time, two days before the leave starts and at least 24 hours after the request was made.

## Partial workflow rule

If a workflow depends on a commented menu item or unconfirmed route, mark it partial in docs and tests.
Do not present partial routes as shipped navigation until frontend `hr-menus.ts` confirms visibility.

## Built-in Gross Salary

Full-month gross is resolved from the employee compensation basis and saved with the immutable revision.
The attendance-adjusted Gross Salary equals full-month gross multiplied by payable days divided by salary basis days, using the existing school policies.
When the working-days rule finds no working day in the month, such as a full summer vacation, payroll uses the calendar days of the month instead.
Staff employed for the whole month receive the full monthly salary, and staff who join or leave are paid for the calendar days they were employed.
No attendance is required for a month paid on calendar or manual days when every day the person was employed was a holiday or weekly off.
Regular earnings must allocate this value completely, with an optional explicit remainder earning.
Gross-based earning and deduction formulas run against this value and receive no second attendance reduction.
One-time bonuses and incentives are additional earnings, excluded from this base and included in total earnings and net pay.
Statutory calculators retain their existing wage treatment and effective rules.
Payroll snapshots and payslip lines retain monthly amounts, formula types, formula values, and component dependencies.

ESIC school settings use direct save with no month picker, preview confirmation, or activation journey.
Changes apply to current/future unlocked payroll; prior and locked figures are preserved.
New templates default to CTC, with Monthly salary as the alternative and authorized employee overrides.
The chosen basis determines the compensation target; there is no independent protection selector.

## ESIC continuity invalidation

The payroll lock and payslip finalization workflows invoke EsiContinuityInvalidator within their evidence transaction.
Only later months in the same contribution period are affected.
The service removes affected unlocked snapshots and review markers and supersedes dependent preview runs.
Immutable payslips protect their employee-month even when the snapshot remains unlocked.
The preview worker initializes a missing ESIC baseline for an authorized, nonempty staff scope in the start transaction before it records the input revision.
Calculation and independent progress writes then use the committed baseline.
Payroll preview publication rechecks persisted run state under the tenant fence before writing snapshots.
Published preview rows use the database's persisted money, attendance precision, and holiday evidence so approval can verify the reviewed snapshot.
Regeneration is required before reviewing or locking superseded results.
Registration pending permits salary preparation, payroll locking and payslip finalization.
Eligible employee and employer contributions apply before identifiers are available; adding identifiers later does not change amounts.

## Payroll preview worker timings

The worker calculates every eligible, unlocked employee again because a school or month revision cannot identify all affected employees.
Within one run, staff who share a payroll policy and work calendar use the same monthly working days and holiday impact.
Daily attendance evidence reuses the preceding policy only when the same employee's effective assignment resolves to the same attendance policy and school year.
Late deductions use the shifts already loaded for the run.
The worker saves changed deductions together and reloads adjustments only for the affected staff.
Correction drafts continue to calculate deductions in memory.
The worker reports intermediate employee counts at most once per second and sends the final count before publication.
Wait for a successful, current preview before using the results because ownership, input revision and lease checks still follow the last count.
Each setup error code produces one warning per calculation while each affected employee keeps their own issue.

After committing a result or scheduling a retry, the worker logs `PreviewStatus`, `PreviewCategory`, `RosterBand`, `Attempt` and `ElapsedMs`.
Duration starts at worker entry, includes lock waits and the database commit, and excludes queue delay.
The roster bands are 0-50, 51-250, 251-1000 and 1001+ scoped employees.
Attempt counts started calculations and may be zero when setup fails before calculation.
The event omits identifiers, payroll values, exception details and exact roster size.
Terminal replays, workers that lost ownership and uncommitted writes produce no new outcome.
Use the authorized school workspace to confirm individual run state.

Subscribe a .NET metrics collector to the meter `ShikshaMitra.HR.Payroll` for the histogram `payroll.preview.worker.duration` in seconds.
Its sample count tracks committed outcomes by `status`, `category` and `roster_band`.
Compare successful duration percentiles within a band and track queued retries separately from terminal failures.
Use the structured logs to distinguish first attempts from retries.
The histogram does not measure the time a user waits for the register to open.

An unexpected processing exception produces a separate diagnostic containing only `ExceptionType` and the worker's W3C `TraceId`.
Use that trace to find related database or runtime diagnostics in the authorized log sink.
Keep trace IDs out of metric labels.
An exception alone does not prove the run failed, because a retry or another worker may finish it.
Provider failures cannot prevent retry scheduling or change a committed outcome, so missing logs require verification against the run state.
If a logging provider throws, the worker marks the current activity with `PayrollPreview.LogWriteFailed` without invoking that provider again.

| PreviewStatus | Interpretation |
| --- | --- |
| SUCCEEDED | The generation committed. Compare first-attempt duration within the same roster band. |
| QUEUED | A retry was scheduled. Count separately from new submissions and completed runs. |
| SUPERSEDED | The input, calculation version or scope became stale. Check the current generation before reviewing. |
| FAILED | Review the authorized run status and retry history. |

Categories distinguish NONE, STALE, UNAVAILABLE and PROCESSING without recording raw error text.
If preview latency increases, compare p95 and sample counts for successful first attempts in the same band and release.
Check retry volume and queue age separately, then inspect worker CPU, database lock waits and the approved-revision query plan.
Repeat the [local PostgreSQL comparison](testing.md) with comparable CPU limits and data before attributing a slowdown to a release.

## Issued payslip documents and delivery

The [payslip acceptance specification](references/payslip-design.md) owns the completion requirements and remaining work.
Payroll locking and direct finalization persist frozen document facts, PDF bytes and a SHA-256 checksum in the same transaction as finalization.
During direct lock, issuance reuses the existing salary slips and input revision checked under the school and month locks.
Existing drafts still check for a first document before issuing, and each new document requires validation of the frozen attendance basis, line amounts and policy evidence.
Configured school name and address are required for draft PDFs and official issuance.
Draft PDFs use the saved school facts rather than the tenant display name or employee name.
Missing school facts block document rendering with the existing actionable error while payroll preparation remains available.
Direct finalization repeats current-preview, review, setup and insurance checks under the tenant payroll fence.
For direct and section-review locks, the server compares the signed-in finalizer with the recorded reviewer of every selected employee. A match on any row rejects the entire selection with `HR:Payroll:030065` before issuance. A section override reason cannot waive this rule. The same check applies when finalizing an individual draft payslip. Have another authorized operator with matching employee scope finalize the reviewed selection.
After persistence starts, an issuance exception aborts the lock transaction instead of committing a partial slip or delivery intent.
Issued downloads read stored bytes; changes to employee, bank, school or renderer facts cannot silently alter them.
The preview endpoint also returns those stored bytes once a revision is issued.
Payslip request diagnostics retain employee/period/status/timing fields without earnings, deduction or net-pay totals.
The document labels the recorded payroll-basis-minus-payable aggregate as Non-payable days because it includes employment-boundary days as well as unpaid attendance.
This label applies to newly issued documents without rewriting earlier stored PDFs or changing their payroll facts.
Payment status, date/reference and actor are recorded separately and never regenerate the issued artifact.
Payment timestamps use PostgreSQL microsecond precision so identical retries remain idempotent after a reload.
For a whole month, Salary Payments lists the current payslips, prepares a bank sheet and records many payments under the school payroll lock.
Check the month totals separately from the filtered count.
Selecting all unpaid results includes matching people on other pages.
Narrow a selection above 1,000 and verify the number of staff and net amount before continuing.
If a reviewed payslip or payee changes, load the list again and repeat the review.
Review the current bank details before preparing the sheet.
Confirm changed destinations with the staff member, including older payslips without a verifiable original destination.
If a destination changes after review, refresh and review the selection again before preparing a new sheet.
Staff without usable bank details stay off the sheet but can still be recorded as paid by another method.
Nobody can record their own salary payment.
A recorded payment is final, so later corrections use the paid settlement path.
If a transfer is returned, incorrect or uncertain, report a payment exception with a reason on the current payslip.
Use an uncertain result for a transfer the school has yet to record.
An open exception holds bank export, payment recording, document replacement and payslip correction for that employee and month.
Payroll Overview counts the staff member and amount under review while keeping the full issued amount visible.
An independent Finance reviewer with payslip view access verifies the external outcome and records a reference and review note.
The payee, the reporter and the original payment recorder cannot resolve the case.
Confirm the actual settlement time only after verifying delivery, including any replacement payment made outside ShikshaMitra.
Release a previously unpaid slip only after confirming no transfer settled.
Review the released slip and record a separate new payment only after the bank confirms it.
Retrying a previous batch keeps each skipped row skipped, including after a release.
The original payment and expense remain intact and the payment list shows the latest confirmed time and masked reference.
Neither action initiates a bank transfer or posts another expense.
Reasoned document-detail replacement retains monetary/attendance/statutory evidence and creates another immutable revision.
Older revisions remain readable, but manual sending and mutating actions target only the current revision.

School automatic email is off by default and applies to subsequent successful issuance events.
Issuance stores a delivery intent and background job within its transaction.
The worker revalidates actor permission, employee scope, tenant, current revision and recipient before attaching the exact stored PDF.
Automatic delivery from payroll locking records and rechecks RunPayroll.Lock, independently of the RunPayroll.Add permission used to calculate and review payroll.
Direct payslip issuance and manual Send/Resend retain GenerateSalarySlip.Add as their delivery action.
Concurrent workers serialize under the tenant fence.
Provider acceptance is recorded separately from inbox delivery.
Processing attempts receive a delayed recovery job; an ambiguous crash or SMTP failure becomes UNCERTAIN without an automatic resend.
Each committed terminal transition emits a structured delivery event with `DeliveryStatus`, `DeliveryCategory`, `Automatic` and `ElapsedMs`.
Duration covers this worker invocation, including lock waits and provider work, and excludes queue time.
Count `UNCERTAIN` separately from `FAILED` and compare provider acceptance with delivery history before considering a manual resend.
Provider acceptance does not confirm inbox receipt.
Use authorized school history for individual investigations.
The event fields omit addresses, document details and user identifiers.
Delivery failure does not roll back finalized payroll.
Only successfully issued employees in a partially successful lock receive automatic delivery intents.
Changing automatic email does not cancel previously committed intents; subsequent issuance uses the saved setting.
The user approved Identity-managed account email changes on 2026-10-06.
HR uses the dedicated employee account-email operation, requiring both EmployeeList.Edit and AbpIdentity.Users.Update, a reason, explicit address verification and a current concurrency token.
The transaction serializes with recipient selection and delivery, changes the employee and linked Identity email together, records the old/new values and revokes persisted credentials.
If the username matched the old email, the new email becomes the sign-in name; a distinct existing username is retained.
An acknowledged request can be retried without undoing subsequent changes, and a changed payload or stale account token is rejected.
The generic personal-info immutability check remains in force, and generic Identity/profile email edits cannot disconnect a linked employee's address.
Audit or Identity failure rolls back the account, employee, security stamp and credential revocation; mutable credential caches are evicted immediately and after commit.
Recipient repair leaves finalized payroll and issued PDF bytes unchanged.
The employee write participates in the existing conservative payroll input-revision tracking, so unlocked previews and reviews may require ordinary recalculation before locking.
Retrying a previously failed delivery requires an explicit new delivery attempt after correction, while replaying its old key returns the original failure without sending.
The account workflow sends no address-verification message and does not relax the host's existing bearer-token validation policy.

Unpaid monetary correction starts a reasoned draft with recorded attendance and an immutable copy of the source calculation evidence.
It also starts with the issued one-off earnings, deductions and TDS, which HR can change, remove or add in the same draft.
The month's original payroll adjustments are never edited.
Lines posted by year-end leave, final settlement or late arrivals stay read-only, and the late-arrival deduction still follows the corrected attendance.
PF, ESI and Professional Tax are always recalculated and cannot be typed.

| Change | Payslip not yet paid | Payslip already paid |
| --- | --- | --- |
| Add or increase a one-off earning | Reissue | Pay the difference in a later payroll |
| Reduce or remove a one-off earning | Reissue | Recover it in a later payroll within the existing deduction limit |
| Reduce or remove a one-off deduction | Reissue | Refund it in a later payroll |
| Add or increase a one-off deduction | Reissue | Rejected, add it to the next open payroll |
| Change TDS | Reissue | Rejected, adjust it in the next open payroll |

A renamed deduction counts as a new one because settlement matches lines by name.
Choose a configured earning component when ESI applies, because an unclassified custom earning blocks review.
Removing TDS or increasing corrected earnings on an unpaid slip repeats the yearly withholding check.
If the locked slip needs more tax evidence, stop before review and reissue.
Enter a supported TDS adjustment or document why no further TDS is due from an unlocked month in the same tax year.
Recalculate the correction and confirm that all blocking issues have cleared.
Reissuing changes the month's PF, ESI, Professional Tax and TDS reports, so check whether returns already filed need revising.
Draft calculation reuses PayrollSnapshotRefresher without overwriting the issued snapshot or derived system adjustments.
HR can correct clock-in and clock-out alongside attendance status to recalculate overtime and lateness through the same payroll services.
The correction calculation rejects supplied punches from another attendance date and reversed or equal time ranges, while preserving status-only records, missing punches and the explicit absent-day midnight pair.
The existing same-day attendance clock contract applies; multi-day and overnight punches are not inferred or silently normalized.
Review and reissue recalculate under the tenant transaction fence and reject changed statutory or ordinary input evidence.
Generated statutory and overtime lines retain stable component, rule, or attendance-policy references across calculation and review.
Reissue applies the existing component, total and missing-insurance guards, replaces unpaid payroll and stores the next PDF revision atomically.
Reissue and settlement follow the school's payroll approval setting, so a correction cannot bypass an independent approver.
Both principal workflows require an eligible approver who did not start, last calculate or review the correction and still has access to the employee.
An eligible alternate can take over if the principal prepared the correction or cannot approve that employee.
Only principal-only approval permits the existing school-authorized self-finalization exception.
Changing the approver or pausing approval takes effect on the next reissue or settlement.
Each completed correction writes a payslip_correction audit event with the preparers, the approver and the approval setting version.
The assigned approver receives an [HR notification](#hr-notifications) when a reviewed correction is ready for a second person.
The original PDF and correction evidence remain readable.
Subsequent corrections start from the latest applied correction amounts and attendance, including after a non-monetary document replacement, so recalculation cannot silently restore an older amount or raw attendance.
The resulting payroll evidence identifies its attendance source as payslip_correction.
Cancellation retains the draft and allows payment to proceed; repeated cancellation returns the same cancelled record.
Pending corrections block payment and non-monetary replacement with an actionable error.
Corrected ESIC evidence invalidates later unlocked contribution-period calculations, including when coverage is removed from the source.
Executed correction continuity, fault-injection and authenticated browser cases are recorded separately in the specification ledger and implementation handoff.
On 2026-10-07 the user deferred DOC-15 current Gujarat legal-format verification for both private unaided and government-aided schools and asked engineering to proceed with the existing document.
This deferral does not change statutory calculations, signature fields, immutable issued records or authorization guards, and does not establish legal certification.
Paid corrections retain the paid original and stage signed source-component differences in a selected later unlocked payroll.
Settlement validates source review freshness, target membership, current preview evidence, reconciliation and recovery constraints under the tenant fence.
After checking for an exact retry, settlement requires the latest successful target preview for its month, academic year, staff scope and input revision.
Recalculating with unchanged inputs replaces the earlier preview for settlement.
It supersedes target previews and removes the affected employee's snapshot and reviews, requiring ordinary recalculation, review and locking.
The ordinary payroll calculation applies each committed correction once after attendance and statutory calculation, so source-period differences are neither prorated nor assessed as new target-period ESIC wages.
Subsequent corrections start from the previous applied correction's logical source evidence and attendance without changing the paid snapshot.
Corrected source coverage is used when resolving contribution-period continuity.
Employee contribution increases require corresponding positive source-period earnings; employer contribution differences never become employee deductions.
Recovery validates the aggregate deduction limit against supported statutory wage classifications and rejects unknown custom earning classifications.
The current recovery classifier supports canonical Basic, DA, retaining, special and medical allowance names, with HRA and transport exclusions and the statutory inclusion floor.
Unknown custom recovery classifications return an actionable error rather than an invented statutory treatment.
Executed statutory, security and concurrency cases do not establish browser or jurisdiction-specific legal acceptance.
The document-detail replacement operation is not a monetary correction mechanism.

## Review a full-month salary estimate

HR selects a staff member and preview month to see saved gross, effective salary date and current statutory decisions.
The summary retains the saved template version and agreed gross for gross-protected assignments.
For employer-cost assignments, a changed ESIC policy version rebalances the transient earning distribution with the existing salary calculator while preserving the saved monthly target.
Salary-template previews and saved summaries use the same professional-tax rule ordering and configured cessation-month exemption as monthly payroll.
Missing rules or wage classifications remain actionable blockers; missing registration numbers remain follow-up warnings.
Actual attendance, loss of pay and one-time adjustments belong to Run Payroll.
Existing unlocked payroll receives corrected contributions on refresh and changed rows require renewed review.
Locked payroll and finalized or paid payslips remain immutable.

## Read-only table export

View an authorized table, apply filters and choose Excel or PDF from its shared Export menu.
The server captures the complete matching population and publishes a private download after successful materialization.
See [states, access and exceptions](./references/hr-table-exports.md).

## Migrate ESIC policy assignments

`NamedEsiPolicies` groups unambiguous tenant statutory versions into Standard ESIC and fills policy references on existing template versions and salary revisions.
Duplicate legacy effective starts remain unassigned and surface setup blockers rather than choosing an arbitrary version.
Staff Review resolves each effective compensation revision's selected in-platform policy; an unrelated missing default does not block named assignments, externally managed staff or an empty staff population.
An unassigned in-platform revision or a selected policy without an effective version remains a setup error, consistent with monthly payroll.
The school rule endpoint continues to require the actual default policy and never substitutes a named policy.
The v3 statutory-settings backfill creates a default baseline only when that default has no rule history and legacy effective starts are unambiguous.
Another named policy's version 1 does not suppress this baseline; existing default history, including future, inactive, expired and deleted versions, is retained without filling deliberate gaps.
Unambiguous orphan legacy versions are adopted only when the default has no history; existing named history is never merged with orphan rows by the backfill.
The backfill runs only through an explicitly enabled seeding workflow; a schema-only deployment does not repair an existing tenant's missing default.
School Settings uses the staff-impact preview for its review status and the default-rule request only for help text, so valid named assignments can be reviewed and school settings saved without substituting a default.
An existing tenant with missing staff assignments, ineffective selected versions or ambiguous legacy history still requires inspection and an explicit administrator decision; deploying this code does not change those records.
Existing legacy versions retain school-level calculation settings until a named policy version supplies its own settings.
Migration does not rewrite payroll snapshots, calculation JSON or issued payslips.
Policy writes share the payroll input fence and invalidate affected unlocked employee months; locked payroll and issued documents remain protected.

## Employee work shift cutover

1. Pause employee/shift writes, attendance processing and payroll jobs during a coordinated maintenance window.
2. Back up the database and rehearse migration against a disposable PostgreSQL copy.
3. Verify the database target and run scripts/hr/work-shifts-preflight.sql. `RepairKnownOwnerlessShifts` copies only the two reviewed Afternoon Shift and Full Day Shift definitions used by DDVS/QADEMO02 into tenant-owned school shifts, then moves those tenants' employee and standard references. It leaves the originals untouched and fails if the reviewed names, hours or tenant references have changed. Resolve any other missing, foreign-tenant, ownerless references or invalid tenant-owned definitions (including unassigned definitions) through an approved audited repair. The script uses a read-only transaction and returns category counts followed by sensitive row-level diagnostics. Share counts only in deployment logs; categories may overlap. Migration failures report the same count categories without identifiers. Do not bypass the preflight or rerun deployment until the repair and cutover are approved.
4. Apply RepairKnownOwnerlessShifts and then SeparateEmployeeWorkShifts before deploying the matching backend/frontend pair.
5. Reconcile copied definitions and baseline assignments with original references, preserving attendance, school-class references and locked payroll snapshots.
6. Smoke-test both catalogues and dated employee assignments, then resume processing.

The migration copies all tenant-owned definitions, including unassigned records.
Ownerless unreferenced school records remain untouched and are not inferred into HR ownership.
Employees with null references remain unassigned and require HR scheduling before shift-dependent operation.
ImportedLastKnown baselines cover the known employment/attendance boundary and explicitly identify incomplete historical provenance.
No historical attendance or payroll is recalculated.

Before reopening writes, rollback uses the verified pre-cutover backup and previous application versions.
After reopening writes, use a reviewed forward repair; the migration intentionally refuses destructive Down execution.
The migrator needs permission to install the `btree_gist` extension if it is absent. On Azure Database for PostgreSQL Flexible Server, add `btree_gist` to the server's `azure.extensions` allowlist before running the cutover migration; keep any extensions already allowed. This is a server parameter, not a database migration setting. After the parameter change takes effect, rerun DbMigrator so it can install the extension and create the non-overlap constraint.

## Run a staff appraisal

1. Choose an academic year, a unique cycle name and a period within the year.
2. Define 1 to 20 criteria with positive integer percentage weights totalling 100 and assign up to 100 distinct employees to named reviewers per batch.
3. Launch to freeze the terms and open self-reflection immediately.
   An independent manager can open an existing review and use Add staff to cycle for additional batches.
   Each batch inherits the original criteria and approval levels and leaves existing feedback and scores unchanged.
   Dates describe the assessment period, so late responses remain possible.
4. After reflection, the reviewer supplies evidence and a 1 to 5 rating for every criterion, feedback and a development plan.
   A manager may change the reviewer with a reason before ratings are submitted.
5. An independent manager publishes the result.
   The score is the sum of each rating multiplied by its percentage weight divided by 100.
6. The employee acknowledges receipt or raises a reasoned dispute.
   An independent resolver records the decision and may replace the complete rating set while retaining the original.

Use [CBSE SQAAF section 3.1.3](https://cbseacademic.nic.in/web_material/Circulars/2023/SQAA_Framework_Apr2023.pdf#page=147) and [Gujarat quality and assessment guidance](https://samagrashiksha.ssagujarat.org/en/Quality-Education,-Assessment-Monitoring) as inputs to school policy.
The examples do not constitute board certification or a prescribed GSEB formula.
Coaching notes, CPD credits, salary decisions and retired appraisal records remain separate.

## Payroll review for Indian salary deductions

Use the [Income Tax Department salary withholding guidance](https://www.incometaxindia.gov.in/hi/w/tds-rates) and [tax computation reference](https://wm.incometaxindia.gov.in/w/tax-rates-and-computation) when checking a calculation.
Salary TDS is selected per reviewed employee and month.
The supported case is a resident with a valid PAN, salary-only income, regular monthly payments through March, and the default new tax regime in April 2026 through March 2027.
Include salary and withholding from prior employers in the reviewed figures.
The calculator deducts INR 75,000 once, applies annual slabs, rebate, marginal relief and cess, then allocates the balance after prior withholding across remaining months including this month.
Recalculate from updated totals each month and reconcile in March.
Use manual review for other tax years, projected salary above INR 5,075,000, short payment schedules, excess prior withholding, other income, exemptions or any other exceptions.
Payroll checks every unlocked row that has no income tax deduction.
It estimates the April to March salary from finalized and paid payslips, this month's earnings and a full month's pay for each month left to March.
No later months are projected for an employee who leaves this month.
If tax would still be due after earlier TDS, the row shows TDS_REVIEW_REQUIRED and cannot be locked.
Clear it with a calculated deduction, a verified manual salary TDS deduction or a recorded reason why no TDS is due.
For a manual deduction or correction, choose the explicit salary TDS option and check the amount and reason.
The deduction name alone is insufficient.
For returning staff, the estimate includes pay, TDS and any decision from their earlier employment in the same tax year.
A month without earnings needs no review.
Locking repeats this check, so issuing an earlier month can require the later month to be recalculated.
A recorded reason lasts for the tax year and stops applying if the estimated salary rises.
A row without TDS always needs review when the estimate is above INR 5,075,000.
Months outside the supported tax year block locking with `TDS_RULES_UNAVAILABLE` until manual TDS or a valid no-TDS-due reason covers that tax year.
For an unsupported year or an estimate above the maximum, a recurring line label alone cannot establish review.
Match a positive TDS adjustment by source and reason or document why no additional TDS is due.
The check does not judge the amount of a manually entered deduction.
It cannot see salary from a previous employer or months paid outside this system, so include those in the manual review.
Unpaid payslip corrections repeat the check when earnings increase or the correction removes an income tax line.
Paid settlements recheck pay in the target month.
TDS withheld through a settled correction counts towards the same tax year.

For regular cash earnings the configured PF components are subject to the half-pay wage floor from the first full month under the new definition.
The standard INR 15,000 and INR 25,000 capped schedules follow the ceiling in force for the payroll month without editing the stored rule.
Higher and uncapped agreements retain their own ceiling.
September 2026 uses 16 days under the earlier ceiling and 14 under the new one.
First-time entrants over the earlier ceiling have no contribution for the first period.
Check the [EPFO transition examples](https://arfma.org/resources/government-circulars/epfo-wage-ceiling-faqs-2026.pdf#page=2) and [Ministry FAQ 121](https://www.labour.gov.in/static/uploads/2026/11/da640b1558a315e81e22ce5ac12f463f.pdf#page=25).
Partially paid transition months require separate review.
Verify unusual allowances, noncash earnings, higher-wage agreements and fund remittance allocations separately.

## Annual settlement and default policy impact

Finalize after the last day of the academic year in the school's time zone.
A settled employee's paid leave cannot be reused by creating, approving or cancelling a request against the closed year.
Policy transfers retain earlier consumption by paid type.
Yearly and monthly accrual rules remain separate.

Payroll, attendance and linked work calendar previews count distinct employed staff over resolved assignment periods, including inherited defaults.
Changing a default may reach earlier unlocked months of that academic year.
Review locked snapshot warnings and recalculate after any change to staff membership, assignment dates or the proposal.
School-wide totals can exceed the scoped detail sample of up to 100 people.

## Payroll funding and expense recording

Direct payroll locking and approval finalization require an active school bank account for the academic year. The server checks the verified selection’s net salary payable against the opening balance plus confirmed recorded bank credits less confirmed debits. Insufficient funds or an unconfigured opening balance block finalization. One automatic Payroll expense records the net salary of the successfully finalized staff in the same transactional unit of work as payroll issuance. Retrying a command receipt returns its previous result without creating another expense.

Reissuing an unpaid payslip records the change in net salary as a second Payroll expense on the same bank account.
An increase needs enough balance in that account, and a decrease is recorded as money returned to it.
The payslip, its expense and the correction are saved together, so a failure or retry never records the difference twice.
If the original payroll expense or bank account is missing, stop and ask Finance to reconcile the original posting before changing net pay.
A correction that leaves net pay unchanged requires no additional posting.
A paid settlement records no separate expense because the later payroll includes the difference.
