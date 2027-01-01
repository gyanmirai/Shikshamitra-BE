---
module: hr
domain: product
content_type: Reference
status: canonical
updated_on: 2026-12-27
owner: backend-team
audience: humans-and-agents
---

# Understand HR product behavior

TL;DR: HR manages employee records, attendance, leave, payroll, HR policies, professional management, reports, notifications, and calendar-backed HR scenarios.
Use this page for business behavior and shipped-surface status before reading API or code details.

## New-school starter policies

New schools created through the host tenant API or the legacy tenant API opt into editable HR starter settings. Policies need a real academic year, so they are created when that school's academic year is first saved, including through initial setup. The legacy creation path also initializes any empty years its existing seed pipeline has just created. The production host flow does not invent academic years, employees, holidays, salary amounts, statutory rates, or demo records. Existing tenants are not backfilled.

| Setting | Starter value and rationale |
|---|---|
| Work calendar | Active for the selected academic year's dates; Monday-Friday work week, Saturday/Sunday off; linked central holidays with overrides, initially empty. Uses existing standard school calendar and API conventions. Schools can change the weekly pattern and add local holidays. |
| Attendance | Active default, manual status capture (no device setup required), manual corrections allowed, missing punches require review. Full-day and half-day thresholds of 75% and 50% (less worked time than the half-day threshold counts as absent), five-minute grace and three late arrivals remain editable; penalties, early-exit rules, overtime and payroll preview are disabled. Holiday work creates no automatic benefit. |
| Shift | One tenant-wide editable morning shift, 07:00-12:30, grounded in the existing demo catalogue's morning timing. Employee validation requires a shift reference even for manual status capture. Existing shifts are preserved; no employees/classes are automatically assigned. Later academic years neither duplicate the shift nor restore a deleted starter shift. |
| Payroll | Active default using working days and full working Saturdays when the calendar makes Saturday a workday. Matches the existing standard payroll basis; no manual month overrides, holiday pay overrides, locks, salary values or statutory deductions are configured. Review before payroll. |
| Leave | Active default with the two required paid/unpaid rules. Both have **zero unconfigured days**, yearly accrual, approval required, no negative balance, carry-forward or encashment. This supplies valid employee policy references without choosing contractual leave entitlements or automatically generating unpaid leave. Administrators must configure leave before requests can be accepted. Request controls start at zero notice days, 30 days per request, half-days allowed, no attachment requirement. |

These are onboarding settings, not a claim of legal compliance or recommended leave entitlements. Policy names identify starter/review settings; the leave description explicitly explains the unconfigured allocations. They are ordinary records visible and editable through existing HR Policies and Rules APIs/UI, with the usual permission and impact-confirmation checks; the shift appears in HR Work Shifts and the employee selector. Employee finalization can resolve attendance, payroll, leave and calendar references. Salaries, academic scope and reporting-manager requirements retain their existing workflows.

Initialization is transactional, tenant-scoped and repeat-safe. A completed academic year is never reseeded after customization or deletion. Any existing policy setup (including drafts or archived records) is preserved as a whole. See [policy architecture](./references/policy-architecture.md) for lifecycle details. No startup/migrator backfill or public backfill endpoint is added.

## Product areas

HR behavior is split by operational area:

