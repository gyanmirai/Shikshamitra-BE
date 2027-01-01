---
module: hr
domain: api
content_type: Reference
status: canonical
updated_on: 2026-12-31
owner: backend-team
audience: humans-and-agents
---

# Use HR backend APIs

TL;DR: this is the canonical backend HR API map.
Use it for endpoint families, permissions, request conventions, errors, and known partial surfaces.
Use current controllers and application contracts when route behavior is unclear.
Do not restore raw generated exports under `docs/`.

Advisory school setup-review endpoints and storage are documented in [setup review](references/setup-review.md).

## Shared request rules

Use the stable error code for branching and the localized detail for staff guidance.
Every constant in [HRErrorCodes](../../../src/ShikshaMitra.Domain.Shared/HR/HRErrorCodes.cs) needs an English entry in [the localization catalog](../../../src/ShikshaMitra.Domain.Shared/Localization/ShikshaMitra/en.json).
Duplicate staff PAN, Aadhaar and email checks and bank account and IFSC format checks must omit submitted values from error messages and exception data.

All tenant-scoped HR APIs require authentication and tenant context:

```http
Authorization: Bearer your_access_token_here
__tenant: your_tenant_id_here
```

Mutating endpoints must enforce backend authorization.
Hidden frontend buttons are not a security boundary.

## HR setup readiness

`GET /api/hr/setup-readiness?academicYearId=<id>` returns `isReady`, `academicYearId`, `availableYears`, and `checks`.
Each check contains `code`, `step`, `state`, `reason`, `canConfigure` and an optional non-blocking `warning`.
Operators with leave policy View access receive a warning when an otherwise ready default has any active limited rule allocating zero days.
Reviewing an existing ready policy in the editor also requires Edit access.
For unresolved setup, Edit alone requires a non-archived candidate, while Add allows creating a new policy.
Unlimited and inactive rules do not trigger this warning.
An intentional zero remains valid and does not affect readiness or grant leave.
States are `ready`, `missing`, `inactive`, `invalid`, `conflicting`, or `unknown`.
The application service requires an active current-tenant identity and at least one existing operator action from `HrSetupPermissions.Operators`; self-service and read-only grants alone do not authorize this summary.
The response contains configuration status and academic-year choices, without employee records, compensation amounts, or protected configuration details.
Omitting the academic year reports year-specific checks as unknown and offers existing tenant years; a foreign or nonexistent year returns 404.
Checks cover usable shifts, explicitly approved employee roles for both staff groups, unique active default policies and referenced calendars, valid active earnings, and at least one usable active salary template with its required dependencies.
The `pf-coverage` check in the `salary` step also requires a non-cancelled current-tenant PF coverage record effective by the current school month in the configured time zone (default Asia/Kolkata).
Either Covered or Not covered satisfies this configuration check; it does not require PF enrollment or change PF calculations.
If the school is covered, the salary step also requires an active PF rule effective on the first day of the current school month.
Missing coverage keeps `isReady=false`, even when the salary template is usable.
Its `canConfigure` requires the existing PF Rule View and Add grants and backend-confirmed school-wide scope, matching the coverage editor and save endpoint.
The read does not seed defaults, record review acknowledgements, enable schemes, or persist progress.
An explicit year-specific check stores only the resulting school readiness flag, its revision, and its validity dates.
The existing `GET /api/hr/dashboard/overview` reads that flag when `setupAcademicYearId` is supplied and the caller has operator access.
It returns `hrSetupReady` as true or false when the saved result still matches the configuration revision and applicable statutory months.
A missing, stale, or inaccessible result returns null.
Changes to readiness inputs update the school revision in the same transaction as the configuration change.
The saved result is advisory and payroll commands use their own validation.
Configuration writes continue through their existing authorized endpoints, and operational validation remains authoritative.

## Employee picker lookup

`GET /api/employees` accepts one-based `page` (1 to 1,000,000) and `pageSize` (1 to 500, default 10).
The directory and picker validate page bounds before calculating the offset.
`GET /api/employees/options` accepts one-based `page` (1 to 1,000,000), `pageSize` (1 to 50, default 25), optional `search`, and optional `status`.
The response contains `items` with `id`, `fullName`, and numeric `status`, plus `hasMore`.
Name, employee-code, email, and phone searches use the directory's existing search semantics.
The service applies the same authorization and visibility filters before paging, orders by first name, last name, and ID, and reads at most one extra row to determine `hasMore`.
The lookup does not calculate a total count or enrich organization, role, or shift details.
Payroll Structure filters active staff on the server; Payslips leaves status unfiltered for historical staff.
Deploy this backend endpoint before the frontend picker changes.

## Employee API families

Authenticated onboarding operations require school-wide HR scope and the action permission, including table reads and file downloads.
Applications have no reliable stage ownership before finalization.
Public invitation submission remains token-bound.
Each authorized full bank read records an `employee_bank` event with action `revealed`, the operator and employee, without bank values.

`GET /api/employees/reporting-manager/options?search=...` requires Staff View and returns existing visible active employees plus active, unlocked, current-tenant administrator logins without an employee profile. Administrator eligibility uses current database membership in the configured administrator roles. Linked employee profiles retain the directory's active/status and joining-date rules. No role, scope, or permission is granted by this lookup.

`PUT /api/employees/{employeeId}/reporting-manager` still requires a nonempty `reportingManagerId` and Staff Edit with employee scope. `reportingManagerKind` is `Employee` (default for existing clients) or `TenantAdministrator`. Employee IDs persist in `ReportingManagerId`; administrator login IDs persist in the separate `ReportingManagerUserId` identity foreign key. The server rechecks administrator eligibility at save, rejects self-reference, and clears the other reference on a swap. GET returns the saved manager's `id` and `kind`; existing inactive assignments remain readable. Staff-only reporting hierarchy, scope inheritance, leave and review access rules are unchanged.

Apply `AddAdministratorReportingManager` before starting the updated backend, then deploy the frontend selector. The additive nullable column, restricted identity foreign key and exclusive-reference constraint preserve existing employee-manager relationships. No bootstrap backfill, synthetic employee profile, or tenant reseed is needed.

Employee APIs manage staff identity, profile data, documents, status, reporting, and employee payroll details:

| Family | Routes | Permission family |
|---|---|---|
| Employee list and profile | `/api/employees`, `/api/employees/{id}` | `HR.Employee.EmployeeList.*` |
| Employee picker options | `GET /api/employees/options` | `HR.Employee.EmployeeList.View`, same employee visibility and tenant filters as the directory |
| Staff role options | `GET /api/employees/assignable-roles` | `HR.Employee.EmployeeList.Add` OR `HR.Employee.EmployeeList.Edit` |
| Employee profile dashboard | `/api/employees/{id}/dashboard` | Own employee or `HR.Employee.EmployeeList.View` with HR user-scope enforcement |
| Personal info | `/api/employees/{id}/personal-info` | `HR.Employee.EmployeeList.*` |
| Controlled account email | GET/PUT `/api/employees/{id}/account-email` | `HR.Employee.EmployeeList.Edit` AND `AbpIdentity.Users.Update`, employee scope |
| Family info | GET/PUT `/api/employees/{id}/family-info` | `HR.Employee.EmployeeList.View` / `.Edit`, employee scope |
| Academic permission | GET/PUT `/api/employees/{id}/academic-permission` | Staff View/Edit and employee access; bounded creation delegation described below |
| Additional info | `/api/employees/{id}/additional-info` | `HR.Employee.EmployeeList.*` |
| Work experience | GET/PUT `/api/employees/{id}/work-experience` | `HR.Employee.EmployeeList.View` / `.Edit`, employee scope |
| Employee payroll details | `/api/employees/{id}/payroll` | [Employee List and Payroll Structure](#staff-payroll-profile-details) |
| Reporting manager | `/api/employees/reporting-manager` | `HR.Employee.EmployeeList.*` |
| Employee status | `/api/employees/{id}/status` | `HR.Employee.EmployeeList.*` |
| Employee deactivation check | `GET /api/employees/{id}/status-deactivation-check` | `HR.Employee.EmployeeList.Edit` and employee scope |
| Document settings | `/api/employees/documents`; a type with uploaded staff files cannot be deleted (`HR:Employee:010049`) | `HR.Employee.EmployeeList.*` |
| Employee documents | `/api/employees/{id}/documents` | `HR.Employee.EmployeeList.*` |
| Employee onboarding | `/api/employee-applications*` | `HR.Employee.EmployeeOnboarding.*` |
| Public employee application | `GET /api/public/employee-applications`, `POST /api/public/employee-applications/submit` | Anonymous with `X-Employee-Application-Token` |

Employee create and update flows must protect email, mobile, date of birth, date of joining, role, and academic scope consistency.

`GET /api/transport/staff?includeDirectoryStaff=true` includes active drivers and conductors
visible in the caller's HR employee scope alongside saved Transport Staff profiles for the selected
academic medium. Both types of rows participate in the same search, filters, and pagination. A row
with `isDirectoryOnly: true` uses the HR employee ID and can be configured through the existing
Transport Staff create operation. Saved profiles use their Transport Staff ID.

Transport Staff reuses the HR employee document record. Its scoped
`/api/transport/staff/employee-documents` checklist reads only document types allowed for the transport role.
Schools can map HR document setting IDs using the role arrays
`Transport:StaffDocuments:{tenantId}:Driver` and `Transport:StaffDocuments:{tenantId}:Conductor`.
The default Driver checklist reuses an existing driving licence type. A school with no matching type
gets one optional HR document type during its first authorized Driver licence upload. Conductor
uses the school mapping. Missing requirements remain advisory during route assignment.
Transport upload requires the existing Transport Staff permission plus
`ShikshaMitra.Module.Transport.TransportStaffManagement.UploadDocuments` or authorized HR document editing.
File preview continues to require HR employee document read access and employee scope.
The checklist returns `schoolDate` for the licence expiry picker. Driver saves reject a licence
number used by another employee in the school (`TR:Staff:050009`), ignoring case, spaces and
hyphens. A new or changed expiry must be on or after the school date (`TR:Staff:050010`). Updates
to other fields may keep the same driver, licence number and historical expiry date.

The deactivation check returns reporting-manager eligibility and advisory `libraryClearanceStatus` and `libraryOutstandingLoanCount`. Library totals require exact `Library.LibraryMembers.View` and school-wide scope. Narrow assignments receive Limited with their permitted count. Restricted returns a null count. HR's existing `canDeactivate` decision continues to enforce the direct-report rule. Library staff process physical returns through the original loan.

An employee status change to a non-active status requires an effective date from the employee's employment start through the current school date. `HR:Employee:010045` identifies an effective date before joining.
The staff record retains the reason for a status change.
Left and Retired are terminal for this operation.
Repeating the same exit status and effective date returns the stored response.
Changing the date or moving to another status, including Inactive, is forbidden here and uses an [exit correction](#exit-corrections).
The same transaction disables the linked tenant account, rotates its security stamp, revokes valid OpenIddict tokens and authorizations and ends active direct academic scope assignments.
Changing a person to Inactive disables the login, rotates the stamp and revokes tokens in the same way, but keeps direct academic scope assignments.
Changing them back to Active turns that login on again and requires a new sign-in.
A login closed for another reason, including one still off after an undone exit, stays off on activation.
New employees are created Inactive with a working setup login, which closes only when this operation marks them Inactive.
Staff cannot close their own or a school administrator's login through this operation, including by choosing Inactive.
Tenant API requests check the account's current active and deletion flags to reject still-valid bearer tokens on any server.
Run the account lookup after authentication and tenant resolution, before the request middleware reserves the endpoint unit of work.
The lookup uses its own nontransactional unit of work so that bulk commands can start independent transactions for individual records.
Run `EmployeeIdentityBoundaryApi_Tests` and `StudentFeeAssignmentApi_Tests` together when changing this middleware to verify account revocation and independent write transactions.
Operational status-change logs include the employee ID and transition and omit the free-text reason.

### Exit corrections

These routes sit under `/api/employees/{employeeId}/exit-corrections`.

| Method and route | Access | Behavior |
| --- | --- | --- |
| GET `/impact?lastDay=` | Staff edit and scoped modify access | Lists attendance and leave after the day and locked or paid months whose pay runs past it, without salary amounts or leave descriptions |
| GET `/` | Scoped staff view | Returns the latest 20 requests, newest first |
| POST `/` | Staff edit and scoped modify access | Requests a changed last day with `type` 1 and `lastDay`, or an undone exit with `type` 2; `reason` is required, up to 240 characters |
| POST `/{id}/decision` | Scoped staff view and `RunPayroll.Lock` | Approves or declines; the requester can only withdraw |
| POST `/restore-sign-in` | `AbpIdentity.Users.Update` and scoped modify access | Turns the login on after an undone exit |

Nothing changes until a different person approves.
The requester and approver cannot be the staff member concerned.
Only one request can wait at a time.
Approval checks the recorded exit again and returns 409 `HR:ExitCorrection:000008` if it changed.
Both actions return 409 `HR:ExitCorrection:000002` once a later employment record exists.
Self-approval returns 403 `HR:ExitCorrection:000006`, including through a login from another period of employment.
An approved change or undo sets the exit's own leave credits to `Reversed`.
It also withdraws a final settlement whose payroll is not locked.
The impact response names that month in `openSettlementMonth` and any locked ones in `lockedSettlementMonths`.

### Final settlement

These routes sit under `/api/employees/{employeeId}/final-settlement` and return the same current state.

| Method | Access | Behavior |
| --- | --- | --- |
| GET | `RunPayroll.View` | Returns the pay month, daily rate, unused and pending leave days, agreed and short notice, the open settlement and locked ones |
| PUT | `RunPayroll.Adjustments` | Creates or replaces the open settlement; send its `concurrencyStamp`, or null for a new one |
| DELETE `?concurrencyStamp=` | `RunPayroll.Adjustments` | Withdraws the open settlement |

Every route also requires scoped access to the employee.
The body has leave days, a notice choice (0 none, 1 deduct from pay, 2 pay in lieu) with days, and up to 10 named dues or recoveries.
The server prices leave and notice days, so clients never send those amounts.
An optional earning component on a due decides how ESIC treats it.

| Error | Status | Meaning |
| --- | --- | --- |
| `HR:FinalSettlement:000001` | 400 | The person has not left |
| `HR:FinalSettlement:000002` | 403 | Operators cannot settle their own record |
| `HR:FinalSettlement:000003` | 409 | Someone else changed the settlement |
| `HR:FinalSettlement:000004` | 400 | The settlement is empty |
| `HR:FinalSettlement:000005` | 400 | More leave days than are unused |
| `HR:FinalSettlement:000006` | 400 | The daily rate is unavailable |
| `HR:FinalSettlement:000007` | 409 | No open payroll month is left |
| `HR:FinalSettlement:000008` | 400 | Income tax must use the TDS review |
| `HR:FinalSettlement:000009` | 400 | An amount or component is invalid |

For a return after Left or Retired, post a new multipart `data` object to `POST /api/employees/personal-info` with `previousEmploymentId`.
This requires Add and scoped View and Edit on the previous employee in the current school.
Application finalization cannot request a rehire.
Supply fresh onboarding fields and a new joining date after the last working day and no later than today in India.
PAN and Aadhaar must match the prior identity, as must an existing date of birth.
The employee list and detail expose `statusEffectiveDate`, `hasSubsequentEmployment`, `isRehire` and `awaitingRehireApproval`.
Approval uses the regular change to Active after payroll readiness checks.
See [returning staff](./workflows.md#permanent-exit-and-return) for access and clearance rules.

`libraryOutstandingCustodyCount` is a separate advisory count of outstanding classroom copies assigned to the staff member. It requires school-wide scope with exact `Library.Custody.View` and `Library.AllBooks.View`. The field is null when the caller lacks this independent authority.

Staff Academic Permission reads use `academicYearId` and return the existing scope hierarchy shape.
PUT accepts `BulkScopeAssignmentDto`, with exactly the employee's linked user ID.
Existing-account scope management requires `ShikshaMitra.UserScope.BulkAssign`.
The staff endpoint forbids editing your own academic access, including with Bulk Assign.
Global assignments to your own account or to a role require school administrator membership.
Single and bulk scope grants, manual edits, reactivation and staff onboarding require assigned academic authority over every new branch.
Replacing, clearing, revoking, deactivating and editing existing assignments also require access to every affected branch.
Access inherited through reporting or derived from classroom assignments does not authorize delegation.

- Without that global grant, Staff Add/Edit may complete only the caller's inactive, never-transitioned staff draft and caller-created identity, with no other employee sharing that identity.
- Every submitted branch must fit within the caller's live academic scope. Ancestor IDs from a narrower assignment never authorize its parent subtree.
- Existing direct assignments must have this workflow's description and creator. Manual assignments remain protected.
- The target year's replacement, organization synchronization and cache invalidation share the existing transactional writer.

Global User Scope APIs retain their own View/BulkAssign checks. No role grants or scope rows are reseeded.

Before academic assignment, profile reads and edits may access the caller's own newly created staff draft.
The persisted `CreatorId` must match, status must be Inactive with no status-change history, and the employee must have no organization assignments, including deleted assignments.
The caller still needs the endpoint's action permission, current Staff Add, and at least one valid accessible HR stage. Missing or revoked scope denies access.
Organization assignment or any status transition ends this draft exception; normal employee scope applies. Payroll and other module-specific scope checks do not use it.
Family reads and writes enforce employee access in the application service as well as the controller.
Family PUT replaces all contacts and clears any omitted or null relation.
Each supplied contact needs a nonblank name, otherwise the request fails with `HR:Employee:010020` and preserves every contact.
Each entered country or state requires both a name of up to 128 characters and a code of up to three characters.
Family locations may be omitted or have both fields blank.
Onboarding finalization validates the selected family and additional details, including the 50-character second language limit, before creating staff.
Work experience PUT replaces the full list, with `[]` clearing history.
Each row requires organization (`mediumStageName`), designation and a start date.
An optional end date can equal the start date and cannot precede it (`HR:Employee:010046`).
Both dates use the written calendar day and cannot exceed today's date in the school time zone.
One invalid row rejects the entire list.
Onboarding submission and finalization use the same work history rules.
New entries store optional city, state and country separately, including their punctuation and ISO codes.
For older work history, the API retains the original address for review and parses only coded suffixes.
Check the city, state and country before replacing a previously flattened row.
Both family and work history GET responses return a strong `ETag` for that tab.
Use the exact value as `If-Match` on PUT and retain the returned ETag for the next edit.
The creation wizard uses `"empty"` only for an empty section.
An absent revision returns 428 and a stale revision returns 412 without writing the draft.
The school and employee write lock covers the revision check and replacement.
Reload the current version and reconcile the draft before retrying.
The staff role lookup returns `items` containing only `id`, `name`, `roleAudience`, `employeeGroupAudience`, and `employeeOnboardingAssignable` for explicitly approved Employee-audience roles in the current tenant.
Reserved Admin, Super Admin, Student, Parent and configured school administrator roles are excluded.
The lookup, creation and role change paths exclude any role with a permission the caller lacks.
Changing another employee's role also requires `AbpIdentity.Users.Update` alongside Staff Edit.
You cannot change your own role through Staff Edit.
Director, Principal, Vice Principal and IT Administrator start with staff onboarding approval disabled.
Aadhaar input must consist of 12 ASCII digits starting with 2 through 9.
Creating personal information with `policyOverride` requires `HR.Policies.Assign`; the onboarding default-policy confirmation marker also requires `HR.Policies.PreviewImpact`.
The common creation workflow checks these existing policy actions before creating an identity or staff record, and returns HTTP 403 with `errorCode: HR:Employee:010043` and `data.missingPermissions` when access is missing.
Creating personal information without an override keeps its existing Staff Add permission contract.
Policy list reads retain `HR.Policies.View` for attendance/payroll and `HR.AttendanceAndLeave.Setting.LeavePolicy.View` for leave; Staff Add/Edit does not silently grant policy administration access.
For `PUT /api/employees/{id}/personal-info`, omitted `designation`, `qualification`, and `identificationMark1` preserve their current stored values, including requests from older clients.
An explicit `null` or empty string clears only the supplied field; a supplied nonempty value replaces it.
Presence is tracked independently per field through JSON binding, contract mapping, and the application service; all other personal-info field semantics and create behavior stay unchanged.
Generic personal-information updates still reject email changes with HR:Employee:010034.
Use `PUT /api/employees/{id}/personal-info/with-picture` with multipart `data` and `profilePicture` for a replacement photo of up to 3 MB.
The same staff edit permission, employee scope and personal-information validation apply.
The previous photo is removed only after the replacement commits.
Use the authorized `GET /api/employees/{id}/profile-picture` when the profile reports `hasProfilePicture`.
Welcome email delivery retries once with the same in-memory setup link only after explicit temporary SMTP rejection.
Use Forgot password after permanent or uncertain delivery failures.

Employee personal-info (`dob`, `doj`), directory responses and work-experience (`startDate`, `endDate`) use calendar-date strings in `YYYY-MM-DD` format.
The personal-info and work-experience write contracts also accept legacy ISO date-time input and preserve its written calendar date regardless of offset.
A generic Identity update that would disconnect the linked staff email returns HTTP 403.
The controlled account-email endpoint is required for this change.
The controlled account-email GET returns userId, employeeEmail, accountEmail, userName and a concurrencyToken covering both records.
PUT requires email, a 5-512 character reason, confirmEmployeeVerified=true, that concurrencyToken and a non-empty idempotencyKey.
It validates the unique same-tenant employee-account link and rejects duplicate employee or Identity addresses and duplicate email-based usernames.
An email-based username follows the new email; a distinct username remains unchanged.
Identity validation, security-stamp rotation, persisted OAuth credential revocation, employee persistence and the HR audit event share one transaction and the delivery fence.
Request replay acknowledges its original write without restoring an old address after a later change.
HR:Employee:010039 means a stale edit or mismatched request replay; 010040 means an invalid account link; 010041 means the address or sign-in name is in use; 010042 means Identity rejected the change.
Current host validation and self-contained bearer-token expiry remain unchanged.
No new database table or schema migration is required.
Identity role DTOs expose `roleAudience` with `Employee`, `Student`, or `Parent`, `employeeGroupAudience` with `Teaching`, `NonTeaching`, or `Both`, and the Boolean `employeeOnboardingAssignable` approval marker.
New or changed employee role assignments return `HR:Employee:010035` unless the role has the Employee audience, `HR:Employee:010036` unless it supports the selected employee group, and `HR:Employee:010038` unless it is explicitly approved for onboarding.
Admin and Super Admin roles remain unassignable to employees even if stale metadata marks them as approved.
An ordinary update may retain an unchanged legacy custom role when its Employee audience and employee-group compatibility remain valid, but changing to that role still requires explicit approval.
Employee creation contracts reject an absent employee group with `Employee group is required.`, and the domain guard uses `HR:Employee:010037` for callers that bypass contract validation.
The versioned role metadata seeder backfills built-in employee-group classifications and onboarding approvals, defaults missing custom employee-group classifications to `Both`, and defaults missing custom onboarding approval to false.
Role audience metadata is stored in identity-role extra properties and requires no database migration.
Status transitions must be explicit and auditable.
An unsubmitted onboarding application may only be rejected or withdrawn, link regeneration is allowed only at Invitation sent, active workflow transitions move forward, and Finalized, Rejected, and Withdrawn are terminal.
Onboarding Add permits a school operator to issue a new invitation.
Reading an existing link and regenerating it require both View and Edit in that school.
Only the detail of an unsubmitted, unexpired invitation in the Invitation sent state includes an existing link.
Status updates, public submissions and finalization responses omit it.
Attempts to advance or finalize an unsubmitted application return `HR:Employee:010410`.
`POST /api/employee-applications/{id}/finalize` accepts `academicYearId` and `academicScopes`, requires both for a teaching employee, rejects them for a non-teaching employee, and persists the employee, identity, policies, scopes, organization assignments, and application status in one unit of work.
Profile-picture storage, employee-created publication, and the welcome email run only after that finalization unit of work commits.
Invitation application numbers use the varying sequential-GUID tail and retry only application-number uniqueness collisions in a bounded new transaction.
Treat public employee application invitation tokens as credentials.
Invitation links use `/employee-application#token=...` so the page request never carries the credential in its path or query.
Pass one `X-Employee-Application-Token` header on both public API calls.
Public responses are uncached and audit records retain the action without recording the submitted parameters.
Never log the header, full link or file contents.
The public link returns candidate name, email, and mobile for form prefill while the application accepts submissions.
Closed, submitted, and expired links still return application state and work assignment without candidate name or contact values.
Public submission uses multipart fields named `data`, `resume`, and `photo`, limits the complete form to 20MB, limits a resume to 10MB, limits a photo to 5MB, and checks each file length before copying it into application memory.
The upload boundary accepts only safe base filenames with matching extension and MIME allowlists, verifies PDF, Office, and image signatures after copying, rejects scriptable SVG or HTML payloads, and persists a server-selected canonical content type.
Previously stored uploads with a blank or `application/octet-stream` content type derive a canonical type from an allowed safe extension, but their bytes must still pass signature validation before download or finalization.
Public profile validation requires Family Caste, requires a family-member name when any family detail is supplied, requires organization, designation, and start date for a non-empty work row, and rejects dates after the current Asia/Kolkata institution date.
The employee profile dashboard returns stored attendance, approved-leave day overlays, leave balance, pending leave requests, and the resolved work-calendar holidays for the academic year that contains the requested date.
Stored attendance wins when an approved leave and an attendance record exist on the same date.
Approved-leave overlays do not create attendance records, and stored attendance alone drives the employee dashboard recorded-day count and percentage.
Dashboard calendar resolution loads only the applicable attendance policy and work calendar, so missing payroll or leave policy configuration does not discard valid attendance calendar data.
The endpoint returns explicit unavailable states when an academic year or leave policy is not configured and never synthesizes sample attendance.
The HR dashboard excludes approved-leave employees without stored attendance from the missing-attendance count and attendance-rate denominator.
Approved half-day leave removes one-half attendance unit but leaves the unrecorded remainder visible as missing attendance.
A stored attendance row suppresses the same-day leave overlay in HR dashboard totals and trend points.

### Application work assignment

Invitation creation checks the trimmed, case-insensitive email against existing staff and open applications within the current school.
Competing invitations for that address share a PostgreSQL transaction lock until the winning insert commits.
The duplicate receives HTTP 400 with `HR:Employee:010409`.
Another school may invite the same address independently.
Email delivery runs after the insert commits.

Invitation creation accepts optional `workAssignment`: `mode` is `specificOrganizations`, `schoolWide`, or `decideLater`. Specific work requires `academicYearId` and 1–100 unique `organizationIds`, using stage IDs from the actor/tenant/year-scoped `/api/app/academic-organization-options` catalogue. Other modes require no year and an empty ID list. Unknown, duplicate, empty, foreign, unavailable, or out-of-scope choices are rejected before invitation persistence/email.

List, detail, public-token and finalization responses expose the structured assignment with server-resolved `organizationLabels` and `academicYearName` snapshots, plus `workAssignmentDisplay` for exports. These are organizational context only. School-wide never assigns academic access, selects all units, changes roles or bypasses teaching validation. Functional `personalInfo.department` remains independent; legacy `departmentAppliedFor` stays readable and is never mapped to IDs or overwritten by public submission.

Finalization may supply a revised `workAssignment` and must set `workAssignmentConfirmed: true` whenever a structured assignment exists or is supplied. Saved or revised specific IDs are revalidated against current actor scope and hierarchy before employee creation. Missing/deleted years or organizations require HR review. Legacy clients may omit assignment; blanks remain unclassified. The additive `AddEmployeeApplicationWorkAssignment` migration must be applied by the normal release process before using this contract; this change does not execute migrations.

### Application finalization salary contract

`POST /api/employee-applications/{id}/finalize` requires `salary` using the existing `SaveEmployeeCompensationDto` contract.
The optional `statutoryProfile` is forwarded to the canonical compensation save as its statutory profile override.
Existing compensation Manage, statutory enrollment, employee scope, template, PF/ESIC, validation, and effective-month rules still apply.
The saved salary must cover the employee's required activation month.
The application ID supplies the stable initial salary idempotency key; concurrent submissions and response-loss retries return the same finalized employee.
The response includes `activationReadiness`, including the persisted `compensationRevisionId` and remaining blocker codes.
Employee status remains Inactive; activation remains a separate authorized status transition and login does not change employee status.
Deploy this backend contract before the corresponding frontend onboarding change.

## Attendance and leave API families

Check `isOwnAttendance` and `canEditOwnAttendance` before offering a direct mark change.
The server checks staff identity, attendance access and school administrator membership independently.
For an administrator's own day save, send a nonblank `selfEditReason` of at most 256 characters.
The register uses its existing correction reason of at most 500 characters.
Unauthorized self-edits, including operator imports, return `HR:Attendance:020317`.
A missing administrator reason returns `HR:Attendance:020318`.
When a correction changes a later penalty in that month, the service checks the affected dates and writes the audited changes together.
Locks on affected attendance or payroll stop the entire correction.

Attendance and leave APIs feed payroll, so locks and policy resolution matter:

| Family | Routes | Permission family |
|---|---|---|
| Attendance tracking | `/api/attendance-tracking/*` | `HR.AttendanceAndLeave.AttendanceTracking.*` |
| Manual attendance | `/api/hr/attendance/take-attendance/*` | `HR.AttendanceAndLeave.MarkAttendance.*` |
| Attendance register | `/api/hr/attendance/register*` | `HR.AttendanceAndLeave.AttendanceTracking.*` |
| Attendance notification history | `GET /api/attendance/notifications` and `GET /api/attendance/notifications/{id}` | `HR.Notification.View` with school-wide scope in the current tenant |
| Onboarding invitation introduction | `GET` and `PUT /api/hr/notifications/invitation-introduction` | School-wide scope plus `HR.Notification.View` and `HR.Employee.EmployeeOnboarding.View`. Writing also requires Notification Add and Onboarding Edit. |
| HR event notifications | `GET` and `PUT /api/hr/notifications/events`, `PUT /api/hr/notifications/events/{eventKey}` | School-wide scope and `HR.Notification.View`. Saving also requires Add. |
| HR delivery history | `GET /api/hr/notifications/deliveries` | School-wide scope and `HR.Notification.View` |
| Retry and test email | `POST /api/hr/notifications/deliveries/{id}/retry` and `POST /api/hr/notifications/test-email` | School-wide scope and both Notification View and Add |
| Automated attendance notification settings | `/api/attendance/automated-notifications` | School-wide scope and `HR.Notification.View`. Creating and updating require Add. Removal requires Delete. |
| Attendance import | `/api/attendance-import/*` | `HR.AttendanceAndLeave.ImportAttendance.*` |
| Automated attendance runs | `/api/hr/attendance/automated-runs*` | `HR.AttendanceAndLeave.ImportAttendance.*` |
| Automated attendance ingestion | `POST /api/hr/attendance/integration-runs` | `HR.AttendanceAndLeave.BiometricAttendance.Add` and school-wide HR scope |
| Raw clock events | `/api/hr/attendance/device-events` | School-wide HR scope with BiometricAttendance Add for POST, View for GET and both for POST to `/{id}/retry` |
| Attendance evaluations | `/api/hr/attendance/evaluations*` | `HR.AttendanceAndLeave.Evaluations.*` |
| Leave policies | `/api/leave-policies`, `/api/hr-leave-types` | `HR.AttendanceAndLeave.Setting.LeavePolicy.*` |
| Leave management | `/api/leave-management*` | `HR.AttendanceAndLeave.LeaveManagement.*` |

Submit `startDate` and `endDate` to the leave and self-service forms as school calendar dates (`yyyy-MM-dd`).
When a timestamp is supplied, the written date is authoritative, including when the offset would move the instant across UTC midnight.
New leave records store both boundaries at midnight UTC for the same calendar dates.
Half-day shift confirmation uses separate school-local times.
Creation and approval check the inclusive employment period and reject overlapping pending, reviewed or approved requests for the employee, excluding the request being approved.
These checks also apply to unpaid and unlimited leave.
Existing overlapping requests require review before approval.

Daily attendance saves, register adjustments (single and bulk) and automated run row saves require a nonblank `statusWire` unless the request uses explicit punch edits.
To update only remarks on an existing record, omit the status and set both punch operations to `keep`.
Provide the status when replacing or clearing punches.
An explicit null or blank status is invalid.

`GET /api/leave-management/my/effective-policy?academicYearId={id}&date={date}` resolves the authenticated staff member's effective leave policy using the self-service employee identity. The response contains only the applicable leave policy and its active rules. It does not grant policy administration access or accept another employee ID.
Leave list and detail responses include `appliedDate` and the organization resolved for the employee. Approval remarks and rejection reasons are persisted independently.
Employee-wise attendance uses the confirmed attendance facts, approved leave, applicable holidays and unmarked dates. Dates outside the recorded employment period are classified as `OutsideEmployment` (8) and excluded from attendance totals. Approved half-day leave without recorded punches is classified as `ApprovedHalfDayLeave` (7), including future approved leave; the approved-leave total counts half-day units as 0.5. A school-wide reader may read an authorized tenant employee's attendance without requiring an academic-stage assignment. Explicit stage filters and restricted-reader scope checks still apply.
Weekly offs are classified as `WeeklyOff` (9), and past working days nobody marked as `NotMarked` (4).
Neither counts in the attendance totals, so Absent counts only days recorded as absent.
Attendance on a weekly off keeps the `WeeklyOff` status with the description "Weekly off (worked)".

Manual attendance reads require `HR.AttendanceAndLeave.MarkAttendance.View`, saves require `.Add`, and day lock or unlock requires `.Delete`.
Tenant and user-scope checks remain mandatory in addition to these endpoint permissions.
Attendance is open on a date when either the person's attendance calendar or their payroll calendar counts it as a working day.
A school holiday therefore closes the day only for staff whose own calendars both have the day off.
On a holiday for that person, manual attendance accepts Present or Half Day with `holidayWorkReason` and returns the saved reason.
Imports, device events and register adjustments return `HR:Attendance:020314` for a holiday without a recorded reason.
Sending `holidayWorkReason` on a working day returns `HR:Attendance:020324`, and another status returns `HR:Attendance:020325`.
Holiday work is evidence only: it adds no payable day, late penalty or compensatory leave, and the attendance policy's holiday work setting is not applied to pay.
When the attendance policy does not allow manual corrections, a hand edit to a saved mark returns 409 `HR:Attendance:020326`.
The same error applies to any hand mark for staff on device capture.
First marks for staff on manual capture, device punches, remarks and unchanged resends stay allowed.
An import skips only the rows that would replace a saved mark.
Day rows return `manualCorrectionBlocked` so clients can disable those controls.
An authorized attendance or employee leave write returns HTTP 409 with `HR:Attendance:WritesPaused` when the host has paused writes for that school.
Read-only leave interval previews remain available, and persisted CSV previews require refresh after an availability revision changes.
New timed records keep the school-local clock and resolved instant, and dated input must resolve to the selected school attendance date.
A plain clock or an offsetless timestamp with a space or T separator represents school time.
An explicit offset or Z identifies an instant that must fall on that date after conversion to school time.
Attendance policy, monthly late counts and new payroll deductions compare the school clock to the assigned shift.
Elapsed work uses the difference between resolved instants.
Overtime compares the accepted school departure clock with the assigned shift end.
Rows without a school clock retain their stored UTC clock and day offset.
Manual attendance saves, CSV confirmation, and automated attendance ingestion return HTTP 409 with `HR:Attendance:020316` if any requested staff member has a locked payroll snapshot or an issued payslip for the attendance month.
Confirming a CSV preview rechecks this protection even if the preview was created before payroll was locked.
CSV preview and confirm require Biometric Attendance Add and current employee scope.
Restricted operators can import employees assigned to an accessible stage for the attendance date's academic year.
Existing attendance assigned to an inaccessible stage is excluded from preview and cannot be overwritten.
Preview reports out-of-scope codes as unknown, and confirmation rejects the entire batch if a cached target is no longer in scope.

Automated run and payroll import log lists require current HR scope and filter batches before counting and paging.
Delegated staff can open a batch containing at least one visible staff code and see only rows matching their current scope.
Counts describe the batch, while error and warning summaries require full batch visibility.
List and detail responses include `hasFullBatchScope` for error downloads and whole-batch lock changes, and `canDownloadFile` for file downloads.
These flags supplement the endpoint action grants.
Only school-wide operators can download an original upload because it may contain unparsed columns or worksheets.
Generated files, error reports and lock changes require visibility of every row, including unresolved codes, which are visible only school-wide.
Confirmation, row edits and lock changes acquire the tenant payroll lock before reading batch state.
Confirmed import rows keep the logged `timeIn` and `timeOut` values for audit and expose `savedAttendanceTimeIn` and `savedAttendanceTimeOut` for the scoped daily attendance record.
When `hasSavedAttendance` is true, each null saved timestamp means that the current daily punch is empty.

The target leave model uses paid and unpaid rule buckets inside leave policies.
Do not reintroduce removed leave-type behavior without product approval.

Self-service leave access requires exactly one current staff link to an active user account in the same school.
Full-day and half-day self-service details return `/api/leave-management/my/{id}/attachment` when a file is available.
A matching email, a seeded login alias or a role claim alone grants no access.
An administrator acting without a staff profile needs persisted admin membership and school-wide HR scope.
Managers' leave reads cover their own requests and staff linked through up to 64 reporting levels in the current school.
The staff reporting hierarchy uses the same descendant read and returns each level in parent and employee-code order.
`GET /api/employees/reporting-manager/my/employees` requires a unique current staff link even for administrators.
`GET /api/employees/reporting-manager/{managerId}/employees` allows the linked manager or a verified school-wide administrator.

`GET /api/leave-management/calendar` compares the local date components of the requested range with stored leave business dates, inclusive at both ends.
The optional `mediumStageId` narrows the authorized staff set before counting and paging.
An unknown stage or one outside the caller's academic scope returns an empty page.
The effective direct staff assignment takes precedence over role assignments, which must agree on a single stage to qualify.
Leave list, detail and calendar responses return the stored school dates at midnight, including for historical requests that carried a time.

Unpaid leave removes the pay for a day already marked Present or Half Day.
`PATCH /api/leave-management/{id}/approve`, and creation when the unpaid rule needs no approval, therefore return HTTP 409 with `HR:Leave:WorkedDaysConfirmationRequired` and nothing is saved.
The response `data.workedDates` lists the days that would lose pay.
Send the same request again with those days in `confirmedWorkedDates` to continue.
The server checks the days again, so a day marked since the first response is asked about too.
Paid leave, days that are not working days, and half-day leave beside a half-day mark need no confirmation.

For new half-day requests, send a single date, `halfDay=true`, `shiftHalf` and the preview confirmation fields.
Both staff and HR creation return HTTP 409 with `HR:Leave:HalfDayPreviewStale` if the supplied `confirmedDate` differs from the requested school date.
Leave list, detail and calendar responses retain the nullable `halfDaySession` for historical records.
Existing half-day requests without a session or shift evidence require manual review for period-level lesson log coverage.
A half-day uses 0.5 leave units.

`PATCH /api/leave-management/{id}/end-early` shortens approved leave from a `returnDate` with a required `reason`.
It uses the leave approval permission and staff scope, and requires a date after the first day and on or before the last day.
Only payroll months that lose leave days are checked, so an earlier locked month does not block the change.
Days in open months are removed and return to the balance at once.
Days in a locked month stay on the leave as a pending balance credit, and pay changes for them go through a payslip correction.
After the credit is approved, attendance entered in that correction replaces the leave on those days, so unpaid leave can be paid back.
Locked months must come before open months within the removed days.
A finalized year-end settlement refuses the change with `HR:Leave:020042`.
`PATCH /api/leave-management/{id}/credit/approve` returns those days to the balance and rejects the person who ended the leave with `HR:Leave:020052`.
`PATCH /api/leave-management/{id}/credit/decline` keeps the balance unchanged.
Leave with a pending or approved credit cannot end early again.
List items expose `creditPending`, `GET /api/leave-management?creditPending=true` returns only those requests, and details include the latest `earlyReturn`.
Year-end settlement reports `pending_leave_credit` until the credit is decided.

### Leave impact and immutable versions

| Endpoint | Existing permission and contract |
|---|---|
| `POST /api/leave-policies/impact/preview` | `inspect`: Leave View; `create`: Add; `update`: Edit; `set-default`: SetDefault; `archive`: Delete. Exact tenant/year/date scope, optional expected version and proposed policy body. |
| `POST /api/leave-policies/impact/details` | Same action grant, plus the owning employee, assignment, leave-center or payroll read grant and staff scope. Assessment/fingerprint, metric and bounded skip/max page; accessible, assessed and redacted totals are distinct. |
| `GET /api/hr/leave/policies/{policyId}/versions` and individual/compare reads | Existing `HR.LeaveManagement.Setting.LeavePolicy.View`; shared immutable snapshot contract. |
| Version `restore-preview` and `restore-draft` under that route | Existing `HR.LeaveManagement.Setting.LeavePolicy.Add`. New policy/rule identities, same tenant/year, Draft, nondefault, source provenance. Source history and references remain unchanged. |

Measures carry nullable count, status, definition, scope and availability reason. Zero means a completed query; unavailable/partial is never zero. Effective staff, assignment records, pinned requests and factual payroll-period exposure are separate. Balance deltas and salary differences remain not calculated. Preview changes are field-level and use stable Paid/Unpaid rule keys.

Applicable active/default mutations require `X-HR-Policy-Impact-Token`. Update bodies include the exact reviewed `impactScope` and `expectedVersion`; default/archive actions send `X-HR-Leave-Impact-Scope` as JSON. Changed proposal, actor, source version/dependencies, expired token or incomplete assessment fails server revalidation. Draft maintenance adds no operational gate. The first changed write enrolls existing configuration as an honest baseline; reads do not backfill events. See [policy architecture](references/policy-architecture.md#leave-impact-and-version-history) for lock ordering, rollout and reference invariants.

### Leave year-end settlement

The base path is `/api/leave-management/year-end-settlements`.
Every operation also requires school-wide HR scope in the current tenant.

| Operation | Permission |
|---|---|
| List or page by academic year, get by run ID, or export staff rows | `HR.LeaveManagement.Setting.LeavePolicy.View` |
| Generate or refresh a preview | `HR.LeaveManagement.Setting.LeavePolicy.Edit` |
| Finalize a reviewed run | `HR.PayrollManagement.RunPayroll.Adjustments` |

Use GET /page with academicYearId, skipCount, and maxResultCount to get the whole-run totals and one staff page.
The default page size is 25 and the limit is 100.
A year without a run returns JSON null.
GET /{runId}/export returns the matching staff rows without paging.
Both reads accept blockedOnly, sortBy, and descending.
Preview and finalize accept summaryOnly=true to return the run summary without staff rows.
The paged review token identifies the saved draft and is independent of pagination, sorting and the blocked-only filter.
The draft detail and full preview responses include an opaque `reviewToken` for the reviewed items.
Send it in the JSON body of `POST /{runId}/finalize`.
A stale token or changed payout, carry-forward, or other reviewed staff result returns HTTP 409 with `HR:Leave:020044` and writes no settlement.
Refresh the preview, review the new results, and submit its token.
This request contract requires a coordinated frontend and backend rollout.

## Payroll API families

Preview reports `ESI_POLICY_REQUIRED` on staff whose in-platform ESIC policy is missing or ineffective for the period.
The affected row cannot be reviewed or locked.
Correct its setup and regenerate before proceeding.
Unrelated staff remain reviewable.

Supply an Indian state or union territory code such as `IN-KA` in `jurisdictionCode` for professional tax and `statutoryProfile` for template preview, save, calculation and employee compensation.
Template samples use the selected profile for proof validation.
An approved compensation revision records the employee’s profile for the effective month.
Changing the profile requires a new preview and a distinct compensation request key.
Only that school's effective rules for the selected jurisdiction apply.
Configure each required salary band explicitly, including a zero deduction where appropriate.
Bands entered in whole rupees cover the paise up to the next band, so 0 to 14,999 also applies to 14,999.50 when the next band starts at 15,000.
When tax starts just above a limit, start the next band one paisa higher, such as 12,000.01.
A gap wider than one rupee has no band.
A missing band for an included tax blocks the preview or raises `PROFESSIONAL_TAX_RULE_REQUIRED` before payroll lock.
The supported formula is a fixed monthly deduction by salary band with an optional cessation-month exemption.
No other state-specific exemptions, periodic adjustments or statutory rates are inferred.

Payroll APIs manage setup, preview, review, lock, and salary slips:

| Family | Routes | Permission family | Status |
|---|---|---|---|
| Earning components | `/api/payroll/earning-components` | `HR.PayrollManagement.Settings.EarningComponents.*` | Implemented |
| Deduction components | `/api/payroll/deduction-components` | `HR.PayrollManagement.Settings.DeductionComponents.*` | Implemented |
| Provident fund rules | `/api/payroll/pf-rules` | `HR.PayrollManagement.Settings.PfRule.*` | Implemented |
| Salary structure templates | `/api/payroll/salary-templates*` | `HR.PayrollManagement.Settings.SalaryTemplates.*` | Implemented |
| State and union territory professional-tax rules | `/api/payroll/professional-taxes` | `HR.PayrollManagement.Settings.ProfessionalTax.*` | Implemented |
| ESI statutory scheme | `/api/payroll/statutory-schemes/esi*` | `HR.PayrollManagement.Settings.StatutorySchemes.*` | Implemented |
| Pay elements | `/api/payroll/pay-elements` | `HR.PayrollManagement.PayrollStructure` requires View for reads, Add for create and update, and Delete for removal | Implemented |
| Payroll policies | `/api/hr/payroll/policies` | `HR.Policies.*` | Implemented |
| One-time salary components | `/api/payroll/employees/{employeeId}/salary-structure` | [Employee List and Payroll Structure](#staff-payroll-profile-details) | Implemented |
| Compensation revisions | `/api/payroll/employees/{employeeId}/compensation` | `HR.PayrollManagement.CompensationRevisions.View`, `Manage`, or `ViewAudit` | Implemented |
| Reviewed CTC migration | `POST /api/payroll/employees/{employeeId}/compensation/protection-migration/preview` and `/apply` | `HR.PayrollManagement.CompensationRevisions.Manage` and employee scope | Implemented |
| Run payroll | `/api/payroll/run` | `HR.PayrollManagement.RunPayroll.*` | Generation-bound review and lock; rollout pending |
| Durable payroll previews | `/api/payroll/run/previews*` | `HR.PayrollManagement.RunPayroll.View` | Additive migration and integration verification pending |
| Salary slips | `/api/payroll/salary-slips` | `HR.PayrollManagement.GenerateSalarySlip.*` | Implemented |
| Payroll attendance imports | `/api/payroll/attendance-imports*` | `HR.PayrollManagement.RunPayroll.View` | Implemented |

`GET /api/payroll/run/adjustments/earning-options` requires Run Payroll Adjustments permission and returns active tenant earning-component IDs and names. Manual adjustment requests can provide the optional `earningComponentId` to use that configured component's statutory treatment. The server validates the active same-tenant component before storing the adjustment, and preview and issuance use the same ID.
`POST /api/payroll/run/tds-decisions` requires Run Payroll Adjustments permission and employee payroll scope.
It accepts `Month`, optional `AcademicYearId`, `EmployeeId` and a `Reason` of up to 512 characters, then returns HTTP 204.
It records that no TDS is due for the April to March tax year, writes an HR audit event and recalculates the employee's payroll row.
The decision marks only the requested month as changed, and other months read it when they are next calculated.
Repeating the same reason is safe.
`HR:Payroll:030055` means the reason is missing and `HR:Payroll:030056` means the row is not waiting for TDS review.
The estimate adds pay, TDS and decisions from the same person's earlier employment records in the tax year, and a month without earnings needs no review.
`TDS_REVIEW_REQUIRED` and `TDS_RULES_UNAVAILABLE` in `IssueCodes` block locking.
For a tax year without supported rules, enter manual TDS or record a valid no-TDS-due reason for that year.
The full payroll register returns `readiness.payslipSchoolDetailsReady` and blocks lock readiness when the required payslip settings or institute address are missing. Finalization independently revalidates school details.

PF and professional-tax application services enforce their existing View, Add and Delete actions for direct calls as well as HTTP requests; Add does not require View.
Salary-structure application calls retain the same employee ownership/scope and modification checks as their controllers.
Salary-template reads require Salary Templates View, except the active assignment catalogue, which requires Compensation Revisions Manage.
Template create, update, default and archive calls retain their independent Add, Edit, SetDefault and Archive actions, including idempotent responses without an extra View prerequisite.
Compensation-history and effective-revision application reads require Compensation Revisions View or Manage plus the existing employee-scope check before querying salary data.

Template preview, salary calculation and compensation saves require a positive monthly amount up to 100,000,000 with at most two decimal places.
Compensation retries must retain the same month, template version, salary basis, amount, overrides and customization reason.
Changing those terms under an existing employee request key returns HTTP 409 with `HR:Payroll:CompensationSaveConflict`.

Migration preview accepts `sourceRevisionId` and the first day of the target `effectiveMonth`.
Apply also requires the signed `previewToken` returned by preview.
The source must be the effective approved Monthly salary revision with a complete calculation snapshot.
Stale sources, changed calculation inputs, and locked payroll prevent applying the preview.
An authorized retry using the original proof returns the revision created by the first successful apply.
Payroll preview rows include optional `salaryProtection` evidence for the recurring CTC target, achieved cost, difference, gross adjustment, and result status.
The calculated CTC evidence does not extend the public payslip response.

Payroll month parameters use `MMMM-YYYY`, such as `JANUARY-2025`.
Payroll lock is idempotent for an already locked month and returns the documented payroll lock error.
Finalized and Paid salary slips are immutable and are both included in month-lock and dependency-impact checks.
The salary-slip response includes the stored ESI rule, wages, coverage decision, insurance number, contribution period, and effective compensation revision evidence.
These fields describe the finalized snapshot rather than current enrollment or compensation settings.
Saved employee salary-component rows satisfy salary-structure readiness even when optional employee payroll metadata has not been saved.

### Durable preview contract

The synchronous preview and readiness HTTP actions are replaced in the coordinated release.
Do not deploy this contract until the additive migration, PostgreSQL concurrency tests, and paired frontend acceptance pass.

| Operation | Contract |
|---|---|
| `POST /api/payroll/run/previews` | Accepts `month`, optional `academicYearId`, `refresh`, and `commandKey`. Returns HTTP 202 and the authorized run status. A matching command key returns its original run. |
| `GET /api/payroll/run/previews/current` | Accepts `month` and optional `academicYearId`. Returns `currentRun` with the latest status for the exact authorized preview scope, or `null` when no matching run exists. An active or failed run may include `lastCompletedRunId`. The lookup does not change runs, calculation inputs, or jobs. |
| `GET /api/payroll/run/previews/{id}` | Returns status, completed employee count, timestamps, freshness, and safe failure information |
| `GET /api/payroll/run/previews/{id}/employees` | Accepts zero-based `page`, `pageSize` from 1 to 100, and trimmed `search`; returns one page plus unfiltered authorized-population readiness |
| `GET /api/payroll/run/previews/{id}/undecided-leave` | Lists leave touching the payroll month that is still pending or reviewed, for staff in the preview. It is a live read and never changes the payroll revision |
| Review and lock | Require `previewRunId` and explicit selected `employeeIds`; stale inputs return HTTP 409 with `PAYROLL_PREVIEW_STALE` |

Run reuse requires matching tenant, month, academic year, and server-resolved employee scope.
The worker rechecks the requesting user's active account, permission, and scope.
Generation employee results and the complete summary publish in one transaction.
Input revisions currently use a conservative tenant-wide fence, so an input change can invalidate additional unlocked employees.
Attendance, HR policy/calendar, compensation, employment, enrollment, and manual adjustment writes advance that fence transactionally.
Calculator-generated adjustments are outputs and do not invalidate their own calculation.
Manual adjustment writes require a positive decimal amount that fits `numeric(18,2)`.
The earning flag determines the direction of the adjustment.
Review and unreview retries return the same canonical month as the first successful response.
Review markers identify the exact generation, and locking retains the revision fence and owner-checked month lease until commit.
Direct lock accepts an optional client-generated UUID in operationId.
After an interrupted response, repeat the same payload and operation ID to retrieve the committed result, or use the receipt read below.
Reusing the same operation ID with a different selection, month, generation, academic year, or override reason is rejected.
Issuance and its receipt commit in the same transaction.
Finalized employees are excluded before recalculation.

### Payroll register and approval

| Operation | Contract |
|---|---|
| `GET /api/payroll/run/register` | Uses Run Payroll View and current staff scope. Accepts month, academic year, zero-based paging, staff name or code search, review state, issue class or code, and one sort. Counts eligible staff plus issued staff before filtering. Flags pending section reviews separately from submissions for finalization. Use `reviewState=RECHECK` to show pending staff whose review was cleared by that calculation. `readiness.reviewResetCount` covers the same pending group before table filters. |
| `GET /api/payroll/run/register?includePreview=true` | Full or compact register with `previewLookup.currentRun` for the latest authorized attempt, or null if none exists. Shares the selected month, academic year and eligible staff fingerprint with the displayed register. A pending attempt may differ from the last successful run. The rows-only projection omits lookup data. |
| `GET /api/payroll/run/register?compact=true` | Includes only register columns, issue codes and action guards in `registerItems`. The full `items` list is empty. Mutually exclusive with `rowsOnly`. |
| `GET /api/payroll/run/register?employeeId={id}` | Filters the live authorized month to one employee. Use the default full projection for detail, check the run and identity against the selection, and discard superseded results. Period readiness still covers the full authorized month. |
| `GET /api/payroll/run/register?reviewState=READY` | Pending, unsubmitted working rows without a lock blocker match `readyForReviewCount`. `BLOCKED` includes unissued rows with a lock blocker (`blockedCount`). `SUBMITTED` counts staff awaiting final approval (`submittedCount`). The counts cover the authorized month before search and paging. |
| `GET /api/payroll/run/register?rowsOnly=true` | Uses the same permissions and criteria to return the requested page of saved staff facts in `registerRows`. Use the full read for counts, detailed rows, and review or locking evidence. |
| `GET /api/payroll/run/approval-settings` | Requires View and returns the school policy, version and caller’s `canManage` flag, including approver names for school-wide managers. |
| `PUT /api/payroll/run/approval-settings/workflow` | Saves the entire school workflow in one version with View, ManageWorkflow and school-wide HR scope. |
| `GET /api/payroll/run/approval-settings/approvers` | Requires ManageWorkflow and school-wide HR scope. Searches active users with payroll view, payroll lock and payslip view permissions. |
| `PUT /api/payroll/run/approval-settings` and `POST /api/payroll/run/approval-settings/{activate,pause,resume}` | Require ManageWorkflow, school-wide scope, a reason and the expected settings version. |
| `GET /api/payroll/run/approval-settings/{section-options,section-reviewers}` | Requires ManageWorkflow and school-wide scope. Lists tenant sections and roles or eligible users for one exact stage and role. |
| `PUT /api/payroll/run/approval-settings/sections` | Requires ManageWorkflow, school-wide scope, a reason and the expected settings version. Maps each academic section to one tenant role. An empty configuration returns to manual finalization once open section reviews have been resolved. |
| `GET /api/payroll/run/submissions/summary` | Requires Run Payroll View and checks current access to every batch member for `month` and `academicYearId`. Returns only `totalCount`, `pendingSections`, `pendingApprovals` and `hasCorrections`. |
| `GET /api/payroll/run/submissions/page` | Returns authorized batches newest first with a stable ID tiebreaker, a summary, page offset and recommended decision. `focusId` locates a permitted submission. `sectionsOnly`, `cycleId` and `latestOnly` narrow progress views. |
| `GET /api/payroll/run/submissions/{id}/return-roster?version=` | Requires the current reviewer or approver with return authority over the whole pending batch and the expected version. Returns compact submission metadata, totalCount and employee IDs, names, identifiers and review sections for the complete picker. A stale batch or version returns `PAYROLL_SUBMISSION_VERSION_CONFLICT`. |
| `GET /api/payroll/run/submissions/{id}/staff` | Authorizes and verifies the entire batch before staff search, ordering and paging. `totalCount` counts matches and `submission.staffCount` covers the decision. Attendance-only users cannot sort by net pay. |
| `GET /api/payroll/run/submissions` and `GET /api/payroll/run/submissions/{id}` | Show batches to currently authorized participants who cover every employee in the batch. The read may mark evidence stale in the response while preserving the saved state. |
| `GET /api/payroll/run/submissions/{id}/undecided-leave` | Uses the same access as reading the batch. Lists undecided leave for the batch’s staff and month without changing the batch. |
| `POST /api/payroll/run/submissions` | Requires View, Submit, exact reviewed staff IDs, current preview evidence, settings version and a command key for principal-only approval. |
| `POST /api/payroll/run/section-options` | Requires View and Submit for `month`, `academicYearId` and `employeeIds`, returning scoped stage choices for employees with multiple configured matches. |
| `POST /api/payroll/run/section-reviews` | Requires View and Submit, reviewed staff from the selected academic year, current preview evidence, a command key, settings version and explicit `sectionAssignments` for ambiguous employees. |
| `POST /api/payroll/run/submissions/{id}/review` | Requires ReviewSection or both View and Add, current membership of the assigned role and scope over the section and staff. |
| `POST /api/payroll/run/submissions/{id}/{finalize,return,withdraw,return-stale}` | Requires the expected batch version, command key and the relevant current permission and scope. All financial writes for one batch share a transaction. |
| `POST /api/payroll/run` | In SectionReview mode, authorized HR still locks current, reviewed payroll. A nonblank `sectionReviewOverrideReason` is required for selected staff awaiting review or whose latest section review for the payroll month was returned. Recalculation does not clear a return. |
| `GET /api/payroll/run/locks/{operationId}` | Requires RunPayroll.Lock and current access to the receipt’s payroll scope. Returns the committed result for the current tenant and actor, or HTTP 404 when no matching receipt exists. |
| `POST /api/hr/table-exports` with `table=payroll-review-sheet` | Requires HR Reports Export, Run Payroll ExportReview and View. Exports an exact reviewed preview selection or the exact pending submission version in Excel or PDF. |

The [approval workflow](workflows.md#payroll-approval-and-section-review) defaults to direct finalization (`Legacy`).
Each stage in the section options includes its `academicYearId` so clients can prioritize the selected year while retaining routes for other years.
Roles are school-wide and have no academic year.
Reviewer discovery checks active membership, effective permissions and stage scope in the current request.
Submission and review still check the actual staff in each batch.
For principal approval, use the same `academicYearId` for the preview, reviews and submission.
At finalization, send the `bankAccountId` of an active school account for that year with an opening balance and enough available funds for the net payroll.
The operator with Run Payroll Lock can check balances at `GET /api/payroll/run/funding-options?academicYearId={id}`.
Send `mode`, `sectionRoutes`, `approverId`, `alternateApproverId`, `allowSelfFinalization`, `expectedVersion` and a nonblank `reason` to the workflow endpoint.
Supply unique stage and role pairs with one role per stage for `SectionReview` and `Combined`, or an empty array otherwise.
Supply a primary and optionally a distinct alternate for `Active` and `Combined`, or nulls otherwise.
Only `Active` can enable the separate payslip correction option. It never permits a submitter to finalize a payroll batch.
Pausing returns `mode=Paused` for principal-only schools and `mode=Combined` with `paused=true` for combined schools.
Pausing stops new submissions, review completion and issuance while allowing return and withdrawal.
Resolve open batches before changing settings and resume before switching paused workflows.
HTTP 409 reports stale settings (`PAYROLL_SETTINGS_VERSION_CONFLICT`), open batches (`PAYROLL_WORKFLOW_BATCHES_PENDING`) or paused mode changes (`PAYROLL_WORKFLOW_PAUSED`).

For section submissions map each ambiguous employee ID to one of the returned stage IDs in `sectionAssignments`.
The server rechecks assignment and scope on submission.
Missing or ambiguous routing fails unless a non-teaching employee has no section in the selected year and the workflow is combined.
A combined submission returns section batches and a consolidated batch linked by `cycleId`.
The consolidated batch stays `Waiting` until all required reviews clear, then becomes `Pending` for principal approval.
A combined return accepts a reason and optional `employeeIds` subset, with `returnedEmployeeIds` identifying staff needing correction.
Resubmit those employees through `section-reviews` using current reviewed evidence and a fresh command key.
For a retry of the same command keep the original key and payload.
ReviewSection alone permits scoped section reads and decisions with `salaryVisible=false`.
Treat the redacted amount fields as unavailable even when a numeric field defaults to zero.
See [payroll actions](references/permissions.md#exact-payroll-and-esi-actions) for salary, issuance and export access.

Only `SectionReview` allows an HR override for pending or returned section checks.
The override audit records the affected batches and HR's reason.
An open section batch from an older calculation does not prevent HR from marking the current calculation reviewed.
Locking staff from a pending section batch closes that batch and releases its outstanding claims in the issuance transaction.
HR must have scope for the full pending batch to close it, and can send its remaining eligible rows again.
New payroll submissions with `selfFinalize: true` fail with `PAYROLL_APPROVER_UNAVAILABLE`. The primary or alternate approver must be a different eligible user. Withdraw any pending self-assigned legacy batch and submit it again for independent approval.
Select 1 to 500 explicit employee IDs from the same preview for each review or undo request.
A successful recalculation retains reviews only for unchanged evidence within the same school, month, academic year and employee scope.
Mark Reviewed rejects the entire request with `HR:Payroll:ReviewAttendanceRequired` when any selected preview row has `NO_ATTENDANCE`.
For rows with that issue, record the missing attendance and recalculate before marking them reviewed.
Approved unpaid leave on an eligible working day counts as attendance evidence and contributes zero payable attendance units.
If evidence changes, the assigned approver's finalization attempt returns the whole batch for fresh review and releases its claims.
An earlier finalized batch keeps its original payslips.
Review sheets display Pending finalization, and a new staff claim permanently revokes earlier selection exports.
Submitted review sheets remain valid while the exact version is pending, current and accessible to the requester.
The official salary register uses issued records and records capture-time month coverage separately from included rows.

Apply both payroll workflow and register criteria migrations before starting the updated APIs and preview workers.
Drain the older preview workers before the migration so every new result writes the typed register fields.
For a multi-instance deployment, the payroll API and export workers need the same retained ASP.NET Core Data Protection key ring.

Salary structure templates are tenant-scoped, versioned calculation definitions.
Exactly one Basic earning is required, while an explicitly designated balancing earning is optional.
Underlying earnings must allocate gross before rounding; `HR:Payroll:SalaryTemplateAllocationMismatch` includes gross, allocated earnings, difference, and a readable explanation.
Salary generation and payroll share `GrossEarningAllocation`, evaluating earning dependencies at decimal precision and distributing fractional paise by largest remainder, with ties ordered by ordinary earnings before Basic and then component ID.
Fixed monthly inputs are normalized to two decimals, attendance is applied once, and deductions use finalized earnings.
Basic at 100 percent with PF does not require Special Allowance; ESIC is calculated from the employee assignment and effective policy when managed in ShikshaMitra.
Active versions are immutable and carry a default salary basis, derived protection target, PF applicability, and PF rule.
The calculate endpoint accepts Monthly salary (GROSS) or Monthly cost to school (EMPLOYER_COST), an effective month, and optional employee context.
With no employee ID, a statutory override must be a complete onboarding draft (`statutoryProfileUpdatePf` and `statutoryProfileUpdateEsic` both true), without a concurrency stamp or persisted profile version ID. The shared statutory domain validator checks numbers and required off-reasons, and calculation applies the draft without writing an employee, profile version or compensation revision. Partial updates or persisted-profile references without employee context return `HR:Payroll:StatutoryProfileEmployeeRequired`. Existing employee scope, scheme permissions and concurrency checks remain mandatory; finalization recalculates and saves in its existing transaction.
It returns earnings, employee deductions, employer contributions, ESI coverage and contribution details, statutory references, target variance, warnings, and a formula trace.
`GET /api/payroll/salary-templates/active` exposes only valid active templates to Compensation Manage users.
The settings list returns Active, Needs setup, and Archived templates to Salary Template View users.
Both lists read the editable version and count version history in the database.
Use the versions endpoint when the historical rules are needed.
`GET /api/payroll/salary-templates/component-catalog` returns active tenant earning and deduction components to Salary Template View users.
`POST /api/payroll/salary-templates` creates a complete active template, and `PUT /api/payroll/salary-templates/{id}` atomically creates the next active immutable version.
`POST /api/payroll/salary-templates/preview` accepts current rules, salary basis, monthly amount, effective month, PF selection, and optional template/version/concurrency context under Salary Templates View permission.
It is employee-independent and does not persist templates, versions, employee structures, or payroll records.
It returns `isSample`, `calculation`, `previewToken`, and `expiresAt`.
Preview lines include `calculationDetail` where needed to explain their effective rule.
Amounts are INR and `ratePercent` uses percentage points, so `12` means 12%.
Details carry the actual basis, applied PF ceiling, matching Professional Tax slab, or ESIC exemption and rounding when relevant.
Professional Tax resolves the jurisdiction rule active on the first day of the selected payroll month across salary previews, monthly payroll, and correction recalculations.
An unreachable monthly target returns HTTP 400 with `HR:Payroll:CompensationTargetNotSolvable`, an actionable explanation, and `data.field=monthlyAmount` / `data.relatedField=rules`.
An uncalculable configured ESIC sample returns HTTP 400 with `HR:Payroll:SalaryTemplateSampleBlocked`, `data.issues`, and `data.effectiveMonth` (`yyyy-MM`). Missing wage classification receives concise earning-treatment guidance. A treatment effective in November does not satisfy an October sample; the classification and statutory validation remain mandatory, and a successful preview still does not persist a template.
`data.unclassifiedEarnings` identifies the unresolved earnings as `{ componentId, name }`, without salary amounts or raw diagnostics. The calculator supplies only classifications required by the selected eligibility/contribution bases. Classifying Basic does not classify HRA; every fresh preview rechecks the remaining earnings and effective month. The calculation DTO also exposes `employeeStateInsurance.unclassifiedEarnings`. These additive diagnostics do not change eligibility, contributions, preview proof, or CTC reconciliation.
When fixed earnings alone exceed an employer-cost target, safe numeric data includes `target`, `fixedEarnings`, and `reason=FIXED_EARNINGS_EXCEED_EMPLOYER_COST`.
Employer cost includes gross plus employer contributions; employee deductions cannot make an over-budget template valid. A fixed-only template needs a target matching its actual employer cost, not an arbitrary higher amount.
Each create/update carries `previewToken`, `sampleMonthlyAmount`, `sampleEffectiveMonth`, an idempotency key, expected active version, and concurrency stamp.
The protected preview expires after 30 minutes and binds tenant, user, normalized inputs, version context, and calculation results.
Save recalculates using current configuration and rejects a missing, changed, mismatched, or expired preview with `SalaryTemplatePreviewRequired`, `SalaryTemplatePreviewChanged`, or `SalaryTemplatePreviewExpired` under the `HR:Payroll:` prefix.
Completed idempotent retries retain their result and require a proof bound to the same identity and inputs, without requiring an unexpired preview.
Name and description changes do not invalidate the calculation proof.
A successful sample establishes validity only for its amount and effective month; employee salary generation still validates actual compensation and eligibility.
The first valid template becomes the tenant default, and archiving the default requires a replacement.
Payroll preview recalculates employee PF from prorated eligible wages and professional tax from actual monthly gross for the approved compensation jurisdiction.
Salary previews and payroll resolve the same effective-dated ESIC configuration for the selected month.
`GET /api/payroll/statutory-schemes/esi/configuration` ensures a default-on baseline and returns the current configuration, audit history and school-wide scope.
`suggestedEffectiveMonth` is the next school payroll month in `yyyy-MM` format.
Unknown school registration facts remain empty and do not block salary calculations.
PUT /api/payroll/statutory-schemes/esi/configuration saves enabled status, registration facts, and earning-treatment changes with a concurrency stamp and idempotency key.
Saving requires Edit, Activate and ConfigureCalculation permissions plus HR-wide scope.
Omitting `effectiveMonth` on save selects the current school payroll month.
Initial setup and subsequent changes can use an older month only when no locked payroll snapshot or finalized/paid payslip exists from that month onward.
The check includes later periods because contribution continuity can depend on earlier months, even across configuration changes.
Rejection returns `HR:Payroll:EsiConfigurationLocked` (409) before configuration history changes.
Save shares the payroll input-revision transaction fence with payroll locking.
Identical retries are idempotent; stale edits and changed retry payloads are rejected.
Unlocked snapshots and reviews from the effective month onward are invalidated. Earlier periods retain their configuration and figures. Current/future changes retain the existing preservation of locked and finalized payroll; historical changes are rejected when they overlap any protected later period. Same-month changes supersede the prior version without deleting its audit history; later saved versions remain effective from their existing dates.
Off mode omits ESI deductions and employer contributions while retaining employee enrollment facts.
ESI uses effective-dated component wage classifications, the employee coverage record, the standard or disability ceiling, contribution-period continuation, and audited overrides.
The wage-mapping catalog includes active master earnings and employee-specific earnings applicable to the selected month so a custom salary line cannot become an unresolvable payroll blocker.
`GET` and `POST /api/payroll/statutory-schemes/esi/employees/{employeeId}/overrides` expose immutable exception history and add permission-controlled exceptions.
ESIC exceptions require EffectiveFrom on the first day and EffectiveTo on the last day of their selected months, inclusive.
Partial-month and reversed ranges fail validation.
When exceptions overlap, the newest applicable coverage or amount exception is authoritative.
Unclassified wages block statutory-mode payroll lock.
Missing registration numbers produce follow-up warnings without suppressing eligible employee or employer contributions.
Disabled Apply flags suppress the corresponding contributions.
HR supplies registration facts and supported exceptions; eligibility and contribution-period continuation are derived automatically.
Locked salary slips retain the ESI rule version, statutory wages, coverage decision, insurance number, contribution period, employee deduction, and employer contribution.
PwD employer-share relief requires the PwD wage-ceiling category, an effective start date, and a disability evidence reference.
Valid relief moves the employer ESI share to the government contribution ledger and does not reduce the employee deduction.
Invalid PwD relief data is rejected before enrollment is saved.
Recurring employee compensation is exposed as effective-dated immutable Effective and Superseded revisions.
`PUT /api/payroll/employees/{employeeId}/compensation` validates and recalculates the complete salary before saving it directly as an effective revision.
Saving again for the same effective month supersedes the prior effective revision, while future-effective revisions remain scheduled until their month.
The save contract includes template-version provenance, a salary basis of GROSS or EMPLOYER_COST, PF selection, permitted overrides, customization reason, idempotency key, and expected month revision.
Employee payroll and salary-structure update contracts also accept only `GROSS` and `EMPLOYER_COST` when a quote basis is supplied.
`TAKE_HOME` is rejected by contract and domain validation.
Template provenance remains all-or-nothing, and bank or one-time-component updates do not alter saved compensation revisions.
The salary-structure component lists may be empty because recurring earnings belong to the effective compensation revision.
Basic, DA, and ordinary rows may be customized with a reason.
Balancing, PF, professional-tax, and ESI rows cannot be overridden.
Employee enrollment and override endpoints enforce the employee scope in addition to the route permission.
Impact preview returns only employees in the caller's HR scope, while tenant-wide statutory writes and activation require HR-wide scope.
`GET /api/payroll/statutory-schemes/esi/attention?monthYear=MM-yyyy` requires Statutory Schemes View and evaluates the saved configuration in the same scope as impact preview.
Supply a two-digit month and a year from 2000 through 9998.
`employeesNeedingAttention` counts each employee with one or more issues once, including warning-only cases.
`hasEarningClassificationIssue` indicates an earning classification blocker, which can exist even with zero staff needing attention.
Disabled calculation returns zero and false without reading the roster.
The response omits employee details, monetary totals and preview evidence.
`POST /api/payroll/statutory-schemes/esi/impact-preview` accepts `monthYear`, trimmed employee name or code search, coverage, readiness, enrollment statuses, zero-based page, page size up to 100, one documented sort field, and `asc` or `desc` direction.
Preview requires Statutory Schemes View.
An optional `configurationDraft` also requires ConfigureCalculation and its `effectiveMonth` (`yyyy-MM`) must match `monthYear` (`MM-yyyy`).
Its summary and `canActivate` always cover the complete scoped employee population, while `totalCount` and `items` reflect the active filters and requested page.
Preview issues contain a stable code plus server-authored severity, title, message, resolution target, and affected employee count where applicable.
Coverage decisions contain both the stable decision code and a server-authored display label.
Preview responses include `generatedAtUtc` and a deterministic SHA-256 `previewFingerprint` over activation-relevant rule, establishment, classification, employee, enrollment, override, and calculated result inputs.
`PUT /api/payroll/statutory-schemes/esi/configuration` saves directly with a concurrency stamp and idempotency key; it does not require a client impact-preview fingerprint.
The former establishment activation and standalone classification mutation routes have been removed.
Configuration save and draft-preview validation reject school employee/employer rate overrides, including documented overrides.
Contribution rates come from the effective statutory policy; component classification continues through the existing effective-dated configuration command.
Compensation audit identities, timestamps, legacy workflow details, and calculation snapshots require `HR.PayrollManagement.CompensationRevisions.ViewAudit`.
Payroll resolves the latest effective revision for the month and keeps one-time salary components separate.
Locked payroll at or after the effective month prevents compensation revision changes.
Payroll records quote provenance and blocks locking when the normalized protected amount differs from the saved target.
Gross-protected salaries retain agreed gross.
Employer-cost assignments reuse their immutable source template and saved overrides to rebalance recurring earnings when the selected ESIC policy version changes, without rewriting salary revisions or calculation snapshots.
This follows the wage-protection principle in [Social Security Code section 124](https://labour.gov.in/sites/default/files/ss_code_as_passed_by_lok_sabha.pdf).
The calculation uses the school ESI policy, employee and employer rates of 0.75% and 3.25%, and upward rupee rounding under [Central Rules 2026 rule 19](https://www.labour.gov.in/static/uploads/2026/05/49aa9b62c2125499c37399b90e969d67.pdf).
Monthly-rated average daily wages use contractual monthly statutory wages divided by 26; the employee share is exempt up to Rs 176 per day, while the employer share remains payable, as described in the [ESIC official report](https://www.esic.gov.in/attachments/publicationfile/b830b6c5a968aae81fdbc3a09e9063fb.pdf).
The selected effective professional-tax slab also controls whether tax is deducted in an employee's employment cessation month.
Employer PF is stored separately and never reduces employee net pay.
Percentage-based earning components with a custom-component base may reference only an active earning component in the current tenant and may not create a self-reference or dependency cycle.
An earning component cannot be deactivated or deleted while an active custom-component percentage component depends on it, and activation revalidates the full dependency chain.
Dependency validation returns `HR:Payroll:030035` for self-reference, `HR:Payroll:030036` for a cycle, `HR:Payroll:030037` for an invalid target, and `HR:Payroll:030038` for an active dependent.

## Policy API families

Policy APIs resolve work calendars, payroll policies, attendance policies, assignments, versions, and impact:

| Family | Routes |
|---|---|
| Work calendar policies | `/api/hr/work-calendar-policies*` |
| Attendance policies | `/api/hr/attendance/policies*` |
| Payroll policies | `/api/hr/payroll/policies*` |
| Leave policies | `/api/leave-policies*` |
| Policy assignments | `/api/hr/policy-assignments*` |
| Current/proposed assignment resolution | `POST /api/hr/policy-assignments/resolution-preview` |
| Effective policies | `/api/hr/employees/{employeeId}/effective-policies?date=YYYY-MM-DD` |
| Holiday impact preview | `/api/hr/policy-holiday-impact-preview*` |
| Policy versions | `/api/hr/{policyType}/policies/{policyId}/versions*` |

Work-calendar effective dates accept years from 1900 through 2100, and a custom weekly-off pattern must leave at least one working day.
`holidaySyncMode` is `linked_with_overrides` by default: the calendar follows the school's holidays, and its saved rows hold only its own holidays and its changes to school holidays.
A saved row with `calendarHolidayId` and `isIncluded: false` removes that school holiday from the calendar.
`snapshot` and `independent` calendars use only their saved rows.
The list and detail `holidaySummary` count the school holidays a linked calendar follows, while the detail `holidays` and `GET /api/hr/work-calendar-policies/{id}/holidays` return the saved rows.
The HR and staff dashboards use the same holidays as attendance and payroll.
Attendance and payroll policy creation and updates require the respective `HR.Policies.Add` or `HR.Policies.Edit` action.
Creating a default or changing a policy's default designation also requires `HR.Policies.SetDefault`.
The dedicated `set-default` actions use `HR.Policies.SetDefault` and the existing impact review.
Assignment resolution preview requires the existing `HR.Policies.PreviewImpact` grant at both controller and application-service boundaries. Supply `assignment`, `date`, optional `assignmentId` and optional `sampleEmployeeId`; the tenant is server-derived. It resolves current and detached proposed assignments through the same staff/group/default ordering without saving them. Staff samples require current staff scope. A group-only result is explicitly scoped to that group; a new-ID tie returns `isComplete: false` and no proposed winner rather than guessing its future ID.
Effective-policy responses, including `GET /api/hr/policy-assignment-preview`, expose `leavePolicy.rules[].minNoticeDays` as the selected active Paid or Unpaid rule's integer notice requirement.
Both effective-policy read routes require `HR.Policies.View` and enforce employee scope when the request names a staff member.
The projection preserves explicit zero and each bucket's own configured value; it does not infer a one-day default or change server-side leave-request validation.
Shared policy impact responses add `ruleDifferencesStatus` and `ruleDifferences` for current/proposed contract fields. Collection differences describe operational holiday, weekday and payroll-month values while excluding temporary row identities. Unknown comparisons are not represented as no changes. These disclosures do not simulate salary or change confirmation/locking behavior.
Work-calendar, attendance, payroll, and leave policy names are unique only among non-archived policies in the same tenant and academic year, so an archived name can be reused.
Leave policy uniqueness is case-insensitive and is backed by the normalized database key, while the other policy families preserve their existing case-sensitive name contract.
Duplicate active policy names return a stable business error that the frontend can present without exposing database details.
Work-calendar, attendance, and payroll list endpoints accept nullable `isArchived`, and the filter is applied before count and paging.
`GET /api/leave-policies` preserves the existing active-only result when `archivedOnly` is omitted and returns current or archived policy pages when it is explicitly `false` or `true`.
`POST /api/leave-policies/{id}/unarchive` restores an archived leave policy as a non-default draft after checking that its name is still available.
Normal create and update endpoints reject Archived status so callers cannot bypass the dedicated archive permission.
Restore-as-draft, create, clone, update, and unarchive workflows all enforce the same policy-name invariant before and during persistence.

Read [references/policy-architecture.md](./references/policy-architecture.md) before changing policy resolution.

## Calendar and reports API families

Calendar and reports APIs support HR operations and exports:

| Family | Routes | Notes |
|---|---|---|
| Event types | HR calendar event type routes | Used by calendar-backed HR event scenarios |
| Holiday types | `/api/calendar/holiday-types` | Normalized names are unique per tenant among nondeleted rows. Deleted names can be reused. |
| Events | `GET /api/calendar/events`, `/{id}`, `/by-type/{typeId}`, `/by-status/{status}` | Requires `HR.Calendar.View` and applies calendar audience visibility. |
| Holidays | `GET /api/calendar/holidays`, `/{id}`, `/by-type/{typeId}`, `/by-status/{status}` | Requires `HR.Calendar.View` and applies calendar audience visibility. |
| Calendar view | `GET /api/calendar/view`, `GET /api/calendar/items/{itemId}` | Requires `HR.Calendar.View` and applies the same school-wide and audience visibility rules to both reads. |
| Reports | `/api/hr/reports/*` | Exports must match preview filters |

Verify active frontend navigation separately before treating HR menu access as shipped.
The combined calendar and direct event and holiday routes resolve audience membership using each item's academic year, even when the list omits a year filter.
Users with school-wide HR scope can read all items in the school.
Other readers can see unrestricted items and targeted items for their eligible groups.
Employee group access requires one linked staff record with Active status and an active identity in the current school.
Missing status, ambiguous links and stale group login IDs cannot grant employee membership.
Add and Delete permissions do not widen read access.
Event and holiday updates require `HR.Calendar.Add`, and removal requires `HR.Calendar.Delete`.
Both actions check the saved item's academic year and audience before making changes and return 404 for an item outside the caller's scope.
A planner can create an item for another group or change a visible item's audience without belonging to the resulting group.
After saving, a planner outside the new audience may need a school-wide editor to change or remove the item.
Lists apply audience visibility before counting and paging.
Combined details, direct details and announcement source lookups return 404 for a missing or audience-restricted item.
The combined calendar list and detail return the number of distinct selected audience groups in `audienceCount`.
Zero means the item has no audience restriction.
Members shared by multiple groups and groups with no members do not change this count.
The combined list orders ties by item ID and kind and rechecks the audience before returning the page.
Event writes require the end instant to follow the start, or a later same-day end clock for meetings.
For online mode, `venue` contains an absolute HTTP or HTTPS meeting URL without embedded credentials.
New and replacement posters use `/api/files/{returned filename}` after uploading through `POST /api/files`.
The server checks the tenant file, a 5 MiB limit and either a PDF header or a decodable PNG or JPEG image of at most 16 megapixels.
An unchanged historical filename can remain during editing.
An empty or null poster clears the event reference.
Calendar event results expose `isRecurring` and `recurrenceJson` for displaying and editing the stored pattern.
Bounded calendar reads include the original meeting and its scheduled repeats through the inclusive `repeatUntil` date.
The server checks only days in the requested interval, applies audience and occurrence status filters, and counts matching dates before paging.
Repeats keep the same meeting ID for details and use their written date with separate start and end clocks.
The editor supports daily, weekly, monthly and custom day, week or month intervals.
Weekly intervals follow the editor's Sunday-first weeks and monthly intervals skip missing days such as February 31.
Simple weekly or monthly schedules without a day selection retain the original weekday or day of the month.
Unsupported historical schedules show only the original meeting and new writes require a valid schedule.
Older Dayjs UTC end timestamps are read using the India school date.
The annual dashboard and direct event endpoints return one row per saved series.
Series remain active through their last matching occurrence.
Direct event date filters match a series when at least one meeting falls inside the requested range.
See `CalendarScheduleApi_Tests` for upload, edit, filter and occurrence examples.

`GET /api/calendar/view` accepts `visibleStart` (inclusive) and `visibleEnd` (exclusive) at local midnight with each date's UTC offset, for up to six calendar weeks.
Omit both to request the academic year.
Range filtering precedes counting and paging and uses written days for meetings, holidays and dates with separate clocks.
`GET /api/calendar/view` sets `isMeeting` from the saved meeting date, independent of the event type's display name.
Meetings use the written meeting day with separate start and end clocks.
Ordinary event ranges retain the submitted instants.
Both types require `startTime` and `endTime` in `H:mm` or `HH:mm` format.
Holiday dates include the last day.

The report workspace uses the capability catalogue, versioned library, designer preview, private runs, captured rows, and captured-result exports under this route family.
The library and catalogue each resolve the caller's live membership once per request and evaluate distinct dataset permissions together.
Subsequent reads, generation and exports still authorize separately.
See [HR reporting workspace](./references/reporting-workspace.md#interfaces) for the current endpoint contract and source authorization rules.
The narrow salary-document adapter retains preview/export routes for existing payroll screens and requires the salary-slip source permission.
Schedules, delivery, AI planning, and result sharing are removed.

## Operational HR dashboard

`GET /api/hr/dashboard/overview` requires `HR.Dashboard.View` and returns generation time, current IST `asOfDate`, capabilities, explicit section states, typed workforce, leave, onboarding and appraisal summaries, seven-day attendance counts, and this month's payroll progress.
It answers with `Cache-Control: no-store`.
`GET /api/hr/dashboard/staff` additionally requires `HR.AttendanceAndLeave.AttendanceTracking.View` and returns matching staff with bounded server pagination.
Both reads enforce the current tenant and persisted UserScope before serialization.
Attendance aggregates require `HR.AttendanceAndLeave.Dashboard.View`, employee counts and profile actions require `HR.Employee.EmployeeList.View`, leave counts require `HR.LeaveManagement.LeaveCenter.View` with the existing own/reporting hierarchy boundary, and payroll counts require `HR.PayrollManagement.Dashboard.View`.
Mark attendance additionally requires its existing View and Add grants, and opening Run Payroll requires its View grant.

Overview accepts ISO `date` for attendance only.
Staff reads additionally accept optional `isTeaching`, `educationMediumStageId`, `department`, and `shiftId`.
Date defaults to today in IST and rejects future dates.
The overview returns up to seven attendance days ending on the selected date, bounded by the first representable calendar date.
Staff reads additionally accept name/code `search`, `status`, `sorting` of `name`, `name desc`, `status`, or `status desc`, nonnegative `skipCount`, and `maxResultCount` from 1 to 100.
Name ordering uses employee ID as the final stable tie-breaker.
Staff search and status selection narrow only the separate staff response.
Overview attendance covers the whole authorized daily population without staff filters.
It counts the shared attendance classifications directly and leaves stage, shift, and staff row details to the staff endpoint.
`Review` filters secondary review flags without inventing another primary attendance status.

Workforce counts eligible current staff with teaching/non-teaching totals and joins from the current IST month.
Leave uses the same reader as the [leave team overview](#leave-team-overview) and returns `pendingRequests`, `oldestPendingDays`, `pendingStartingSoon`, `awayToday`, `upcomingCount` and up to five approved requests in `upcoming`.
The pending figures count requests with status `Pending` or `Reviewed`.
Both upcoming fields cover seven days including today.
Onboarding requires `HR.Employee.EmployeeOnboarding.View` and HR-wide scope because pending applications have no reliable school/stage ownership.
Restricted users receive Unavailable, a safe explanation, and `canOpenOnboarding=false` rather than an unscoped count or shortcut.
Onboarding counts ReadyForOnboarding separately from Applied, Screening, Interviewing, and Offered applications; invitations and completed/rejected applications are excluded.
The appraisal section counts formal reviews visible to an independent appraisal manager across academic years.
Pending includes every review awaiting action, including staff responses and disputes.
Overdue means the cycle has ended in India and the review has not been acknowledged or resolved.
Payroll returns `month` and the staff counts of the [payroll overview](#payroll-overview) for the current IST month, regardless of the attendance date.
It uses the latest calculation of that month in any academic year and never returns an amount.
Each module failure produces a Failed state with a null payload without blocking independent sections.

### Staff appraisals

Use `/api/hr/professional-management/appraisals` with the exact tenant actions under `HR.PerformanceManagement.Appraisal`.
The HR visibility prerequisite applies to grants.
No coaching enrollment, legacy outcome permission or pilot tenant setting gives access.
See [approval, feedback and plan options](references/appraisal-workflow.md).

| Method and relative path | Required action and scope |
| --- | --- |
| GET `/years` | Any appraisal action with concrete HR scope |
| GET `/deadlines` | Pending actions for the current actor by academic year, overdue or due within seven days in India |
| GET `/insights?academicYearId={id}` | Manage, aggregate comparison with up to two earlier academic years |
| GET or POST `/rubrics`, DELETE `/rubrics/{id}` | Manage, shared school criteria with an archive operation |
| GET `/staff`, POST `/cycles` | Manage within the selected academic year and employee scope |
| POST `/cycles/{id}/assignments` | Manage with independent access to an existing review in that cycle and scope over each new subject |
| GET `/reviews`, GET `/reviews/{id}` | Own Self, assigned Review, independent Manage or eligible Resolve for disputed and resolved cases |
| POST `/reviews/{id}/reflect`, `/respond` | Self on the named employee account |
| POST `/reviews/{id}/review` | Review on the named reviewer account with current access to the subject |
| POST `/reviews/{id}/reassign`, `/publish` | Manage independently of both participants |
| POST `/reviews/{id}/resolve` | Resolve independently of both participants and the publisher |

For `GET /reviews`, set `sortBy` to `employeeName`, `cycleName`, `reviewerName`, `endsOn` or `status` and optionally set `descending=true`.
Indexed `filters[0].column`, `.type` and `.value` predicates combine with search and status before pagination.
Names support `contains`, `equals`, `startsWith` and `endsWith`.
End dates use `dd-MM-yyyy` with `before`, `after` or `equals`.
Status uses `equals` with the enum name.

Staff and review lists accept `academicYearId`, `search`, `skipCount` and `maxResultCount` up to 100 per page.
Use `excludeCycleId` on the staff list to omit employees already assigned to a managed cycle.
Send 1 to 100 distinct employees in the `assignments` array per batch.
Adding a duplicate subject returns HTTP 409 and rolls back the batch.
Refresh the list and confirm the remaining choices before retrying.
Reviews for employees marked Left or Retired remain available to authorized readers as read-only history.
They no longer appear in pending work or deadlines.
Reviews also accept `cycleId` and the exact status name.
Send date-only ISO values for the period and the current `expectedRevision` on each transition.
Reload after a conflict and reconfirm the action.
Review details exclude unpublished scores, evidence, feedback and development plans from the subject.
Do not place identifiable student information in evidence.

### Staff development

The development API keeps its existing route at `/api/hr/professional-management/pilot`.
Legacy appraisal routes, dashboard metrics and HR report exports from the retired appraisal dataset are unavailable.
Retained legacy database records have no public pilot read or write path.

| Endpoint family | Methods | Exact permission suffix under `HR.PerformanceManagement.Pilot` |
| --- | --- | --- |
| `/context` | GET | Any development action |
| `/start` | POST to create the current personal record without a mentor | `GrowthSelf` or personal `CpdSelf` before school periods |
| `/cohort`, `/cohort/years`, `/cohort/employee-options`, `/cohort/members` | GET, PUT cohort, POST enrollment and named member actions | `ManageCohort` |
| `/growth`, `/growth/{id}/transition` | GET and POST with a bounded transition | `GrowthSelf` or `GrowthMentor`, with participant ownership |
| `/cpd/claims`, `/cpd/claims/{id}`, `/cpd/claims/{id}/submit` | GET for own claims, POST create/submit and PUT draft update | `CpdSelf` |
| `/cpd/claims?verify=true`, `/cpd/claims/{id}/decision` | GET queue and POST verifier decision | `CpdVerify` and a different claimant |
| `/cpd/worksheet` | GET | `CpdWorksheetView` for the school's named worksheet officer |

The server checks current Identity membership, exact permission, tenant, academic year and scoped employee or mentor participation.
An account linked to multiple active staff records in the current school receives HTTP 403 for development requests until the link is resolved.
Each command includes a `requestId` UUID and `expectedRevision`.
A replay with identical input returns the recorded applied revision after current authorization.
PostgreSQL serializes writes per school, including first saves that have no cohort row yet.
Concurrent identical retries return the first committed result, and stale revisions or reused request IDs with changed payloads return a conflict.
The command receipt and operational audit event commit with the record change.
List responses use `skipCount` and `maxResultCount` up to 100.
Dates are ISO calendar dates and cohort operations use the school's configured local date.
CPD verified attendance and credited minutes are separate fields.
The approved worksheet is manually reconciled by the school, with no automatic compliance determination.

The trusted server configuration is `TeacherPerformancePilot:Tenants:<tenant UUID>`.
Its keys are `Mode`, `Coaching` and `Cpd`.
Schools need no configuration to start.
Absent settings default to Live with coaching and CPD available to authorized accounts.
An explicit Disabled mode or lane restriction still blocks access.
Use `Synthetic` with synthetic data in Development and Testing.
In Staging, `TeacherPerformancePilot:StagingSyntheticTenantId` must identify the dedicated synthetic tenant before its `Synthetic` mode can open either lane.
Production rejects `Synthetic` even if the staging tenant is configured.
Use `Paused` to preserve authorized reads while stopping writes.

### School CPD and personal staff records

The CPD-only workspace uses `/api/hr/school-cpd`.
School CPD is available by default unless explicitly disabled through `SchoolCpd:Tenants:<tenant UUID>:Enabled`.
Operator requests require tenant-wide HR scope and the specific action under `HR.PerformanceManagement.Pilot`.

| Path under `/api/hr/school-cpd` | Use | Server authorization |
| --- | --- | --- |
| `/access` | Current workspace capabilities | Authenticated tenant identity |
| `/boards`, `/employees`, `/periods`, `/periods/{id}/participants` | Period setup, employee selection and eligibility | `CpdSetup` for changes and setup queries |
| `/periods/{id}/participants/bulk`, `/periods/{id}/participants/{participantId}` | Assign school-confirmed staff codes or correct eligibility dates | `CpdSetup`, with a current revision for date correction |
| `/roster/preview`, `/roster` | Preview and record school-run or proxy training | `CpdRecord`, with a request UUID on save |
| `/records?own=true`, `/records/my`, `/records/my/{id}` | Own records, outside claims and returns | `CpdSelf`, own employee link and eligible period for claims |
| `/records/{id}/review` | Review, correct credit or reverse | `CpdVerify`, independent of the beneficiary and recorder |
| `/records/{id}/correct-evidence` | Supply individual evidence for a returned entry | `CpdRecord` and original recorder |
| `/records?unassigned=true`, `/records/{id}/attribute` | Reconcile legacy pilot records | `CpdSetup` |
| `/periods/{id}/progress`, `/periods/{id}/inspection.xlsx` | Reviewed totals and inspection workbook | `CpdWorksheetView` |

The read-only endpoints under `/api/staff/self` resolve a single active employee link from the current tenant and Identity user.
Access flags are `StaffSelfService:Attendance` and `StaffSelfService:Payslips`, enabled by default.
The attendance endpoint accepts a date and returns personal attendance facts and calendar context.
The payslip list contains the current issued revision for each available pay period and accepts `skipCount` and `maxResultCount`.
The private PDF route `/api/staff/self/payslips/{monthYear}/pdf` takes the pay period in `yyyy-MM` format and checks the current stored finalized or paid revision at download.
These personal routes accept no employee or document ID selector.

### Staff attendance dashboard

`GET /api/hr/dashboard/attendance?date=YYYY-MM-DD` requires `HR.AttendanceAndLeave.Dashboard.View`.
The date defaults to today in IST, and future or invalid dates are rejected.
The read uses the caller's current tenant and persisted employee scope from Security.
For scoped callers, each day uses authorized staff assignments in its academic year.
Dates without one matching academic year are identified in `unavailableDates`.
The response includes the scope label, generation time, daily classified counts, and the seven calendar dates ending on the selection.
Primary status counts sum to the eligible staff count.
The review count measures distinct staff with review flags and may overlap any primary status.
`review` is included only with `HR.AttendanceAndLeave.AttendanceTracking.View` and returns at most five flagged staff with status and review reasons.
The same grant adds `groups`, `absent` and `notMarked`, which are left out of the response without it.
`groups` splits the selected date by department with the staff count and every primary status, and puts the departments with the most unmarked and absent staff first.
Staff without a department share one group whose `name` is null.
`absent` and `notMarked` each name at most five staff with their department.
The read has no preview writes, scheduled refresh, or shared response caching.
Legacy Attendance preview read and refresh responses redact stored named exceptions during rollout.

| Primary status | Operational definition |
|---|---|
| Present | Recorded present, including a working exception on a non-working day |
| Absent | Recorded full-day absence without covering approved full-day leave |
| OnLeave | Approved full-day leave without contradictory present or half-day attendance |
| HalfDay | Recorded half-day attendance, with approved half-day leave shown separately |
| NotMarked | Required working attendance remains unrecorded or unresolved |
| NotScheduled | Holiday or weekly off in both the attendance and payroll calendars, without a recorded working exception |
| NeedsSetup | Missing or ambiguous calendar or policy prevents classification of an unrecorded day |

Counts, staff rows, filters, and trends share one classification and eligible employee population.
Approved full-day leave converts a recorded absence to OnLeave, while recorded presence or half-day attendance is preserved and flagged if it conflicts with full-day leave.
Incomplete imported or integrated punches never establish absence, and unmarked attendance never becomes confirmed absence.
Joining and effective employment-status dates constrain each daily population.
Effective attendance assignment precedence, group membership, work-calendar holidays, and configured weekly offs determine scheduling through batch reads.
The dashboards expect a mark on the same days as the attendance register, so a day off in the attendance calendar stays NotMarked while the person's payroll calendar schedules it.
Payroll Saturday rules and payroll holidays apply, and a linked calendar includes school holidays that it has not moved or excluded.
Unavailable and failed sections use explicit states and nullable payloads rather than zero counts.
The read model excludes leave reasons, salary, banking information, and documents.
Reads do not create payroll previews or alter attendance, leave, or audit records.

The combined `/api/hr/dashboard/summary` route is retired, and Main preview reads and refresh requests are rejected.
Scheduled refreshes ignore existing Main snapshots and create only Attendance and Payroll previews.
Existing snapshot history remains stored, and separate attendance and payroll preview workflows remain supported.

### Saved dashboard previews

`GET /api/hr/dashboard/previews/{key}` and `POST /api/hr/dashboard/previews/{key}/refresh` require `HR.Dashboard.View`, the corresponding Attendance or Payroll dashboard View permission and staff scope.
Attendance reads only active staff and the seven-day attendance and approved-leave window.
Payroll uses the IST school month and the latest successful saved run matching the eligible employee set, validating its academic year when supplied, calculation version, current input revision and exact row coverage.
The refresh reads review markers and finalized or paid slips without calculating payroll or modifying payroll records.
Fully issued months need no working run.
Missing, incomplete or stale payroll data produces `Failed` with `isStale=true` and a safe diagnostic.
Failure retains the prior payload and last successful timestamp when available.
Automatic retries wait five minutes per tenant, dashboard and staff scope.
An explicit refresh can retry sooner.

### Payroll overview

`GET /api/payroll/run/overview?month=YYYY-MM&academicYearId={id}` returns one month's staff counts, amounts and six-month trend within the caller's payroll staff scope.
The academic year is optional and selects saved calculations the same way as `GET /api/payroll/run/register`.
Any one of `HR.PayrollManagement.RunPayroll.View`, `HR.PayrollManagement.GenerateSalarySlip.View` and `HR.PayrollManagement.Dashboard.View` opens it, and other callers receive 403.
It answers with `Cache-Control: no-store`.

| Section | Permission | Without it |
|---|---|---|
| `cycle` | Run Payroll View or Payroll Dashboard View | `null` |
| `amounts` and `trend` | Run Payroll View or Salary Slip View | `null` |
| `amounts.workingNetPay` | Run Payroll View | `null` |

`capabilities` repeats these checks as `canViewCycle`, `canViewIssuedAmounts` and `canViewWorkingAmounts`.
Each staff member belongs to exactly one of `notCalculated`, `toReview`, `reviewed`, `submitted`, `issued`, `underReview` and `paid`.
The seven counts add up to `staffCount`.
`underReview` counts unresolved payment exceptions, including returned payments previously recorded as paid.
`issued` counts unpaid finalized payslips without an open payment exception.
A request waiting for a section reviewer stays in `toReview` or `reviewed` until it is submitted for approval.
`blockedCount`, `missingAttendanceCount`, `missingSalaryStructureCount`, `policyConfigurationIssueCount` and `blockingIssues` cover calculated staff who are not issued.
`runState` is `NotStarted`, `Calculating`, `Current`, `OutOfDate` or `Failed`.
`workingNetPay` totals the latest completed calculation for everyone in it and is null when there is none.
`issuedNetPay` totals every issued payslip of the month including the portions reported in `paidNetPay` and `underReviewNetPay`.
An unresolved payment contributes to `underReviewNetPay` and is excluded from `paidNetPay`.
`trend` lists six months ending on the selected month, and a month without issued payslips has zero staff and zero net pay.

### Leave team overview

`GET /api/leave-management/team-overview` uses the access rules and staff scopes of the leave list and answers with `Cache-Control: no-store`.
Pending figures and the `pending` list cover every request still waiting for a decision, which is any request with status `Pending` or `Reviewed`.
A reviewed request counts because it can still be approved or rejected.
The caller's own requests are left out, including those on their earlier or later employment records, because nobody decides their own leave.
`pendingStartingSoon` counts waiting requests whose first day is at most two days ahead, including leave that has already started.
`oldestPendingDays` is null when nothing is waiting.
`pending` lists up to five requests by first day, and `upcoming` lists up to eight approved requests overlapping 14 days including today.
`upcomingCount` counts every approved request in those days, so a client can tell when the list is shortened.
`days` has one entry for each of the 14 dates.
`away` counts distinct staff with approved leave on the date, and `halfDay` is the part of them away for half the day.
`awayToday` equals `away` for today.
The counts are calendar days, so a weekend inside a leave request is included.
The read covers every academic year, while the leave list shows the selected year.
Reasons, remarks and attachments are never returned.

## Error and contract rules

Use business exceptions with stable HR error codes for domain failures.
Use validation errors for request-shape failures.
Use permission failures for unauthorized actions.
Do not use old generated exports as the source for response shape.

## Source inspection rule

Inspect controllers and DTOs when this page does not include enough request or response detail.

## Gross Salary calculation base

Earning and deduction component create/update requests accept `calculationBase: "GROSS"` for percentage calculations, with the selected component ID omitted.
Use `calculationBase: "COMPONENT"` with a selected component ID for ordinary component references.
Responses return this discriminator so the editor can reopen system-based formulas without inventing a component ID.
Salary-template calculation lines include `formulaValue` and `basisComponentId`, preserved in compensation calculation JSON and consumed during payroll.
Run payroll returns regular `fullGrossSalary` and attendance-adjusted `grossSalary`, plus `additionalEarnings` and `totalEarnings`.
Payslips return `fullGrossSalary`, `grossSalary`, `additionalEarnings`, and the existing `totalEarning`, deduction, and net totals.
Gross is a summary and is never added again to its earning breakdown.

New salary templates default to EMPLOYER_COST.
New setup contracts derive protection from the salary basis and do not accept an independent protection choice.
Salary previews include the applicable ESIC configuration ID, including when calculation is off.
Employee-facing payslips omit employer contributions; school cost reports and stored audit evidence retain them.

## Staff presentation and attendance file headers

HR output headings, export labels, generated attendance templates, onboarding email copy, and permission display labels use Staff terminology.
Existing user data, stored documents, historical audit records, official statutory scheme names, routes, permission keys, enums, database names, and API property keys remain unchanged.
New attendance templates use Staff Code and Staff Name.
CSV and XLSX imports accept either Staff Code or Employee Code and either Staff Name or Employee Name, case-insensitively with the existing whitespace normalization.
Different fields may use mixed aliases.
Both aliases for one field, or repeated copies of one field, are rejected with `HR:Leave:020217`.
Normalization retains the internal `EmployeeCode` and `EmployeeName` row fields and the existing attendance calculations.
A sole-default attendance archive or clear-default rejection includes `reason: sole-default` in business-error data, allowing concise UI guidance without reinterpreting every use of `DefaultAttendancePolicyRequired`.
Removal of the frontend policy lookup page does not remove authenticated effective-policy APIs, impact previews, permissions, grants, or payroll safeguards.

## Payslip documents and distribution

All endpoints below require authentication, the exact payslip action permission and employee scope where relevant.
School settings writes additionally require HR-wide school scope.
There is no public document URL or arbitrary email-recipient override.

| Endpoint | Permission | Contract |
| --- | --- | --- |
| GET /api/payroll/payslip-documents/issued?monthYear=&search=&skipCount=&maxResultCount= | GenerateSalarySlip.View | Paged metadata for the latest issued revision of each finalized or paid payslip in the caller's current employee scope, newest pay period first. Search matches staff name or code, and month is optional. |
| GET /api/payroll/payslip-documents?employeeId=&monthYear= | GenerateSalarySlip.View | Revision metadata, current marker, checksum, replacement reason/relation, recorded employee email and separate payment state. |
| GET /api/payroll/payslip-documents/{id}/pdf | GenerateSalarySlip.View | Exact immutable PDF bytes for the requested revision, including a replaced revision. |
| POST /api/payroll/payslip-documents/payment | GenerateSalarySlip.View and Add | DocumentId, IdempotencyKey, PaidAt and Reference for a current finalized revision. |
| GET /api/payroll/salary-payments?monthYear= | GenerateSalarySlip.View | Current payslips with masked details, review revisions, exception actions, filtered totalCount and unfiltered summary. |
| POST /api/payroll/salary-payments/selection | GenerateSalarySlip.View | Re-read matching unpaid documents across pages for review, with optional documentIds, search and filters. |
| POST /api/payroll/salary-payments/bank-sheet | GenerateSalarySlip.View and Add, PayrollStructure.Add and EmployeeList.Edit | Send MonthYear, 1 to 1,000 DocumentIds, BankRevisions keyed by document ID and ConfirmChangedDetails for changes since issue to receive a no-store XLSX with full account numbers. |
| POST /api/payroll/salary-payments/record | GenerateSalarySlip.View and Add | Send MonthYear, 1 to 1,000 DocumentIds, IdempotencyKey, PaidAt and Reference to receive one outcome per payslip. |
| POST /api/payroll/salary-payments/exceptions | GenerateSalarySlip.View and Add | Send DocumentId, IdempotencyKey, Kind and Reason (1 to 500 characters) to open a settlement exception. |
| POST /api/payroll/salary-payments/exceptions/{id}/resolve | GenerateSalarySlip.View and Finance.Accounts.Reconciliation.View and Add | Send DocumentId, IdempotencyKey, Resolution, ResolutionNote (1 to 500 characters), Reference (1 to 200) and PaidAt for a confirmed transfer. |
| POST /api/payroll/payslip-documents/replace-facts | GenerateSalarySlip.Add | DocumentId, IdempotencyKey and Reason; preserves payroll amounts and returns replacement metadata. |
| GET /api/payroll/payslip-deliveries?salarySlipId= | GenerateSalarySlip.View | Delivery history across all issued revisions, with recipient, actor, times, status and safe error category. |
| POST /api/payroll/payslip-deliveries | GenerateSalarySlip.Add | DocumentId and IdempotencyKey; queues the current official document for its employee. |
| GET /api/payroll/payslip-settings | GenerateSalarySlip.View | SchoolName, SchoolAddress, AutomaticEmail, ConcurrencyStamp and last IdempotencyKey. |
| POST /api/payroll/payslip-settings/preview | GenerateSalarySlip.View | Accepts validated `SalaryDocumentPresentation` and returns a no-store A4 PDF using the issuance renderer. Reads current tenant school identity/logo; ignores client logo references. Fixed, explicitly synthetic employee/payroll facts only; no employee lookup, settings persistence, document issuance or delivery. |
| PUT /api/payroll/payslip-settings | GenerateSalarySlip.Add | Presentation, AutomaticEmail, ConcurrencyStamp and IdempotencyKey; optimistic concurrency and idempotent retries under the payroll fence. Incoming school details are ignored. |

These short permission suffixes refer to the existing HR permission catalogue, not new grants.

The salary payment endpoints prepare a file and record payments made elsewhere.
They never contact a bank or move money.
Send the opaque `bankRevision` from each selected row in `bankRevisions`.
The revision binds the current operator, school, staff member, document, settlement history and complete bank destination.
The API refuses the whole sheet with `HR:Payroll:030059` for missing, mismatched or stale revisions, an ineligible row, or missing confirmation of changed details.
Review all selected rows again before retrying.
Each prepared sheet records one bank detail access event per staff member in the audit trail.
Recording returns `RECORDED`, `ALREADY_PAID`, `OWN_PAYSLIP`, `CORRECTION_PENDING`, `EXCEPTION_PENDING`, `CHANGED` or `NOT_AVAILABLE` for each payslip and saves the recordable ones together.
An exact retry by the same operator returns the original per-document outcomes, including skipped rows, without recording another payment or audit event.
The receipt binds the school, operator, normalized month, ordered document selection, employee scope, payment instant and reference.
Changing the command or losing access to a selected document invalidates replay.
Review a previously skipped row again and submit a new key to record it after a hold clears.
Report `RETURNED` or `INCORRECT` against a paid slip and `UNKNOWN` against a paid or unpaid slip.
An unresolved exception sets `sheetIssue` to `EXCEPTION_PENDING` and `paymentExceptionPending` on payslip history and issued rows.
Use `paymentException.canResolve` for an independent reviewer's actions.
`CONFIRMED` needs an actual payment time no later than now.
`UNPAID` omits PaidAt and only releases a previously unpaid slip.
Each action needs a new non-empty idempotency key.
An exact retry by the same authorized actor returns the existing case without repeating the change.
Conflicting actions return `HR:Payroll:030063`.
Keep bank and identity details out of the reason and resolution note because operators with payslip view access can read them.
A future payment date is refused with `HR:Payroll:030058`.

School Payroll Register layouts use the existing HR Reports View and GenerateSalarySlip.View permissions under the current school tenant.
The school write additionally requires GenerateSalarySlip.Add and HR-wide scope.

| Endpoint | Contract |
| --- | --- |
| `GET /api/payroll/register-layouts` | Returns the school layout, caller's personal copy if present, and whether the caller may update the school layout. |
| `PUT /api/payroll/register-layouts/personal` | Saves ordered column IDs for the caller after checking the current concurrency stamp. |
| `PUT /api/payroll/register-layouts/school` | Updates the existing register preset after checking the current concurrency stamp and leaves other presentation fields and email settings intact. |

The layout contains ordered IDs drawn from the register field allowlist and grants no access to employee records.
Table Excel and PDF export validate the visible columns and current staff scope through the existing HR table export contract.
The filtered register preview totals cover all matching rows before pagination.
Payslip reads require an existing Finalized or Paid slip and its issued document. Employee/month reads, direct service-ID reads and both PDF-preview aliases never create or return drafts; unavailable reads return `HR:Payroll:PayslipNotAvailable`. The compatibility Generate command only returns an existing issued slip. Salary register/statement reads and exports exclude unlocked snapshots even when an older client sends `includeDrafts=true`; captured legacy draft reports require regeneration.
Existing saved salary-register/statement definitions may declare the retired `includeDrafts` parameter. Validation removes that exact declaration from the working definition so preview, queued generation and saving remain usable with `IncludeDrafts=false`; explicit true run requests remain rejected. Reading or previewing never rewrites the stored published revision, and saving persists the normalized definition as the next ordinary revision. Captured legacy draft-report guards remain in force.

`GET /api/payroll/salary-slips/availability?employeeId=&monthYear=&academicYearId=` requires GenerateSalarySlip.View and the existing employee scope. The optional academic year identifies preview context; issued history remains readable independently of that current context. Its read-only response contains `employeeId`, canonical `monthYear` (`yyyy-MM`), `status`, fixed `message`, and `canViewPayslip`, with no monetary or draft evidence. Status is `NOT_PREPARED`, `PREPARING`, `FAILED`, `PENDING`, `REVIEWED`, `UNAVAILABLE`, `ISSUANCE_REQUIRED`, or `AVAILABLE`; only `AVAILABLE` enables payslip reads. `UNAVAILABLE` identifies an authorized staff member outside the eligible payroll population for that month and asks for employment-date/eligibility review without advising an impossible preparation or lock action.
Only a preview using the current calculation version can report `PREPARING`, `FAILED` or `REVIEWED`.
For `REVIEWED`, the latest successful preview must also match the current payroll input revision and the employee's saved review.

Background delivery from payroll locking rechecks the recorded RunPayroll.Lock action, so an approver does not need RunPayroll.Add to distribute an already reviewed payroll.
Manual Send/Resend and direct payslip issuance retain GenerateSalarySlip.Add; delivery still revalidates the actor, tenant, employee scope, current revision and recipient.
A retried Send request returns the same attempt; deliberate resend uses a new key.
Send and history responses include the persisted IdempotencyKey for request correlation.
The key does not grant access; existing action, tenant, employee-scope and current-document checks remain authoritative.
Delivery statuses are QUEUED, PROCESSING, PROVIDER_ACCEPTED, FAILED, UNCERTAIN and SUPERSEDED.
Delivery responses include RequestedByDisplayName resolved from the requesting account within the current school tenant, with full name preferred over username.
RequestedBy remains the persisted audit identifier; the display name is current account metadata, not a frozen historical name.
Missing, deleted or foreign-tenant accounts yield a null display name; the client cannot supply or override it, and history resolution batches the required identities after the existing permission and employee-scope checks.
UNCERTAIN requires checking receipt before deliberate resend because SMTP cannot guarantee exactly-once delivery.
Reasoned monetary corrections use the following typed endpoints.
Every operation also checks employee scope and tenant ownership.

| Endpoint | Permissions | Contract |
| --- | --- | --- |
| GET /api/payroll/payslip-corrections?documentId= | GenerateSalarySlip.View and RunPayroll.View | Correction history with source, reason, status, attendance, original totals, candidate and concurrency stamp. |
| POST /api/payroll/payslip-corrections | Read permissions, GenerateSalarySlip.Add and RunPayroll.Adjustments | DocumentId, IdempotencyKey and Reason; one active correction per salary slip. |
| POST /api/payroll/payslip-corrections/{id}/calculate | Same edit permissions | ConcurrencyStamp, source-month Attendance and optional Adjustments; calculates without changing issued payroll. |
| POST /api/payroll/payslip-corrections/{id}/review | Edit permissions and RunPayroll.Add | ConcurrencyStamp; revalidates current inputs, statutory evidence and blocking issues. |
| POST /api/payroll/payslip-corrections/{id}/cancel | Edit permissions | ConcurrencyStamp; retains the cancelled evidence and supports repeated cancellation. |
| POST /api/payroll/payslip-corrections/{id}/apply | Read permissions and RunPayroll.Lock, plus edit permissions when approval is not required | ConcurrencyStamp; rechecks the calculation, replaces unpaid payroll and issues the next revision atomically. |
| POST /api/payroll/payslip-corrections/{id}/settle | Read permissions and RunPayroll.Lock, plus edit permissions when approval is not required | ConcurrencyStamp, TargetMonth (yyyy-MM) and PreviewRunId; commits a reviewed paid-source difference to a calculated later unlocked payroll and invalidates that target for regeneration. |

Apply and Settle follow the school's payroll approval setting, checked under the payroll fence.
Both principal workflows require an independent eligible approver for corrections.
The alternate can act if the primary started, last calculated or reviewed the correction or cannot approve this employee.
Only in principal-only mode with self-finalization enabled can an operator with edit permissions and RunPayroll.Add, Submit and Lock also complete it.
HR:Payroll:030052 returns HTTP 409 while approval is paused.
HR:Payroll:030053 returns HTTP 403 to anyone who is not the approver.
HR:Payroll:030054 returns HTTP 403 to an approver who last calculated or reviewed the correction, until another person recalculates and reviews it.
HR:Payroll:030057 returns HTTP 403 to an approver who started the correction, which must be cancelled and started by another person.
A correction reviewed before the calculation author was recorded returns HR:Payroll:030047 under an active setting until it is recalculated and reviewed.
Section review mode keeps the existing permissions because HR already gives the final approval.
History, Calculate and Review responses include Approval for an active correction, with Required, ApproverName, CanComplete and BlockedCode for the current user.

Correction attendance uses ISO calendar dates, statuses Present (0), HalfDayLeave (1) and FullDayLeave (2), and optional offset-aware TimeIn/TimeOut.
Duplicate dates, dates outside the source month and undefined statuses are rejected.
Supplied punches use attendance's offset-zero clock contract and must fall on the attendance date when read as UTC.
TimeOut must be after TimeIn when both are supplied, except the supported FullDayLeave midnight pair.
Status-only records and individual missing punches remain supported; invalid supplied timestamps return HR:Attendance:020313 with the attendanceDate and field.
Adjustments is the complete list of editable one-off lines after the correction, with at most 50 entries.
Omit it to keep the current lines, and leave a line out of the list to remove it.
Each entry has an optional Id, Name, Amount, IsEarning, Reason, optional EarningComponentId and Description, and optional SalaryTds inputs for calculated TDS.
Send Id for an existing line and omit it for a new one.
An unknown or repeated Id returns HR:Payroll:030047, and a line posted by another HR feature returns HR:Payroll:030034.
Changing calculated TDS requires SalaryTds again, and a second income tax line returns HR:Payroll:030050.
Responses return the proposed Adjustments, OriginalAdjustments, OriginalEarningComponents and OriginalDeductionComponents for comparison.
Annual TDS inputs are stored with the correction and never returned.
HR:Payroll:030060 rejects a new or higher deduction on a paid payslip, and HR:Payroll:030061 rejects a TDS change on one.
HR:Payroll:030062 rejects a reissue when the bank account that paid the payroll cannot cover the increase.
Calculation, review, reissue and paid settlement share this invariant through the correction calculation pipeline.
`HR:Payroll:030064` stops a net pay change when the slip lacks its original payroll expense or bank account.
Finance must reconcile the original posting before reissue.
Corrections that leave net pay unchanged require no additional posting.
Apply accepts unpaid finalized payroll only.
Settle accepts paid source payroll only and retains its issued artifact and monetary snapshot.
The target preview must be successful, current, contain the employee and belong to the selected later month.
The employee must still belong to that payroll, and the target employee-month must not be locked, finalized or paid.
The target must be recalculated and reviewed before locking after settlement.
Exact Correction Start and facts-only replacement retries return their committed responses after current employee scope and receipt evidence are checked.
The same rule applies to version 2 Apply and Settle, including the original settlement month and preview ID.
A changed command or a missing or invalid required payslip receipt returns HTTP 400 with HR:Payroll:030047.
Historical unmarked Start and facts-only replacement results retain their existing retry behavior.
Signed component differences retain source document, correction and source-period evidence in the calculated target components.
Payment and document-detail replacement return HR:Payroll:030048 while a correction is pending.

## Staff payroll profile details

Reading an employee’s payroll requires both `HR.Employee.EmployeeList.View` and `HR.PayrollManagement.PayrollStructure.View` and current employee scope.
Both payroll and one-time salary component reads enforce this rule.
The payroll response shows only the last four account digits unless the caller also has both write actions below.
The personal-info read omits PAN and Aadhaar values for callers without Employee List Edit.

`PATCH /api/employees/{employeeId}/payroll/profile-details` accepts the typed `EmployeePayrollProfileDetailsPatch` and returns 204.
It requires both `HR.Employee.EmployeeList.Edit` and `HR.PayrollManagement.PayrollStructure.Add`, plus employee modify scope within the current tenant.
The application service repeats the employee-scope check for direct service callers.
Supply `bankDetails` or `attendanceIntegration`.
Use the statutory profile endpoint for identifiers.
Omitted groups remain unchanged. Attendance changes apply immediately. Bank setup and edits through PATCH or payroll PUT create one encrypted proposal per employee. The last approved account stays active until approval. Identical retries by the same submitter retain the request ID. A different proposal requires resolving the open request first.

GET payroll returns `pendingBankReview` with the request ID, `submittedByMe` and proposed bank fields only to readers with both edit grants. Account access is audited.
POST `/api/employees/{employeeId}/payroll/bank-changes/{requestId}/decision` takes a JSON boolean. Send true to approve or false to withdraw or reject. Both edit grants and employee scope are required. Employees cannot act on their own payroll and submitters cannot approve. A stale ID cannot decide a replacement. A successful decision returns 204. Submission and decision audits share the request ID.

Apply the additive RequirePayrollBankReview migration before deploying. Drain previous writers before enabling traffic. Verify the HR key ring on all instances. Do not drop the columns with unresolved requests or roll back to writers that bypass review. Preserve the data and roll forward with writes paused.
Bank fields use the existing bank validator.
Attendance fields use the dedicated patch validator and working hours accept null or a value from 0 through 744.
Unknown top-level properties are rejected rather than silently ignored.
This endpoint cannot change compensation revisions, salary components, salary-template metadata, PF calculation rules, or policy assignments.
Stored temporary components and historical finalized payroll remain unchanged.
The write refreshes the employee cache and invalidates unlocked payroll reviews using the existing payroll-details behavior.
Salary and policy changes retain their separate APIs and permission requirements.

Contract and security coverage is in `test/ShikshaMitra.HttpApi.Tests/HR/Employees/EmployeePayrollApi_Tests.cs`, in the ProfileDetailsPatch tests.

Compensation revision reads expose `estimatedStatutoryDeductions` from the saved calculation snapshot for display alongside persisted recurring component lines.
These PF, professional-tax, and ESI estimates do not include employer contributions and are never copied into manual salary components.

## PF enrollment and ESIC calculation settings

Gross and CTC retain their existing single monthly amount input and calculation contracts.
Salary calculation and compensation save accept `pfEnrollment` with `membership` (`UNKNOWN`, `EXISTING_MEMBER`, or `NOT_MEMBER`) and an optional `consentReference`.
Both requests require an explicit Boolean `pfApplicable`; omitting it returns a validation error rather than silently opting the staff out.
Responses expose `pfEligibility` with status, full-month `grossSalary`, Basic plus Dearness Allowance `wages` for contributions, the enrollment ceiling, enrollment requirement, save readiness, and issue code.
HR records the declaration through the existing scoped compensation permissions; there is no employee self-service or new approval workflow.
Existing membership continues above the ceiling; unknown membership or school coverage requires review, and voluntary enrollment above the ceiling requires consent evidence.
The salary-setup policy defaults Apply PF on up to and including INR 25,000 full-month Gross and requires an explicit choice above that amount.
An authorized administrator can disable PF below the threshold or for an existing member with a recorded reason; underlying eligibility and membership evidence remain intact.
CTC inputs use the calculated Gross rather than the quoted employer cost, and attendance reductions do not change the enrollment decision.
This school enrollment policy does not change the statutory contribution wage basis, percentages, caps, or existing-member continuity.
Salary calculation and payroll readiness use the same gross-based decision.
Previously saved compensation decisions and locked payroll snapshots retain their original values; older decisions without `grossSalary` remain readable without backfilling history.
An assigned PF rule requires a positive full-month PF wage base; there is no fallback to Gross.
Employee and employer PF amounts round independently to the nearest whole rupee, with midpoint rounding away from zero.


The PF rule list accepts effectiveMonth (yyyy-MM) for eligibility on the first day of the month.
Eligibility and name or code search apply before pagination.

`GET /api/payroll/pf-rules/coverage` requires `HR.PayrollManagement.Settings.PfRule.View` and returns immutable configuration history and `hasSchoolWideScope`.
`PUT` requires `HR.PayrollManagement.Settings.PfRule.Add` and school-wide UserScope.
Its payload contains `effectiveMonth` (first day of a month), `isCovered`, `evidenceReference`, `expectedConfigurationId`, and `idempotencyKey`.
`evidenceReference` carries the PF establishment number for a covered school as nonblank text of up to 1000 characters.
For `isCovered: false`, callers may omit the reference and history returns an empty string when none was provided.
Set `isHandledExternally: true` together with `isCovered: false` to manage PF outside ShikshaMitra starting in the effective month.
This option needs no establishment number and completes the PF setup check.
An effective external setting returns `HANDLED_EXTERNALLY` for PF eligibility, suppresses PF rules, registration warnings and both contribution shares, and leaves staff registration records and finalized payroll intact.
Apply the additive `AddExternalSchoolPfManagement` migration before deploying the API.
Existing coverage versions start with external management disabled.
The effective month can be in the past.
A setting applies until the month of the next saved one, and a past month is refused with HTTP 409 and `HR:Payroll:PfCoverageMonthLocked` when payroll is locked, finalized or paid in any month it would cover.
Saving clears unlocked payroll previews and reviews for the covered months.
Identical retries reuse the saved outcome; stale version IDs and changed retry payloads return 409.

`GET /api/payroll/pf-rules/coverage/management?effectiveMonth=yyyy-MM-01` requires Compensation Revisions Manage and returns the tenant's effective external-management flag and `isCovered` (null when no effective coverage decision exists).
Salary saves can send `expectedPfHandledExternally` from their preview and receive 409 `HR:Payroll:PfManagementChanged` if the school's PF setting changed.

ESIC configuration save accepts `effectiveMonth` (`yyyy-MM`) and `calculationSettings` in addition to the existing configuration fields.
`eligibilityBasis` and `calculationBasis` independently select `CLASSIFIED_EARNINGS`, `GROSS`, or `COMPONENT`.
`eligibilityComponentId` and `calculationComponentId` identify their respective active tenant recurring earning components.
The component must be present in the employee salary structure; selecting it uses that component alone, without other earnings or a Gross fallback.
Eligibility uses full-month values; contribution calculation uses the finalized payable component once, without further proration.
A Basic component can use the existing 60 percent of Gross formula.
The statutory wage reference remains separately visible through reconciliation warnings and audit evidence.
Rates, contribution-period continuity, exemptions, and upward rounding continue to apply.
New writes reject the retired `wageBasis` and shared `basicComponentId` contract.
Stored legacy settings and historical snapshots remain readable without rewriting issued evidence.
Configuration saves and draft previews reject `employeePercentage` and `employerPercentage`, including when `overrideReason` and `evidenceReference` are supplied.
New calculation settings use the contribution rates from the effective statutory rule.
Saving configuration requires the exact Edit, Activate, and `HR.PayrollManagement.Settings.StatutorySchemes.ConfigureCalculation` capabilities plus school-wide UserScope.
New built-in administrator roles receive ConfigureCalculation during creation; existing roles are never granted it by reseeding.
Impact preview accepts an optional `configurationDraft`, requires ConfigureCalculation for that draft, and rejects a draft whose effective month differs from `monthYear` (`MM-yyyy`).
Past-month configuration writes are rejected; saving versions invalidates unlocked affected payroll only.
Payroll items expose `esiCalculationDetailsJson` and `pfEligibilityDetailsJson` containing the resolved calculation evidence.
Locked and finalized snapshots retain their recorded settings and amounts.
`ESI_RATE_OVERRIDE` can appear on historical configurations that retain legacy override evidence.
Registration suppression, reconciliation differences, and explained enrollment-related CTC variance are also visible warnings.
Missing required salary rules, invalid selected components, unknown coverage, stale previews, unauthorized actions, and unexplained target variance remain blockers.

## Canonical employee statutory profile and salary documents

| Endpoint | Permission and behavior |
| --- | --- |
| GET /api/employees/{employeeId}/payroll/statutory-profile | Employee UserScope and the applicable CompensationRevisions.View or StatutorySchemes.View; identifiers are projected only for authorized schemes. |
| PUT /api/employees/{employeeId}/payroll/statutory-profile | CompensationRevisions.Manage for PF and StatutorySchemes.ManageEnrollment for ESIC, with employee scope, concurrency stamp and a GUID idempotency key. |
| GET /api/payroll/statutory-profile/readiness | RunPayroll.View and scoped employees. Search matches the displayed first and last name or staff code without case sensitivity before paging. Returns up to 100 rows with flags and number presence only. |
| POST /api/payroll/payslip-settings/logo | GenerateSalarySlip.Add and HR-wide UserScope; tenant-owned PNG/JPEG, 2 MiB maximum, validated dimensions and decoded pixels. |
| POST /api/hr/reports/preview | Existing HR Reports View; payroll_statement requires one employee and an inclusive month range, payroll_register requires one month. |
| POST /api/hr/reports/exports | Requires HR Reports Export, Reports View and salary-source View for queued PDF/Excel exports with ownership, current scope, limits and expiry. |

The profile payload contains Apply PF, PF number, 12-digit UAN, PF disabled reason, pension scheme membership, Apply ESIC, insurance number and ESIC disabled reason.
The two schemes are independent; blank, whitespace and the exact placeholder 0 count as a missing number.
PF, UAN and ESIC identifiers may be supplied later and do not block salary calculation, saving, activation, payroll locking or payslip issuance.
School PF references such as 7 and 244 are accepted.
An intentional disabled scheme requires a reason; incomplete registration can be saved.
`pensionMember` is true, false or absent.
Absent means nobody has answered; the server never derives it from age, wages, a UAN or joining date.
A PF save that leaves it out keeps the recorded answer.
The readiness endpoint returns the answer so staff with PF applied and no answer can be reviewed.
The answer is saved with each payroll snapshot and payslip and does not change contribution amounts or block payroll.
Existing onboarding finalization persists supplied statutory details within its transaction.
Legacy bank/profile and enrollment APIs delegate or project these identifiers instead of maintaining another writable owner.
The effective month defaults to the current Indian month and moves past locked or issued months.
Past-month writes are rejected; stale or conflicting retry writes return 409.
Changed profiles invalidate affected unlocked previews and reviews, preserve issued and paid history, and never generate catch-up deductions or re-solve saved Gross.
Payroll snapshots retain reference and applied amounts, number presence, flags, rule versions and warning reasons.
Review records the current warning codes and profile version before locking.

Payroll document settings own Compact/Detailed layouts, optional staff/bank/attendance/earnings/zero-deduction fields and statement/register column presets.
SchoolName and SchoolAddress are read-only projections of the Institute Setup tenant profile.
New payslips, previews, payroll statement/register branding and salary-document table exports resolve the current institute name and postal address on the server.
The school-level School Identity logo replaces the former payroll-specific logo override.
Settings edits retain existing preferences and issued documents; no data migration or historical PDF rewrite occurs.
Identity, period and totals always remain; every nonzero deduction always appears.
Issuance freezes the presentation version, school branding and logo checksum with the stored PDF.
Statements and registers read saved evidence, use issued payroll for official output and label draft-inclusive output Preview.
Missing months and unreconstructable historical leave fields are unavailable rather than fabricated zero values.
New evidence captures CL, other paid leave and unpaid leave separately from employment-boundary non-payable days.

The ESIC coverage endpoint treats insurance numbers as read-only profile projections.
Identifier writes use the statutory-profile endpoint with caller-supplied concurrency and idempotency keys.

## Full-month salary summary

GET /api/payroll/employees/{employeeId}/salary-summary?month=YYYY-MM requires CompensationRevisions.View or Manage and employee UserScope in the current tenant.
The read model uses saved recurring compensation with full-month payable units and effective statutory rules through the existing payroll calculation services.
It excludes attendance and one-time adjustments, and does not create payroll snapshots or reviews.
The response includes revision identity, salary effective month, earnings, employee deductions, school contributions, and PF/ESIC/PT decisions with reasons and registration completeness.
Incomplete statutory setup returns IsComplete=false and unavailable deduction, take-home and school-cost totals rather than valid-looking zeros.
Registration identifiers are not returned by this endpoint.
Salary-template calculation responses include the same StatutorySummary presentation contract.
Refreshing current unlocked payroll applies eligible contributions before registration is complete; saved gross and locked or issued history remain unchanged.

## HR table export interface

Leave year-end settlement exports require HR Reports Export, leave policy View and school-wide access. The audit event records the settlement run and number of rows released.

See [complete HR table exports](./references/hr-table-exports.md) for the allowlisted background capture API, private authenticated downloads, source permissions and explicit limits.

## Named ESIC policies

| Endpoint | Contract and authorization |
|---|---|
| `GET /api/payroll/statutory-schemes/esi/policies` | Tenant policy/version catalogue; Statutory Schemes View |
| `GET /api/payroll/statutory-schemes/esi/policies/options` | Selection catalogue; statutory View, template View/Add, or compensation View/Manage |
| `POST /api/payroll/statutory-schemes/esi/policies` | Name, code and initial version; existing Edit, Activate, ConfigureCalculation and HR-wide scope |
| `POST /api/payroll/statutory-schemes/esi/policies/{id}/versions` | New immutable version with expected concurrency stamp and GUID idempotency key; same write permissions |
| `GET /api/payroll/statutory-schemes/esi/policies/{id}/archive-review` | Current policy/coverage and live template name/version/status dependencies; same write permissions and HR-wide scope as archive |
| `POST /api/payroll/statutory-schemes/esi/policies/{id}/archive` | Expected concurrency stamp plus `confirmed: true`; same write permissions; default policy cannot be archived; live template dependencies block with HTTP 409 `HR:Payroll:EsiPolicyInUse` |

Version inputs include employee/employer percentages, wage ceilings, daily exemption, establishment threshold, caps, rounding, calculation settings, source and verification date.
Versions begin on a month boundary; each later version supersedes its predecessor without editing historical versions.
Reject duplicate/backdated version starts, stale writes and changed-body retries.
The response includes `appliesUntil`; expired versions and gaps never fall back to an older version.
Template read/save contracts carry `defaultEsiManagementMode`, `defaultEsiPolicyId` and `defaultEsiExternalReason`.
Preview/calculate and employee compensation contracts carry `esiManagementMode`, `esiPolicyId` and `esiExternalReason`.
Employee compensation saves require `expectedEsiPolicyVersionId` from the preview's `employeeStateInsurance.ruleId` when ESIC is calculated in the platform.
The effective version is checked under the payroll input transaction lock before any salary or statutory-profile changes.
A changed version returns HTTP 409 with `HR:Payroll:CompensationPreviewStale`; refresh the preview before retrying.
Idempotent retries compare the original saved version rather than recalculating the saved result.
`IN_PLATFORM` requires a tenant policy; `EXTERNAL` requires a reason and no policy ID.
External management suppresses both ESIC shares and payslip presentation, while retaining enrollment facts.
Policy selection does not confer eligibility; the existing wage classifications, enrollment, contribution continuity and rounding engine still apply.
Missing effective versions return `HR:Payroll:EsiPolicyNotEffective`; missing/invalid assignment returns `HR:Payroll:EsiPolicySelectionInvalid`.
New assignments reject archived policies; existing employee assignments and historical references continue resolving them.

Archive reviews include the published and latest version selections of non-archived salary templates using in-platform ESIC. Superseded versions and archived templates remain historical evidence and do not block archive. Templates have no effective date range; policy version dates are metadata, not proof of active usable payroll coverage. The archive UI displays recorded `effectiveFrom`/`effectiveTo`, never the successor-derived `appliesUntil`, so an explicit expiry remains visible before a later successor. Missing expiry and unavailable activity status must not imply availability. The conservative live-template block requires an administrator to preview the relevant salary month and save a usable replacement, or archive an unused template; it never silently reassigns policies. Archive and template create/update serialize through the tenant payroll input fence, and save recalculates policy validation after acquiring it. Archive recomputes dependencies under the lock, so stale reviews and direct API calls cannot bypass the block. Missing confirmation is HTTP 400 `HR:Payroll:EsiPolicyArchiveConfirmationRequired`; a changed policy stamp remains HTTP 409. Already archived retries are no-ops. Existing policy date gaps remain errors; archive does not rewrite policy versions, compensation, payroll or payslips.
Preview proof and compensation idempotency include assignment values and resolved calculation evidence.
Reusing a template save key with a changed ESIC assignment or submitting a stale template write returns HTTP 409.

### Manual attendance query composition

Manual attendance day reads trim the optional department substring and match it case-insensitively. Department, nullable isTeaching and name/code search intersect before counting and pagination. Empty department and omitted group retain all authorized staff; false selects non-teaching staff. Operational table queries and exports reuse the same day reader.

### Attendance register query composition

The grouped register (`GET /api/hr/attendance/register/grouped`) accepts indexed `educationMediumStageIds[0]`, `educationMediumStageIds[1]` query parameters. These identify academic organization assignments, not student/class divisions. Empty selection retains the existing all-authorized behavior. Selected IDs use OR; staff ID, group, department substring, date, attendance status, payroll state, exceptions and search combine using AND. The legacy single `educationMediumStageId` remains supported and intersects a supplied list. Every requested stage is checked against the actor's current scope before reading; year-specific assignment lookup still applies. Filtering occurs before day projection, summary and pagination.

For staff summaries, pass `includeDays=false` on the grouped route or in `query.includeDays` on the filtered operational table route.
Each route preserves its employee counts, summary and ordering while returning empty `days` lists.
An employee expansion requests the grouped route with that employee's ID and the same date and domain filters.
Omitting the flag keeps detailed reads and exports compatible.
Each detail request rechecks current view permission, tenant and staff scope.

Grouped `sorting` accepts one `employeeName`, `present`, `employeeGroup` or `department` field with `asc`/`desc`. Unknown fields fall back to the existing exception-priority order. Employee ID provides stable ties. HR register Excel/PDF exports deserialize the same criteria and call the same grouped reader for every export batch; no loaded-page filter or separate unscoped query is used. This additive contract needs no schema migration.

Register calendar reads load overlapping academic years once per request and overlapping policy assignments once per academic year.
Policy and calendar lookups reuse request-local results, including missing configuration, and date-specific assignment precedence still applies.
Scoped stage labels are resolved together using the same access rules.
Global exception ordering, population totals and filtering still require reading the matching population before paging.

### Reporting table queries

`POST /api/hr/reports/runs/query` accepts `skip`, `take` and `criteria` for private generated-report history.
`POST /api/hr/reports/runs/{id}/rows/query` accepts `page`, `pageSize` and `criteria` for an immutable captured result.
Criteria contain `search`, `filters` (`column`, `type`, `value`) and `sorts` (`column`, `direction`).
Only columns from server-owned history or captured-result metadata are accepted.
Search is limited to 256 characters, criteria to 32 KB, filters to 30 and distinct sorts to 60.
Filter alternatives within one column use OR, and different columns use AND.
Numbers and money support equals, greaterThan, lessThan and inclusive between; dates support equals and inclusive after/before; booleans support equals.
Date-time comparisons use school time and minute precision, while ordering preserves full timestamp precision and stable capture-order ties.
History status filtering includes computed Expired, and access checks run before visible pagination.
Existing GET history/row reads remain available without table criteria.
Reporting table exports accept the same criteria object in their query and preserve visible ordered columns.
Filtered captured exports omit original report totals rather than attach totals from the unfiltered population.
No grants, ownership checks, tenant filters, captured data or retention rules change.

## Operational table queries

POST `/api/hr/table-query` accepts `{ table, query, criteria: { search, filters, sorts }, offset, size }`. Offset is zero-based, size is 1–500, query/criteria are bounded, and source/field/operator/type allowlists are server-owned. This read-only contract preserves each owning reader's response envelope and existing permission, tenant and staff scope. It cannot select arbitrary entities, joins, SQL expressions or hidden staff banking columns. Salary criteria are limited to the explicitly selected salary source columns. Existing authentication-only document-configuration reads retain their existing authorization; no grants are widened here.

The operational endpoint evaluates criteria across the authorized population within a transactional snapshot.
Staff onboarding can apply status filters, submitted and expiry time filters and timestamp ordering in the database.
When the database cannot reproduce the display comparison, the complete bounded capture supplies the result.
Offsets need not align to a source page.
For example, `offset=1,size=5` returns rows 1 through 5, and the response size may exceed a reader's native 100-row page.
Aligned exports without criteria retain their existing streaming path.

Operational criteria and complete table exports share `HrTableExportSources` and its projection. Filters/count/order precede response pagination. Equal-column alternatives are OR; different columns are AND. Numeric/date/clock/enum handling is typed on the server. Unbounded amounts sort above finite values and do not match finite numeric criteria. Salary displayed-page totals and full-export available-value totals use their respective matching populations. See [implementation limits](references/hr-table-exports.md#operational-query-population-capture).

The table count reflects matching rows. Other owning-reader business summary metadata retains its canonical domain scope (for example the selected payroll/calculation month); table header criteria do not recalculate payroll or statutory business totals. Salary totals explicitly labeled for displayed rows are recomputed for the displayed matching page.

## Employee work shift APIs

The `hr-shifts` operational table query and export include `isActive` as Active or Inactive alongside the shift name and times.
Status criteria apply before pagination within the current school and require HR shift View.
Lookup access alone does not grant table access.

| Method | Endpoint | Required action |
| --- | --- | --- |
| GET | /api/hr/work-shifts | HR shift View |
| GET | /api/hr/work-shifts/lookup | Employee Add/Edit or HR shift View |
| POST | /api/hr/work-shifts | HR shift Add |
| PUT | /api/hr/work-shifts/{id} | HR shift Add |
| DELETE | /api/hr/work-shifts/{id}?concurrencyStamp=... | HR shift Delete |
| GET | /api/hr/employees/{employeeId}/shift-assignments | Employee View and employee scope |
| POST | /api/hr/employees/{employeeId}/shift-assignments | Employee Edit and employee scope |
| DELETE | /api/hr/employees/{employeeId}/shift-assignments/{assignmentId}?concurrencyStamp=... | Employee Edit and employee scope |

HR shift actions retain the exact HR.AttendanceAndLeave.Setting.ShiftManagement namespace.
Employee actions retain HR.Employee.EmployeeList.
No new grants are seeded.

Catalogue writes accept shiftName, startTime, endTime and isActive; updates require the returned concurrencyStamp.
The lookup returns active options and today in the school's configured HR timezone.
Assignment POST accepts workShiftId, effectiveFrom and the employee schedule concurrencyStamp.
Schedule reads return today, concurrencyStamp, current, upcoming and history, including immutable hours and provenance.
Employee creation accepts initialWorkShiftAssignment with workShiftId and effectiveFrom; legacy shiftId input is no longer accepted as a schedule write.
Ordinary profile updates cannot change work schedules.

Protected or referenced changes return HTTP 409, invalid dates/times return HTTP 400, stale writes return HTTP 409, and foreign catalogue IDs return HTTP 404.
All operations derive tenant ownership from the server context.
## Configurable employee identity cards

Existing `/api/employees/i-card/templates` operations keep their action permissions, tenant and employee scope, school-identity selection and authorized asset loading. Schema versions 1 and 2 are supported. Version 2 accepts the `staff-professional` preset and explicit `widthMm`/`heightMm` in `layoutJson`; `width`/`height` and element coordinates remain canvas units. Physical dimensions must be 30–200 mm. Legacy layouts without physical dimensions use 85.60 × 53.98 mm, reversed for Vertical.

`front.elements` and optional `back.elements` share text, photo, logo, QR, barcode, shape and line support, with at most 100 elements per side. IDs must be unique within each side and finite element rectangles must remain inside the canvas. Existing field bindings and `fieldsJson`, QR, barcode and back-side flags still govern rendering. School text and static content do not widen employee field access. Fonts support Arial, sans-serif, Inter, Roboto, Noto Sans and Lato at 4–100 canvas units; invalid properties, colours, enums and unsupported bindings fail validation.

`printSettingsJson` uses `pageSize` (`A4` or `Card`), `units: "mm"`, `cardsPerPage` (1–10), `margin`, `gap`, `showCutMarks`, `bleedMm`, `safeInsetMm`, `duplexFlip` (`long-edge` or `short-edge`), `backRotation` (0 or 180), `backOffsetXmm`, `backOffsetYmm`, and `sideMode` (`both`, `front`, `back`). Defaults are A4, 8 cards, 10 mm margin, 3 mm gap, no cut marks/bleed, 3 mm safe inset, long-edge, no rotation/offset and both sides. Legacy schema-1 margin/gap without `units` are converted from points once on read.

A4 capacity includes margins, gaps and bleed; the renderer lowers the batch capacity without shrinking credentials and rejects sheets with no usable slot. A centred full-capacity grid retains empty slots on partial sheets. Long-edge backs reflect columns and short-edge backs reflect rows. The matching back follows each front sheet. Card output emits per-card front/back pages at trim dimensions plus twice the bleed, and omits cut marks. Back offsets require A4 and must keep artwork on the paper. Selecting back-only requires an enabled, configured back. Text wraps within its element; schema-2 overflow reports the affected element instead of truncating identity data. Barcode values must use Code39 characters.

Saving configuration and generating a PDF do not establish physical printing or distribution. This rendering change adds no migration, issuance entity, verification service or permission grants.

### Visual studio assets and personal photo edits

Schema 2 additionally supports `type: "image"` with `imageData` containing an embedded PNG/JPEG data URI. Other element types cannot contain `imageData`. Each raster must fully decode, be at most 512 KB and have dimensions at most 2048 × 2048. SVG, external URLs and malformed rasters are rejected. Layout JSON is limited to 2 MB in UTF-8. Optional element properties are `rotation` (-180 to 180), `opacity` (0 to 1) and `groupId` (at most 100 characters); numbers must be finite. Styles add `shape` (`rectangle`/`ellipse`), `fontStyle` (`normal`/`italic`) and `textDecoration` (`none`/`underline`/`line-through`). PDF rotation is around the element centre and opacity applies to the complete element. Existing geometry and defaults remain unchanged.

The exact resolved font variant used for measuring/wrapping is registered with the PDF renderer, including its actual fallback family when the requested family is unavailable. Underline and strike-through use explicit vector strokes for each wrapped line, positioned from the same font metrics and aligned to its measured advance. They inherit the element's rotation and opacity; native SVG text-decoration is omitted because the PDF importer does not reliably render it.

Line and shape elements accept optional `style.borderStyle` values `solid`, `dashed` and `dotted`. A styled line runs horizontally from `x` to `x + w` at `y + h / 2`. Its colour comes from the border, background or theme, in that order. Its stroke width comes from `borderWidth` or the element height. A line without a style uses its full-height filled rectangle. Rectangle and ellipse styles apply the pattern to the shape's border and preserve its fill and geometry. A width of zero hides the stroke.

Dashed strokes repeat four stroke widths of ink and two widths of gap with flat ends. Dotted strokes repeat a segment of 0.01 stroke widths and a two-width gap with round ends. Solid strokes use a continuous line. Saved employee and student layout JSON retain the optional style within their existing schema versions.

`GET /api/employees/i-card/templates/photos/{employeeId}` returns `{recordId,imageData,sourceHash}` for the authorized employee's full, uncropped raster photo. `sourceHash` is lowercase SHA-256 over the original blob bytes. The read requires the existing I-Card View action, current employee UserScope and tenant match before loading pixels. Missing/invalid photos return a structured configuration error. Existing PNG, JPEG, GIF and WebP originals are safely bounded to 5 MB, 8192 pixels per dimension and 32 million pixels before allocation. Rasters larger than 2048 in either dimension are proportionally resized with camera orientation preserved; GIF/WebP normalize to PNG using their first decoded frame. Returned pixels are PNG/JPEG and the hash always identifies the unchanged original blob. Photo responses disable browser/proxy caching.

The existing `POST /api/employees/i-card/templates/{id}/pdf` request accepts optional `photoEdits: [{recordId,sourceHash,imageData}]`. IDs must be distinct members of the requested, authorized employee cohort, and each hash must match that employee's current original photo. Edited rasters use the same 512 KB/2048 limits and an 8 MB decoded aggregate limit. An unknown ID, duplicate, malformed raster or stale source rejects the request before rendering. `ShikshaMitra:IdentityCard:PhotoSourceChanged` asks the caller to reload and reapply the edit. Every requested employee retains the exact I-Card View and canonical employee scope checks. These transient overrides neither update profile-photo blobs nor enter reusable template JSON. `photoEdits` and nested `imageData` are excluded from ABP audit parameters; selected record IDs and other request metadata remain auditable.

## Staff service book

The staff tenant and standard employee scope are required for every service-book read.
Reads require `HR.Employee.EmployeeList.View`; milestone writes also require `HR.Employee.EmployeeList.Edit`.
The routes below are relative to `/api/employees/{employeeId}/service-book`.

| Method and path | Response |
| --- | --- |
| `GET /?offset=0` | Up to 500 timeline entries, current operational status and date, effective last working day, and next probation decision date. |
| `POST /milestones` | A new immutable milestone or a correction referencing the latest recorded entry. |
| `GET /documents` and `GET /versions/{documentId}` | School-approved current Staff Documents and eligible known versions. |
| `GET /evidence/{versionId}` | Scope-checked bytes of a cited version. |
| `GET /clearance` | Separate Library loan scope and outstanding custody counts, plus equipment and settlement review flags. |
| `GET /inspection?offset=0` | Single-employee PDF summary and evidence index for one timeline part. |

`GET /api/hr/staff-service-book/probation?offset=0` lists 25 scoped staff with a recorded pending probation date, earliest due first.
Historical records do not start live probation, post payroll or change identity or staff status.
Staff Status records the operational exit in the same transaction as the permanent status change.
Only a correction with the same last working day can amend that live entry directly.
An approved [exit correction](#exit-corrections) adds a linked entry for a new date, or an `ExitReversed` entry (type 13), and keeps the original.
Type 13 cannot be recorded by hand.
Use milestone type 11 for equipment review or 12 for settlement review, with a paper reference or approved document evidence.
Each review requires a permanent exit and a date between the last working day and today's school date inclusive.
Repeat an identical request ID and payload to recover a receipt, or correct the latest entry with a new request ID and reason.
Only a genuinely cited version can be downloaded through the Service Book.
Replacing an approved file publishes a new Staff Documents version; ordinarily removing a versioned logical document leaves its historical versions retained.

For pilot configuration, set `StaffServiceBook:Schools:{tenantId}:EvidenceDocumentSettings:0` and further numbered items to approved normal Staff Documents setting IDs.
An empty list permits paper references and denies linking or retrieving digital evidence through the book.
School leadership should keep separately restricted material out of Staff Documents evidence types and use neutral paper references.
Setting `StaffServiceBook:Schools:{tenantId}:WritesEnabled` to `false` pauses milestone writes and preserves scoped reads.
Account cut-off, retention, and exceptional disposal remain school-owned policies.

## Public application uploads

The submit route checks invitation eligibility before multipart model binding and again when writing the submission.
Hosts sharing the same database share a limit of 30 submissions per address per 60-second window and a separate budget of 30 invitation reads.
The request's remote address is normalized and hashed with the operation before storage.
No invitation token or tenant header selects the quota.
Invalid requests consume an attempt even if validation later fails.
HTTP 429 includes `Retry-After: 60`.
Expired counters are reclaimed in small batches as traffic arrives.

## Attendance integrations and delivery history

### Individual device punches

Use `POST /api/hr/attendance/device-events` for individual arrivals and departures.
The clock or its connector verifies the person and maps the vendor's staff identifier to a school employee UUID before submission.
Keep fingerprint or face templates out of attendance payloads.
Send an `integrationProvider` of 1 to 100 characters and an `events` array with 1 to 100 items within 128 KiB.
Each event needs a stable `externalEventId` of 1 to 100 characters, an `employeeId` UUID, a `direction` of `in` or `out` and an ISO 8601 `occurredAt` with Z or an explicit offset and at most microsecond precision.
One reader can send one event immediately without waiting to fill a batch.
When several readers share an integration provider, keep event IDs unique across those readers within the school.
For example, if each reader numbers scans independently, prefix its stable scan number with its permanent reader ID and keep that combined ID on every retry.
Use the same provider for readers that share a pairing workflow.
Events from different providers remain separate and cannot form an automatic pair.
Keep the same school, operator, provider, event IDs and payload when retrying an interrupted submission.
Check each result in input order.
Malformed rows, unknown staff, self-actions and conflicting references are rejected without creating a new event.

Arrival and departure events are saved before pairing.
A successful response reports the result for each event after attempted posting.
Only `applied` confirms a posted mark.
The host can reject a busy device submission or retry before processing with HTTP 429.
Database connection exhaustion can return HTTP 503 after some events have already been recorded.
For either status respect `Retry-After`, then retry with increasing delays and jitter and the original IDs.
Use the same idempotent retry after a timeout or lost response.
Do not assign a fresh reference to clear an uncertain result.

For a vendor that provides a daily spreadsheet, map the columns to the school attendance template, then preview and confirm the Excel or CSV file.
Each row represents one employee and attendance date.
Review replacement rows before confirmation.
An unpaired list of raw scans needs explicit pairing and exception review before it can serve as a daily attendance file.

The school date determines the pairing day.
Within a submission, ready pairs are evaluated in school date order so later dates see earlier punches.
When academic years overlap, date-based HR policy selection follows the register and chooses the latest start date, then the lowest year ID.
Same-day pairs can share one integration batch ID.
Match receipts by event ID and keep input order when reporting results.
One arrival and one later departure from the same provider can create a mark only on an unmarked working day under an integrated attendance policy.
Three or more punches for one employee and day require review.
An extra punch after posting leaves the applied pair and mark intact, even when other staff in the submission have clear pairs.
The normal attendance workflow enforces school availability, shift and payroll restrictions.
HR can inspect exceptions with `GET /api/hr/attendance/device-events` using `skipCount`, `maxResultCount` up to 100 and optional `status` of `pending`, `failed` or `applied`.
Use `POST /api/hr/attendance/device-events/{id}/retry` only when `canRetry` is true and the underlying issue is resolved.
This also lets an operator recheck a pending day with multiple events after an interrupted submission.
Review ambiguous events and existing marks in the attendance register.

### Whole-day attendance

Send a stable, nonblank `externalCorrelationId` of up to 100 characters for each device or internal submission to `POST /api/hr/attendance/integration-runs`.
Keep the school, provider, operator, file name, source and data unchanged for retries.
An exact retry returns the original batch and counts after access and lock checks.
Reusing the same reference with different input returns a conflict.
Use a new reference only for a deliberate full-day replacement.
These requests synchronize attendance-owned timetable availability.
Omitting the stage preserves the recorded stage on replacement.
An explicit stage must be assigned to the employee, match any recorded stage and cover the attendance date in the school's academic year.

### Staff attendance email

At `/api/attendance/automated-notifications`, enable one rule per attendance status with `notificationMethods: [0]` for email.
Use `employeeAttendanceStatusType` 0 for present, 1 for half day or 2 for absent.
PUT cannot change the chosen status.
Disable a rule by deleting it.
Saving a rule does not send historical notifications.
A new or changed attendance mark can queue one message per school, employee, attendance date and status in the same transaction.
The worker rechecks the rule, current mark, school, employee and confirmed active school login before sending.
It never uses a directory fallback address.
Each worker rotates through schools with due messages and [schedules up to 100 attempts per pass](architecture.md#staff-attendance-email-queue) by default.
The worker checks eligibility for a small group of messages together and claims at most one live email per transaction.
The next claim checks the current login again.
PostgreSQL workers skip locked rows and commit each live claim before handing it to the email provider.

`GET /api/attendance/notifications` defaults to descending notification time and ID.
Use the optional `deliveryStatus` query parameter to select one of the six uppercase outcomes below.
Filtering happens within the authorized school before counting and paging.
For the oldest waiting items request `?deliveryStatus=PENDING&sorting=NotificationTime%20asc`.
The notification time is the original queue time, including any wait for a scheduled retry.
Sort on NotificationTime, AttendanceDate, DeliveryStatus, NotificationType, ReceiverName, ReceiverRole, IsDelivered or Id with an optional direction.
Unknown statuses and sorts return HTTP 400.
The history endpoint does not schedule new messages.
Read `deliveryStatus` for the outcome.
`PENDING` includes scheduled retries and `PROCESSING` identifies a claimed attempt.
`ACCEPTED` confirms provider acceptance only.
`CANCELLED` means the rule, mark or recipient no longer qualified.
Only explicit transient rejection can retry automatically, after one and then five minutes.
`FAILED` is a terminal rejection.
An unknown provider response or a claim outstanding for 15 minutes becomes `UNCERTAIN`.
Check provider records before considering any separate contact.

### HR delivery history and test email

Request `GET /api/hr/notifications/deliveries` with `skipCount` and `maxResultCount` (1 to 100).
Filters default to `all`.
Use `source=events|attendance`, `channel=inApp|email` and a lowercase `status` from the [delivery contract](../../../src/ShikshaMitra.Application/HR/Notifications/HrDeliveryAppService.cs).
The `attention` filter selects failed and uncertain rows.
Pending sorts oldest first and all other views sort newest first.
The filtered count and page cover HR event deliveries and attendance mail only.
An event without deliveries appears once, with no channel, until dispatch rows replace it.
School totals cover retained history across all filters.
Worker indicators describe configuration, without promising a running process.
HR event rows exclude recipient identities, message contents and source records.
Official payslip documents and invitation links retain their own workflows.

Send the displayed `source` and `retryToken` to `POST /api/hr/notifications/deliveries/{id}/retry`.
HTTP 204 confirms requeue only.
Refresh on any conflict or uncertain response.
Attendance allows up to four total attempts, including automatic retries.
The shared event queue permits a final retry only for a matching temporary provider rejection after checking the operation, attempt, recipient and current policy.
Never retry uncertain handoffs.

Send a fresh UUID as `requestId` to `POST /api/hr/notifications/test-email` and reuse it if the response is lost.
This synchronous diagnostic only sends fixed content to the signed-in operator's verified school account.
The endpoint reserves a receipt before sending and limits attempts to one per operator per minute and five per school in 15 minutes.
Provider acceptance does not prove mailbox receipt.

### HR event notifications

`GET /api/hr/notifications/events` returns the [HR events](workflows.md#hr-notifications) with their category, in-app state, email state and `concurrencyStamp`.
The built-in `sampleSubject` and `sampleMessage` use fictional values and do not read custom templates or staff records.
A null version with `isRemoved: false` means the default is pending setup.
A removed rule has `isRemoved: true`, stays off and rejects updates.
`isDeliveryAvailable` is false while the notification worker is disabled or paused for the school.
`isEmailConfigured` is false until the school has an enabled email provider.
Send changed rules together to `PUT /api/hr/notifications/events`.

```json
{
  "changes": [
    { "eventKey": "HR.Leave.Approved", "enabled": true, "emailEnabled": true, "concurrencyStamp": null }
  ]
}
```

Send each event key at most once and include at least one change, up to the catalogue size.
Use the version from the last read for each rule.
The first successful write may create missing defaults.
The batch returns the entire updated catalogue with fresh versions.
An invalid or stale change rolls back the whole transaction, including any defaults.
The single-event `PUT /api/hr/notifications/events/{eventKey}` accepts the same fields except `eventKey` and returns that rule.
Email requires in-app delivery and a configured email route for new opt-ins.
A missing provider does not prevent switching email off.
See [delivery channel setup](references/notification-channels.md) for the provider checklist.
Both choices are required, so leaving one out returns HTTP 400.
A stale stamp returns HTTP 409.
Turning on email for an issued or corrected payslip returns HTTP 400 because payslip delivery sends that email.
A change applies to new events only.
Recipients read the notices through the shared personal inbox API.

## Salary payment paging and selection

The list accepts `status` (all, unpaid, paid or review), `skipCount` (default 0), `maxResultCount` (default 25, range 1 to 100), `sorting`, `search` and up to 40 indexed column filters.
For example, send `filters[0].column=netPay&filters[0].type=between&filters[0].value=100&filters[0].maximum=200`.
Match any filter within a column and require every filtered column to match.
The summary is for the whole authorized month, regardless of status, page or search.

Post the same month and optional search and filters to select all matching unpaid rows.
For a specific set, supply 1 to 1,000 distinct document IDs.
An oversized match returns the count with no items, so narrow the selection before continuing.
Compare every reviewed document ID and revision before preparing the bank sheet.
Neither endpoint marks any salary as paid.
See the [versioned JSON example](../../../test/ShikshaMitra.HttpApi.Tests/HR/Payroll/salary-payments.v1.json) for exact field names and nullable values.

## Reviewed payroll adjustments and statutory checks

`GET /api/payroll/run/tds-availability?month=yyyy-MM` checks whether the month has a usable rule.
`POST /api/payroll/run/tds-preview` accepts `month`, `annualSalary` and `priorWithholding` without employee details.
Both endpoints require a school and Run Payroll Adjustments permission.
`CALCULATED` returns `ruleId`, `annualTax`, `remainingMonths` and `monthlyTax`.
`RULES_UNAVAILABLE`, `MANUAL_REVIEW` and `EXCESS_WITHHELD` require manual review.
For calculated salary tax, submit a deduction named `TDS` through the reviewed-row adjustment API.
Supply the preview’s `salaryTds.ruleId`, `salaryTds.annualSalary`, `salaryTds.priorWithholding` and `salaryTds.confirmedResidentSalaryOnly` with the amount shown in the preview.
The server recomputes the installment under the month lock and rejects stale rule IDs, mismatches or duplicate tax lines with `HR:Payroll:030050`.
A verified manual withholding uses `isManualSalaryTds: true` and omits `salaryTds` in both adjustments and corrections.
The two classifications are mutually exclusive and both require a deduction.
The source types are `MANUAL_SALARY_TDS` and `SALARY_TDS` with the same `SalaryTds` semantics.
Naming an ordinary deduction TDS does not classify it.
New component and payslip lines can include `classificationVersion` and `wageTreatment`.
Unversioned lines represent historical evidence.
A calculated posting keeps its calculation evidence on the adjustment and requires fresh inputs when edited.
The audit contributor removes serialized adjustment parameters while retaining the action metadata.
The payslip and registers show the deduction without the annual projection.

For PF the API evaluates uncapped wages before capping employee and employer contributions.
Mandatory internal membership with PF disabled prevents locking even when HR has recorded a reason for disabling PF.
Externally managed PF continues to use the school's external configuration.

Year-end settlement reads include `awaitingYearEnd` and `includesOwnPayout`.
An early finalization returns `HR:Leave:020048`.
The operator cannot finalize an encashment that benefits them.