| Area | Status | Behavior owned by backend HR |
|---|---|---|
| Dashboard | Implemented | English module overview for workforce, leave approvals, onboarding, appraisals, seven-day attendance, and this month's payroll steps |
| Employees | Implemented | Employee lifecycle, profile data, documents, I-card data, status transitions, payroll details, reporting manager, and academic scope |
| Attendance | Implemented | Manual attendance, attendance tracking, grouped register, imports, automated runs, locks, and payroll tags |
| Leave | Implemented | Paid and unpaid leave policies, leave requests, approvals, balances, leave center, and payroll impact |
| Payroll | Implemented | Component settings, versioned compensation revisions, Monthly salary and Monthly cost to school (CTC) quotes, ESI statutory setup and calculation, readiness, preview, reviews, adjustments, lock, salary slips, and PDF output |
| HR policies | Implemented | Work calendar policies, attendance policies, payroll policies, assignments, effective preview, versions, audit, and holiday impact |
| Staff appraisals | School permissions | Formal cycles for teaching and support staff with school-defined weights, reflection, evidence, publication and independent dispute resolution |
| Staff development | School permissions | Personal growth goals, optional mentors, shared observations, follow-up, verified CPD claims and an internal worksheet |
| Reports | Implemented | Reusable private/school templates, guided generation, captured results, and Excel/PDF downloads |
| Notifications | In app and email | Approvers and affected staff receive [HR event notices](workflows.md#hr-notifications) in the app, with optional email per event. School-wide operators can enable [attendance emails](api.md#staff-attendance-email) by status and review provider outcomes. Only the marked employee's current active school login can receive the email. |
| Events and holidays | Calendar | [Calendar reads](api.md#calendar-and-reports-api-families) apply school and audience visibility |
| Professional tax | Implemented | [Payroll settings](api.md#payroll-api-families) manage school-specific slabs for the compensation jurisdiction and payroll month |
| TDS | Partial | Reviewed monthly adjustments calculate default-regime salary withholding for eligible residents when the month has published rules |
| Training | School CPD | [School CPD records](api.md#school-cpd-and-personal-staff-records) cover school training, personal claims and independent verification |

## Payroll approval choices

A school chooses one [approval workflow](workflows.md#payroll-approval-and-section-review) for future payroll submissions.

| Workflow | Review and issuance |
|---|---|
| Direct finalization (default) | Another authorized person must lock the rows reviewed by HR. |
| Section review | Section heads can check staff assigned to their role and school section before HR locks payroll. The finalizer must be different from each payroll row reviewer. |
| Principal approval | A designated approver other than the submitter finalizes each payroll batch. |
| Section review and principal approval | Applicable sections review in parallel before a single independent approver can issue the consolidated submission. |

Section review alone never issues payslips.
Finalization issues official payslips, and payment remains a separate action.
A person cannot act on their own salary in any mode.

## Business rules that protect data

Treat these rules as critical because HR feeds payroll and staff records:

| Rule | Consequence |
|---|---|
| Employee data is tenant-scoped | Queries and reports must not cross school boundaries |
| Employee status changes require valid transitions | Left or retired employees cannot silently become active through unrelated updates |
| Marking a person Inactive turns off their sign-in | Suspended staff cannot sign in or keep an open session, and only a login paused this way returns on activation |
| Attendance locks protect payroll basis | Locked days or batches must block or control edits |
| Leave policies separate paid and unpaid rules | Payroll impact depends on paid type and policy resolution |
| Effective compensation revisions are the recurring salary source of truth | Superseded and legacy non-effective records cannot silently drive payroll |
| One-time salary components remain separate | Temporary earnings and deductions cannot change the effective recurring compensation revision |
| Saving recurring compensation is direct and immutable | Every save is recalculated on the server and creates a new effective revision without an approval queue |
| Employee activation requires payroll readiness | New employees remain Inactive until an effective salary covers the later of joining month or current payroll month and valid calculation rules exist; pending PF/ESIC registration is a follow-up warning and eligible contributions still apply |
| CTC protection applies to unlocked payroll | The recurring period cost is reconciled to the prorated approved CTC using the effective employer contributions. Explained scheme-application differences still warn without changing gross. Unsolvable differences block locking. |
| Earning component dependencies are tenant-scoped and acyclic | A percentage component cannot reference itself, another tenant, an inactive target, or a dependency chain that returns to itself |
| Payroll preview and lock use the same policy basis | Salary slips must match the locked payroll snapshot |
| Policy assignments resolve by specificity and date | Employee overrides beat group assignments, and defaults are fallback only |
| Reports must be reproducible and scope-safe | Captured rows and downloads stay fixed, remain private, and require current source permissions and record scope |

## Salary package protection

Monthly salary fixes recurring gross, while Monthly cost to school (CTC) protects recurring gross plus applicable employer contributions.
Payroll prorates the approved CTC once using payable days, then evaluates the existing earning formulas and effective PF and ESIC rules at the resulting gross.
One-time amounts and their statutory effects stay outside the recurring target.
The period result and any gross adjustment are recorded with the payroll snapshot and copied to the salary slip.
Locked payroll and issued slips retain their recorded values.

A compensation manager can preview and apply a new CTC revision using the approved employer cost in a Monthly salary revision.
The signed preview binds the employee, source revision, effective month, and current calculation.
Applying it creates an effective revision through the existing save workflow while retaining the source in history.

## Unpaid payslip funding

Reissuing an unpaid payslip with a different net amount requires links to the original payroll expense and bank account.
If either link is missing, `HR:Payroll:030064` stops the reissue before any expense or replacement document is recorded.
Finance must reconcile the original funding before the reviewed correction can proceed.
A correction that leaves net pay unchanged needs no additional posting.
See [payroll funding and expense recording](workflows.md#payroll-funding-and-expense-recording) for the bank checks and retry behavior.

## Product behavior by area

Use this map to choose the right API and source path:

| Area | Key behavior | Read next |
|---|---|---|
| Employees | Create, search, edit profile tabs, manage documents, update status, assign reporting manager, and manage payroll details | [api.md](./api.md#employee-api-families) |
| Attendance | Capture day attendance, import files or device rows, track registers, adjust rows, and lock batches | [workflows.md](./workflows.md#attendance-workflows) |
| Leave | Configure paid and unpaid policies, submit leave, approve or reject requests, and update balances | [workflows.md](./workflows.md#leave-workflows) |
| Payroll | Configure components, assign salary structures, preview, review, adjust, lock, and generate slips | [workflows.md](./workflows.md#payroll-workflows) |
| Policies | Manage calendars, payroll policies, attendance policies, assignments, impact previews, versions, and audit | [references/policy-architecture.md](./references/policy-architecture.md) |
| Reports | Build report definitions, preview, export, and track history | [api.md](./api.md#reports-api-families) |

## Salary withholding review

An unpaid month needs no TDS review.
Payroll blocks issuance when withholding appears due and a paid month has no positive income tax deduction.
An unsupported tax year or an annual estimate above the calculator's limit requires explicit review even if a recurring component is named TDS.
An authorized reviewer must mark a verified deduction as manual salary TDS with a reason or document why no additional TDS is due for the April to March tax year.
Changing the name of an ordinary adjustment cannot meet this requirement.
A higher salary estimate or a new tax year requires a fresh assessment.
Locking rechecks the estimate against issued pay, including prior employment at the same school.
An unpaid payslip correction rechecks withholding if earnings increase or the deduction is removed.
An unrelated correction to a historical untaxed payslip preserves the original treatment.
Paid slips retain their deductions and any settlement earnings are checked in the target month.

The school verifies manual deductions, outside earnings, exemptions and eligibility for the supported calculator.
Payroll does not prepare tax declarations or file returns.
See the [payroll workflow](workflows.md#payroll-workflows) for the supported calculation and exceptions.

## Canonical contract rule

Use [api.md](./api.md) for current endpoint behavior.
Use current source files for behavior that is not covered here.
Do not restore old generated exports or old planning docs under `docs/`.

## Employee work shifts

Work shifts are tenant-owned HR records assignable to any employee, independently of job roles and access roles.
School sessions and employee working hours have separate catalogues and lifecycles.
This release supports daytime working hours only, one assignment per employee per date, and inclusive start/exclusive end dates.
Overnight shifts, split shifts, rosters and historical corrections are not supported.

Assignments capture immutable shift-name and time snapshots.
Unreferenced definitions are editable; assigned definitions require a new work shift to change hours.
Renaming or deactivating a definition preserves existing assignments.
Deactivated definitions cannot receive new assignments, and referenced definitions cannot be deleted.

Changes start today or later, no earlier than joining, and cannot affect saved attendance or locked payroll.
Future changes preserve subsequent scheduled assignments.
Cancelling a future assignment extends its predecessor until the next change.
Historical evaluation uses the assignment for each attendance date, including monthly late-arrival counts, payroll overtime and teacher availability.
Missing required assignments fail explicitly rather than using school shifts.
Imported baselines identify the last-known configuration; they do not reconstruct historical schedule changes.
