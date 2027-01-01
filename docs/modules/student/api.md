---
module: student
domain: api
content_type: Reference
status: canonical
updated_on: 2026-11-24
owner: backend-team
audience: humans-and-agents
---

# Find Student Enrollment Admissions APIs

TL;DR: Admission Offering APIs use `api/student/enrollment/admissions/offerings` and separate read, validation, state, clone, delete, and bulk commands.

Offering detail includes `inquiryCount`, `hasConfigurationUsage` and server-derived `canEditConfiguration`. Setup is editable only for an inactive, never-used Offering. Update and preview validation reject workflow/Inquiry form replacement, removal, or an explicit different Registration reference on a locked Offering with `Admissions.Offering.ConfigurationLocked`. A missing derived Registration reference retains the saved value for an otherwise unchanged locked setup. Historical routing normalization remains compatible, while effective workflow/form references stay fixed. Operational fields, action permissions, activation/deactivation commands and application snapshots retain their existing contracts.

Finalization may report `Students:Family:MainContactInvalid` when the selected main school contact has no saved profile. For unambiguous new legacy identities, finalization preview exposes this as a failed `family_contact` readiness item; `Students.Onboarding.FinalizationNotReady` includes the failed check labels in `Blockers`. Existing structured error codes are preserved with localized English/Hindi recovery text. Preview does not modify the applicant or concurrency stamp.

## Review and apply an Admission version

Both `forms/{id}` and `workflows/{id}` under `api/student/enrollment/admissions` support these commands for a saved successor draft.

| Method and suffix | Response or request |
|---|---|
| GET `publication-impact` | Returns the previous definition ID, field or stage changes with before/after values, linked offerings with saved inquiry, in-progress and finalized application counts, a per-offering `versionCounts` breakdown using actual saved version IDs (null denotes an unverified or unrelated version), blocking reasons, the concurrency stamp and a review token. |
| POST `apply-version` | Accepts `{ concurrencyStamp, reviewToken }` and the optional Registration-only boolean `updateAdmittedStudentDetails`. Rechecks permissions, draft content, offering setup and compatibility, then publishes and updates every eligible linked offering within the same transaction. Returns the published definition. |

Use the owning Forms or Workflows publication grant. A rollout with linked offerings also requires Offerings View/Add, Applications View, Inquiries View and access to all affected records. A restricted impact returns a blocking reason without names or counts. An outdated impact requires a fresh review. A successful request can be retried with its original token. Initial publication continues to use `publish`.

For Registration, `false` updates future intake and retains the previous Details layout for existing students. `true` updates intake and the Details layout together. Omitting the value preserves the original behavior of updating both. The same review covers either selection. A retry must preserve the effective selection. Existing inquiries and applications retain their assigned forms. Students whose submitted version is newer than the retained Details layout keep their submitted layout.

## Saved Registration composition preview

`GET /api/student/enrollment/admissions/forms/{id}/inheritance-preview?inquiryFormDefinitionId={sourceId}` requires Admission Forms View at both HTTP and application boundaries. It composes the saved Registration definition with a previously approved Inquiry source or its reviewed successor. Successor preview requires access to an offering linked to the selected source. The server verifies saved approval before composing the form. `AdmissionFormInheritancePreviewDto` returns the effective definition and separate read-only Inquiry context. Draft `POST /forms/inheritance/preview` requires Manage permission.

## Workflow archive refusals

Workflow `POST /api/student/enrollment/admissions/workflows/{id}/archive` retains its current concurrency and active-Offering guard. A blocked archive returns `Admissions.WorkflowInUse` with `data.ActiveOfferingCount` and `data.Reason`, explaining how many active offerings must be deactivated or moved to another workflow. Inactive offerings do not block archiving. Refusal leaves workflow status, concurrency stamp and governance history unchanged; the same error code on Delete retains its existing semantics.

## Admission form audit

`GET /api/student/enrollment/admissions/forms/{id}/audit` returns the exact form version's activity newest first. Admission Forms View and tenant scope govern the read. Each entry includes the action, occurrence timestamp, version, recorded actor ID and optional comment. The additive `actorName` field resolves recorded identities within the current tenant when available.

## Admission form archive and restore

| Endpoint | Existing permission | Contract |
|---|---|---|
| `GET /api/student/enrollment/admissions/forms/{id}/archive-impact` | Admission Forms Add/Update (`AdmissionForms.Archive`) | Current form identity/status/stamp, scoped retained Inquiry/Application counts, visible offering count, workflow/public-link counts and dependency IDs/names/stage context; `hasRestrictedOfferings` marks hidden offering links, `hasRestrictedDependencies` marks incomplete feature visibility; no answers or link tokens |
| `POST /api/student/enrollment/admissions/forms/{id}/restore?concurrencyStamp=...` | Admission Forms Add/Update (`AdmissionForms.Archive`) | Validates the exact archived version, returns Published `AdmissionFormDto` with unchanged ID/version/schema/publication metadata and adds a Restored audit entry |

Offering validation errors retain `code`/`message` and optionally include `formDefinitionId`, `formName`, `formPurpose`, `workflowDefinitionId`, `workflowStageId`, and `workflowStageName` for actionable recovery. Failed activation writes include `ConfigurationErrors`, `ValidationErrors` and `ValidationMessages` in business-error data. Archived form errors identify restore/replacement actions; inherited Inquiry approval remains required in the Registration form. Restore rejects non-archived states, invalid immutable definitions, stale stamps, unauthorized access and other-tenant IDs.

`Admissions.FormRestoreInvalidDefinition` returns a localized recovery message that directs staff to Clone as Draft and publish a corrected replacement. Diagnostic validation entries remain in `data.Errors` for clients to interpret.

Form version writes retain Forms Add/Update access. `Admissions.FormVersionSourceRequired` identifies a Draft source; `Admissions.FormDraftAlreadyExists` includes `DraftId` for the existing same-family draft; `Admissions.FormVersionCodeImmutable` rejects changing a version's family code. These are HTTP 400 business validations with corrective messages. Version comparison reads from the first form ID to the second and returns an empty `changes` list when the definitions are equivalent. It never rewrites either definition or captured answers. Change messages use configured field labels and section names, include both names for a rename, and use `Unnamed field` / `Unnamed section` for legacy missing names. The response also includes `fieldChanges` with a zero-based `changeIndex` into `changes`, a section code for grouping, and the display names and kind for each field change. Internal codes continue to match definitions but are not displayed as change descriptions.

Publication readiness reports `Admissions.FormVersionUnchanged:<version>` when a valid Inquiry or Registration draft matches its latest Published version. The publish endpoint independently rejects the same condition with HTTP 400, code `Admissions.FormVersionUnchanged` and business data containing `Version` and `Reason`. Draft saves and in-place restore retain their existing contracts.

For Inquiry and Registration drafts, form validation and Publish require each configured State selector to reference a Country and each City selector to reference a Country and a State linked to that same Country.
Current and permanent Student address selectors require parents from their own address.
The order is Country, State, then City across fields, sections, and steps.
Validation and Publish use the existing errors collection with `Admissions.FormAddressMissingCountry:<fieldCode>`, `Admissions.FormAddressMissingCityDependencies:<fieldCode>`, or `Admissions.FormAddressOrder:<fieldCode>`.
Draft inheritance previews report missing parents in source definitions and order issues on composed fields using the same codes and display-ready messages.

## Correct an application before finalization

`GET /api/student/enrollment/admissions/applications/{id}/form` adds `canCorrectForm` and nullable `correctionBlockedReason`. The capability uses the caller's actual existing `AdmissionApplications.Edit` permission, scoped application access and current lifecycle/workflow state. Legacy approved applications may retain a Draft or Reopened form instance; the correction does not require changing that instance's status.

`POST /api/student/enrollment/admissions/applications/{id}/form/corrections` requires the same existing Edit permission at both controller and application boundaries. It accepts `{concurrencyStamp, reason, idempotencyKey, values:[{fieldCode,valueJson}]}` and returns the existing form DTO in the normal Result envelope. Reason is required and at most 512 characters; the retry key is required and at most 80. Values must contain distinct known field codes and at least one answer.

New writes allow Submitted, InReview, Waitlisted, Approved, Offered and OfferAccepted applications with an Active or Completed workflow. Draft uses the existing draft save. Withdrawn, Rejected, OfferDeclined, Enrolled and AdmissionFinalized are blocked. Any saved Student, Onboarding or enrollment finalization link, or finalization timestamp, blocks a new correction even if the application status is inconsistent. Missing, cancelled, failed or unstarted workflows and unavailable current stages are blocked.

The command validates the merged full pinned form and master data before mapping current answers. Unchanged or normalized-equivalent requests return `.Invalid` without advancing the application stamp or appending correction history. Inherited/read-only and hidden answers cannot be changed, and the existing Finance joining-date lock and linked-adult mapping protections remain authoritative. Approval actor/time/reason, application number, workflow/stage evidence, form version/status/submission attempts and submitted snapshots remain intact. Finance accounts, prepared dues, payments and receipts are retained. The caller must request fresh finalization readiness after a successful save.

An exact authorized key/payload replay is safe after the first save changes the stamp, including after later finalization; it returns the current form without another correction event. Reusing a key for a different payload, stale revisions and database concurrency conflicts return HTTP 409 with `Students.Admissions.FormCorrection.Conflict`. New-write state blockers use `.Blocked`; correction input/form failures use `.Invalid` (HTTP 400). Business errors carry `data.Reason`, and validation failures carry `data.FieldErrors` keyed by field code or input property. Framework DTO validation retains the existing validation error envelope. Permission and tenant/scope errors retain their existing 401/403/404 behavior.

`FormCorrected` history and `ApplicationFormCorrected` activity append the actor, reason, changed field codes/labels and a fixed-size request fingerprint. They omit answer values and photo payloads. Deterministic history identity and a serializable transaction protect one event per retry key. No schema migration or new permission grant is needed.

## Mobile student profile

`GET /api/mobile/v1/students/{studentId}/profile?academicYearId={academicYearId}` is an authenticated, read-only portal API.
It requires an active self-student or guardian association in the current tenant; Student Records staff grants do not replace portal ownership.
An explicit academic year must belong to the student's available enrollments; omission uses the student's current year.
The response uses the normal `Result<MobileStudentProfileDto>` envelope with `studentId`, `academicYear`, `summary`, and `formSources`.
Each form source contains the retained definition/version, current values, masked field codes, and selected option labels, including repeated field paths.
The retained profile definition survives promotion, matching the web Details tab rather than filtering forms to the selected enrollment year.
Original submissions, change evidence, edit permissions, file bytes and field defaults are excluded.
Configured school masks and protected identity rules are applied before serialization; masked answers are null and identified by `formMaskedFieldCodes`.
Sibling option labels are limited to the caller's linked students; unavailable saved choices are represented without exposing unrelated identities.
No retained form returns an empty `formSources` array, not a fixed substitute schema.
The endpoint is implemented by `Application/Students/Portal/MobileStudentProfileAppService.cs` with shared Records reading/projection helpers; the existing staff endpoint and its permissions are unchanged.

## Application numbering settings

The same numbering endpoint supports Inquiry and Registration independently. `kind=0` selects Inquiry and `kind=1` selects Registration (the legacy default). `scope=0` is School-wide and `scope=1` is Board-wise. GET accepts optional `kind`, `scope`, `boardType` and `academicYearId`, returns the selected format, active scope, available boards for the year and the latest version for that number type. PUT and preview accept the same scope context. Board-wise configuration requires a valid board in the selected academic year and a prefix beginning with its board code (for example `CBSE-REG` or `GSEB-INQ`). An unconfigured board in Board-wise mode uses its own board-prefixed calendar-year default. Switching scope preserves previously saved configurations and counters. History accepts `kind` and identifies each revision's scope and board.

Board counters use the stable board type, so Continuous Numbering survives academic-year board record recreation. Academic-year and calendar-year reset policies still restart in their respective periods. Numbers remain unique within the tenant and record kind, including soft-deleted records. School-wide rules remain the default, and existing Registration rules and counter keys remain valid. Inquiry defaults continue to use `INQ-YYYY-000001`; Registration defaults use `APP-YYYY-000001`. Staff and public inquiry submissions share the Inquiry allocator, and inquiry-to-application and Special Registration share the Registration allocator. An already-issued number is never rewritten by a scope, format or offering change.

Apply `20261230054004_AddAdmissionBoardWiseNumbering` before running the updated backend. It classifies all existing rule rows as Registration, adds board scope columns/indexes, and widens counter keys. It leaves existing issued numbers and counter values intact. The migration guards against downgrading after new scoped settings have been used.

| Endpoint | Permission | Contract |
|---|---|---|
| `GET /api/student/enrollment/admissions/application-numbering` | `Students.Admissions.View` | Selected kind and scope rule, `expectedVersion`, `isConfigured`, `sequenceLocked`, `activeScope` and available boards; omitted kind defaults to Registration. |
| `GET /api/student/enrollment/admissions/application-numbering/history` | `Students.Admissions.View` | Immutable school-specific revisions, newest first, with creation time, staff display name and numbering fields; earlier implicit legacy defaults have no saved revision. |
| `PUT /api/student/enrollment/admissions/application-numbering` | `Students.Admissions.Add` | `expectedVersion`, `kind`, `scope`, `boardType`, `academicYearId`, `prefix`, `separator`, `suffix`, `yearFormat`, `resetPolicy`, `digits`, `startingNumber`; returns the saved immutable revision. |
| `POST /api/student/enrollment/admissions/application-numbering/preview` | `Students.Admissions.View` | Same draft fields plus optional `academicYearId` (required for academic-year format/reset). Returns `nextNumber` and `nextSequence` from the allocation calculation without saving a rule, reserving a number or creating a counter. Stale `expectedVersion` returns `.Changed`. |

Year format: 0 none, 1 UTC calendar year, 2 offering-period academic year (`YYYY-YY`). Reset policy: 0 continuous, 1 calendar year, 2 academic year. Yearly resets require the matching year token. Prefix is optional, with up to 20 ASCII letters/digits/hyphens; suffix accepts 0–20; separators are `/`, `-`, or empty; digits 1–12; starting number 1–999999999. Legacy saves without an explicit new series retain the starting-number and reset-policy lock after first custom issuance. Stale saves return `Students.Admissions.Numbering.Changed`; invalid combinations use `.Invalid`; locked legacy sequence changes use `.SequenceLocked`. Existing action permissions and registration permissions are unchanged.

The optional `beginNewSeries` flag on save and preview starts an explicitly selected numbering series at the requested starting number, with independently scoped counters and the first unused exact formatted number. School-wide prefixes may be empty. Preview returns `startingNumberUnavailable` when the formatted starting number already exists. Collision checks include soft-deleted records and run under a tenant and record-kind transaction lock; the existing unique indexes remain the final guard. Existing rules and clients omitting the flag retain the legacy counter, carry-forward and locking behavior. Rule revisions store their series marker in existing extensible metadata.

Apply `AddAdmissionApplicationNumbering` before starting the updated API. The migration adds rule/counter tables only and does not rewrite applications or seed school settings.

Changing from the default format to a school prefix carries the existing sequence: `APP-2026-000050` → `DDVS-2026-0051` with four digits. Starting number is a minimum. Calendar reset adopts the matching legacy calendar counter; continuous adopts the highest legacy counter; academic reset adopts issued default APP numbers in that academic year, including soft-deleted applications. Existing custom scope counters and matching historic numbers also set a floor. Preview and issuance share this logic under the same tenant transaction lock; previews are current observations, not reservations. This continuation/preview change adds no schema migration.

## House Management

For `GET students`, `filter` matches the visible student name or GR number using a trimmed, case-insensitive substring. Search runs on the same tenant-, enrollment-, academic- and user-scoped projection as the returned rows; masked GR numbers cannot match hidden identities.

Apply `20261119190000_RestoreHouseScopedLeadership` before starting this API version. Databases that still store appointments on houses keep their existing House and Division leaders. Databases that already applied the division-based migration transfer each eligible House leader back to their house. The migration stops if an appointment has no eligible house or multiple appointments map to one house. Authorized staff must review those appointments before retrying. A downgrade requires a reviewed database restore.

All endpoints below use the authenticated `/api/students/records/house-management` root and existing Result envelope. Controller and application boundaries use exact `Students.Records.HouseManagement.View`, `.Add` and `.Delete` permissions. Positive permission assignments require the existing Student and Student Records visibility flags; adding the feature does not grant roles/users access. This is the only supported house catalogue API; legacy House Settings routes are retired.

| Method and suffix | Authority | Contract |
| --- | --- | --- |
| GET `houses`, `students`, `divisions` | View | Require `academicMediumId`. Paging uses `skipCount` and `maxResultCount` (1–100), with optional `filter` and supported `sorting`. Student reads accept `standardId`, `divisionId`, `houseId`, and one of `unassignedOnly` or `assignedOnly`. House reads accept an exact `houseId` and return the visible House `leader` and `houseLeaderCount` (0 or 1). Division reads accept `standardId`, `divisionId` and `houseId`. A house filter selects divisions with visible members of that house. Each division returns its visible Division `leader`. |
| POST `houses`; PUT `houses/{id}` | Add | Medium, required name/color and optional description/logo URL. Update requires current `concurrencyStamp`. Shared configuration requires medium-wide or broader scope. |
| DELETE `houses/{id}` | Delete | Query contains medium and current stamp; populated houses are rejected. |
| POST `assignments/preview`; POST `assignments/commit` | Add | Require `academicMediumId` and one `divisionId`. Selected assignment uses 1–500 distinct `enrollmentIds` and a null `houseId` removes membership. Entire-division assignment sends `targetScope: "division"` and `houseId`, and omits `enrollmentIds`. `includeAssigned` defaults to `false`. `true` includes students assigned to other houses. Preview returns affected students, departing House Leaders and a `previewToken`. Commit supplies the same mode, scope, destination and token and revalidates the atomic batch. |
| PUT `houses/{id}/leader` and `divisions/{id}/leader` | Add | Require the medium, nullable `enrollmentId` (null clears the role) and the current `concurrencyStamp` of the house or division. Candidates must be active enrolled members of the selected house or division, respectively. |

The server enforces active actor, tenant, medium/year, operational enrollment and affected-record scope independently of action permission. Entire-division assignment requires full scope on the selected division. It resolves active enrolled students from server data and skips students already in the destination. Preview rejects an empty target set with `NoEligibleStudents` and more than 500 targets with `AssignmentLimitExceeded`. Commit resolves targets again and rejects a changed preview with `StalePreview`. Leaving a house clears its House Leader role while preserving Division leadership. Other `Students:HouseManagement:` codes include `InvalidInput`, `AssignmentDivisionMismatch`, `HousePopulated` and `IneligibleLeader`. See [product rules](./product.md#house-management) and [frontend integration](../../../../Shikshamitra-FE/docs/student/clients.md#house-management-client).

## Birthday roster

| Endpoint | Permission | Response |
|---|---|---|
| GET `/api/students/records/birthdays` | `Students.Records.Birthdays.View` | Effective school date and inclusive range, total occurrence count and a page of student names, placement labels, occurrence dates and profile-link eligibility |
| GET `/api/students/records/birthdays/options` | `Students.Records.Birthdays.View` | The existing academic options shape restricted to the selected year and the caller's Birthday scope |

Both Birthday reads accept `assignedOnly=true`. The Class Teacher dashboard and its Birthday drilldown use this parameter to restrict results and filter options to the caller's exact active class assignments, including for users who have Birthday Office Scope.

Both endpoints require `academicYearId`. The roster accepts `boardId`, `mediumId`, `standardId`, `divisionId`, `search`, `skipCount` and `maxResultCount` (up to 100), plus `period` (`today`, `next7Days`, `thisMonth` or `custom`). Custom dates use `startDate` and `endDate` in `YYYY-MM-DD` format, with a maximum of 366 inclusive days.

The additional `Students.Records.Birthdays.OfficeScope.View` grant lets a caller with Birthday View use their existing wider academic scope. Other callers are also restricted to currently assigned class divisions. Dates of birth excluded by the Records Identity policy supply no roster matches or counts. Profile links require Student List View and existing profile eligibility.

## Student action permissions

The Student registry exposes 35 feature groups with 116 distinct `View`, `Add` and supported `Delete` action leaves, including the two Birthday read grants and the two Certificate Templates grants.
Student List groups the Changes, Transitions, Overrides, Guardian Access, App Access and Identity Compliance permission identifiers in one feature bundle. Endpoints enforce their exact permissions and record scope. Explicit edits to a Student List action manage the matching workflow actions together.
The permission editor labels `Add` as **Add/Update**.
Approve, reject, publish, rollback, waive, finalize, activate, identifier unlock and attendance lock/unlock use the owning feature's `Add` permission.
Lifecycle commands including close, archive, deactivate, cancellation, withdrawal, seat release, payment reversal and document void use the owning feature's `Add` permission. Actual record removal retains `Delete`.
Overrides, Guardian Access and App Access expose View and Add.
Permissions come from effective role/user grants; teacher assignments restrict student/class scope and never supply a Student action grant.
Tenant isolation, active identity, configured approval stages, separate approvers, reasons, concurrency and owning Finance/Identity permissions still apply.
Attendance lock/unlock requires MarkAttendance.Add and the same assigned-class scope as marking, with the existing database-administrator scope exception.
Onboarding settings, policy, identifier-series, offering and historical-preview reads use View.

On the onboarding list, `pendingTask=gr-number` (or `gr`) counts missing GR numbers only for cases without completed onboarding or a linked enrollment. The unfiltered worklist can still show those historical or enrolled cases.

`GET /api/student/onboarding/{id}/identifier-series` accepts an optional `divisionId` for previewing the GR series before saving a division. The proposed division must belong to the student's intended class and be within the staff member's academic scope. The request resolves the published rule for that division and returns the next available preview without reserving a number or changing placement.

`GET /api/student/onboarding/settings/gr-number-previews?academicYearId={id}` uses Onboarding View and the same academic-year scope check as configuration reads. It returns published-rule `ruleId`, `nextSequence`, nullable `maximumNumber`, `limitReached`, `isEffective` and nullable `nextPreview`. Previews share the allocation rule identity, version lineage, format and year/school counter scope. Continuous counters are read even when created in an earlier year. Explicitly scoped rules skip numbers already assigned or reserved in that scope. This read neither creates a series nor reserves a number. Exhausted or future-effective rules have no available preview. Allocation remains authoritative at save time. Exhaustion keeps `Students.Onboarding.IdentifierSeriesUnavailable` and adds `data.ReasonCode=SeriesLimitReached`, `MaximumNumber` and `NextSequence`.

GR configurations accept optional `grUniquenessScope` values `section` and `board`. Both require one board. Section coverage accepts matching school-level IDs across mediums. Board coverage includes every section. Publishing establishes the board's duplicate policy across academic years. Publication checks assigned and reserved GR numbers, including historical and equivalent legacy numeric values. A conflict returns `Students.Onboarding.GrScopeConflict` with `data.Reason`. Boards without an explicit policy use the existing school-wide checks. No GR numbers are rewritten. Run `AddStudentGrUniquenessScopes` before using scoped numbering on PostgreSQL. Its down migration restores the school-wide unique indexes and will fail if legitimate scoped duplicates already exist.
Selected-year reads require academic scope; class-specific configuration is limited to readable classes, while inherited school/year defaults remain visible.
Configuration writes require the whole affected year or class; division-only scope cannot change shared class settings. School-default writes require tenant-wide scope.
Historical reconciliation and placement options use scoped application/division queries; applying a backfill still requires Add.

Existing canonical grants retain their identifiers. Records Policy settings View/Add/Delete and the retired Publish alias are no longer catalogue actions; those saved grants and denials do not transfer to other features.
Retired specialized positive grants do not automatically grant broader Add/Update access; administrators must review and explicitly assign canonical actions.
Retired explicit user denials conservatively deny their canonical replacement, including both Add and Delete for the old Transitions.Create denial.
Changing an override replaces that legacy denial while retaining any other affected canonical denial.
Deploy the matching frontend and backend together, review roles/users holding retired grants, and verify effective access before use.
No schema migration or grant reseed is required for this permission change.

## Parent-default contact and recipient contracts

| Contract | Behaviour |
| --- | --- |
| Inquiry / Direct Registration `familyContacts` | Optional `{otherParent?,otherGuardian?,mainContactRelationship}`. Each added person has `fullName`, `relationship`, optional `mobile` and `email`; the selected other guardian needs its own mobile or email. The other-parent relationship must differ from the captured parent. `parentRelationship` and confirmed sibling source IDs remain Father/Mother proof and are never replaced by the main-contact choice. |
| Records `family` snapshot/read/write | Adds `mainContactRelationship` (`father`, `mother`, `guardian`) and `guardianRelationship`. The existing Changes grants, school policy, reason and expected snapshot apply. Omitted sibling IDs preserve existing links. A contact preference is not portal authority. |
| Inquiry `mainSchoolContact` | Additive captured recipient display: `fullName`, `relationship`, `relationshipLabel`, `mobile`, `email`. Messaging uses this contact without a different-person fallback; original inquiry identity fields remain unchanged. |
| Credentials recipients | Adds `isMainContact`, optional `relationshipLabel`; `hasLinkedAccount` identifies the exact relationship and saved mailbox. An occupied adult link cannot be replaced by choosing another person. Generic-guardian email editing remains reviewed-only. |
| Send Credentials | Adult requests additionally require `confirmRecipientAccess: true`; the saved relationship, expected mailbox, case stamp, grants and scope remain authoritative. Student self requests retain their existing contract. |
| Activation `guardianAccessSelection` | Optional `{expectedEmail,confirmRecipientAccess}` permits an explicitly authorised saved guardian instead of an unlinked sibling parent handoff. It validates the current guardian mailbox, enabled access policy, actor authority, conflicts/collisions and case stamp. The case-only choice grants no link by itself and cannot replace an existing adult link. |
| Credentials workspace `guardianAccessEnabled` | Explicit Boolean from saved account policy (`optional`/`required` enabled; `not-needed` disabled), independent of required/readiness status. It does not establish family proof or account authority. |
| Credentials `parentSibling.guardianAccessSelected` | Reports an existing case-only guardian choice, including a legacy case with `enabled: false`. It is not confirmed sibling-family provenance. A changed mailbox needs explicit reconfirmation; linked-owner changes retain review. |

## Portal account owner profiles and case correction

`GET /api/account/my-profile` returns the identity profile with authorized linked student contexts under `extraProperties.studentContexts`.
It also returns `extraProperties.portalSession`: `{version:1,status:"ready"|"restricted",students:[{account,context,contextStatus}]}`.
`account` uses the existing `StudentPortalAccountDto` contract, including student/user IDs, student name, account type, relationship, email, confirmation and activity flags. `context` uses `PortalTimetableContextDto`.
`contextStatus` is `loaded`, `unavailable` (transient context-read failure), or `invalid` (invalid/ambiguous placement); failed contexts are null. Valid no-enrollment/no-published-timetable states remain loaded contexts with their existing `availability` values.
Restricted portal access returns no student records. Association-query failures are errors, never successful empty association lists. Context reads use an isolated read-only unit of work; authorization errors and cancellation are not converted to partial enrollment success.
The profile resolves associations once and batches context reads for all linked students. Legacy `studentContexts` is derived from the successful results. `/api/student/onboarding/portal/my-students` remains available for older consumers.
Deploy this additive backend contract before the updated mobile client. The updated client uses only this profile endpoint for login/shared student details and treats a missing/unsupported `portalSession` as a contract error. Authentication and academic feature endpoints remain separate.
Profile diagnostics record association/context durations, record counts and failure categories; they do not log bearer tokens or profile payloads. Compare staging latency distributions before claiming a transport or database stall is resolved.
Each context's `student` includes nullable `gender` (`0` Male, `1` Female, `2` Other; null when unrecorded), `mediumId`, `mediumName`, `stageId`, and `stageName`, alongside its existing identity, standard, division, and roll number fields.
Medium and stage come from the validated current class placement and remain null when no current academic year, active enrollment, or complete class assignment is available.
The same student fields are returned by `GET /api/mobile/v1/academics/timetable/context`.
Existing confirmed student/guardian association and tenant checks apply; revoked or unauthorized links are excluded from the profile.

The scoped Onboarding case-detail GET includes optional `portalAccountOwners` with account type, relationship, display name and saved email from the current Student contact/family profile. Student/self, guardian/father, guardian/mother and guardian/guardian are distinct recipients. List responses do not load these profile details. The existing case View grant, tenant isolation and case scope apply; provisioning still validates the current saved email and explicit ownership confirmation, and preserves identity/sibling checks. This additive response field has no new endpoint, write or migration.

`POST /api/student/onboarding/{id}/guardian-credential-email/enable` accepts `{reason,concurrencyStamp}` and returns the updated case detail. Controller and application service require Onboarding Configure (currently `Students.Onboarding.Add`), a current tenant/user, scoped case access, current stamp, an activated open case, a reviewed `ReadinessRulesSnapshot` and `guardianAccount=true`. The reason is required (3–400 characters). The command enables only `sendGuardianCredentialEmail` in this case's pinned snapshot, retains every other rule and school/Offering settings, and adds a creation-audited `GuardianCredentialEmailEnabled` event with previous/new values. An already-enabled current-stamp retry is a no-op. The command never provisions accounts, refreshes provisioning or enqueues emails. No schema migration is needed.

General Father/Mother/Guardian contact corrections continue through the existing Records snapshot/change APIs, including their section authority, stale snapshot check, approval policy and guardian-access review.
The explicitly approved Onboarding email-only command is the narrow exception described in [app-login email edits](#onboarding-app-login-email-edits); it does not replace those wider contact/account-repair workflows.
The selected saved email and ownership checks remain mandatory during portal provisioning.

## Decision history display

The existing application decision-history read also returns nullable `actorName`, resolved in one batch from recorded `actorId` values using the tenant-filtered Admissions people service. Missing/deleted actors retain their history with a null name. The existing Applications View grant and application academic/counsellor scope check run before history or people are read. This is an additive display field; no endpoint, workflow command, entity or migration changes are required.

## Academic list filters

`GET /api/students/records/directory` accepts up to 20 `columnFilters` bound with indexed keys, for example `columnFilters[0].column=rollNo&columnFilters[0].operator=between&columnFilters[0].min=2&columnFilters[0].max=7`. Criteria are ANDed with the existing academic year, population, scope selectors and search before counting, sorting and paging. Supported columns/operators are `name`, `grNumber`, `classDivision` with `contains`/`equals`/`startsWith`/`endsWith`; `rollNo` with `equals`/`greaterThan`/`lessThan` (string `value`) or inclusive `between` (`min`, `max`); and `status` with `equals`, values `6` Active, `7` Inactive, `8` Left. Text matches are case-insensitive; GR values remain identifiers. Class/division and roll filters use the same scoped selected-year enrollment projection and fallback as the returned rows. Identity filters cannot match masked identity. Unsupported fields/operators, malformed values, invalid ranges and excessive criteria fail with `Students:Records:InvalidDirectoryFilter`. Existing tenant/scope/grant checks remain in force. Actions is not a supported filter or sort column. No schema migration is required.

Student List clients can request `includePendingDetails=true` on this endpoint.
Positive `pendingDetailsCount` values reflect editable unmet requirements for enrolled students in an applied Registration layout, after the same scope, current value and masking checks as the profile.
This count requires Student List View and Records Changes View and Create.
The response omits the count for students with no applicable pending details and retains the enrollment status, filtering and paging behavior.

With Student List View, `columnFilters[0].column=status&columnFilters[0].operator=equals&columnFilters[0].value=detailsPending` selects enrolled students with the same actionable pending requirements used for the count.
The filter combines with the other criteria before calculating totals and paging.
It applies to directory exports that omit `includePendingDetails`.
Callers who have Student List View and lack either Records Changes grant receive an empty result for this filter.

Inquiry list/detail responses expose nullable `standardId` and `standardName` from the inquiry's linked admission offering and tenant-filtered class. List reads resolve class names in one batch for the current page. Missing offerings leave both fields null; a missing class leaves its name null. This additive read projection does not change capture, application handoff, permissions or persistence and needs no migration.

Admissions Application, Inquiry (including CSV export), Offering, Pipeline/options, and Review queue list inputs accept `StandardIds` in addition to the existing optional `StandardId`. Student Onboarding list accepts `StandardIds` and `DivisionIds` alongside the scalar filters. Collections bind from repeated query keys, for example `standardIds={guid1}&standardIds={guid2}`. Nonempty collections match any member; scalar, Board, Medium, academic year and other supplied criteria intersect with that match. Empty collections do not restrict classes or divisions. Existing tenant and authorized academic scope applies before counting and paging; these filters do not broaden permissions. No persistence change is required.

## Active admission Pipeline and follow-ups

`GET /api/student/enrollment/admissions/applications/pipeline` requires AdmissionApplications.View and projects active inquiry-linked applications and started RTE/Management/Staff special registrations before Admission Decision within existing tenant and offering scope. Unlinked historical General applications and special rows without a started workflow remain excluded. Direct cases return nullable `inquiryId`, `sourceInquiryAvailable: false`, primary guardian contact data and zero Inquiry follow-ups; no synthetic Inquiry is created. Existing Inquiry-linked contact precedence is preserved. Inquiry follow-up commands still require an available source Inquiry.
It accepts academic hierarchy, status, stage code, search, whitelisted sorting and bounded paging. Legacy `MyCases` and `AssignedCounsellorId` inputs remain accepted for compatibility and do not filter results.
Each row includes `stageProgress` (runtime stage ID, name and status in display order), `nextFollowUpPurpose` (the earliest scheduled inquiry follow-up) and `overdueFollowUpCount` (only scheduled follow-ups before the server UTC clock). Progress is batched for the authorized result page from existing workflow instances, never inferred from a global stage list or from the number of completed steps. These additive read fields do not mutate stages, follow-ups or Finance data and require no database migration.
For the current Assessment stage, `assessmentAction` is available to users with Assessment View. It is `book` for an active managed stage that requires scheduling when the caller can book and the exact stage's non-cancelled attempts allow a new booking. It is otherwise `view`. Assessment evidence is batched for the authorized page, and assessment commands continue to enforce their own access and eligibility.
`GET /api/student/enrollment/admissions/applications/pipeline/options` supplies complete scoped active stage choices and the current user without page/search truncation. `counsellors` is empty and `defaultMyCases` is false for all staff since staff assignment was retired. Historical assignment data remains readable. Tenant and academic scope continue to govern access.
Terminal applications, failed/cancelled workflows and cases that have reached Admission Decision are excluded.
`GET /api/student/enrollment/admissions/applications?decisionWorkspaceOnly=true` applies the shared persisted phase rule before search, count, sort and paging and includes Withdrawn cases in the Applications archive; generic list consumers can omit this flag.
Application list/detail DTOs expose `hasReachedDecision`, `decisionEnteredAt`, `standardName`, `contactPhone` and `contactEmail` from existing authorized application, workflow, class and family/inquiry data.
Once a case has entered Admission Decision, correction back to Form or Documents does not restore Pipeline ownership.
An admission journey ended before Admission Decision remains discoverable in Applications with `hasReachedDecision=false` and no invented decision-stage entry.
Next-action guidance comes from the existing stage registry, due dates from published Form/Payment policies and follow-up reminders from existing scheduled inquiry records.
Missing source inquiries remain visible through an application-backed projection with `sourceInquiryAvailable=false`.

Application `GET /{applicationId}/follow-ups` requires Application View; schedule `POST /follow-ups` and complete/cancel `POST /follow-ups/{followUpId}/complete|cancel` additionally require exact Inquiry Manage.
These routes reuse inquiry management, policy, owner restrictions and concurrency stamps, and return `canManageFollowUps`.
Inquiry details/qualification remain locked after transfer, while follow-up commands require an active linked application.
Closed cases reject follow-up writes; an unavailable source inquiry returns a corrective business error.
No new workflow, messaging store or finalization path is created.

## Admission journey preparation and closure

| Contract | Authority and behavior |
|---|---|
| POST `/api/student/enrollment/admissions/applications/{id}/end-journey` | Existing AdmissionApplications.Decide (`Students.Admissions.Applications.Add`) and tenant/academic scope. Requires `{reason, concurrencyStamp}`; the trimmed reason is mandatory and limited to 512 characters. Returns the updated Application DTO with `canEndJourney=false`. |
| GET `/api/student/enrollment/admissions/applications/{id}/resume-preview` | Existing AdmissionApplications.View and the application's tenant/academic scope. Returns the exact closure ID/stamp, target stage or finalization boundary, target workspace and eligibility blockers. Reads do not restore resources. |
| POST `/api/student/enrollment/admissions/applications/{id}/resume-journey` | Existing AdmissionApplications.Decide. Requires `{reason, concurrencyStamp, closureHistoryId, idempotencyKey}`; reason max 512, key max 80. Revalidates inside a serializable transaction. Same-closure/key/reason replay returns the existing result; stale/changed closure returns `Admissions:JourneyResumeConflict` (409). `Admissions:JourneyResumeBlocked` (400) includes the actual `data.Reason`. |
| Application `canEndJourney` | Available before finalization for Draft, Submitted, InReview, Waitlisted, Approved, Offered and OfferAccepted applications without Student/Onboarding/enrollment links. Rejected, OfferDeclined, Withdrawn, finalized and enrolled applications cannot be closed again. |
| Future-stage preparation | Existing Form draft/verification/correction, Documents evidence/review, Assessment booking/attendance/results and fee-selection permissions remain authoritative. Capabilities permit Pending or Active stages only while the workflow is Active and the application is open; published configuration and independent review rules still apply. |
| Current-stage progression | Form submission (except the existing Inquiry entry handoff), Continue, completion and admission decisions retain their current-stage guards. Preparing evidence does not enter or complete a Pending stage. Fee selection confirms Admissions intent only and never collects payment. |

Ending a journey records Withdrawn with actor, reason, decision history and activity; cancels unfinished stages and unused assessment bookings; releases provisional seat reservations; and cancels scheduled inquiry follow-ups. Completed stage/evidence history and Finance records are retained. A matching pending Records return is closed through its owner service. The transaction validates the application stamp; a repeated successful withdrawal with the same reason returns the saved outcome without duplicating history, even when the retry carries the prior stamp.

## Intake setup lifecycle

Intake setup create/update/archive/restore and intake-profile write HTTP routes have been removed. Historical intake reads and stored profile references remain available under their existing permissions. Internal retired-operation guards remain in place.

## Intake counsellor options

Admissions no longer selects or assigns a counsellor or Onboarding case owner. Inquiry/application assignment and both Onboarding owner HTTP routes have been removed. Legacy list ownership filters are ignored; action, tenant and academic scope checks remain authoritative. Offering writes ignore intake profile references; readiness still validates workflow, forms, hierarchy and dates.

### Removed retired HTTP operations

The 46 previously disabled operations have been removed from the HTTP surface, including conventional ABP aliases for Onboarding owner assignment and document overrides. Requests to removed routes return a missing route or unsupported method response. Existing internal service guards, historical DTOs, permissions, stage enum values, and persistence mappings remain available for historical reads and supported workflows.

| Removed operation family | Operations retained |
|---|---|
| Intake setup/profile writes, inquiry/application/Onboarding staff assignments | Historical intake and staff reads, public inquiry links, inquiry follow-ups, scoped activity history |
| Eligibility, Review and Offer stage commands and stage detail routes, retired application review/offer/enroll routes | Workflow and decision history, reviewer lookups, review queue, active admission decision, finalization and Onboarding placement |
| Standalone application form-section verification, legacy assessment attempt review | Form read/save/submit/correction and assessment attendance, scoring and retake |
| Legacy document original/waiver and Onboarding document override/original | Document read/upload/review/download, physical receipt and physical-original-check, historical evidence |
| Legacy admission payment transaction commands | Payment-stage read, Finance-owned fee selection and collection, historical transactions |
| Direct Records list status update | Governed Records change requests and status history |

Coordinate FE deployment and confirm old clients have migrated before deploying this contract removal.

## Public inquiry link options

Anonymous public Inquiry context and submission omit `Family.IsSingleChild`, `Family.SiblingAtSchool`, `Family.SiblingStudentIds` and exact StudentSiblings sources; Single-parent child remains. New public captures preserve the effective exposed source for later Registration composition. POST accepts optional `requestId` (GUID): the same tenant/link/key and normalized body is a retry, while changing the body under the same key is rejected. A different explicit key is a distinct intent. Legacy no-key callers retain normalized-body retry handling. Responses remain generic; same-contact different-child submissions do not disclose matches or grant family/account authority. Token, tenant, offering, expiry, consent and rate-limit checks remain authoritative.

Public context and branding GET requests share a connection-IP read budget of 120 per minute. Public and verified-parent POST requests share the existing link budget of 120 per minute and an independent connection-IP budget of 30 per minute. Exhausted budgets return HTTP 429. The connection IP uses the host's existing network configuration.

The copied link also supports verified Parent accounts through two authenticated POST operations. Both require the link's tenant and eligible offering and recheck active account status, completed setup, and persisted access to the existing child.

| Path under `/api/public/admission-inquiries/{token}` | Request | Result |
| --- | --- | --- |
| `/verified-parent-context` | `admissionOfferingId`, `guardianPhone`, optional `guardianEmail` and `parentRelationship` | `children` contains only eligible linked children whose saved parent contacts match. The list is empty when no child qualifies. |
| `/verified-parent-submissions` | Public submission answers and consent, with required `siblingStudentId` and `requestId` | HTTP 202 after creating the inquiry in the verified child's family or acknowledging an identical retry. |

The server derives the family from verified ownership. It preserves the submitted contact snapshot and creates the new applicant in the existing family without inserting another family or parent. The action records membership and leaves portal links and credentials to the existing Onboarding flow.

Existing Application Form GET adds optional `autoFilledFieldCodes` and `familyPrefill` (source applicant/application, display name and confirmed relationship). Values contain safe draft-only parent projections; GET creates no values or history. Existing form-values PATCH accepts optional `autoFilledFieldCodes` identifying untouched submitted projections. These hints are validated against input and writable parent bindings; they cannot bypass field, concurrency, scope or source permissions. Authored answers/clears win over automatic aliases. Ordinary Save records target-only reuse history; submitted forms and source/shared identities are unchanged.

Registration's legacy System-bound `Guardian.Relationship` question can prefill from the explicitly captured primary-contact role when its own profile value is unavailable. Text answers use Father/Mother/Guardian; Select/Radio answers require a matching configured choice. A draft GET may project a missing, visible, nonrepeatable, noninherited answer through the same `autoFilledFieldCodes` contract. Every stored answer, including null/empty clears, takes precedence; inherited questions retain their exact source answers even when a captured null has no value row. Reads create no values or audit records. Normal draft saves persist the answer with existing concurrency/field guards and never change primary-contact selection or sibling-account provenance. Submitted/finalized forms are not projected and published schemas are not rewritten.

`GET /api/student/enrollment/admissions/public-inquiry-links/options?admissionCycleId={guid}` retains Offerings View and returns distinct published Inquiry forms from accessible active Inquiry/Both Offerings. The legacy assignment-profile field is always null. Create retains Offerings Add and requires the selected published form on an accessible active Offering in that period. It stores no assignment profile. Existing links retain their form, token hash, source, expiry and revocation behavior; their former routing profile no longer controls public capture. `Admissions.PublicInquiry.OfferingRequired` remains HTTP 400 with corrective form/Offering guidance and `PeriodName`. No new schema migration is required.

`PATCH /api/student/enrollment/admissions/public-inquiry-links/{id}/name` uses Offerings Add, accepts `name` and `concurrencyStamp`, and returns the updated link without its token. Create and rename reserve names tenant-wide across periods, including expired and revoked links. Matching ignores case and surrounding whitespace. A conflict returns HTTP 409 with `Admissions.PublicInquiryLinkNameExists`; existing duplicate records can be individually renamed without a data migration.

`GET /api/student/enrollment/admissions/public-inquiry-links/{id}/copy-token` returns the token on demand with `Cache-Control: no-store`. It requires Offerings View and Add, the same tenant, and an active, unexpired link. New links store their lookup hash and a Data Protection-encrypted token in existing metadata. The API instances serving a deployment must share a persistent Data Protection key ring. List responses expose only `canCopy` metadata. If the protected token is missing or unreadable, the API returns `Admissions.PublicInquiry.CopyTokenUnavailable`.

`POST /api/student/enrollment/admissions/public-inquiry-links/{id}/regenerate` applies the same permission and lifecycle checks. It accepts the current `concurrencyStamp` and replaces the token in place. The previous URL stops accepting inquiries when regeneration commits. Regeneration preserves the link record, configuration and expiry, and returns metadata without the token.

`POST /api/public/admission-inquiries/{token}` and authenticated `POST /api/public/admission-inquiries/{token}/verified-parent-submissions` return HTTP 202 with `{ "inquiryNumber": "INQ-2026-000001" }` and no-store caching. A replay of the same request returns the same number, without another inquiry or email. New public submissions with a matching student identity within the same tenant and period return `Admissions.PublicInquiry.DuplicateStudent`. This check applies across links and allows different children sharing parent details. Independent captures share the period and link lifecycle fences, while matching request and canonical identity/contact keys serialize competing writes through commit; direct Registration uses the same identity fence. The `20261225183000_IndexPublicInquiryReplay` migration indexes PostgreSQL replay keys for historical and new submissions. The response never returns family or applicant identifiers. Acknowledgement email intent is saved with the inquiry and processed through Communication; provider availability, approval, consent and safe retry rules govern delivery independently of submission.

Activity and timeline DTOs return `actorName`; completed workflow and Onboarding steps return `completedByName`, and Onboarding events return `actorName`. New activities/events/transitions snapshot the authenticated server actor. Historical rows resolve retained creator IDs in the current tenant where possible; missing attribution is not replaced by a former case owner.

## Admission student field contracts

| Contract | Behavior |
|---|---|
| Form system-field metadata | `validationJson` describes shared field formats. `destination` distinguishes `studentProfile` from `capturedAdmissionDetails`. The predefined catalogue has 107 fields. |
| Form `metadata/options`, source `StudentSiblings` | Existing AdmissionForms.View authority and current tenant/staff scope. Optional `searchTerm` (at most 100 characters), `skipCount`, `maxResultCount` (default 20, maximum 21) supply a bounded option list. Repeated `selectedIds` GUID parameters hydrate up to 20 selected identities within scope; other data-source behavior remains unchanged. |
| Finalization preview and possible Student matches | `canApplyProfileFieldsDirectly` identifies pending Admission/Registration profiles. `canReviewProfileFields` accounts for Records View/Create authority. `capturedStudentFields` contains `{key,label,value}` rows with a safe photo summary; `profileReviewDescription` explains the handoff and separate Compliance review. |
| Finalization input | `applyStudentProfileFields` defaults to false for existing profiles. New profiles receive supported answers automatically. Protected existing profiles use the Records review service and its current section guards. |

`GET /api/student/enrollment/admissions/applications/{id}/finalization-preview?forApproval=true` evaluates the existing readiness shape before the final Approval is recorded. It accepts only the current active terminal Approval stage, or an already approved completed workflow; preceding stages and nonterminal conditional decisions remain blockers. The preview adds `primaryContact: {name,mobile,email,relationship}` from the saved school-contact selection (with the retained legacy primary adult as fallback), plus the captured `joiningDate` when present. Reads do not approve, complete stages, verify ownership or change application stamps.

`POST /api/student/enrollment/admissions/applications/{id}/approve-and-finalize` accepts `{concurrencyStamp,idempotencyKey,existingStudentId?,confirmCreateNew,applyStudentProfileFields}` and returns the existing `AdmissionFinalizationResultDto`. Decide, Advance and Finalize permission aliases all remain required, with the existing tenant and offering scope. The command records approval, completes only the final Approval through the authoritative workflow runtime, creates/links the Student and Onboarding case, and performs document/Finance handoffs in one transaction. Failure rolls back all writes. It retains duplicate resolution, core identity, actual saved contact, guardian-responsibility, document, fee-selection, seat and concurrency guards. It has no manual contact-verification field and leaves `GuardianContactVerifiedAt` null. An already finalized retry returns the recorded Student/case without replaying handoffs or audit events. The legacy `/finalize` input and attestation behavior remain compatible.

A pinned workflow with a nonterminal Approval and a terminal Approval uses a Principal decision. On a nonterminal Approval, `POST /decision/approve` stores a recommendation with optional note, actor, and timestamp on the current stage instance without changing application approval status. `POST /workflow/advance` requires that recommendation; manual skip and override are unavailable for these two types of Approval steps. The workflow read projects `isAdmissionsReview`, `reviewRecommendation`, `principalFinalizationRequired`, and `canFinalizeAsPrincipal`. Terminal decisions and both finalization commands require current membership in the tenant's `Principal` role in addition to the existing permission and scope checks. Single Approval workflows retain their ordinary actions. A terminal Approval always requires an Approved or Rejected application status, including `skipCurrentStage` and `adminOverride`; a missing final decision produces `Admissions:ApplicationStageCannotAdvance` when the other skip/override guards pass. The runtime `allowManualSkip` flag is false while the final decision is pending.

Student captured summaries exclude Aadhaar, APAAR, PEN, UDISE, PAN and raw photo payloads. Their existing canonical storage and read permissions remain authoritative. The original admission evidence stays on the applicant.

## App Login settings

The shared Onboarding configuration API and schema version 1 remain for GR/Roll settings. Existing readinessAccess login fields remain accepted and persisted for compatibility, but effective runtime access is Optional for Student and Parent, manual delivery, activation timing, with automatic-email flags disabled. These runtime values do not rewrite historical rule documents, published numbering, identity links or passwords.

Login preparation requires an explicit scoped staff credentials command after enrollment activation. With no recipient selected, activation prepares no account and queues no email. Existing required-account handoffs remain historical evidence but no longer gate readiness, completion or credentials queues. Pending/failed explicit staff email intents remain visible separately from setup completion; unrequested legacy automatic intents are not dispatchable. Historical renewal evidence remains frozen.

The existing readiness refresh remains the explicit reconciliation path for an already active unfinished legacy case; it retains Records return validation. No GET performs this completion mutation. Saved owner, tenant/scope, permissions, active enrollment, identifiers, documents and identity-collision checks remain authoritative. Existing verified sibling Parent links use the existing linking command without a new password or initial credential email.

## Onboarding credential delivery

| Endpoint | Authority and contract |
|---|---|
| GET `/api/student/onboarding/{caseId}/credentials` | Onboarding.View plus current tenant/user and case scope; returns `caseId`, `concurrencyStamp` and legal saved recipients with `accountType`, `relationship`, `name`, `email`, `canSend`, `blockedReason` and optional delivery status. No credentials or tokens. |
| POST same credentials route | Onboarding.Edit plus current scope; `{accountType,relationship,expectedEmail,concurrencyStamp}` authorizes the selected saved owner, prepares or safely reuses the account and records a durable email intent in one transaction. New preparation additionally requires Identity.Users.Create; verified sibling Parent reuse also requires Identity.Users.Update. Returns the refreshed workspace. |
| POST `/api/student/onboarding/{caseId}/credentials/retry-parent-setup` | Onboarding.Edit plus current tenant/user, target stamp and scope for both this case and the original setup case. Accepts `{concurrencyStamp}`; retries the server-resolved original failed parent setup intent with its existing cooldown and saved-recipient checks. It never accepts an arbitrary source-case ID or creates a sibling email request. |
| POST `/api/student/onboarding/{caseId}/credentials/link-parent` | Onboarding.Edit and Identity.Users.Update plus current tenant, enrolled case scope and stamp. Accepts `{concurrencyStamp,siblingParentSelection?,confirmExistingParentAccess?}`. Explicit Onboarding confirmation uses the exact own saved Father/Mother/Guardian relationship/email/user ID and a scoped verified source-child Parent association without requiring Admissions family confirmation. Omitting the new flag retains the confirmed-sibling contract. Returns the workspace without new identity, password, email intent or enrollment/Finance writes. |
| GET `/api/student/onboarding/{caseId}/credential-emails` | Onboarding.View and current academic scope; returns student/guardian rows including NotRequested/Blocked, mailbox, enabled flag and server canSend. No password/token fields. |
| POST same route | Onboarding.Edit and current scope; `{accountType, concurrencyStamp?}` uses the onboarding case stamp and current mandatory readiness. Returns durable status; already-pending requests are idempotent. |
| POST `/api/student/onboarding/{caseId}/documents/override` | Removed HTTP route. Use canonical workflow evidence and verification. |

Email status DTO includes id, accountType, email, status, message, sentAt, attemptCount, emailEnabled and canSend.
For the explicit Father/Mother admission flow, the credentials workspace adds `parentSibling` with current eligible candidates, selection/link status, optional saved selection, review blockers and server `canLink`/`canRetrySetup` capabilities.
Candidate email and identity ID are drift guards, not permission to link by email alone.
`parentSibling.requiresOnboardingConfirmation` identifies available candidates requiring the explicit Onboarding confirmation. It does not prevent initial activation without a selection. Saved rules disabling adult access clear this flag and `canLink`, hide candidates and report `NotRequired`. Confirmation is stored only on the Onboarding case, with its actor/time and an Onboarding event.
The POST credentials body additionally accepts `sendExistingParentHelp`; it requires `accountType: guardian`, `confirmRecipientAccess: true`, the exact currently linked reused adult and current saved email/stamp. The recipient exposes `canSendExistingParentHelp` only for that recipient when authorized and eligible. This durable manual intent uses owner recovery/setup tokens, never an initial password; automatic and ordinary reused-account sends stay suppressed. Original failed setup retries remain separate. Success reports sender acceptance only.
Activation accepts optional `siblingParentSelection: {relationship,expectedEmail,expectedUserId}`; two eligible parents require an explicit choice, while one eligible parent can be selected deterministically.
Reuse requires Onboarding.Add and Identity.Users.Update, current scope, a confirmed family, a verified Father/Mother link for another child, matching current saved parent email and an active Parent-only identity.
An unconfirmed identity additionally requires the exact verified child's existing setup request; no new identity, password or sibling email is created.
Historical generic parent links are eligible only for the exact confirmed source child, matching current saved email and the staff-confirmed new Father/Mother relationship; the old relationship is never relabeled.
Parent access disabled by saved rules grants no link; failed reviewed-selection or contact drift leaves a reviewable access-pending state rather than switching identities.
New parent-only first accounts remain manual even under retained automatic school configuration. Student self-login retains its existing behavior; existing adult accounts require explicit Onboarding confirmation or retained confirmed-sibling activation proof.
Reused account status is `Linked`, not a fabricated `Sent`; original setup Pending/Failed remains separately visible.
`expectedEmail` detects saved-profile drift and is not an arbitrary destination.
The new command preserves pinned account requirements, readiness and delivery timing; explicit manual requests can send when automatic email is Off without changing school/case flags.
Only an authorized saved-recipient manual intent receives this delivery authority; unmarked automatic requests and legacy commands retain their original email-enabled checks.
The command never invokes a case-only policy override, fabricates mailbox verification or resets an existing password.
Student recipients require explicit Applicant email capture matching the current profile, an applied Records correction that actually changed to the current email, or the explicit scoped Onboarding email-only capture marker matching the current Student profile.
Inherited parent/guardian email is never a Student recipient.
Completed cases allow eligible delivery retries without reopening or replacing their account links.
Completion-timed one-click intents may remain Pending until all non-email completion requirements pass; the dispatcher postpones only this typed timing condition before generating a password.
Exact already-pending owner intent retries are idempotent, while different owners, changed emails and stale new writes are rejected.
Manual resends/retries require the current saved readiness and sender permission, with a two-minute cooldown.
Automatic dispatch preserves the initial account creation grants; exact sender grants and academic scope are checked again before transport.
Email/mobile/username login aliases apply to exclusive Student/Parent identities with email and eligible child access.
An ambiguous mobile match fails closed; the owner verifies the mailbox and changes an initial password through the existing Account setup route.

## Admission-derived Onboarding operations

All routes below are under `/api/student/onboarding`, enforce tenant/academic scope, and retain existing Onboarding permission aliases.

`POST /{id}/placement` saves the selected division for the case. It checks current capacity against active enrollments and creates no temporary seat hold. `GET /{id}/placement-options` reports capacity and active enrollments for the case's academic year. Its legacy `liveReservations` field returns zero.

`GET /{id}/activation-preview` reports `activationBlockerCode: "Students.Onboarding.DivisionFull"` and the saved `divisionName` when the division is full. `POST /{id}/activate` rechecks capacity in the enrollment transaction and returns the same code with `data.DivisionName` if the division is full. Staff can save another available division and retry. Legacy seat holds remain in history and do not count against available capacity.

`GET /filter-options` returns scalar academic IDs, names and parent links, with the optional year filter applied first.
Years, boards, mediums and classes come from scoped cases.
Each visible class includes its configured divisions that the caller can access, even when no case has been assigned to a division.
The endpoint projects scalar fields without loading the academic entity graph.
View remains independent of the identifier-Unlock capability, which additionally requires configured database administrator membership.

The worklist GET applies all filters and counts in the scoped database query before paging.
`placementDivisionId` adds a Division filter alongside the existing Board, Medium, Class, and Division selectors. Division and Roll worklists pass `useCurrentPlacement=true` to use the scoped active enrollment for division filters and placement sorting when available. Historical case placement supplies the fallback. The admission case scope still governs which rows are visible.
`includeUnassignedDivisions=true` selects the named division and cases with no division in the selected class. The named division must belong to that class for the query to return rows.

The list accepts an optional repeated `statuses` parameter for matching any supplied lifecycle state before counting and pagination. This narrows the existing authorized scope and intersects with the legacy singular `status` filter if both are supplied. `sorting=SetupStatus asc` or `desc` groups Pending, InProgress and Provisioning as one state, then sorts NeedsAttention, ReadyForActivation, Completed and Cancelled. The legacy `Status` sort continues to use the stored enum order.
`unassignedDivisionOnly=true` selects cases with no division in the selected class and requires `divisionId` and `divisionIds` to be omitted.
Both modes require exactly one class through `standardId` or a single `standardIds` value. The first mode requires exactly one division through `divisionId` or a single `divisionIds` value. If both forms of a selector are supplied, they must agree.
The flags are mutually exclusive. Invalid combinations use the existing `PolicyScopeInvalid` validation metadata. Tenant and academic permissions still apply to every case, including unassigned cases.
`studentNameFilter` and `ownerNameFilter` accept `contains`, `equals`, `startsWith` or `endsWith` through their respective operator fields, case-insensitively.
`rollNumberFilter` accepts `equals`, `greaterThan` or `lessThan`; `between` requires ordered `rollNumberMin` and `rollNumberMax` bounds.
Sorting is a fixed whitelist of `StudentName`, `Placement`, `DivisionName`, `OwnerName`, `AssignedToUserName`, `RollNumber` and `Status`, followed by optional `asc` or `desc`.
Every sort has an identifier tie-breaker, and null Roll numbers remain last.
Unknown operators, incomplete/conflicting ranges, overlong text or unsupported sorting reject through the contract's FluentValidation rules rather than broadening the query.
Text filters are bounded to 300 characters and sort expressions to 100; validation failures identify the field and carry the existing `PolicyScopeInvalid` validation metadata.
This is a read-contract correction, not a new bulk assignment endpoint, permission, numbering policy or Finance operation.

| Route | Contract |
|---|---|
| GET `/settings/offerings?academicYearId=...` | View permission and academic scope; compatibility lookup for older clients. The current settings screen does not require an Offering selection. |
| POST `/{id}/requirements/review?concurrencyStamp=...` | Edit permission; compatibility refresh for eligible pending cases. Normal case reads and preparation adopt admission requirements automatically. |
| POST `/{id}/gr-number` | AllocateIdentifier; `{numberSeriesId, manualValue?, manualSequence?, reason?, concurrencyStamp?}`. First manual assignment needs no correction reason. |
| POST `/{id}/roll-number` | AllocateIdentifier; `{rollNumber, rollAssignmentMode?, reason?, concurrencyStamp?}`. Independent from GR assignment. |
| POST `/identifier-locks` | Add/Update (AllocateIdentifier and Repair aliases); `{academicYearId, divisionId, identifierType: gr|roll, isLocked, reason?}`. Both actions enforce the selected division scope; Unlock requires a reason. No Division placement lock. |
| GET `/{id}/fee-structure` and `/fee-structure/candidates` | View; existing Admissions selection/candidate DTOs backed by published Finance structure reads. Missing confirmation does not set `onboardingBlocker`; fee assignment/payment do not gate activation. |
| PUT `/{id}/fee-structure` | Edit; `{structureId, optionalHeadIds, concurrencyStamp?}` confirms admission intent only. No Finance mutation. |
| GET `/{id}/workflow-documents` | View; frozen applicable workflow requirements and canonical evidence. |
| POST `/{id}/workflow-documents/{stageId}/{code}/upload` or `/original` | Edit plus AdmissionDocuments.Upload or RecordOriginal respectively; reuses canonical Admissions evidence contracts. |
| POST `/{id}/workflow-documents/{stageId}/{code}/physical-receipt` | Edit plus AdmissionDocuments.Add. Uses the existing application concurrency stamp and applicable frozen requirement. Records receipt once before activation, independently of evidence approval or physical-original checks. |
| POST `/{id}/workflow-documents/{stageId}/{code}/physical-original-check` | Edit plus AdmissionDocuments.RecordOriginal and the existing scoped case and application checks. Records the first staff member and timestamp for a configured physical check, including after activation. Retries preserve the original check. |
| POST `/{id}/workflow-documents/evidence/{evidenceId}/review` | Edit plus AdmissionDocuments.Review; canonical verification, with no required-document waiver bypass. |

The optional workflow requirement flag `requirePhysicalOriginal` is saved with the published policy and frozen into the onboarding case. A separate physical check does not change online evidence versions, decisions or activation readiness. Existing original-evidence records count as checks. The case worklist returns `physicalOriginalsPendingCount` and applies `physicalOriginalsPending=true` together with `enteredToday` and other filters before counting and paging.

Case DTOs retain `requirementsNeedReview=false` for compatible clients, frozen document availability, admission confirmation, fee confirmation, identifier lock and credential pending flags. Pending case reads adopt common checks and current saved account choices once per change and preserve document snapshots; activated and terminal cases are not reconfigured. Filter options expose `canUnlockIdentifiers` and the persisted `grNumberLocked` and `rollNumberLocked` flags on each scoped division, including divisions with no students. List supports `enteredToday` and task filters including fees/credentials. A successful activation persists enrollment before access preparation; access failure leaves Records-visible enrollment and a retriable credential state.

## Student attendance notification APIs

The authenticated staff base path is `/api/student/notifications`. The permission prefix is `Students.Notification.AttendanceManagement`. Staff history also checks the source record permission and scope. Lifecycle staff notification audiences batch active role memberships, direct permission denials and effective academic scopes within the evaluation unit of work. Each candidate still undergoes the owning feature permission and exact source-record scope check. Actor-specific source predicates are projected as recipient IDs and evaluated in bounded batches of up to 16.

| Route | Action | Result |
|---|---|---|
| `GET /catalogue` | View | Attendance, Admissions and Onboarding event definitions, supported In-App channel and queue readiness |
| `GET /rules` | View | Paged rules and inherited effective configuration for the requested scope |
| `PUT /rules/{eventKey}` | Add | Save a scoped rule using its current concurrency stamp for updates |
| `GET /templates`, `/{id}`, `/{id}/history`, `/{id}/preview/{revisionId}`, `/options` | View | Current drafts, published template options and version history |
| `POST /templates`, `/initialize-defaults`, `/preview`, `/{id}/publish`, `/{id}/restore-default` and `PUT /templates/{id}/draft` | Add | Create, preview, publish, restore or edit a version within authorized template scope |
| `DELETE /templates/{id}/draft` | Delete | Delete the editable draft |
| `GET /history/recent`, `/operations/{id}`, `/history` | View and source access | Read recent Student operations, status, delivery attempts and exclusions |

History detail requires `operationId`, `eventKey`, `sourceType`, and `sourceId`. Recent history uses a cursor bound to the school, caller and event filter. Attendance history checks Mark Attendance View and the dated class assignment or administrator access. Leave history checks Leave & Absent View and access to the student and saved placement. History omits guardian account identifiers.

| Change event | Staff selector | History source type and ID | Source access for history |
|---|---|---|---|
| `Student.Admissions.ParentRegistrationReadyForReview` | `AdmissionsStaff` | `Student.Admissions.ParentRegistration`, parent hand-in grant ID | Admissions Applications View and application scope |
| `Student.Onboarding.CaseReady` | `OnboardingStaff` | `Student.Onboarding.Case`, case ID | Onboarding View and case scope |
| `Student.Onboarding.LoginDeliveryFailed` | `OnboardingStaff` | `Student.Onboarding.LoginDelivery`, credential request ID | Onboarding View and case scope |

Save these rules with the listed staff selector, the In-App channel, and a matching published template. Lifecycle inbox items include the event key, source type, source ID and authenticated relative action link. The owning route authorizes the application or case when opened.

Save `Student.Attendance.RegisterUnsubmitted` with `staffAudienceSelectors: ["AssignedTeacher"]`, `channels: ["InApp"]`, timing delay and school-day lead both set to `0`, and quiet hours disabled. Use a published `AssignedTeacher` template. The scheduler supplies the fixed 14:00 school-local cutoff. In Delivery History, `Student.AttendanceRegister` uses the division ID for `sourceId` and an ISO school date for the source revision, including when no attendance day exists.


The personal inbox API continues to use `/api/communication/notifications/me`. Guardian items include their event key, source type, source ID and student ID. Attendance and leave items include the school date of the attendance day or leave start when the source record is available. `GET /inbox/{id}/student-record` resolves the current attendance entry or leave decision from the owned notification. The guardian must still have verified access to the linked student. The response provides the current status and school date, and a rejection reason for a rejected leave request. Unavailable records return 404.

## Admissions family email APIs

The base path is `/api/student/enrollment/admissions/applications/{applicationId}/family-notifications`. All operations require Admissions Applications View and current application scope.

| Method and route | Additional authority | Result |
|---|---|---|
| `GET` | Current Admissions and Communication grants control capabilities | Eligible document reminder recipient, current campaign preview and permitted actions |
| `POST /document-reminder` | Admissions Applications Edit, Documents Upload and Communication Campaigns Add | Prepare an email for required outstanding uploads on the authorized parent grant |

Prepare commands take `concurrencyStamp` and `idempotencyKey`. Repeating the same eligible source revision and recipient returns the saved campaign. When the current campaign reports `canRetry`, pass its ID as `retryCampaignId` to prepare a fresh draft after a confirmed SMTP rejection. The earlier campaign and its delivery history stay available. This command prepares the email without sending it. An uncertain delivery cannot be retried through this operation.

A draft whose current rules require approval reports `requiresApproval`. Staff with campaign Add and application Edit can use `PUT /api/communication/campaigns/{id}/submit-for-approval` to request approval. The existing `PUT /api/communication/campaigns/{id}/approve` and `PUT /api/communication/campaigns/{id}/publish` routes govern approval and delivery. Publication checks the current source and recipient before the Communication consent, approval and provider checks. Generic campaign edit and clone are blocked. Retired admission decision email campaigns remain accessible to authorized historical reads, and their write actions are blocked.

## Student Attendance API families

The scoped `/students` and `/workspace` attendance rows include optional `guardianAbsenceReason` from the recorded attendance entry. Staff remarks and mark requests retain their existing contract.

| API family | Contract and authority |
|---|---|
| Existing `/api/students/attendance` | GET `/students` and `/history` under Attendance_MarkAttendance.View; POST `/mark`, `/lock` and `/unlock` under Add. |
| Attendance workspace | GET `/api/students/attendance/context?academicYearId=...` returns scoped Directory hierarchy options, server `schoolToday`, current database `isAdmin`, exact active employee-linked `assignedClasses`, and `canManageLock`. GET `/workspace` accepts academicYearId, date, optional Board/Medium/Class/Division, search, whitelisted sorting and bounded paging; returns active Directory students with daily status and applicability reasons. Both require Attendance_MarkAttendance.View; Records permission is not required. |
| `/api/students/attendance/settings/leave-types` | GET paged list and active list under Attendance_SettingLeaveType.View; POST and PUT under Add; DELETE under Delete. These are the only attendance-settings commands. |
| `/api/students/attendance/leaves` | GET list and status counts under Attendance_LeaveAndAbsent.View. Optional `tableFilters` is a JSON array of column, operator, value, and optional min/max bounds for Student, Medium, Class, Division, Leave type, start/end date, total days, and status. Filters apply before count, sort, and paging; date bounds are UTC instants for the user's selected local calendar day. |
| `/api/students/attendance/register` and `/summary` | Register GET uses Attendance_Reports.View; summary GET uses Attendance_MarkAttendance.View. Both require academicYearId and bounded dates. Register permits optional Standard/Division and server paging. With `belowTargetOnly=true`, its rows and total count include complete results below the school target, using the digest’s eligibility criteria. Summary identifies one student. DTOs return nullable percentage, expected/recorded/missing counts, provisional and school-target metadata. The summary’s daily rows include `hasApprovedLeave` when the selected attendance entry links to approved leave, independent of attendance credit treatment. |
| `/api/students/attendance/corrections` | GET under Attendance_LeaveAndAbsent.View. POST request requires Attendance_LeaveAndAbsent.Add and the same active, exact class-teacher assignment (or configured database admin exception) as daily marking, within academic scope, including retries. Approval/rejection requires an independent active office reviewer or admin with Attendance_LeaveAndAbsent.Add and the correction's academic scope; reviewers need no class-teacher assignment. Applying a locked correction additionally checks Attendance_MarkAttendance.Add. Commands require reasons and revisions and prohibit self-review. |

The Class Teacher dashboard's Attendance Reports link sets `assignedClassesOnly=true` on the register read. This option intersects the report's existing tenant, academic scope, and supplied placement filters with the current employee's active class assignments before counting or paging.


### Student report export permissions

For Attendance, Records and Admissions, use the View and Add permissions of the corresponding report module. The requester must remain active in the same school. The server checks source and record access separately. A saved file never grants access by itself.

| Action | Required access | Result after removal of Add |
|---|---|---|
| Preview | View and current source scope | Preview remains scoped |
| History | View, current school and requester | Personal history remains visible with `canDownload=false` |
| Queue and publish | View, Add and current source scope | No new export can be published |
| Download | View, Add, ownership, current authority and unexpired file | HTTP 403 even with a previously saved URL |

The standard Eligible Attendance Register workbook includes roll number, student name, expected days, recorded days, unmarked days, present credit, attendance, completion and state. It omits contact, identity, bank and guardian details. Enhanced requests have separate report-specific fields and masking rules.

The restricted ABP audit log records `StudentReportExport` actions for generation and authorized release. The log attributes the event to the school and requester. Its action parameters contain only the job UUID, report type as the operational purpose, format and row count. Release records the server's decision to return the file. It cannot confirm that the client received every byte.

Eligible Attendance Register preview uses the same paged `/api/students/attendance/register` endpoint. The separate `/api/students/attendance/reports/exports` route lists requests owned by the signed-in staff member across academic years. It supports `reportType=EligibleRegister`, search, sorting and paging. Creating an export accepts the register's explicit dates and filters, `format` (`pdf` or `excel`), and a UUID `clientKey`. Repeating a key with the same filters returns the original job. Empty results and conflicting keys are rejected.

Enhanced attendance requests use optional `criteria` with `boardIds`, `mediumIds`, `classIds`, `divisionIds`, `genders`, `attendanceStatuses`, and `recordingStatuses`. Empty arrays include all authorized values, and the server intersects the selected academic hierarchy and teacher assignments. The six display names are Student Attendance Register, Daily Attendance Summary, Daily Attendance by Gender, Monthly Attendance Summary, Monthly Student Strength, and Student Strength Trend. Report type identifiers and legacy saved requests remain compatible. With `criteria`, all six use `POST /api/students/attendance/reports/preview` and the same projection for preview and PDF/Excel. The response adds full-filtered-cohort `summary` values. The register includes GR Number and placement and enforces existing identity visibility for the report and source profile years. Gender filters use the existing demographic visibility check. Register attendance statuses include `BelowTarget`, `MeetsTarget`, `Provisional`, and `NotAvailable`, with recording statuses `Complete`, `Provisional`, and `NotExpected`. Daily and monthly attendance summaries support `Present`, `Absent`, `ApprovedLeave`, `Unmarked` and `NoUnmarked` or `HasUnmarked`; these filters identify matching division rows without removing other attendance outcomes from their calculations. Strength-only reports support scope and gender. Monthly rows include net change. Totals avoid adding class subtotals to division counts, and the trend compares first opening and last closing snapshots. Mixed legacy scope and enhanced criteria are rejected so the effective scope is unambiguous.

Attendance Reports View permits reading personal history. Add is also required to queue, cancel or download a file. `POST /exports/{id}/cancel` cancels queued or running jobs. `GET /exports/{id}/download` returns the stored PDF or workbook while the job is ready and within its seven-day lifetime. The worker exports the full matching register in batches and rechecks the requesting user's permissions and class scope. Download rechecks current scope against the saved class paths and the exported enrollments, including historical placements within the saved dates.

**Daily Strength & Attendance Summary** (`DailyStrengthAttendanceSummary`) and **Daily Strength & Gender Summary** (`DailyStrengthGenderSummary`) use `POST /api/students/attendance/reports/preview`. Pass `reportType`, the same academic scope, one school date in both `startDate` and `endDate`, and preview paging. The response contains `columns`, `rows`, and `totalCount`. The existing exports endpoint accepts the same `reportType` plus format and client key. `EligibleRegister` remains the default for requests that omit `reportType`. History supports each Attendance report type and existing saved jobs.

Daily strength uses dated membership, applicable school days, and submitted roster evidence within authorized class and division paths. The class total includes only divisions in the effective report scope and is followed by the matching division rows. Each eligible enrollment contributes once to Present, Absent, Approved leave, or Unmarked. Draft marks and conflicting observations do not count as submitted attendance. Approved leave excluded from the denominator still contributes to strength. Percentages sum submitted present and denominator credits before division so half days and excused leave preserve the recorded attendance policy. The gender summary uses the same counts and credits by saved gender, with `Not recorded` for missing or invalid values. Existing Records masking rules protect the selected and source profile years during preview, export generation and download.

**Monthly Strength & Attendance Summary** (`MonthlyStrengthAttendanceSummary`) and **Monthly Strength Summary** (`MonthlyStrengthSummary`) accept the natural first and last dates of one calendar month. The server intersects that month with the selected academic year. **Monthly Strength Summary (Date Range)** (`MonthlyStrengthSummaryDateRange`) requires both inclusive dates within the same selected academic year and returns one bucket per calendar month in that range. Monthly requests accept optional `gender` values `Male`, `Female`, `Other`, and `NotRecorded`. Omitting the filter includes all students without reading gender. Filtering by gender applies existing Records demographic masking to both the report and source profile years and requires no separate Records action grant. All three use the existing preview and export endpoints.

Each monthly bucket shows opening and closing eligible headcounts on its first and last applicable school days. Date selection respects published calendars, submitted historical evidence, and school today. Class total rows count distinct students from the included divisions' opening and closing snapshots. When those dates differ, the class row shows the span of the contributing dates and a transfer between two snapshots is counted once. A midmonth entry or exit can contribute attendance during the month and produce a zero opening or closing headcount. Empty and future-only scopes return no rows. The Attendance variant also totals Present, Absent, Approved leave and Unmarked student-days and uses submitted policy credits for attendance percentage. The strength-only variants return endpoint headcounts. Preview and queued PDF/Excel exports use the same projection.

`GET /api/students/attendance/students` accepts optional `includeCumulativeSummary=false` for daily facts without annual reporting.
Omission, null or true retains the existing cumulative response.
The opt-out preserves the daily roster, policy, revisions, daily counts and action capabilities; cumulative-only counters use their unavailable defaults (zero counters, null percentage and provisional).
The query setting is omitted from durable correction request JSON when null, preserving legacy actor/payload retry comparisons.

`GET /api/students/attendance/leaves/status-counts` returns `pendingCount`, `approvedCount` and `rejectedCount` for the same scoped year, search and non-status table criteria as the list.
It ignores the active status, paging and sorting and removes a status column criterion before counting all three groups.
Leave pages return attachment indicators, filenames, and byte sizes. File content is available through the existing scoped `GET /api/students/attendance/leaves/{id}/attachment/download` endpoint under Attendance_LeaveAndAbsent.View.
Updating a pending leave retains its attachment by default. Supply a new file to replace it, or set `removeAttachment` to clear it when submitting without a replacement.
Create, edit, and approve check the student's approved leave against inclusive school-calendar dates. An overlap returns HTTP 400 with `StudentAttendance:OverlappingApprovedLeave` and a message that names the student and gives the conflicting dates.
`POST /api/students/attendance/leaves/{id}/approve` requires Attendance_LeaveAndAbsent.Add, current tenant and student scope, and an authenticated reviewer independent of the saved request creator (including a recorded guardian requester). A self-approval returns HTTP 400 with `StudentAttendance:LeaveSelfApproval` before changing the leave or recording a notification.

Daily saves require current `revision` when a day exists and `rosterRevision` from the roster response.
Daily roster reads check the exact active employee-linked ClassTeacher assignment before loading student identities, directory enrichment or statistics; tenant-wide UserScope alone does not authorize an unassigned class. History rows intersect the existing tenant/year/academic scope with active teacher assignments to the recorded day, so an assignment revocation also removes that history on the next request. Configured database administrators retain their existing data-scope exception and still require View. The workspace uses the same assignment authority.
`submit=false` saves partial drafts; `submit=true` checks the entire eligible roster.
The current school-date register uses the shared active Directory population. Visible students without applicable dated enrollment/placement remain disabled; historical membership and submitted snapshots remain preserved. Workspace count/search/paging precedes class enrichment; name/GR search and exact numeric roll/GR search respect identity masking.
Mark/Submit requires Add, current database identity, academic scope and an exact active ClassTeacher assignment through an active employee's UserId; configured database administrators retain the existing scope exception but still require the action permission. Claims alone and tenant-wide staff scope do not confer administrator or class-teacher authority. The roster exposes `canMark`, `canSubmit` and `canLock`. Lock/Unlock requires Add and the same assigned-class scope; Lock rejects incomplete, stale or credit-correction-required submitted rosters.
`operationId` identifies an actor/payload-specific durable retry, and `correctionReason` supplies observation conflict or correction evidence.
`isPastMarkingCutoff` informs the UI; `canMark` remains the server capability.
`needsCreditCorrection` identifies a submitted row whose approved-leave link or credit now differs from its recorded snapshot. Ordinary saves cannot refresh that row, and Submit checks omitted rows too. A correction request may retain the same Present/Absent mark when this flag is true; it requires a reason and independent office approval even on the same day. All correction requests return Pending and ordinary attendance saves reject changes to previously recorded submitted marks. Pending rows expose canReview for independent authorized office reviewers or admins with the existing scoped action grant. Approval rejects stale recorded credits or changed request-time leave facts.
Correction responses expose `isCreditCorrection` and nullable before/requested present and denominator credits, derived from saved request evidence and policy. The review preview stays pinned when source leave later changes; legacy evidence without recorded credits remains unknown.
The former policy draft, preview, publish and individual-schedule endpoints are removed. New attendance uses fixed default rules; submitted attendance keeps its recorded rule snapshot. Legacy policy and schedule rows remain stored for historical preservation but do not govern new attendance.
Business errors are centralized in `AttendanceOperationErrorCodes` and `AttendancePolicyErrorCodes`, with English attendance localization.
Stale roster/revision, incomplete submission, invalid status/detail, conflicting leave, tenant/scope violations and duplicate retry payloads are rejected atomically.

## Student Profile Academic reads

The following GET routes under `/api/students/records/{studentId}/academic` require
`academicYearId`, Student List View, full Records profile access, and scope to the
saved year, class, and division. Each also requires the existing Academic permission shown.

| Route | Additional permission | Response data |
| --- | --- | --- |
| `timetable` | `Academics.Timetable.TimetableManagement.View` | Published recurring periods for the selected placement, with only approved student electives. |
| `subject-performance` | `Academics.Dashboard.View` | Subject averages and exam counts from released student marks. |
| `learning-tasks`, `learning-tasks/{id}` | `Academics.HomeworkAndAssignment.LearningTasks.View` | Published homework and assignments for the student, with their submission status and student-visible details. |
| `exams`, `exams/{id}` | `Academics.Examination.ScheduleExam.View` | Eligible papers and publication status. Exam detail returns marks only with `Academics.Examination.ResultCreation.View` and a complete, released result. |

Responses use `Result<T>` and identify the requested student, year and availability.
Task and exam lists accept 1-based `pageNumber`, `pageSize` from 1 to 100, `status`,
and optional `subjectId`. Exams also accept `search`. Task lists return a separate
authorized subject filter list. Detail reads enforce the same publication and placement
rules as their lists. Missing enrollment or placement, missing published timetable,
pending elective setup and missing verified exam admission date have distinct availability states.

Historical reads use the saved placement for the selected year. The timetable shows
the recorded published recurring week. Exam eligibility uses the verified admission date
and the selected year's limits. These reads share Academic data and have no write route or migration.

## Student Profile Transport reads

`GET /api/transport/student-profile/{studentId}?academicYearId={guid}` returns a `Result<TransportStudentProfileDto>` for one student and academic year. The controller and application service require `Students.Records.StudentList.View` and `Transport.ApplicationManagement.View`. Records eligibility must be `Full`, the current and selected year identity fields must be visible under the database-resolved role policy, and the requested student/year must be within the caller's scope.

The response includes the effective assignment (or next scheduled assignment), pending or held request, published directional journey schedules, and transport history. When an active assignment has a future replacement, `upcomingAssignment` identifies that replacement separately. Journey schedule times use saved stop/route configuration; `serviceDate` distinguishes future and current journeys. Actual attendance and the recent attendance history require `Transport.Attendance.View` and office authority for the selected year. Actual time/status comes from the stored rider snapshot, never from the scheduled time or a GPS inference. Fee estimate, approved fare snapshot, and Finance sync status require `Finance.Fees.StructureAssign.View`; the profile does not compute or modify Finance dues. The recorded pricing version identifies the approved model and period where available.

The history returns up to 50 assignments and 50 applications in the selected year, plus recorded attendance from its latest 30 calendar dates when authorized. The response includes the academic-year boundaries so an expired year has no active service and the existing history remains visible. Missing configuration and denied optional sections are distinct from no assignment. A published journey without a vehicle is explicitly flagged. Request creation, review, route transfer and stop/service changes continue through the existing Transport application endpoints. A scheduled end is represented by the assignment's `discontinuation` evidence, with Finance details restricted to authorized callers.

`POST /api/transport/student-profile/{studentId}/discontinue/preview` and `POST /api/transport/student-profile/{studentId}/discontinue` require the profile read permissions plus `Transport.ApplicationManagement.Add`, `Finance.Fees.StructureAssign.View`, and `Finance.Fees.StructureAssign.StopOptionalService`. The request identifies the selected academic year and existing assignment, includes `lastServiceDate` (inclusive), a reason and a unique request ID. Confirm requires the server-issued preview token. A fresh server-side calculation verifies the assignment, student scope, dates and Finance evidence before recording the service end and fee disposition. Eligible unpaid installments covering only future service are cancelled. Paid, partly served and protected installments retain their existing evidence and may require Finance review. No automatic refund is created. The response reports the cancellation and retention amounts and counts, eligible confirmation state, and the exclusive effective end date.

## Student Records API families

For a pre-enrollment Student, `PUT /api/students/records/{studentId}/information/general` retains saved RTE, scholarship, caste-certificate, APAAR consent and UDISE evidence. Omitted, blank and masked identity inputs preserve saved identifiers. A new or changed sensitive identifier requires `Students.IdentityCompliance.Add`; a read-authorized caller can echo unchanged APAAR/PEN values. Without Identity Compliance View, ordinary Registration reads and save responses omit the protected numbers and evidence. The dedicated identity-compliance commands retain their own permission and explicit update contract. Operational Student edits still use the Records write guard.

Directory/Profile, Transitions, Guardian Access, App Access and certificate/ID metadata use the shared `Result<T>` envelope. Changes, Duplicates, Reports and photo-upload metadata return their DTO or paged DTO directly. PDF, photo and Excel downloads return file responses. Permission names use the central `Students.Records.*` catalogue. Profile requires `Students.Records.StudentList.View`. Directory search and academic options accept Student List, Student I-Card or Certificates View. Scope and policy masking still apply.

The former Records policy settings GET, roles, draft, preview and publish endpoints are retired. Existing policy storage, effective resolution and frozen request snapshots remain valid. The old certificate editor template GET/PUT and placeholders endpoints are also retired; the versioned certificate-design API owns configuration, and legacy issuance can still read historical saved templates.

The scoped direct multipart `POST /api/students/records/{studentId}/photo` retains the existing Student List Add action and operational Records write guard. It validates the upload, saves a new immutable blob and persists the Student's current photo reference in the upload transaction. Failed storage or reference persistence leaves the previous photo available. Previously saved photo assets remain available to frozen ID-card snapshots and Records photo history; successful replacements change the current reference.

`GET /api/students/records/list/{divisionId}` requires Student List View and division/record scope. The existing `skipCount`, `maxResultCount` and `searchTerm` filters return a paged DTO with a filtered `totalCount`. Search accepts case-insensitive student names (including full names) and legacy numeric GR values for students whose Identity policy permits disclosure. Creation time and student ID define the stable page order. The published academic-year policy (with school-level fallback) and the caller's current database roles determine masking. Identity masking hides identifying fields, including category and photo, and prevents name/GR matches before counting and pagination. Identity or Contact masking hides DOB, derived age, address and contact details. Student ID, placement and roll number remain available within scope.

`GET /api/students/records/changes` accepts optional ISO 8601 `createdFrom` (inclusive) and `createdBefore` (exclusive) bounds on the record's creation timestamp. When supplied together, `createdBefore` must be later than `createdFrom`. Optional `section` selects one record-change section, such as `gr-number` or `family`. `inProgressOnly=true` includes Pending, Approved and Scheduled changes. The authorized query combines these filters before counting and paging. When `studentId`, `section=family`, and `inProgressOnly=true` are supplied together, unmasked list items include `familyEmailRelationships` with the changed relationships from `father`, `mother`, and `guardian`. The list omits addresses and payloads.

Division changes require a writable Student Records profile and active enrollment matching the student's current academic year, class and division. The server derives the preserved roll number, which may be null, and validates destination scope, seats and roll reservations at submission and application. The request uses action `Placement`, section `placement` and `isDivisionChange: true`. Existing changes keep their history and review actions. The generic Changes POST and editable `snapshot/placement` return `Students:Records:PlacementChangeRetired` for placement requests and corrections. New command errors under `Students:Records:` include `DivisionChangeRequiresActiveEnrollment`, `DivisionChangeTargetInvalid`, `DivisionChangeDivisionFull`, and `DivisionChangeRollConflict`. A later conflict appears on the original change with `status: "Conflict"` and `exceptionCode`.

Manual roll corrections require matching active Student and enrollment placement, an assigned positive roll, manual numbering access under the current school rule, and unlocked roll identifiers. The command checks the supplied year, class, division and previous roll in its submission transaction. Action `Placement` uses the school's existing approval policy. The audit uses section `placement` and `isRollNumberChange: true`. Application rechecks the source placement, permissions, lock and number availability and changes the roll in both operational projections. Reusing the same client key and request returns the same change. Only one correction can be open for a student. Student Setup list and detail include `currentEnrollment` when the linked active enrollment still matches the permanent Student and falls inside the caller's live scope. It includes academic year, class and division IDs and labels, roll number, and roll lock status. Numeric roll filters and sorting use this scoped projection when present.

GR requests require independent approval through the existing Records change workflow. They use the school's configured Correction review stages, with the standard admin stage as a fallback when no stages are configured. Only one open GR request per student is allowed. Both modes check permanent and reserved numbers in the published GR uniqueness scope, including equivalent legacy numeric values. Auto uses the shared published GR series and advances its counter only when the approved proposal still matches the next available number at application. Application rechecks scope, the enrollment snapshot and the empty permanent GR fields, and writes the approved value and audit record in one transaction.

| API family | Commands and permissions |
|---|---|
| `/api/students/records/{studentId}/profile` and `/details` | Records.StudentList.View plus tenant/student and historical enrollment scope. Optional `academicYearId` contextualizes placement and visible journey evidence. Profile adds admission/onboarding milestones and actual credential readiness; Details returns structured availability/current section data and frozen submitted Registration sources, original/current typed values, captured/editable field codes and returning differences. Details also returns nullable `studentEmail` from the existing saved student email ownership resolver when the general section is readable. A parent or guardian fallback alone does not qualify. Reads never create custom storage. |
| GET `/api/students/records/{studentId}/details/options` | Record-bound dynamic options query: `submissionId`, `fieldCode`, optional `parentId`, `searchTerm`, `skipCount`, `maxResultCount` (1–21), `selectedIds` (up to 20) and `selectedOnly`. The frozen source determines source kind and academic year. Available choices require Changes.View/Add and an editable field; selected-only labels require Records read and reject search/pagination. All reads enforce source masks, school hierarchy and target sibling Records eligibility/scope/Identity visibility. No Admission.Forms.View grant is required. |
| `/api/students/records/changes/students/{studentId}/snapshot/custom-details` | Existing Changes.View snapshot contract. A `custom-details` request submits `{sources:[{applicationId,formInstanceId,submissionId,values:{FIELD_CODE:typedValue}}]}` with the existing reason, client key and expected snapshot; Changes.Add and the school's Correction approval policy govern application. Unknown/mismatched sources, fields, types, changed hidden fields, stale snapshots and conflicting compatible values fail closed. |
| `/api/students/records/changes/students/{studentId}/snapshot/gr-number` | Active, writable, scoped Records student with a current active enrollment and neither permanent GR field assigned. Requires Changes.View and Changes.Add. Returns `autoGrNumber` or an `autoUnavailableReason` without allocating. A `gr-number` change submits `{mode,grNumber,registerReference?}` with the standard reason, client key and expected snapshot. Mode is `auto` or `manual`; manual requires a verified school-register reference. |
| GET and POST `/api/students/records/changes/students/{studentId}/division-change` | Changes.View and Changes.Add. GET returns `{academicYearId, standardName, divisionId, rollNumber, snapshot, divisions:[{id,name}]}` with alternate divisions in the caller's scope in the student's current class. POST accepts `{divisionId,reason,expectedSnapshot,clientKey}` and returns the unwrapped `StudentRecordChangeDto`. |
| POST `/api/students/records/changes/students/{studentId}/roll-number-change` | Changes.View and Changes.Add. Accepts `{academicYearId,standardId,divisionId,expectedRollNumber,rollNumber,reason,clientKey}` and returns the unwrapped `StudentRecordChangeDto`. |
| GET `/api/students/records/{studentId}/details/form-snapshot` | Records.StudentList.View, Changes.View and Changes.Add; full writable scoped profile required. Returns the existing unwrapped snapshot DTO with `section: registration-form`, hash and safe typed `{sources:[{applicationId,formInstanceId,submissionId,values}...]}` for the retained full Registration forms. |
| PUT `/api/students/records/{studentId}/details/form` | Same existing read/create permissions; body `{clientKey,reason,expectedSnapshot,payload}` using the full form snapshot. Immediately applies one atomic `registration-form` Correction audit, returning the unwrapped `StudentRecordChangeDto` with Applied status. This explicit inline profile command does not run school approval stages; generic section/custom correction requests retain their published approval policy. Immutable submitted answers are never rewritten. |
| Canonical Student document actions | The conventional `StudentDocumentAppService` list, required-status and download actions require Records.StudentList.View; upload requires StudentList.Add and delete requires StudentList.Delete, before scoped storage access. Ordinary uploads keep the existing RegistrationFormIssued/Registration lifecycle restriction. Admissions evidence and Onboarding workflow-document commands retain their separate source owners and action grants. |
| `/api/students/records/transitions` | GET paged cases and `/{id}` under Transitions.View. Historical promotion, renewal and return records remain available for scoped history. |
| Transition requests | POST `/preview`, `/batches`, `/{id}/correct`, `/{id}/approve`, `/{id}/reject`, `/{id}/apply` and `/{id}/cancel` require Transitions.Add. Only School Exit and supported corrections may execute. |
| Other Records surfaces | Directory, profile, changes, historical overrides, duplicate review, documents/IDs, guardian reviews, and reports use their source-owned controllers in `HttpApi/Controllers/Student/Records/`. Existing certificate/ID permission compatibility is preserved. |
| Certificates | Directory requests with `includeActiveStudentList=true` require Certificates.View and include enrolled Student List students without records onboarding; former students retain records eligibility. `academicMediumStageId` filters the academic stage. Directory options expose `stages` under Medium and `stageId` on Classes. Certificate preview, generation, history and downloads accept active scoped students while retaining identity masking and Leaving exit rules. GET `/api/students/records/certificates/batches` accepts `certificateType`, `generatedFrom`, `generatedTo` (offset-bearing timestamps spanning at most 32 days), `skipCount` and `maxResultCount` (1–100). It returns paged generation groups. GET `/batches/{batchId}?certificateType=...` returns the saved certificate snapshots for visible students. Both require Certificates.View. A multi-student generation uses one stable UUID followed by each student UUID as its idempotency key; older independent requests appear as individual groups. |
| Student I-Card | GET `/api/students/records/ids/templates/list` lists saved designs; POST `/templates` creates one, and GET/PUT/DELETE `/templates/{id}` views, edits, or deletes it. The existing GET/PUT `/templates` remains for older clients and addresses the oldest design. List and read require StudentICard.View, create and update require StudentICard.Add, and delete requires StudentICard.Delete. A student can belong to only one saved template in an academic year; creating or updating a template moves selected students from any other template in that year to the saved template. The same student may use a different template in another year. POST `/preview`, `/issue`, and `/export` accept an optional `templateId` to select a saved design; omitted ID uses the oldest design for compatibility. Preview validates up to 100 student IDs; issue creates numbered snapshot cards with an idempotency key; export returns an A4 bulk PDF for up to 100 IDs and requires StudentICard.Add. Deleting a design leaves issued card snapshots intact. Individual PDF requires View; reprint and void require Add. Directory accepts repeated `boardIds`, `mediumIds`, `standardIds` and `divisionIds` query parameters for the multi-select student step; scope and identity masking still apply. |

GET `/api/students/records/ids/history` requires `StudentICard.View` and returns `Result<PagedResultDto<StudentIdCardListItemDto>>`. Required query values are `academicYearId`, `boardId` and `mediumId`; optional `standardId` and `divisionId` refine the current saved Student placement, and a division requires its class. Every selected hierarchy value must belong to its supplied parent and the actor's current scoped options. Historical enrollment membership does not qualify a student. `search` (maximum 150 characters) matches current full student name, current GR number or issued card number. `skipCount` is nonnegative and `maxResultCount` is 1–100. `sorting` accepts `studentName`, `grNumber`, `standardName`, `divisionName`, `cardNumber`, `issuedAt` or `status`, with `asc`/`desc`; a field alone means ascending. Default ordering is `issuedAt desc`; every order uses ascending card ID as its stable tie-breaker. Invalid queries/sorts return `Students:Records:InvalidIdHistoryQuery`/`Students:Records:InvalidIdHistorySort` (HTTP model validation can reject annotated bounds first).

Rows contain only `id`, `studentId`, `studentName`, `grNumber`, `standardName`, `divisionName`, `cardNumber`, `status` and `issuedAt`. The names, GR, class and division describe the current saved Student. Issued, Printed and Voided cards, including cards from older issuance years, remain included when both the current Student year and card year allow Identity visibility. Tenant ownership, active database actor, current Student scope and Full Records eligibility are enforced before count and pagination. Masked or ineligible cards do not contribute to search/count results. This metadata projection never loads frozen student/template JSON or full Student aggregates. Existing per-student history and card-ID PDF/reprint/void endpoints retain their frozen snapshot behavior; no issuance snapshot, permission or migration changes.

I-card designs return `id`, `concurrencyStamp`, and a saved `selection` containing `academicYearId`, `boardIds`, `mediumIds`, `standardIds`, `divisionIds` and `studentIds`. Each array accepts at most 100 distinct, nonempty IDs; selected students require an academic year. Preview does not create or transfer assignments. A missing selection on a legacy design is an empty cohort; omitting or sending null `selection` on an update preserves its stored cohort. An explicit empty selection clears membership only after the same current authority checks as replacement.

Template metadata remains readable with I-card View when a saved cohort is outside the actor's current scope. In that case the server returns `selectionRestricted: true` and `selection: null`, including when stored class/division filters alone are inaccessible. Clients must omit selection for a design-only edit. Explicit cohort replacement, removal and design deletion validate the affected saved and replacement scope, student eligibility and Identity masks; denied writes also withhold opaque saved member IDs from error details. No additional Student List grant is inferred. Transfers are atomic within a Serializable transaction; stale template stamps fail with `Students:Records:IdTemplateConflict`, and a concurrent serialization conflict returns HTTP 409 for a fresh reload. Issued-card responses and PDFs never disclose a template's saved cohort, and template edits/deletion do not rewrite persisted issued snapshots. Apply the existing `20261012060526_AllowMultipleStudentIdCardTemplates` migration before enabling multiple designs on an existing database; it changes only the template tenant index from unique to nonunique.

### Class I-Card assignment

Class assignment uses one saved template per tenant, academic year and class. It applies to newly enrolled students when they enter the current class roster. Existing template selections remain available through their existing API. The new table starts empty. Class assignments resolve the latest saved design when staff preview, export or issue. Issued cards retain their original snapshots. Removing an assignment leaves previous issues available.

All routes below are under `/api/students/records/ids/assignments`. Paged list and roster requests accept `skipCount`, `maxResultCount` (1–100) and `search` (up to 150 characters).

| Route | Permission and behavior |
| --- | --- |
| GET `/` | StudentICard.View. Requires `academicYearId`, `boardId` and `mediumId`. An optional `standardId` narrows the result to that class in the authorized medium. Returns authorized classes, including empty and unassigned classes, with `canManage`, template identity and current rule and template stamps. Search matches class or stage. |
| PUT `/{academicYearId}/{standardId}` | StudentICard.Add and whole-class scope. Accepts `templateId` and `concurrencyStamp` for an existing rule. Omit the stamp for initial assignment. |
| DELETE `/{academicYearId}/{standardId}?concurrencyStamp=...` | StudentICard.Delete and whole-class scope. Requires the current rule stamp. |
| GET `/{academicYearId}/{standardId}/roster` | StudentICard.View. Optional `divisionId` narrows the current class and the caller's scope. Search matches student name, GR number or an exact roll number. Visible rows require active enrollment matching current Student placement, Full Records access and visible Identity fields. `rollNumber` comes from that enrollment when assigned. `hasPhoto` reports profile photo presence, and `hasValidIssuedCard` reports an Issued or Printed card for the selected year. |
| POST `/{academicYearId}/{standardId}/preview` | StudentICard.View. Returns the usual preview envelope. |
| POST `/{academicYearId}/{standardId}/export` | StudentICard.Add. Returns a PDF sheet for printing and accepts optional `cardsPerPage` and `photoEdits`. Defaults to the assigned template's cards-per-page setting. |
| POST `/{academicYearId}/{standardId}/issue` | StudentICard.Add. Returns issued card snapshots. Requires `idempotencyKey` and accepts optional `photoEdits`. An exact batch retry returns its original cards while the scope and stamps are current. A new request rejects if any selected student has a valid same-year card. Void a card before issuing its replacement. |

Roster requests accept up to 20 indexed `columnFilters` alongside search and division. The server applies all criteria before counting and paging the authorized roster. `studentName` and `grNumber` accept case-insensitive `contains`, `equals`, `startsWith` and `endsWith` with a string `value`. GR filters preserve leading zeroes. `rollNumber` accepts `equals`, `greaterThan` and `lessThan` with a numeric string `value`, or inclusive `between` with `min` and `max`. `hasValidIssuedCard` accepts `equals` with `true` or `false`. For example, `columnFilters[0].column=rollNumber&columnFilters[0].operator=between&columnFilters[0].min=10&columnFilters[0].max=20`. Invalid criteria return HTTP 400 with `Students:Records:InvalidIdAssignmentRosterFilter`.

The class document commands accept 1–100 distinct `studentIds`, the rule's `concurrencyStamp` and `templateConcurrencyStamp`. The server resolves the assigned template and rechecks every student against the current scoped roster. A division-only actor can view the class and operate on their eligible students with the appropriate action grant. Changing or removing the whole class rule requires whole-class scope.

Stale rules or studio revisions return HTTP 409 with `Students:Records:IdAssignmentChanged`. A changed roster returns `IdAssignmentRosterChanged`, a valid existing card returns `IdAssignmentAlreadyIssued`, and reusing a batch key with different students, stamps or photo edits returns `IdAssignmentIssueKeyReused` in the same error namespace. Remove or change the template's active class assignments before deleting it. The delete endpoint returns HTTP 409 with `Students:Records:IdTemplateAssigned` while those assignments exist. When deletion succeeds, it retires assignments whose academic placement has been removed in the same transaction.

Batch requests contain one to 100 distinct students, source academic year, stable idempotency key, per-row outcome/reason/effective date, and preview student/enrollment concurrency stamps. Only Withdrawal, Transfer and Graduation are accepted for new School Exit requests. Submission validates stamps and school batch behavior again. Reusing a key for a different request is rejected.

Under HoldAll, an approved or due row blocked by another request or a later effective date in the same batch returns `status: "Held"` and `lastError: "Students:Records:BatchHeld"`. The scheduler excludes blocked Held rows until the batch is eligible. The batch applies in one transaction with authority, scope and owner checks for each row. A failed application rolls back the batch's placement, enrollment and apply events; the failing row enters Exception and eligible siblings remain Held. Existing permissions govern explicit retry.

Registration evidence uses the frozen form version and final submitted snapshot before finalization, never Inquiry answers or current draft values. Original Aadhaar evidence is masked and raw profile-photo payloads are omitted. Current custom storage excludes mapped Student fields; nonmapped catalogue fields and custom questions retain typed values, including false, zero and repeated entries. Unclassified captured data requires Identity, Contact, Guardian, Medical and Bank policy visibility together, under current and source-year policies. Restricted source values, definitions, snapshots and change payload/history are withheld consistently. Correction DTOs add tenant-resolved `requestedByName` and decision `actorName`; missing former actors remain unknown.

Details also returns additive `formSources` for the complete retained Registration schema with safe canonical current values, `formEditableFieldCodes` and `formMaskedFieldCodes`. Legacy `registrationSources` and custom editable/captured codes remain compatible. Mapped fields use their owning section's current/source-year masks; unknown custom fields retain all five groups. Masked form answers are Restricted and uneditable; their original values are likewise redacted. Protected identity numbers, photo/file capabilities, read-only fields and mapped repeatable fields without matching canonical row storage cannot be changed through this command. Split guardian names retain submitted/saved parts while they match the current full name; a later independent full-name change is shown intact rather than guessed into name parts. The form save preserves unrepresented nullable flags, medical/disability details, sibling IDs, placement and protected identifiers; guardian changes retain the existing access-review handoff. A repeated identical client key returns its existing audit; changed payloads conflict, and stale snapshots or any invalid mixed change roll back the entire save.

For an applied Registration revision, each scoped `formSources[].definition` follows its own originating offering and version family. The source's `formVersion` and `formDefinitionId` still identify the submitted Registration. Removed answers the caller may read appear in `previousDetails`. The original authorized answers appear in `submittedDetails`. Built-in parent declarations and consent choices are read-only, and an unanswered attestation appears as Not collected. New fields carry `templateParentAttestation` in form metadata across versions. A manually created field stays editable even when it uses a built-in consent code. Older fields without recorded origin use the exact custom binding, field code and field type to identify template questions. A manually authored legacy field with that identical combination is indistinguishable from the built-in template field. Print signature blocks have no captured answer. `registrationSources` retains the submitted definition and evidence. Inline snapshots include `profileDefinitionId` when the displayed layout differs from the submitted one. Echo that ID in the save payload and in field-option requests for the updated layout.

Full form sources survive promotion and remain visible independently of the selected year context; historical Registration journey evidence retains its existing year filter. File/photo answers use safe read-only attachment markers, including repeated values, to exclude raw binary payloads from the form and its concurrency snapshot. Field masks also redact submitted/current differences and defaults. Identity Compliance read permission governs identity evidence, including PAN. Changed answers, newly visible questions and questions becoming conditionally required are validated per repeated row. Required MultiSelect/AddressGroup answers cannot be empty arrays or objects. Hiding a question retains its current answer and immutable original/history evidence.

Sources include `optionsByField` for selected dynamic labels and eligible editable choices, and `optionsByFieldPath` for repeated row-specific parent choices. Unavailable or restricted selected items receive inactive safe labels while their saved IDs remain unchanged. Dynamic school choices are constrained to the source academic year and current actor hierarchy; these finite catalogues retain the full existing dropdown list. Search/skip/max pagination applies to sibling students, which excludes masked identities before paging. File and photo-format captured fields remain read-only; student photo changes retain the existing Records photo owner. Custom audit payloads, reasons and approval capability are masked when any recorded submission is outside the current actor's readable source set.



Initial Onboarding exposes its school mode on the case DTO. `POST /api/student/onboarding/{id}/roll-preview` requires AllocateIdentifier and accepts `{divisionId?,rollNumber?,rollAssignmentMode?,reason?}`; it returns `{divisionId,schoolAssignmentMode,rollAssignmentMode,proposedRollNumber,rollNumberRuleName,concurrencyStamp}`. Optional `divisionId` previews a selected, unsaved division in the case's intended class, subject to tenant and placement access checks; omission retains the saved placement behavior. Preview resolves the selected division's published rule, locks and available numbers without saving placement, reserving a seat or identifier, or advancing the issued-number cursor. An unlocked roll from another division is not reused; a locked roll remains preserved and must be available in the selected division. The stamp is the saved case's concurrency stamp. Existing placement and identifier save commands remain authoritative and revalidate current availability; preview does not reserve its displayed number. The existing identifiers command retains GR inputs and positive `rollNumber`, adds optional `rollAssignmentMode`, and validates the accepted automatic proposal using the shared owner allocator.

Each placement option returns nullable `grNumberSeriesName` and `rollNumberRuleName` for its own division. Case detail includes nullable `rollNumberRuleName` for the saved division. The names are current published matches. The roll label is empty for fallback numbering and when a previously assigned roll is retained.

School Exit decision commands require `concurrencyStamp`. Correction first supports `previewOnly`; submission uses a reason and idempotency key and returns the new `transitionId`. Case DTO capabilities are derived from state, actual actor/role, permissions, and correction impact; they do not replace server authorization.



Common blocking errors use `Students:Records:*`: `ConfigurationChanged`, `ConcurrencyConflict`, `StaleSnapshot`, `BatchHeld`, `TargetEnrollmentExists`, `AuthorityChanged`, `GuardianAccessReviewRequired`, `FinancialDependency`, and `DownstreamDependency`. Required result/Finance/Library/Transport evidence has distinct readiness codes. Refresh a stale preview or resolve the owning module issue before an explicit retry.

`FinancialPlacementImpactRequired` blocks a same-year class change when Finance already has an assignment. Records does not provide a Finance impact confirmation/reassignment contract; a paid installment is not evidence that old-class fees apply to the proposed class. Same-class division/roll edits remain independent of this class-impact blocker.

## Student Records App Access

| Endpoint | Required permissions | Contract |
| --- | --- | --- |
| GET `/api/students/records/{studentId}/app-access` | `Students.Records.AppAccess.View` | Returns `Result<T>` with `studentId`, `recipients` and newest-first `history`. |
| PUT `/api/students/records/{studentId}/app-access/{recipientKey}` | `Students.Records.AppAccess.View`, `Students.Records.AppAccess.Add` | Accepts `enabled`, `reason` (3–400 characters after trimming) and the recipient's current `concurrencyStamp`. Returns the refreshed workspace in the same envelope. |

Each recipient includes `recipientKey`, `relationship`, optional `displayName`, `status` (`on`, `off` or `not-set-up`), `canUpdate` and `concurrencyStamp`. The workspace includes Student (`self`) and eligible linked `father` and `mother` accounts. History includes `id`, `relationship`, optional `displayName`, `enabled`, `reason`, UTC `changedAt` and optional `changedByName`.

Both operations require an active tenant staff identity, full scoped Records access, visible Student Identity and current active enrollment. A Guardian mask filters parent recipients and their history. Updating the current state is idempotent. A changed stamp or missing recipient returns HTTP 409 with `Students:Records:AppAccessConflict` so the caller can reload. Successful changes apply immediately and save a reason and acting identity in the same transaction. Existing account setup and linked identity management remain with their owners.

The mobile roster at `GET /api/student/onboarding/portal/my-students` returns only children that the signed-in identity can still access. A request for a child excluded by App Access is forbidden. If the last association of a portal-only identity is turned off, its earlier access and refresh tokens are invalidated. An authenticated request with an invalidated access token returns HTTP 401, the header `X-ShikshaMitra-Portal-Session: restricted` and JSON `{"errorCode":"Students.Portal.SessionRestricted"}`. The token endpoint uses the existing generic `invalid_grant` response. Turning access back on allows a fresh sign-in using the existing password.

Onboarding credential recipients expose `appAccessOff`. When it is true, sending or resending login details is disabled for that recipient until access is restored in Student Records.

Apply `20261123064329_AddStudentAppAccess` before deploying these endpoints. It adds the restriction and change-history tables. An active linked account with no restriction starts On.

## Reserved Student identity contract

The reserved GUID is backend-owned and is not accepted by inquiry, applicant-update, form or finalization inputs.
Existing public DTO shapes are unchanged; `StudentId` continues to mean an actual Student, not a reservation.
Finalization may return `Admissions:ReservedStudentIdConflict` if the reserved identity is occupied, including a concurrent finalization; refresh and review the actual linked Student before retrying, and escalate a persistent conflict.
The error does not reveal other-tenant or deleted Student details.
Existing finalization permissions, scope checks, idempotency and onboarding boundaries remain unchanged.

## Permission catalog

Student submodules normally expose `View`, `Add`, and `Delete`. Workflow Builder retains compatibility
`Approve`, `ManageGovernance`, and `Rollback` grants; current direct publication still requires
Workflow Add and does not depend on those retired builder controls.
Module visibility permissions under `ShikshaMitra.Module.Students.*` remain separate and only control whether the corresponding module or submodule is visible.
Student Dashboard live reads require `Students.Dashboard.View`; the legacy Reporting snapshot refresh command requires `Students.Dashboard.Add`.

## Admission Cycle endpoints

Base route: `/api/student/enrollment/admissions/cycles`.

| Method | Route | Permission | Purpose |
|---|---|---|---|
| GET | `/` | `Students.Admissions.View` | Operational cycle lookup with Academic Year, lifecycle, or window filtering |
| GET | `/periods` | `Students.Admissions.View` | Admission Periods list with server-paged search, lifecycle and column criteria |
| GET | `/{id}` | `Students.Admissions.View` | Details with lifecycle, window, schedules, and usage counts |
| GET | `/{id}/impact` | `Students.Admissions.View` | Offering and Application dependency counts |
| GET | `/{id}/history` | `Students.Admissions.View` | Immutable lifecycle/activity history |
| POST | `/` | `Students.Admissions.Add` | Create Draft |
| PUT | `/{id}` | `Students.Admissions.Add` | Edit Draft using concurrency stamp |
| POST | `/{id}/validate` | `Students.Admissions.Add` | Return publish errors and warnings |
| POST | `/{id}/publish` | `Students.Admissions.Add` | Publish a ready Draft |
| POST | `/{id}/reopen` | `Students.Admissions.Add` | Reopen Closed cycle with reason and optional new end date |
| PUT | `/{id}/window` | `Students.Admissions.Add` | Revise Published/Closed dates with reason |
| PUT | `/{id}/schedule` | `Students.Admissions.Add` | Set future publish and/or close action |
| POST | `/clone` | `Students.Admissions.Add` | Create independent Draft copy |
| POST | `/{id}/close` | `Students.Admissions.Delete` | Stop new applications with reason and dependency acknowledgement |
| POST | `/{id}/archive` | `Students.Admissions.Delete` | Archive a Closed cycle with reason |
| DELETE | `/{id}` | `Students.Admissions.Delete` | Delete an unused period after checking linked settings and saved records |

### Admission settings deletion review

`GET /api/student/enrollment/admissions/settings-deletion/{kind}/{id}` returns the named target and its concurrency stamp, eligibility, linked settings in deletion order, and any visible record references. Supported kinds are `cycle`, `form`, `workflow`, `offering`, `public-link`, and `assessment-slot`.

An offering row can include `context` with a `label` and `value` for its admission period when the caller can view that period. This context does not add a deletion dependency. A row blocked by one visible, actionable linked setting names that setting in its reason.

`DELETE` on the same route accepts the current `concurrencyStamp` query parameter and rechecks eligibility before deleting the named setting. The review applies the target's View and Delete permissions and scope. Each linked row's details and action also use that setting's permissions and scope.

Create, draft update, and clone reserve cycle names tenant-wide before writing. Matching ignores case and surrounding spaces, includes archived cycles, and excludes the edited ID. Conflicts return `Admissions.CycleNameAlreadyExists` or `Admissions.ArchivedCycleNameAlreadyExists`.
On create, applications may open on or after the date one calendar year before the selected Academic Year's actual start date, including an opening before the institution date.
On create, the closing date must be on or after both the institution date and the opening date.
`Admissions.CycleWindowDateTooEarly` identifies the applicable earliest date. Draft edits keep unchanged historical dates and reject changed past dates with the same error code.
Window revisions allow past opening and closing dates when the closing date is on or after the opening date and linked offering overrides fit within the revised window.

List results include `status`, computed `windowStatus`, `isAcceptingApplications`, Academic Year
name, schedule timestamps, and usage counts. All action DTOs carry the current concurrency stamp.
The optional `columnFilters` query parameter is a JSON array of `{column,type,value,valueType}`
criteria (at most 20, 12,000 characters). `name` accepts string `contains`, `equals`, `startsWith`
and `endsWith`; `startDate`/`endDate` accept date-only `equals`, `after` and `before` using
`DD-MM-YYYY` or `YYYY-MM-DD`. `linkedOfferingCount`/`applicationCount` accept nonnegative integer
`equals`, `greaterThan`, `lessThan` and inclusive `between` with `{min,max}`. Criteria combine
with AND before counting and paging; counts use the same authorized Offering/Application scope
as the displayed usage values. Lifecycle/window filters retain their scalar parameters.
Invalid fields, operators, values or malformed JSON return `Students:Admissions:InvalidCycleFilter`.
Close, reopen, archive, and window revision require a reason of at most 500 characters. Cycle
description is optional and limited to 1000 characters.

Cycle `startDate`/`endDate` (including clone and window-revision requests) and reopen's nullable
`newEndDate` are calendar dates. ISO date-only and ISO date-time inputs are accepted; when an
offset is present, the written calendar date is retained before any timezone conversion.
Cycle responses emit those boundaries at UTC midnight (`2026-06-01T00:00:00Z` for a submitted
`2026-06-01T00:00:00+05:30`). Only these properties use `AdmissionCalendarDateJsonConverter`;
property-scoped `DisableDateTimeNormalization` prevents ABP from replacing the calendar converter.
Schedule `publishAt`/`closeAt`, response schedule fields and audit timestamps retain normal instant
serialization and UTC scheduling. No global date converter, schema migration or historical date
rewrite is introduced.

Cycle schedule/lifecycle timestamps and history `occurredAt` use the existing PostgreSQL UTC-instant
mapping helper. Parameters remain `timestamptz` with zero offset under legacy Npgsql settings, and
fresh reads retain the same instant as the save response. Calendar window properties do not use
this mapping. Existing timestamp columns and stored values are unchanged; this does not repair
previously mis-stored schedule intentions or alter the global clock/database timezone.

## Offering endpoints

Create, clone and bulk writes retain the requested supported admission Track and EntryMode rather than normalizing them to General/Inquiry.
Routing on an Offering already used by applications remains frozen; an unused Offering retains the routing supplied on update.
Application form references are resolved from the selected workflow's configured Form stages; the caller cannot override an explicit workflow form.
Direct-only writes clear Inquiry form and Inquiry intake-profile references, while Inquiry-compatible offerings retain independent Inquiry form selection and workflow-default fallback.
Bulk `stageId` is optional and each item's actual stage is resolved from its Standard before tenant, hierarchy and UserScope validation.
Uniqueness includes admission Track, so General and RTE may coexist for the same cycle/class/academic scope, but two non-deleted offerings of the same identity and Track are rejected even when inactive.
Offering clone always uses the target cycle window (`useCycleDates=true`, null `openDate`/`closeDate` overrides), without copying or changing the source's custom dates.
Generic create/update/bulk date contracts retain validated custom-date compatibility.

Scoped Offering list/detail and staff Inquiry `capture-catalogue` rows include nullable `unavailableReason`, derived from the existing batched readiness and availability evaluation without additional per-row reads. Archived Inquiry/Registration forms are named with their restore/replacement guidance. Inactive availability takes precedence over configuration blockers; open rows have no unavailable reason. This display field does not change availability or write guards. Anonymous public capture retains its existing sanitized configuration messages.

Fresh special Registration and family matching accept only RTE, Management, or Staff offerings configured for DirectRegistration or retained Both entry.
RTE configuration still requires DirectRegistration, Form entry, no Inquiry stage and no Assessment stage.
General and Inquiry-first offerings reject these special-entry commands with `Admissions.DirectRegistration.EntryNotAllowed`.
New starts and family lookups require active/open/published-ready, current-tenant, accessible offerings.
Parent-only family matching accepts a saved Father/Mother email or mobile, while legacy mobile-only family linking remains compatible without gaining trusted sibling-account provenance.
Ordinary application start still requires Inquiry evidence; the server-internal Records return coordinator and existing applications retain their governed lifecycle.

| Method | Application route suffix | Permission | Contract |
| --- | --- | --- | --- |
| POST | `direct-registration` | `Students.Admissions.Applications.Add` | Applicant and parent identity with a valid email, Offering ID, stable `requestId`, and optional confirmed existing family. New Special Registration rejects a separate-family override and a current-cycle duplicate child. Creates a Registration-first application transactionally. |
| GET | `direct-registration/family-matches?offeringId=...&guardianMobile=...&guardianEmail=...` | `Students.Admissions.Applications.Add` | Matching scoped family identities, visible child names and saved parent candidates for an available special Registration offering. Mobile may be empty when email is supplied. |
| POST | `direct-registration/review` | `Students.Admissions.Applications.Add` | `{admissionOfferingId, applicantName, applicantDateOfBirth, guardianMobile, guardianEmail}` returns `{possibleDuplicate, matches}` in the Inquiry family-match shape. Read-only, with source View and record/Student scope enforced. |

These existing routes are under `/api/student/enrollment/admissions/applications` and enforce the same Start permission on both controller and application service.
The same-request/same-payload retry returns the existing scoped application without creating a second family/applicant; changed identity, offering, or initial counsellor conflicts.
The email requirement applies to new special registrations, including legacy form versions. Same-payload retries of older registrations retain their original contact rules.

### Parent-only sibling selection

Inquiry creation and Direct Registration accept additive `parentRelationship` (`father` or `mother`) and `existingParentApplicantId` alongside `existingFamilyId`.
Staff Inquiry creation and new Special Registration accept `familyLinkOnly: true` with `existingFamilyId` and a visible source child's `existingParentApplicantId`. In this mode `parentRelationship` remains the new child's own captured relationship; no source parent or relationship is selected or copied. The server rechecks matching authored parent contacts, active family/source, source feature View, tenant and record scope. The witness child need not own the matching contact; another visible child in the selected family can supply it. The child's own parent profiles, school-contact selection and authored form values remain authoritative. Its generic contact is stored on that applicant, so later Inquiry, Registration, Applicant profile and Student finalization operations neither read nor modify another child's shared guardian contact. Valid edits to the currently selected structured parent contact update this applicant-only contact, retaining structured-answer precedence over generic aliases; optional structured name/mobile clears do not erase an independently required generic contact. This membership proof grants no parent-account access. A scoped staff Registration draft can reuse compatible saved home-address answers and missing fields for the same verified parent role. Onboarding retains its separate explicit existing-parent confirmation. No shared guardian is created when the selected family's primary guardian is missing. Omitting `familyLinkOnly` retains the legacy saved-parent flow below for compatible clients and governed return paths.

Special Registration review detects a current-cycle student identity collision using normalized full name and date of birth, including a same-name inquiry with missing DOB and a matching family or contact. The write rechecks the collision before creating records, rejects `CreateSeparateFamily` for new special registrations, and uses the shared intake identity fence with public Inquiry to serialize matching identities and contacts. Scope-limited review exposes only permitted sources; a conflicting write returns a generic duplicate error without identifying another record. Matching parent contact alone remains a sibling suggestion. An exact `requestId` replay returns the recorded application; a changed family link, parent contact or child identity conflicts. Existing governed Student Records return behavior is retained.
An existing family in this new flow requires the source applicant and explicit parent relationship; a family ID or matching email alone never grants portal access.
Family match responses add `parents: [{sourceApplicantId,relationship,name,firstName,lastName,email,mobile}]`, `matchByEmail` and `matchByMobile`.
A legacy generic Parent contact has nullable `relationship`; staff must explicitly identify Father or Mother rather than the server guessing.
Legacy mobile-only responses retain the saved primary contact display name, but Guardian/Relative contacts are not promoted into parent candidates.
Inquiry `duplicate-check` limits weak name suggestions to 50 matching applicants in the visible admission cycle, requiring at least three characters for partial-name searches. Short exact names remain supported. Strong phone, parent-contact and exact name/date-of-birth identity matches are evaluated independently of the weak suggestion limit. Inquiry `duplicate-check` additionally accepts up to two `parentContacts: [{relationship,email,mobile}]` for authored Father/Mother fields and returns the same parent candidates on each family match.
Cross-cycle suggestions require a matching saved parent contact and existing admission scope, not a name-only signal.

Pending applicant mother/father contact suggestions compare tenant-keyed lookup values in the database. The encrypted applicant form properties remain the contact source of truth. Contact edits regenerate lookup values on save and caller scope is applied before returning matching family IDs.
Selection rechecks the active family, source applicant visibility, current saved contact and tenant before recording server-owned confirmation on the new applicant.
The selected saved parent profile wins over typed child-form values; shared family contact rows are not overwritten.
When staff confirms a saved Father or Mother by matching mobile during new Special Registration and that parent's saved email is blank, Registration uses the submitted email for this application and its parent recipient. A saved email from another matching family is rejected in this case. The original contact and the saved email used for existing-account proof retain their existing values.
Anonymous public Inquiry rejects trusted existing-parent selection. The signed-in Parent flow above verifies ownership separately and accepts only a child from that account.
Existing duplicate previews, cycle rules, request replay and finalization identity checks remain authoritative; name/date-of-birth similarity alone introduces no new hard identity block.

The staff Inquiry duplicate preview includes visible same-cycle inquiries with an exact normalized student-name match and either the same recorded inquiry mobile or the same applicant date of birth. The additive `existingInquiryMatchesMobile` flag describes the selected inquiry's own mobile, separately from family-level contact matching. Missing dates supply no date match. The preview uses the existing inquiry scope and does not change write validation.

Admission finalization checks possible permanent Student identities across the current tenant. Matching uses the existing normalized-name rules and the applicant birth date before limiting visible candidates. Only matches within the caller's assigned Student scope and visible under the published Records Identity and Contact policy appear in `possibleMatches`. A restricted match produces a generic identity-review readiness message and blocks creation of a new Student until an authorized reviewer resolves the identity. Match IDs, GR numbers and personal details from restricted records are omitted.
Direct Registration retries compare the recorded submitted email/mobile and selected relationship/source to reject changed payloads.
Pending authored parent profiles use bounded pages filtered by tenant and current admission scope before the protected contact projection is decrypted. The server compares normalized Father/Mother contacts and returns matching family IDs; encrypted values are never passed to database JSON functions.
Current Student Father/Mother contacts and ordinary saved primary contacts also use targeted queries; there is no arbitrary pending-applicant ceiling, unrelated JSON-profile materialization, Student aggregate graph or per-child query.
These additive fields use existing audited extra-property storage and require no migration or new permission.

| Method | Route | Permission |
|---|---|---|
| GET | `/api/student/enrollment/admissions/offerings` | `Students.Admissions.Offerings.View` |
| GET | `/api/student/enrollment/admissions/offerings/{id}` | `Students.Admissions.Offerings.View` |
| POST | `/api/student/enrollment/admissions/offerings/cycles/{admissionCycleId}` | `Students.Admissions.Offerings.Add` |
| PUT | `/api/student/enrollment/admissions/offerings/{id}` | `Students.Admissions.Offerings.Add` |
| POST | `/api/student/enrollment/admissions/offerings/{id}/activate` | `Students.Admissions.Offerings.Add` |
| POST | `/api/student/enrollment/admissions/offerings/{id}/deactivate` | `Students.Admissions.Offerings.Delete` |
| DELETE | `/api/student/enrollment/admissions/offerings/{id}` | `Students.Admissions.Offerings.Delete` |
| POST | `/api/student/enrollment/admissions/offerings/{id}/clone` | `Students.Admissions.Offerings.Add` |
| POST | `/api/student/enrollment/admissions/offerings/validate` | `Students.Admissions.Offerings.Add` |
| GET | `/api/student/enrollment/admissions/offerings/{id}/availability` | `Students.Admissions.Offerings.View` |
| POST | `/api/student/enrollment/admissions/offerings/cycles/{admissionCycleId}/bulk` | `Students.Admissions.Offerings.Add` |

The compatibility create route accepts `POST /api/student/enrollment/admissions/offerings?admissionCycleId=...`.

Offering list accepts optional `workflowDefinitionId` to filter linked offerings by the exact saved workflow version before counting and pagination. List rows return the same workflow definition ID as detail rows. Tenant, Offering View permission and academic scope remain authoritative.

Offering list accepts optional `forSpecialRegistration=true`, default false. It filters RTE/Direct and Management-or-Staff/Direct-or-Both before counting, sorting and paging; cycle, type, academic scope, tenant, active/configuration/availability and search filters still apply. This prevents an inquiry-only first page from hiding eligible later rows. Availability filtering and returned status use the institution calendar date (`Asia/Kolkata`), including UTC/IST date boundaries. No permissions or stored routing change.
The read model projects academic identity/name/parent columns as scalars. It does not materialize Board/Medium/Stage/Standard entities and their recursive academic AutoIncludes; returned identities, readiness checks and sort fields are preserved.
The former Offering class-capacity GET/PUT and room-choice endpoints are retired, and Offering detail/availability DTOs no longer include classCapacity. Staff/public Inquiry capture and Registration start do not check room or Seat-pool occupancy. Their existing availability, entry-route, authorization, identity, concurrency and duplicate rules remain authoritative.

## Workflow endpoints

| Method | Route | Permission |
|---|---|---|
| GET/POST | `/api/student/enrollment/admissions/workflows` | Workflow `View` or `Create` |
| GET/PUT/DELETE | `/api/student/enrollment/admissions/workflows/{id}` | Workflow `View`, `Edit`, or `Delete` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/clone` | `Students.Admissions.Workflows.Add` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/new-version` | `Students.Admissions.Workflows.Add` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/validate` | `Students.Admissions.Workflows.Add` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/validate-preview` | `Students.Admissions.Workflows.Add` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/publish` | `Students.Admissions.Workflows.Add` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/governance/publish` | `Students.Admissions.Workflows.Add` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/submit-for-approval` | `Students.Admissions.Workflows.Add` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/approve` | `Students.Admissions.Workflows.Approve` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/reject` | `Students.Admissions.Workflows.Approve` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/rollback-draft` | `Students.Admissions.Workflows.Rollback` |
| POST | `/api/student/enrollment/admissions/workflows/{id}/archive` | `Students.Admissions.Workflows.Delete` |
| GET | `/api/student/enrollment/admissions/workflows/{id}/versions` | `Students.Admissions.Workflows.View` |
| GET | `/api/student/enrollment/admissions/workflows/{id}/governance/history` | `Students.Admissions.Workflows.View` |
| GET/PUT | `/api/student/enrollment/admissions/workflows/governance/settings` | Workflow `View` or `ManageGovernance` |
| GET | `/api/student/enrollment/admissions/workflows/governance/approvers` | `Students.Admissions.Workflows.View` |
| GET | `/api/student/enrollment/admissions/workflows/governance/notifications` | `Students.Admissions.Workflows.View` |
| POST | `/api/student/enrollment/admissions/workflows/governance/notifications/{notificationId}/read` | `Students.Admissions.Workflows.View` |
| GET | `/api/student/enrollment/admissions/workflows/stage-types` | `Students.Admissions.Workflows.View` |

The validation preview accepts `defaultInquiryFormDefinitionId`, `stages`, and `transitions` in the request body and returns the same `AdmissionWorkflowValidationResultDto` as workflow validation.
It validates this supplied graph through the current tenant's existing form, document, assessment and review checks without saving children, changing workflow status, or recording a governance event.

Workflow creation with stages, workflow updates, and publication require exactly one terminal stage. It must be the Admission decision (Approval, `7`) at the unique highest `displayOrder`, with no outgoing transition. Earlier decisions may have outgoing routes. Invalid endings report `Admissions.WorkflowInvalidFinalStage`. An empty create request with no transitions starts Blank workflow setup. Publishing still requires a complete journey.

`POST /workflows/{id}/new-version` allows only one pending version per workflow code. If one exists,
the endpoint returns `Admissions.WorkflowDraftRequired` and includes the existing `DraftId` in the
business error data so clients can direct the user to the draft. Version creation is serialized by
workflow family. Cloning is independent and creates a new code; the default name is `[Name] Copy`,
with an incrementing numeric suffix when that name is already reserved.
Create, clone and rename enforce unique names across independent workflow families in the same
tenant, including draft and archived workflows. Name comparison ignores capitalization and
surrounding whitespace. Conflicts return `Admissions.WorkflowNameAlreadyExists`.

Both workflow publish endpoints execute immediate publication with the existing Workflow Add,
tenant ownership, graph validation and concurrency checks. Stored maker-checker settings do not
block publication. The compatibility governance payload's effective time no longer schedules work;
old schedule rows and audit/notification read endpoints remain available without automatic
publication or new workflow-specific notification delivery. Compatibility approval/settings and
rollback endpoints keep their original permission enforcement and historical data contracts.
Rollback still creates a separate Draft and never rewrites an Offering or Application reference.
Saved workflow validation returns a blocking `Admissions.WorkflowVersionUnchanged` issue when a pending version matches the current Published definition in its family. Both publish endpoints recheck under the workflow publication lock and reject an unchanged version with HTTP 400 and the same error code. The response includes a `Reason` naming the published version. Draft saves and graph-only validation previews remain available.

## Runtime workflow endpoint

`POST /api/student/enrollment/admissions/applications/{id}/workflow/advance` requires `Students.Admissions.Applications.Add`.
The body includes `expectedCurrentStageInstanceId`, a unique `idempotencyKey`, required `concurrencyStamp`, and optional transition, skip, override, reason and `deferFeeCollection` fields.
`deferFeeCollection: true` is accepted only in the active Payment stage with a nonblank reason of at most 512 characters, without skip or override. Retired saved allowCollectionLater settings no longer prohibit it. Deferral uses existing routing/audit and creates no Finance account, assignment, dues or receipt. Ordinary continuation requires a matching saved selection and any confirmed Finance payment or Finance-verified zero payable; historical flags alone are insufficient. Retired Full settings do not enforce a balance threshold.
Admin overrides additionally require `Students.Admissions.Applications.Add`.
The response returns current workflow status, stage timestamps, immutable transition history, and `nextRequiredAction`. The next action is derived from the server stage-type registry and is `null` after the workflow completes.

## Registration print contract

Form read DTOs expose `printSettings`; create/update input accepts it optionally.
The settings object contains nullable `template` (`simple`, `boxed-grid` or `structured-classic`), `layout` (`compact` or `spacious`), `paperSize` (`A4`, `A5`, `LETTER` or `LEGAL`), boolean `showSchoolHeader`, `showPhoto` and `showSignature` flags, and optional typed `advanced` settings.
Legacy templates normalize to Simple with Compact A4 and all three flags enabled; new-client starters explicitly choose Boxed Grid. Template and density remain independent.
Unsupported template/layout/paper values raise the existing `Admissions.FormInvalidDefinition` error before aggregate or metadata changes.
Omitting the settings on an older-client update retains the saved settings; legacy definitions without settings receive defaults.
Omitting only `template` while updating other print settings retains the current saved template.
Omitting `advanced` or sending it as null preserves the saved advanced configuration; sending `{}` explicitly resets it. Nullable child members are omitted from JSON. Advanced groups are `paper`, `border`, `style`, `branding`, `header`, `headerReference`, `photo`, `footer`, `flow`, `sections`, `fields`, `content` and `copies`; no executable content or arbitrary style declarations are accepted.

`advanced.flow.smartPageFitting` and `advanced.sections[code].keepTogether` are optional booleans retained with the form's print settings. Section `startNewPage` and `keepHeading` remain independently configurable. Rendering and page fitting are performed by the frontend PDF generator.

| Advanced setting | Server bounds |
|---|---|
| Page margins / border inset | 5–30 mm / 2–25 mm |
| Body / title font size | 8–14 / 12–24 points |
| Photo width / height | 20–55 mm / 25–70 mm |
| Logo and banner geometry | Position 0–100%; size 5–100%; contained inside the header band |
| `header.layout` geometry | Position 0–100% with finite rectangles contained in the header band. Size is 1–100% for legacy layouts or greater than 0% through 100% with a saved reference frame. |
| `header.layoutFrame` | Optional point-based reference frame for saved positions. Finite `width` and `height` are required (1–1200). Optional `top` and `left` are 0–300. |
| `headerReference` | Optional original header `template`, `layout`, `paperSize`, `orientation`, `margins`, `fontFamily` and `baseSize`. Uses the same supported values and limits as the corresponding print settings. Stored with draft and version metadata. |
| `header.backgroundColor` | Optional six-digit `#RRGGBB` color for the heading information band. |
| `header.backgroundParts` | Optional list of distinct targets: `schoolName`, `address`, `contactDetails`, `title`, `subtitle`, and `admissionDetails`. Omit it for the original heading band. An empty list applies the color to no parts. |
| `header.writingAreas` | Optional entries for `registrationNumber`, `date`, `board`, `class`, and `academicYear`. Each supports integer `widthPercent` (10–100) and `style` (`line` or `boxes`). |
| `header.addressLayout` | Optional `vertical` or `horizontal`. Omission retains the default stacked address rendering. |
| Per-section / per-field maps | Up to 128 / 512 distinct authored codes; codes up to 128 characters |
| Section columns / blank rows / field writing lines | 1–4 / 1–30 / 1–8 |
| Plain instructions and declaration | Up to 2000 characters per translated value |
| `content.translations[language].instructionsHtml` | Optional formatted instructions up to 16,000 characters. The server retains paragraphs, line breaks, lists, and bold, italic and underline formatting, and removes attributes, media, and other markup. An explicit empty string suppresses legacy plain instructions. |
| Titles, captions, signature labels and checklist items | Up to 128 characters; at most 20 checklist items per language |
| `advanced.content.translations[language].customSignatureLabels` | Optional ordered list of up to 4 labels, each up to 128 characters. Empty strings are allowed for draft entries. |
| Translations / colours | Up to 8 valid language codes / `#RRGGBB` |

`advanced.header.layout` optionally maps `logo`, `banner`, `schoolName`, `address`, `phone`, `email`, `website`, `title`, `subtitle`, `board`, `medium`, `class`, `academicYear`, `registrationNumber`, `date` and `photo` to rectangles with `x`, `y`, `width`, `height` and optional `lockAspectRatio`. Map keys are case-sensitive. An omitted layout uses the existing template placements.

Advanced content may include `parentSignatureImage` and `officeSignatureImage` as PNG/JPEG data URIs. Each decoded image is limited to 5 MiB and must match its declared PNG/JPEG signature. Existing newline-separated instructions remain supported when `instructionsHtml` is omitted. Both formats use the same placement and selected section settings.

All placement, alignment, orientation, palette, font, border, spacing, width, answer-style and copy-mode strings are allowlisted. Invalid nested values reject the command before aggregate mutation. Section/field options address authored question codes and do not alter question bindings, values, required rules or Inquiry locks.
Clone/new-version drafts copy the experience metadata, version comparisons report print-setting changes, and Inquiry composition retains the Registration definition's settings.
Frozen application definitions retain the settings captured with that schema.

`GET /api/student/enrollment/admissions/applications/{id}/form` additionally returns `persistedValues: [{ fieldCode, valueJson }]`, copied from stored form-instance answers before editor-prefill projection.
An empty array means no Registration answers have been saved; it must not fall back to suggested editor answers.
The existing `values` and `autoFilledFieldCodes` expose suggestions to staff editors. A confirmed sibling link can fill compatible blank Home address bindings from the source sibling's saved Registration answers if the actor can read that application and the target address agrees. Country, state and city retain their structured values for location fields. A family-only link can also fill missing details for the same captured Father or Mother when the saved contact matches. The draft read writes no answers or audit records. Saved answers and deliberate clears take precedence, and the existing Save persists accepted suggestions to the target draft.
The response still carries the pinned definition/version and separate frozen Inquiry context.
It also exposes the existing application's `applicationNumber` for the printed Registration No. line, without another lookup.
When the pinned print header enables academic details, `printAcademicDetails` returns the requested optional `board`, `medium`, `class` and `academicYear` display names from that authorized application's offering/cycle. One tenant-filtered scalar join supplies them per form read; there is no catalogue endpoint, permission expansion or query on each preview render. With all academic header flags off, the property is omitted and the join is skipped. Missing linked setup data is not replaced with guessed labels.
Application View, tenant and application-scope checks remain unchanged; printing introduces no separate server PDF endpoint or write permission.
An explicit save before printing uses the existing draft-save command and its Add permission/concurrency checks; a print read does not submit or advance the application.

## Application form runtime

Successful application-scoped document, assessment, eligibility, section verification, review, offer, seat, payment and parent-registration mutations advance the existing `concurrencyStamp`, including changes that persist only related records. Commands using an older application stamp return their existing concurrency conflict response. Clients use the latest returned or refreshed stamp for subsequent writes. Read-only requests and accepted idempotent replays preserve the saved version.

Academic choice sources on the existing form `metadata/options` endpoint are `EducationBoards` (no parent), `EducationMediums` (required board `parentId`), `Standards` (optional medium), `StandardsByMedium` (required medium), `StandardsByMediumStage` (required stage), and `DivisionsByStandard` (required class). All require `academicYearId` and use the same tenant/UserScope-filtered Institute Setup hierarchy with GUID values and configured labels. Missing year or required parent returns no choices. These academic reads additionally accept the existing Admission Inquiries View or Admission Applications View permission; other source reads retain Admission Forms View. Public Inquiry resolves academic choices only for the token-authorized offering and validates submitted IDs against it. Known legacy template Class/Division questions resolve effective live sources without modifying published definitions or historical evidence. Portal profile reads resolve only saved academic IDs within the linked student's tenant and year, without exposing a staff catalogue.

`Standards` options additionally include optional `boardId`, `boardLabel`, `mediumId` and `mediumLabel`, derived through the permitted class-to-medium-to-board hierarchy. Legacy single-class questions use this context for separate Board and Medium filters while retaining the class GUID as their answer. Public resolved choices use only the selected offering's tenant-bound hierarchy. Explicit Class selector groups instead save three linked answers: `EducationBoards` → `EducationMediums` with the actual Board field code as `parentField` → `StandardsByMedium` with the actual Medium code. Nonblank linked public answers require a valid parent answer even when the questions are optional; parentless legacy `Standards` remains supported. Explicit groups do not add companion filters. Inquiry source definitions own inherited Registration labels, source descriptors and dependencies; compatible local class-interest slots are reused without replacing the source configuration. Label edits do not change a question's source identity.

Public Inquiry fields add nullable `optionsSourceJson`, retaining the allow-listed academic source descriptor and actual linked parent codes alongside the existing offering-bounded `optionsJson` arrays. This metadata does not expose an anonymous staff catalogue or authorize protected metadata requests. Only an explicitly configured nonblank `parentField` adds a public parent-answer requirement; standalone historical choices retain their offering-bounded membership checks. Older responses without the descriptor and legacy single-Class arrays remain readable.

| Route | Permission | Behavior |
|---|---|---|
| `GET /api/student/enrollment/admissions/applications/{id}/form` | `Students.Admissions.Applications.View` | Returns the pinned form definition/version, instance status, and saved values. |
| `PATCH /api/student/enrollment/admissions/applications/{id}/form-values` | `Students.Admissions.Applications.Add` | Saves a draft with concurrency checking and rejects unknown field codes. |
| `POST /api/student/enrollment/admissions/applications/{id}/submit` | `Students.Admissions.Applications.Add` | Validates visible fields and stores an immutable submission snapshot. |
| `POST /api/student/enrollment/admissions/applications/{id}/form/reopen` | `Students.Admissions.Applications.Add` | Reopens a submitted form for authorized correction and records the event. |
| `GET /api/student/enrollment/admissions/applications/{id}/form/history` | `Students.Admissions.Applications.View` | Returns form creation, draft-save, submission, and reopen history. |

The staff draft form and pre-submission parent Registration context may include `academicYearStartDate` and `minimumAgeYears` from the application's offering and academic year. Staff submission and pre-submission parent hand-in check the visible, editable question mapped to `Applicant.DateOfBirth` against the class minimum on that date and return a DOB field error if the student is underage. Draft saves remain available, and parent correction proposals for submitted applications keep their existing validation.

Published form definitions are immutable versions. Existing applications retain their original `FormDefinitionId` and `FormVersion` when an offering is moved to a later version.

`AdmissionFormDto` and `CreateUpdateAdmissionFormDto` include nullable `coreFieldPolicyVersion`. The server assigns version `1` on creation and new clone/version drafts, persists it in form experience metadata, and restores the saved value on updates and previews of persisted drafts. Omitting or changing the request marker cannot disable a persisted policy. Historical definitions without the marker retain their existing schema contract. Version-1 structural errors use `Admissions.FormInvalidDefinition` with `Errors` entries `Admissions.FormCoreFieldRequired:<binding>` or `Admissions.FormCoreFieldProtected:<binding>`; unsupported versions report `Admissions.FormUnsupportedCoreFieldPolicy`. Inheritance previews report `CoreIdentityRequired` for DOB/Gender without a guaranteed visible editable source. Versioned intake rejects absent/invalid parent email with `Admissions:ApplicationValidationFailed` and `Fields=Guardian.Email`. Offering readiness reports `ApplicationFormIdentityIncomplete` through the existing configuration error collection, without changing authorization grants.

Inquiry and Registration form definitions publish directly from Draft after validation, with the existing form publish permission and concurrency checks. Form create/update do not create an approval state, and the form API no longer exposes submit-for-review, approve, reject, or admin-override review commands. Historical form approval metadata and audit entries remain readable in storage for compatibility but do not gate publication; application decision approvals are separate and unchanged; workflow publication follows the direct command described above.

Choice fields support either static option arrays or an approved source descriptor such as `{ "source": "EducationBoards" }` or `{ "source": "EducationMediums", "parentField": "BOARD_FIELD" }`. Approved source metadata is exposed by `GET /api/student/enrollment/admissions/forms/metadata/data-sources`; tenant-scoped options are read through `GET /api/student/enrollment/admissions/forms/metadata/options?sourceKey=...&parentId=...`. Arbitrary URLs and executable data sources are not accepted, and submission validates selected values against the authoritative source.

Form list, detail, create, and update contracts expose `purpose`; new forms support `Inquiry` or `Registration`, and list requests may filter by purpose. The additive form-purpose migration may have classified earlier test definitions as `Correction` or `Consent`; those values are retained for reading existing records, but new drafts, clones, and versions cannot use them.

`GET /api/student/enrollment/admissions/forms/name-availability?name=...&excludingFormId=...` checks names tenant-wide across Inquiry and Registration, including Archived forms. It compares case-insensitively after trimming outer whitespace and returns `isAvailable`, the conflicting `existingStatus`, and staff-facing guidance. Create, clone, update and restore enforce the same rule; update/restore exclude every version sharing the current form code so a New Version can retain its family name.

The form list also accepts optional `columnFilters`: a JSON array of `{column,type,value,valueType}`
criteria, limited to 20 entries and 12,000 characters. `name` supports case-insensitive string
`contains`, `equals`, `startsWith` and `endsWith` (at most 150 characters). `version` and
`sectionCount` support nonnegative 32-bit integer `equals`, `greaterThan`, `lessThan` and inclusive
`between` with `{min,max}`. Criteria intersect the existing search, status, purpose and version
parameters before counting and paging. Section criteria and displayed section counts use the
same repository scope. Unsupported or malformed criteria return `Students:Admissions:InvalidFormFilter`.

## Admissions list column predicates

List column-filter additions preserve the existing authorization, tenant, academic and lifecycle
scope. Optional `columnFilters` is a bounded JSON array of `{column,type,value,valueType}`
criteria (at most 20 entries / 12,000 characters); supported criteria combine with AND before
result counts and pagination. Existing scalar scope/status inputs continue to intersect them.

| List | Supported column fields |
|---|---|
| Pipeline | `applicantName`, `applicationNumber`, `inquiryNumber`, `standardName`, `contactPhone`, `contactEmail` text predicates |
| Applications | `standardName` text; nullable `decisionEnteredAt` and `lastSavedAt` local-day predicates |
| Admission Stage/workflows | `name` text; `version`/`offeringCount` integer predicates; `lastModificationTime`/nullable `publishedAt` local-day predicates |
| Admission Offering | Displayed name/code fallback `name`; effective calendar `effectiveOpenDate`/`effectiveCloseDate`; `applicationCount` integer predicates; academic/configuration/availability retain their existing scalar parameters |
| Assessment applicants | `applicationNumber`, `className`, displayed `sessionName` text; displayed-attempt `attendance` and `result` enums; progress retains the existing `status` parameter |

Text operators are `contains`, `equals`, `startsWith` and `endsWith`; numeric operators are
`equals`, `greaterThan`, `lessThan` and inclusive `between` with `{min,max}`. Date operators
are `equals`, `before` and `after`. Application/Workflow timestamp criteria include
`startOffsetMinutes` and `endOffsetMinutes` using JavaScript timezone-offset sign, separately
validated at both selected local midnights for DST. They compare against UTC day boundaries;
missing timestamps remain excluded. Offering calendar dates retain date-only semantics.

Inquiry Class additionally accepts `standardName` and `standardNameFilterType` text predicates
through scoped Offerings/Standards. Workflow sorting adds `statusLabel` for displayed-label order
while preserving the legacy numeric `status` sort. Other supported sorts retain stable ID
tie-breakers. Public Inquiry Links remains a full-list endpoint with client filtering; this adds
no paging, mutation, permission or workflow change to that endpoint.

## Assessment endpoints

The route prefix is `/api/student/enrollment/admissions/assessments`.
Responses use the standard `Result<T>` envelope for data and `Result` for successful deletion.
Permission names below use only `Students.Admissions.Assessments.View`, `.Add`, and `.Delete`.

| Method and suffix | Permission | Behavior |
|---|---|---|
| `GET /scopes` | `View` | Scoped offering/stage choices, including versions pinned to existing applications |
| `GET /applicants` | `View` | Paged assessment work queues and session rosters with scoped counts, evidence, blockers and permitted actions |
| `GET /slots` | `View` | School's reusable slot templates with optional name search and paging |
| `POST /slots`, `PUT /slots/{id}` | `View` and `ManageSessions` | Create or edit a reusable time window. Edits require its current concurrency stamp. A duplicate name within the school returns HTTP 409, ignoring capitalization and surrounding spaces |
| `DELETE /slots/{id}?concurrencyStamp=...` | `View` and `Delete` | Soft-delete an unused slot with its current concurrency stamp. Returns HTTP 409 for a missing or stale stamp or when the slot has a linked session |
| `POST /slots/assignments/occupancy` | `View` and `ManageSessions` | Read the booked count for a selected slot, school-local date and room before preview |
| `POST /slots/assignments/preview` | `View` and `ManageSessions` | Preview a dated slot, available room capacity and selected applicants' eligibility |
| `POST /slots/assignments/confirm` | `View`, `ManageSessions`, and `Book` | Atomically assign the selected applicants and reserve or join the room under its existing approval policy |
| `GET /sessions?admissionOfferingId=...&workflowStageDefinitionId=...` | `View` | Scheduled sessions for an offering and managed stage |
| `POST /sessions` | `ManageSessions` | Create a future session |
| `PUT /sessions/{id}` | `ManageSessions` | Update dates, location, name, or capacity before start |
| `POST /sessions/{id}/cancel` | `ManageSessions` | Cancel a session after its bookings are cancelled |
| `GET /applications/{applicationId}/stages/{stageInstanceId}` | `View` | Policy, attempt history, blockers, and permitted action flags |
| `POST /applications/{applicationId}/stages/{stageInstanceId}/attempts` | `Book` | Create an attempt, with a matching session when scheduling is enabled |
| `PUT /attempts/{id}/attendance` | `RecordAttendance` | Record `present` or `absent` |
| `PUT /attempts/{id}/result` | `RecordResults` | Record marks or an unscored passed/failed outcome |
| `PUT /attempts/{id}/result-draft` | `RecordResults` | Save partial subject scores on a pending attempt without completing it |
| `POST /attempts/{id}/review` | `Review` | Approve evidence or return it for correction |
| `POST /attempts/{id}/retake` | `Book` | Permit another attempt within the configured limit |
| `POST /attempts/{id}/cancel` | `Book` | Cancel an unstarted attempt and release its booking |
| `POST /applications/{applicationId}/stages/{stageInstanceId}/waive` | `Waive` | Record an authorized waiver with a reason |

Slot templates contain `name`, `assessmentType` (`exam`, `individualInterview`, or `groupInterview`), and school-local `startsAt` and `endsAt` in `HH:mm`.
Saved templates also return `id`, `concurrencyStamp`, and `canDelete`.
`canDelete` requires the Delete grant and no linked sessions, including historical, canceled, and soft-deleted sessions.
Occupancy takes `slotId`, `date` (`YYYY-MM-DD`), `roomId`, and selected `stageInstanceIds`. For interviews, occupancy is available before an interviewer is selected.
It validates the school's slot and room, access to the selected applicants' current stages, and access to every offering linked to any matching active session. The response payload is `{ "bookedCount": number }` and returns zero when the valid selection has no matching active session. Preview and confirmation apply capacity, eligibility, and scheduling rules.
Assignment preview takes `slotId`, `date` (`YYYY-MM-DD`), `roomId`, `interviewerId` for either interview type, and selected `stageInstanceIds`. It returns the shared booking preview with the actual dated `scheduledStartsAt` and `scheduledEndsAt`.
Confirm replaces stage IDs with the previewed booking records and adds `previewFingerprint` and `idempotencyKey`. The returned dated assignment carries `slotTemplateId`; legacy dated sessions may have no template.

Workflow stage metadata advertises `assessment` in `SupportedConfiguration` and runtime stage DTOs expose `AssessmentEnabled`.
Scope choices also include optional `offeringCode` and `workflowName` for readable disambiguation of offerings and pinned workflow versions; these labels reuse already-loaded records and do not affect identity or authorization.
The configuration shape is `{ "assessment": { "version": 1, "enabled": true, "schedulingEnabled": false, "attendanceRequired": false, "scoringEnabled": true, "totalMarks": 100, "passingMarks": 40, "reviewRequired": false, "maxAttempts": 1 } }`.
Version 1 supports 1 to 10 attempts and positive total marks up to 10000, with passing marks between zero and the total.
Attendance can also be required in result-only mode.

Version 2 adds `scoringMode: "total" | "subjects"` and `classProfiles`.
Each profile contains `id`, `name`, `boardId`, `mediumId`, `standardIds`, `passRule` (`overall`, `everySubject`, `both`), `passingMarks` and `subjects`.
Each subject contains a stable `code`, nullable Academic `subjectId`, frozen `name`, `totalMarks` and nullable `passingMarks`; per-subject rules require every subject threshold.
Assessment configuration accepts up to 64,000 characters; other stage configuration retains its existing 8,000-character bound.
`GET /api/student/enrollment/admissions/workflows/assessment-catalog` requires Workflow View and returns tenant/user-scoped `classes` with Board, Medium and year context, and active Medium `subjects` with `assignedStandardIds` suggestions.
No Academic module permission or published class assignment is required to select an active Medium subject.
An Offering without one matching class profile fails readiness validation.

Subject result draft and final requests use `{ concurrencyStamp, notes?, subjectScores: [{ code, marks: number | null }] }`.
Drafts may omit subjects or leave null marks; final writes require all configured scores within their frozen maxima.
The server derives total and passed/failed; caller totals or outcomes cannot override subject rules.
The assessment and attempt DTOs expose `effectiveProfile`; attempts include `subjectScores`, and the summary includes `canSaveResultDraft` and `canSubmitResult`.
These flags retain the existing session, attendance, action and scope checks.

Session input requires offering/stage identifiers, name, ISO date-times, location, and capacity from 1 to 10000.
Session update/cancellation requires the session concurrency stamp.
Attempt creation and stage waiver require the application stamp returned in the assessment summary.
A completed passing attempt disables `canWaive` for its stage. The waiver command rechecks saved attempts before making any changes.
Other attempt mutations require that attempt's concurrency stamp.
Review uses `approved: false` plus notes to request correction, and waiver uses `reason`.
Attempt mutations return the refreshed assessment summary.

The applicant workbench accepts optional `admissionOfferingId` and `workflowStageDefinitionId`; other filters are `sessionId`, `search` (name/application number), and `queue` (`toBook`, `attendance`, `result`, `ready`, `attention`, `completed`). It accepts `skipCount`, `maxResultCount` (1-1000), and allow-listed `sorting` (`applicantName`, `applicationNumber`, `sessionStartsAt`, `enteredAt`, with optional `asc`/`desc`). The result contains `totalCount`, paged `items`, and `counts`; counts honor offering, workflow version, session, academic authorization and search before the queue/page filter. Each row contains application/stage identity and the same assessment summary as the individual read. Active stages without attempts are included; completed stage history remains readable. For active stages, a selected session roster requires the latest non-cancelled attempt to belong to that session, so a retake booked elsewhere is excluded from the old session's actionable roster. Inactive/completed stages retain historical non-cancelled bookings to the selected session; their actions are disabled.

The additive `status` filter accepts `pending`, `ongoing` or `complete`. Responses include `statusCounts` (all three statuses plus `all`), each item's `status` and actual `className`; scopes also expose `className`. Counts use the authorized academic/session/search/column-filter context before progress-status filtering and pagination. Unbooked/retake or future appointments are Pending; started and ended-but-unrecorded assessments, required missing attendance, and legacy pending review are Ongoing. Complete requires the appointment end and a finalized result (including zero marks); scored passed/failed results require numeric marks. Qualitative results and absence need no fabricated marks, and waiver completes immediately. Individual interview slot times override the session window. Status is independent of legacy `queue` routing readiness and does not advance a stage; existing Continue permissions, evidence and route gates still apply. No schema migration is required.

Rows additionally expose `displayStatus` (`notBooked`, `scheduled`, `attendancePending`, `resultPending`, `reviewPending`, `ongoing`, `passed`, `failed`, `absent`, `waived`, `retakeRequired`) and `displayAttendance` (`pending`, `present`, `absent`, `notMarked`, `notRequired`, `notApplicable`). One projection supplies these cells, progress groups and column-filter values from the displayed attempt's frozen policy. Waiver/unrequired attendance substitutes Not required only for unrecorded attendance; stored attendance is never overwritten. `columnFilters` accepts exact enum `status` and these Attendance values; legacy `result` criteria remain accepted for older clients. Exact Status filtering is distinct from the top-level progress `status` query parameter. Selected-session history keeps the same displayed-attempt projection.


`ready` means completed evidence has an eligible route under the existing workflow rules, independently of the caller's advance permission. Failed/absent results without an explicit matching route remain `attention`. Independent result review is disabled in new saved Assessment policies; the frontend does not expose a Review queue or result-review action. Result-only attempts use `toBook` for the initial start action. Classification batches scoped candidates, latest non-cancelled attempts, grouped attempt counts, sessions and route facts without per-application queries. Complete history and action DTOs are expanded only for the requested page. Configured JSON routes still require candidate classification before queue pagination, so memory/CPU scale with the authorized Offering/stage/search population. This is a workbench query, not a tenant-wide reporting export; concurrent production load and very large scopes require separate staging acceptance.

### Shared school sessions and confirmed booking

The combined applicant query now permits omitted Offering/stage filters. It also accepts `academicYearId`, `boardId`, `mediumId`, `standardId`, and `standardIds` (CSV GUIDs, maximum 20, intersected with the other academic filters). Rows include Offering/stage identity, Offering name, workflow version and individual appointment times while preserving pinned policies and scoped history.

New session input adds `scopes: [{ admissionOfferingId, workflowStageDefinitionId }]` (1-20 distinct pairs), `sessionType` (`exam`, `individualInterview`, `groupInterview`), Institute `roomId`, Employee `interviewerId` for interviews, and individual `slotDurationMinutes` (5-180) / `breakMinutes` (0-60). Online assessments remain outside the contract. Exam/group capacity cannot exceed usable room seats; individual capacity counts sequential derived appointments. Legacy single-scope sessions remain readable/bookable through the existing API; editing one with an Institute room adopts its original scope and preserves booked attempts/history.

| Endpoint suffix under the Assessments API | Permission and contract |
| --- | --- |
| `GET session-resources` | ManageSessions; tenant room/building/floor/capacity plus initial 50 active scoped Employee choices |
| `GET interviewers?search=...` | ManageSessions; employee-first searchable staff choices, maximum 50 |
| `GET sessions/workbench` / `GET sessions/{id}` | View; combined server-paged/sorted sessions (page maximum 200), or direct scoped lookup |
| `GET sessions/{id}/slots` | Book; free individual appointment times without applicant-private data |
| `POST sessions/preview` | ManageSessions; `{ session, sessionId?, sessionConcurrencyStamp?, skipCount, maxResultCount, search?, stageInstanceIds? }`; paged candidates plus independent proposed bookings (up to 200), availability and fingerprint. Optional `stageInstanceIds` accepts 1–200 distinct non-empty IDs and intersects the authorized eligible stages before pupil deduplication and interview proposals; omission retains the existing combined preview. It never expands authorization or books additional applicants. |
| `POST sessions/confirm` | ManageSessions plus Book when candidates are selected; `{ session, sessionId?, sessionConcurrencyStamp?, idempotencyKey, previewFingerprint, bookings }`; atomic creation/reservation/booking or additional booking of an existing session |

Confirmation rechecks eligibility, application versions, room/interviewer conflicts, shared seats and exact free interview slots. Admissions assessment preview, creation, booking, rescheduling and linked room approval are independent of Academic Calendar holidays, vacations and emergency-closure dates. Physical maintenance blocks, existing room reservations, timetable occupations, interviewer conflicts and room approval still apply. Ordinary Academic room bookings retain their calendar checks; clients cannot disable those checks through the public booking DTO. Durable receipts bind retries to actor and payload; later arrivals are never implicitly booked. Preview excludes conflicting appointments and proposes one application per pupil. Reservation dates/times use the existing India school-day timezone; cross-school-day sessions are rejected. Pending room approval holds bookings but blocks attendance/results. Direct generic room edits/cancellation of a live assessment reservation are rejected with guidance to Assessments; rescheduling replaces the reservation through the existing approval path. Session cancellation with `cancelPendingBookings: true` requires ManageSessions and Book and atomically cancels only unstarted pending attempts before releasing the room. Booked individual interviews cannot silently change slot layout. Partial-scope readers receive only authorized links and `canManage: false`; whole-session management requires every linked Offering. Missing attendance remains pending.

Available condition facts are `assessment.outcome`, `assessment.marks`, `assessment.attemptNumber`, `assessment.attendance`, and `assessment.reviewed`.
Current configured results become authoritative without a separate result-review step.
Negative outcome routes must contain a matching `Equals` or array-valued `In` condition on `assessment.outcome` and satisfy the complete route expression.
Unknown policy versions, stale stamps, unavailable capacity, missing evidence, and missing negative-outcome routes are rejected using `Admissions:Assessment:*` error codes.

## Inquiry management APIs

Inquiry list and detail return `boardId`, `mediumId` and `standardId` from the linked offering when available. Clients use these identifiers to carry the record's academic scope into the Pipeline after starting an application. The list projects the identifiers in its existing batched offering lookup.

`POST /api/student/enrollment/admissions/inquiries/{id}/confirm-family` uses the existing Inquiries Add/Manage action at HTTP, app-service and command boundaries. Input contains `existingFamilyId`, `existingParentApplicantId`, explicit `parentRelationship` (`father`/`mother`) and target `concurrencyStamp`; the response is the current Inquiry with `siblingFamilyConfirmed`. Source reads additionally require source feature View and current scope. New confirmation is limited to a pending target with its own active, untouched admission identity and exclusive original family. Existing Application, Student, Onboarding, account or Finance evidence blocks reassignment; a matching source parent's existing account does not. Exact persisted same-family/source/role retries do not recopy data or add audit; stale or conflicting new intent is rejected. Captured Inquiry schema/answers, reserved identity and shared source/guardian/accounts remain unchanged. Source/target Applicant locks precede the Inquiry lock, and source mutation matching shares that fence with existing Add sibling and Direct Registration.

For sibling membership without replacing the pending child's parent details, send `familyLinkOnly: true`, the selected `existingFamilyId`, a visible child witness as `existingParentApplicantId`, and the target `concurrencyStamp`; omit `parentRelationship`. The same pending-identity and downstream-evidence fences apply to a new family assignment. Existing same-family requests revalidate target/source scope and active membership and then return without mutation or another audit, including retries with the original browser stamp. Parent roles, both parent profiles, school-contact responsibility and captured Inquiry answers remain unchanged. Applicant-only contact snapshots protect subsequent reads/edits and Registration/Student handoff from the shared family guardian. Family-only confirmation is stored separately from `SiblingParentConfirmation` and cannot authorize portal-account reuse or account changes. Staff Registration prefill is limited to the scoped draft behavior described above. Old saved-parent requests and their exact retry behavior remain compatible.

Inquiry detail/list adds `hasLinkedSiblings`, computed from other active applicants in the same family visible in the caller's current admission scope. Both children can therefore display linked membership. This informational flag is independent of the legacy `siblingFamilyConfirmed` parent-account proof and grants no authority. No historical parent/profile repair or data migration is performed.

Inquiry list adds `hasPossibleSiblingMatch` for a pending, unlinked child with another accessible active child's matching saved parent mobile/email.
The read batches contacts for the current page and excludes self, existing Student targets and transferred cases.
An explicitly selected main Guardian does not supply a generic parent-match contact; explicit Father/Mother fields and older unknown-role contacts retain their matching behavior.
`GET /api/student/enrollment/admissions/inquiries/{id}/sibling-matches` requires Inquiry View at HTTP and application boundaries and returns `{inquiry,matches}` with the current Inquiry concurrency stamp and existing duplicate-match DTO rows.
Confirmed membership returns the accessible same-family children with `canLinkFamily=false`; every confirmed match contains the same parent snapshots aggregated from accessible active family children, including the current child.
Candidate reads require current tenant/record scope; application-only sources additionally require Application View, and linked Student identities must pass the same exact Student-scope check used by confirmation.
The linked indicator applies that Student gate too, so a hidden Student cannot supply a parent snapshot or membership signal.
Saved contact matches are suggestions until the existing explicit family-only confirmation; reversed already-same-family requests remain idempotent and preserve contacts, form answers, parent/account proofs and audit history.
Same normalized child names with equal or missing dates of birth are excluded as duplicate identities; different recorded birth dates remain distinguishable.
New family-only confirmation rechecks that identity rule and the existing cycle duplicate guard before changing membership, returning `Admissions.InquiryDuplicateStudent` for a duplicate child.

The existing inquiry capture-context response includes nullable `academicYearStartDate` (a calendar date) and `minimumAgeYears`. After the offering scope check, these are read from its cycle's Academic Year and its Standard's existing `AgeLowerLimit`; non-positive minima return null. Clients use them for advisory DOB age feedback in inquiry create/edit. This does not add inquiry validation, change workflow eligibility policies, require Institute Setup permissions, or introduce persisted settings/migrations.

The inquiry collection route prefix is `/api/student/enrollment/admissions/inquiries`.

Inquiry list and CSV export use case-insensitive text search and name, inquiry-number and email filters. Inquiry list and CSV export accept optional `creationTimeFrom` (`CreationTimeFrom`, inclusive) and `creationTimeBefore` (`CreationTimeBefore`, exclusive) ISO 8601 UTC timestamps against the saved Inquiry `CreationTime`.
Each omitted bound leaves that side open; omitting both retains existing list behavior.
When both bounds are supplied, an equal or earlier upper bound is rejected with `Admissions:Inquiry:InvalidInput`.
The shared tenant- and scope-constrained query applies these bounds before counting and paging; CSV export uses the same filtered population without page truncation.
Existing permissions and other filters remain authoritative, and no schema migration is required.

Inquiry publication requires explicit, required, editable, reachable Student name and coherent primary adult name/mobile mappings. New builder defaults add the configured **Primary contact** question (`Inquiry.ParentRelationship`) with Father/Mother/Guardian choices; Guardian requires the generic primary name/mobile slots. Draft saves remain available while incomplete. Writable full-name and split-name identity mappings cannot be mixed; read-only Registration full-name context remains allowed. Legacy single bound Father/Mother paths and safe code aliases remain readable without runtime question injection. Existing captured roles/read-only contacts protect edits; shared phone/name values never establish role or sibling-account provenance.

Inquiry detail adds `primaryContactRelationship` and `guardianResponsibilityConfirmed`. Staff create/edit and Direct Registration accept an affirmative `guardianResponsibilityConfirmed`; successful new Guardian responsibility choices record actor/time separately from account proof. `parentRelationship` remains Father/Mother-only for sibling matching and is not widened to Guardian. Public Guardian intake is pending staff confirmation and cannot qualify/start/finalize before review; anonymous bodies cannot establish trusted confirmation. Newly choosing a legacy `familyContacts.mainContactRelationship=guardian` follows the same staff rule, while saved Guardian selections remain grandfathered.

Public Inquiry form fields expose binding metadata and step visibility with their configured questions. The response no longer appends synthetic `PUBLIC_*` identity fields. Public submission resolves configured identity on the server and retains link-owned source attribution; it does not gain staff-confirmed parent-account or sibling provenance. Duplicate match results optionally include `existingInquiryAdmissionCycleId`; a visible current-cycle inquiry is selected before older references for the same applicant. Existing scopes, permissions and explicit family confirmation remain authoritative.

Anonymous public inquiry submissions accept the existing inquiry payload with consent and a valid public link. Verified-parent context and submissions require authenticated parent identity and server-side family membership checks. Request IDs and duplicate detection protect repeated submissions. Both public submission routes retain the link-wide and visitor rate limits, and public context reads retain their read rate limit.

Inquiry publication requires explicit `System` connections for minimum identity: Text for names, Phone for mobile and bounded Select choices for the primary role. Custom or alias-only identity questions cannot satisfy or shadow publication mappings. A safe required generic primary pair owns selected-adult name/mobile; otherwise a selected structured path must supply a coherent pair. The visible selected-role email owns its value, including an explicit clear; hidden/opposite-role fields never replace the generic email. New semantically duplicated primary-email questions are rejected unless conditions separate the owners. Runtime legacy aliases and pinned published definitions remain supported without rewriting bindings on read. Failed publication leaves the draft unchanged. System-bound Gender options must match the current backend values; custom survey choices retain their own semantics.

Existing partial published definitions retain each explicitly bound primary contact value without joining different people. A missing name question can use a saved parent's name only after the existing sibling family/role/contact/scope verification; an explicitly blank name question is still rejected. On same-Offering edits, an absent contact question preserves the saved guardian value only when the configured and captured roles agree. Changed Offerings, missing selector decisions, opposite roles and explicit blanks do not receive that fallback. Custom question labels never establish identity bindings; actual student name, parent name and mobile remain mandatory.

Inquiry detail includes nullable `parentRelationship` from the applicant's captured Father/Mother role. It is independent of `mainSchoolContact` and remains null when no role was captured; clients must not infer it from a shared mobile number. Legacy identity field codes remain supported, but an explicit known binding for another person cannot override the supplied primary contact through an alias.

| Method | Route | Permission | Purpose |
| --- | --- | --- | --- |
| `GET` | none | `Students.Admissions.Inquiries.View` | Page and server-sort the CRM queue; filters include cycle, offering, status, source, `assignedCounsellorId`, `isAssigned`, `workQueue`, and search |
| `GET` | `export` | `Students.Admissions.Inquiries.View` | Export the complete filtered/sorted queue as injection-safe UTF-8 CSV, capped at 50,000 rows |
| `GET` | `{inquiryId}` | `Students.Admissions.Inquiries.View` | Read one scoped inquiry, including language and concurrency stamp |
| `GET` | `{inquiryId}/timeline` | `Students.Admissions.Inquiries.View` | Read up to 200 most recent inquiry audit and communication activities, including optional `metadataJson` for distinguishing form edits from status-only changes |
| `PUT` | `{inquiryId}` | `Students.Admissions.Inquiries.Manage` | Update pre-application identity, contact, source, and preferred language using the concurrency stamp |
| `GET` | `counsellors` | `Students.Admissions.Inquiries.Assign` | Find up to 50 active counsellors; an optional `admissionOfferingId` limits results to staff with access to that offering |
| `POST` | `{inquiryId}/assign` | `Students.Admissions.Inquiries.Assign` | Assign manually or through the configured candidate pool after rechecking active status and offering scope |
| `POST` | `bulk/assign` | `Students.Admissions.Inquiries.Assign` | Atomically apply one validated assignment to up to 100 scoped inquiries |
| `POST` | `{inquiryId}/communications` | `Students.Admissions.Inquiries.Manage` plus Communication permissions | Create a family-facing Communication campaign linked to the inquiry; `Communication.Campaigns.Add` is always required and `Communication.Campaigns.Send` is additionally required for immediate delivery |
| `POST` | `duplicate-check` | `Students.Admissions.Inquiries.Manage` | Find current-cycle duplicate signals and saved-parent email/mobile family matches visible in staff scope across admission cycles before creation |

`isAssigned=false` is the authoritative Unassigned queue. Combining `isAssigned=true` with `assignedCounsellorId` produces a specific counsellor queue without loading and filtering all inquiries in the browser.

`workQueue` is server-filtered before counting and paging: `1` Overdue, `2` Needs first contact, `3` Needs qualification, and `4` Open follow-ups. List rows include cycle/offering labels, assigned-counsellor name, management state, optional SLA deadlines, qualification outcome, next scheduled follow-up, open-follow-up count, and overdue flags so clients do not issue one management request per row.

Inquiry communications accept WhatsApp, SMS, and Email only. Email requires both an inquiry email address and a subject. The command creates an explicit one-recipient Communication campaign with Student source metadata, preferred language, and the cycle's academic year. Provider availability, consent, approval, delivery attempts, retries, and usage remain owned by the Communication module. A failed immediate publish returns the preserved draft plus `deliveryErrorCode`; the CRM does not hide the failed handoff or create parallel delivery records. Scheduling is intentionally absent until the Communication publisher supports scheduled execution end to end.

The route prefix is `/api/student/enrollment/admissions/inquiries/{inquiryId}/management`.

| Method | Route suffix | Permission | Purpose |
| --- | --- | --- | --- |
| `GET` | none | `Students.Admissions.Inquiries.View` | Read safe policy, deadlines, blockers, capabilities, qualification, follow-ups, notes and offset-safe `nextReminderAt` |
| `POST` | `contact` | `Students.Admissions.Inquiries.Manage` | Record a structured contact channel, direction, outcome, and note; advance contact readiness |
| `POST` | `follow-up-notes` | `Students.Admissions.Inquiries.Manage` | Atomically record a note and inquiry status, clear previous open reminders and optionally create the replacement reminder |
| `POST` | `follow-ups` | `Students.Admissions.Inquiries.Manage` | Schedule a bounded future follow-up |
| `POST` | `follow-ups/{followUpId}/complete` | `Students.Admissions.Inquiries.Manage` | Complete an open follow-up with an optional note |
| `POST` | `follow-ups/{followUpId}/cancel` | `Students.Admissions.Inquiries.Manage` | Cancel an open follow-up with a reason |
| `POST` | `qualification` | `Students.Admissions.Inquiries.Manage` | Record a checklist-backed qualification outcome and standard closure code when closed |
| `POST` | `reopen` | `Students.Admissions.Inquiries.Manage` | Reopen a non-converted qualification with a reason |

Workflow setup continues to use `GET /api/student/enrollment/admissions/inquiry-settings/counsellors` with workflow view permission. Runtime assignment uses the inquiry collection `counsellors` route with the dedicated Inquiry Assign permission.
Every management command requires the current management concurrency stamp.
`follow-up-notes` additionally requires the inquiry's current `inquiryConcurrencyStamp`, a trimmed nonblank `note` of at most 500 characters and `status` exactly `0` (Pending), `2` (Interested) or `6` (Not interested).
Pending and Interested require an offset-bearing `reminderAt` strictly in the future and within one year, validated against the UTC clock instant.
Not interested ignores any supplied reminder and clears open reminders without creating another.
Scope, actor restrictions, both stamps, locked/duplicate state and counsellor eligibility are checked before mutation.
Replacement cancels prior Scheduled reminders with an audited superseded/closure reason and preserves their history; an existing maximum-open limit does not block this replacement, while the general schedule endpoint retains its limit.
The status, note and reminder changes commit in one transactional unit of work; first Interested retains the existing qualification-email intent guard.
The response contains `notes: [{id,occurredAt,note,status,reminderAt,authorName}]`; older notes without a recorded status expose null, and automated reminder cancellations do not create staff-note cards.
`nextReminderAt` uses the original offset snapshot only when activity metadata identifies the exact active task, then falls back to UTC normalization for older tasks without that evidence.
New note metadata includes `followUpId`; `ScheduledAt` binds through a field-level timezone-aware converter, with no global clock change or rewrite of existing persisted tasks.
Internal policy snapshot JSON and qualification-answer JSON are never returned directly.
Create Inquiry accepts `duplicateOverrideReason`; enabled policies can block duplicates or require this reason when staff explicitly create a separate family.
Legacy `existingFamilyId` without parent-flow fields still requires an active, admission-scope-visible family and a matching primary guardian mobile.
The explicit Father/Mother sibling flow instead uses the server-resolved saved parent candidate described above; same email with a changed mobile requires staff confirmation.
Duplicate-check marks eligible results with `canLinkFamily`, but creation rechecks the family and selected source rather than trusting a preview flag.
Name-only duplicate signals remain within the requested cycle.

## Applicant 360 APIs

The Applicant 360 route prefix is `/api/student/enrollment/admissions/applicants`.

| Method | Route | Permission | Purpose |
| --- | --- | --- | --- |
| `GET` | `{applicantId}` | `Students.Admissions.Applicants.View` | Read the applicant, family, primary guardian, applications, ordered workflow stages, recent activity, and staff notes as one workspace response |
| `PUT` | `{applicantId}/profile` | `Students.Admissions.Applicants.Add` | Correct the applicant identity before enrollment or finalization locks the Admissions copy |
| `GET` | `{applicantId}/activities` | `Students.Admissions.Applicants.View` | Read the 200 most recent applicant activities, newest first |
| `GET` | `{applicantId}/notes` | `Students.Admissions.Applicants.View` | Read internal staff notes, newest first |
| `POST` | `{applicantId}/notes` | `Students.Admissions.Applicants.Add` | Add an internal staff note and append the related activity |
| `PUT` | `{applicantId}/notes/{noteId}` | `Students.Admissions.Applicants.Add` | Update a note that belongs to the same applicant and append the related activity |

Application rows include creation, last-save, and submission times. Each workflow stage includes `EnteredAt` and `CompletedAt`, allowing the client to explain the current admission position without reconstructing timestamps from activity text. The activity cap is applied in the database query so the Applicant 360 response remains bounded for long-running schools.

## List conventions

The list supports server-side search, paging, sorting, academic hierarchy filters, active state, availability, and configuration status.
List rows return display names, effective dates, workflow version, application count, and action capability flags.
Detail responses add override dates, definition references, readiness errors, audit fields, and the concurrency stamp.

## Command conventions

Update bodies include `ConcurrencyStamp`.
Activate, deactivate, and delete receive `concurrencyStamp` as a query parameter.
Active state cannot be changed through ordinary update; callers must use the explicit state command.
Bulk creation previews every row and commits all rows in one unit of work only when every row is valid.

## Offering errors

| Code | Meaning |
|---|---|
| `Admissions.OfferingDuplicate` | The active academic identity already exists |
| `Admissions.OfferingAcademicHierarchyInvalid` | The selected hierarchy is inconsistent |
| `Admissions.Offering.HierarchyOutOfScope` | UserScope does not allow the hierarchy |
| `Admissions.OfferingDateRangeInvalid` | Override dates are missing, reversed, or outside the cycle |
| `Admissions.Offering.ConfigurationIncomplete` | Published runtime configuration is incomplete |
| `Admissions.Offering.Inactive` | New intake/start is blocked until an administrator activates the offering; normalized errors explain this recovery without changing the code or status |
| `Admissions.Offering.IdentityLocked` | Runtime applications lock identity |
| `Admissions.Offering.HasApplications` | Delete is blocked by runtime history |
| `Admissions.Offering.ConcurrencyConflict` | The supplied stamp is stale |
| `Admissions.Offering.StateCommandRequired` | Active state was changed through update |
| `Admissions.Offering.CampusInvalid` | The selected Campus is missing or inactive |

## Admission Campuses

Admission Campuses are tenant-scoped offering configuration records. They are managed through
`/api/student/enrollment/admissions/campuses` and use the offering View/Manage permissions.
Campus codes are unique within a tenant. Only active campuses are returned by the selector and
can be assigned to a new or updated offering; an inactive or missing campus makes the offering
configuration incomplete.

## Document verification APIs

Base: `/api/student/enrollment/admissions/document-verification`. Responses use the standard `Result<T>` envelope except authenticated file downloads.

| Method and relative route | Permission | Behavior |
|---|---|---|
| GET `applications/{applicationId}/stages/{stageInstanceId}` | `Students.Admissions.Documents.View` | Pinned requirements, applicability, chronological evidence/reviews, blockers, effective file limits, action flags, application concurrency stamp |
| POST `applications/{applicationId}/stages/{stageInstanceId}/requirements/{code}/upload` | `Students.Admissions.Documents.Add` | Multipart `file`, `concurrencyStamp`, optional `notes`; appends a fresh revision |
| POST same requirement route `/original` | `Students.Admissions.Documents.Add` | Retained endpoint; unavailable for current upload-only stage policies |
| POST same requirement route `/physical-receipt` | `Students.Admissions.Documents.Add` | JSON `concurrencyStamp`. Records the current staff member and server receipt time once per applicable requirement and stage, including upload-only policies. Returns `physicalReceipt` and `canRecordPhysicalReceipt` in the checklist. |
| POST same requirement route `/waive` | `Students.Admissions.Documents.Add` | Retained endpoint; unavailable because current stage policies disable waivers |
| POST `evidence/{evidenceId}/review` | `Students.Admissions.Documents.Add` | JSON `concurrencyStamp`, `decision: accepted/rejected`, optional `reason` (required for rejection) |
| GET `evidence/{evidenceId}/download` | `Students.Admissions.Documents.View` | Scoped private attachment, no-store response, audit activity; storage keys never exposed |
| GET `document-types` | `Students.Admissions.Workflows.View` | Tenant catalog mappings, allowed extensions and maximum file size |
| GET `classes` | `Students.Admissions.Workflows.View` | Tenant class IDs, names, and academic-year/board/medium/stage context for requirement applicability |

All mutations return refreshed stage state and serialize against the application stamp. History is read-only after leaving the stage. Server authorization validates tenant, offering UserScope, application-stage ownership, frozen workflow version, current stage, policy, and evidence revision. Error family `Admissions:Documents:*` provides localized invalid-policy/state/evidence/review, stale-stamp, and completion-gate messages.
The current stage policy clears collectionFormStageCode and disables early Form collection, original checks and waivers. Uploads require the active Documents stage; accepted/rejected evidence review remains available. Student document category mapping is retained.

Physical receipt uses the application stamp and the same scope, open stage and applicability checks as document collection. Its audit event and receipt save share one transaction. Physical receipt records custody only. The evidence review, Onboarding original check and stage readiness use their existing rules.

Linked Student evidence uses GET `/api/student/records/students/{studentId}/admission-evidence` with both `Students.Records.StudentList.View` and `Students.Admissions.Documents.View`. Its `/{evidenceId}/download` uses the same Admissions document `View` permission and verifies the finalized source application and Student link.

### Student record profile

GET `/api/students/records/{studentId:guid}/profile` requires `Students.Records.StudentList.View` on both the controller and application service.
It returns `Result<StudentRecordProfileDto>` with matching canonical GUID `id` and `studentId`, current names, numeric `grNo` and alphanumeric `grNumber`, roll number, standard/division/academic-medium IDs and names, lifecycle `status`, date of birth, and gender.
Optional identity and placement values remain null when absent.
`hasPhoto` is true when the student has a saved photo reference and the actor has full Records access with unmasked Identity. A direct GET of `/api/students/records/{studentId}/photo` for an authorized record with no saved photo still returns `404`.
The read projects scalar fields from the current Student record; it does not return the aggregate, an inquiry snapshot, financial data, or photo bytes.
Tenant filtering and the shared Student direct-record guard apply before projection; explicit academic-year, board, medium, stage, standard, or division grants determine access, and ancestor IDs from a narrower assignment do not grant wider access.
The same direct-record guard protects linked admission-evidence reads and downloads.
This endpoint does not add a Student write or change lifecycle behavior, and it requires no schema migration.

### Onboarding documents

GET/POST `/api/student/onboarding/{caseId}/documents` requires `Students.Onboarding.View`; POST also requires `Students.Onboarding.Add`. Uploads validate the scoped active case, permitted Student lifecycle, tenant document type, file evidence, and concurrency, then refresh readiness. Replacing an existing file preserves its old private blob until the transaction commits successfully.

### Onboarding configuration

GET `/api/student/onboarding/settings/configurations` requires `Students.Onboarding.View` and returns school configuration plus the requested academic-year override. PUT requires `Students.Onboarding.Add`, scope access and a concurrency stamp, and validates rule hierarchy, overlap, dates and numbering bounds. DELETE `/api/student/onboarding/settings/configurations/{id}` requires configuration permission, scope access and concurrency. Runtime resolves this configuration for readiness, account requirements and numbering; case commands enforce capacity, uniqueness and activation.

Publishing a same-priority overlapping GR or roll rule, or an unchanged revision of the current published rule, returns `Students.Onboarding.PolicyScopeInvalid` with `ReasonCode` (`NumberingRuleOverlap` or `NumberingRuleUnchanged`), `ConflictingRuleId`, `ConflictingRuleName` when named, and `Reason`. Draft saves remain editable. A replacement must change effective coverage or a numbering setting, and standalone rules at equal priority need distinct coverage. Blank effective dates and equivalent GR format whitespace count as unchanged.

`DELETE /api/student/onboarding/settings/gr-number-rules/{ruleId}?academicYearId={id}&concurrencyStamp={stamp}` requires `Students.Onboarding.Delete`, write access to the shared academic-year or school settings, and the current settings concurrency stamp. Omit `academicYearId` to act on saved school settings. The API returns the updated settings and only acts on the exact stored scope. Settings responses include `deletableGrNumberRuleIds` and `grNumberRuleDeleteBlockReasons` (`InUse` or `DependentVersion`) where the caller has delete authority. Any historical allocation or stored counter in the published series lineage prevents deletion. A rule referenced by a newer draft or published version is also protected. A blocked delete returns `Students.Onboarding.IdentifierSeriesInUse` with `ReasonCode` `GrNumberRuleInUse` or `GrNumberRuleHasDependentVersion`.

`DELETE /api/student/onboarding/settings/roll-number-rules/{ruleId}` uses the same permission, scope and concurrency stamp. Settings responses expose `deletableRollNumberRuleIds` and `rollNumberRuleDeleteBlockReasons` where the caller may delete. A newer draft or published version blocks deletion. Before deleting a published rule, the server checks current and historical roll records, sequence cursors and batch references in the saved year, or across school years for a school rule. Individual legacy assignments lack a rule ID, so roll history in covered classes blocks deletion when usage cannot be ruled out. The delete transaction rechecks eligibility. A blocked delete returns `Students.Onboarding.IdentifierSeriesInUse` with `ReasonCode` `RollNumberRuleInUse` or `RollNumberRuleHasDependentVersion`.

GET `/api/student/onboarding/settings/campuses` requires onboarding configuration permission and returns active tenant campuses for the optional campus selector in readiness, GR, Roll, and Division rules. Saved campus-specific coverage is validated against active campuses. Omitting campus coverage preserves the existing all-campus behavior; this endpoint does not modify Academic Setup or Finance.

PUT `/api/student/onboarding/{id}/admission-route` accepts the four built-in routes or a school-defined route present in the case's effective onboarding configuration. The server canonicalizes the saved route name, checks the case concurrency stamp, resets approval review, and recalculates readiness. Unconfigured route names are rejected.

GET `/api/student/onboarding/{id}/portal-accounts` reads scoped account requirements and links. POST requires onboarding management plus `AbpIdentity.Users.Create`, saved contact-email equality and explicit contact verification. Linking an existing guardian additionally requires `AbpIdentity.Users.Update` and an already linked, active, confirmed Parent-only identity. New identities are passwordless; staff cannot reuse privileged identities or supply a password. GET `/api/student/onboarding/portal/my-students` requires an active, confirmed identity and returns only that identity's tenant-local student associations.

`StudentPortalAccessService` supplies the same association policy to the mobile timetable context/schedule endpoints. It accepts active persisted portal links and the existing `Student.UserId` self association when that user/student pair has no explicit self-link history. A soft-deleted explicit self link suppresses the older association, so revocation cannot restore access through fallback. Names, email matches, client roles and staff wildcard scopes never establish a student association. Reads do not create links, reseed identities or change grants.

Mobile timetable context uses active current-year `StudentEnrollment` placement first. For legacy Admission/Enrolled students with no enrollment history in that year, it uses the student's saved current-year class/division, matching the Academic 360 placement source. Inactive or soft-deleted enrollment records prevent that fallback. Class/year/medium/division consistency and timetable publication checks still apply. Schedule responses contain timetable data only, not the rest of the Academic 360 overview.

For newly created demo students, `StudentSeederContributor` creates the login with `IdentityUser.Id = Student.Id` and saves the same value in `Student.UserId`. The existing-tenant guard skips student seeding when records exist; reruns do not rekey identities or replace passwords/roles. Existing logins with different IDs remain resolved through their persisted student association.

POST `/api/student/onboarding/{id}/service-consent/confirm` requires `Students.Onboarding.Add` and scoped access to an enrolled, unfinished legacy case with an applicable required `service-consent` handoff. The body supplies the case `concurrencyStamp` and a 3-200 character saved-consent `evidenceReference`. The server audits the staff confirmation, acknowledges only that handoff, and rechecks the remaining access completion gates. Repeating an already acknowledged confirmation is idempotent; it does not collect consent or write money. Snapshot-retired blanket consent cannot be confirmed or presented as current required work.

The existing Account reset-password contract validates the protected owner token. First password setup confirms email for an eligible linked Student-only or Parent-only identity. For first mobile sign-in, `/connect/token` returns the existing `ShouldChangePasswordOnNextLogin` challenge after the current temporary password is proven and its tenant-local onboarding credential delivery qualifies. Email confirmation and token issuance occur only after successful password replacement. Invalid or replayed tokens do not confirm email. Delivery requires the authorized onboarding email workflow.

Case list/detail responses include configured `intendedBoardName` and `intendedMediumName`, plus independent `studentAccountRequired`, `guardianAccountRequired`, `studentAccountStatus` and `guardianAccountStatus`. Before enrollment, requirements resolve from effective saved settings; after enrollment, including completed cases, they come from persisted required handoffs. `requiredServiceHandoffs` projects those effective required handoffs, retaining acknowledged entries after completion so the checklist denominator remains stable. Only Acknowledged satisfies a required handoff; Pending, Dispatched, Failed and Cancelled do not. Operational handoff reads, retry eligibility and completion use the same applicability rule: retired `finance-first-payment` and snapshot-retired blanket `service-consent` rows remain stored history, not actionable current requirements. Current onboarding confirms a published fee structure; payment remains a separate Finance action. Account handoff acknowledgement means linking is complete, not that the owner has verified email or set a password.

The nullable `requiredCredentialDeliveryConfirmed` reports the existing activation-timed delivery requirement independently from account linking: false while required delivery is pending or failed, true when satisfied, and null when no such requirement applies. Pre-enrollment, cancelled, completion-timed and optional-only delivery do not add this check; reused sibling parents do not require a second setup email. It shares the existing saved-rule, explicit-intent and sibling exemptions with completion checks. Reading these projections neither sends email nor changes persisted case status; saved Action Required failures still require the normal explicit recheck.

## Eligibility APIs

Eligibility, Review, and Offer are retired Admission Stage types. New drafts cannot select them, publication rejects them, application workspaces do not mount their working panels, and their direct admission operations reject unsupported stages. Existing enum numbers and stored audit records remain intact. Inquiry qualification, Student Records reviews, division placement, and Finance ownership are separate contracts.

## Review APIs

Eligibility, Review, and Offer are retired Admission Stage types. New drafts cannot select them, publication rejects them, application workspaces do not mount their working panels, and their direct admission operations reject unsupported stages. Existing enum numbers and stored audit records remain intact. Inquiry qualification, Student Records reviews, division placement, and Finance ownership are separate contracts.

## Managed Form stage APIs

Base: `/api/student/enrollment/admissions/applications/{applicationId}/form-stages/{stageId}`. Read requires `Students.Admissions.Applications.View`; verification requires `Edit`; correction requires `Reopen`. The application service repeats every permission check and validates tenant, Offering UserScope, pinned workflow, stage identity, and frozen form identity.

| Method and relative route | Behavior |
|---|---|
| GET base | Return effective pinned policy, form status, deadline, attempts, historical verification state, blockers, concurrency and capability flags; retired verification requirements are disabled |
| POST `sections/{sectionId}/verification` | Legacy compatibility route; effective policy disables new section verification |
| POST `correction` | Require a reason, append audit history, reopen the form, and invalidate earlier section verification |

Commands carry the application `concurrencyStamp`; route identifiers are excluded from bodies. Managed submit also enforces the deadline and maximum attempts through the existing application-form endpoint. Legacy manual-continuation settings may hold after submit for explicit continuation; retired section-verification flags do not block completion. Stored configuration and verification history remain unchanged. Missing or disabled `configurationJson.form` retains legacy Form behavior. Offering configuration rejects a Form-stage definition that differs from the Offering application form.

## Managed Payment stage APIs

### Application fee selection

Base: `/api/student/enrollment/admissions/fee-selections/applications/{applicationId}`.
The service returns server-controlled ownership, requiredness, locking and confirmation capabilities alongside the optional saved Finance-reference snapshot. hasRecordedFeePayment is historical evidence, not readiness. paymentCompletion retains canComplete, canDeferCollection, status and blocker as runtime capabilities; paymentRule and allowCollectionLater are removed. Retired workflow paymentCompletion settings are ignored at runtime and stripped from newly normalized drafts, including unsupported legacy policy values; malformed stage-root JSON remains invalid. feeCollectionDeferral exposes stage ID, reason, actor and UTC timestamp.

| Method and relative route | Contract |
|---|---|
| GET base | Read the application's saved selection and current capabilities |
| GET `/candidates` | Read eligible published Finance structures for the Offering class and admission-cycle academic year. `isClassDefault` identifies the effective Finance class default when it is eligible. |
| PUT base | Save `structureId`, `optionalHeadIds` and application `concurrencyStamp`; mandatory heads are included by the server. Optional `assignmentDraft` uses the joining-date preview input contract and requires Finance Fee Collections View/Add and applicable policy/date override permissions. |
| POST `/confirm-onboarding` | Explicitly confirm the saved choice with application `concurrencyStamp` |

Reads accept the existing Applicant View, Application View or linked Onboarding View capability, with record scope enforced separately.
Saving requires `Students.Admissions.Applications.Add`; confirmation requires the existing Student Onboarding edit capability.
These endpoints preserve the standard `Result<T>` envelope.
They do not create Finance assignments, dues, allocations or receipts.

When an assignment draft is supplied, the server validates it through the existing Finance preview against the selected revision and heads. It synchronizes the actual joining date and stores validated assignment inputs with that selection in the same transaction. Finance collection viewers receive `selection.assignmentDraft` through Admissions and Onboarding fee-selection reads. An unchanged selection retains the saved draft; changing the revision or included heads discards the previous draft. Existing selections without a draft continue to load normally. Finance preparation remains the authority for obligations and revalidates the inputs before collection.

Payment summary reads remain at `/api/student/enrollment/admissions/payments/applications/{applicationId}/stages/{stageId}` and include the runtime completion decision with feeStructureRequired, collectionPending, partiallyPaid, pendingVerification, financeCleared or historical collectionDeferred status. Confirmed payment verification retains Finance collection View permission; zero-payable clearance consumes the existing scoped internal Finance settlement contract. Legacy admission record/review/waive/reverse capabilities remain false; the Finance adapter owns collection.

Confirmation saves through the existing fee-selection PUT with structureId, optionalHeadIds and current application concurrencyStamp. Workflow advancement remains a separate permissioned/idempotent command. Actual collection uses the Finance-owned application adapter at `/api/fee-collections/admission-applications/{applicationId}`: read `summary`, explicitly `prepare` canonical dues, read `collect-form`, then POST a payment with its stable retry key. Collection View/Add and academic scope remain mandatory even when the Finance menu is hidden. Deferring collection invokes none of those monetary commands. See [Finance collection ownership and handoff](../finance/references/admission-fee-collection.md).

### Payment joining date

Base: `/api/student/enrollment/admissions/applications/{applicationId}/joining-date`.

| Method and relative route | Contract |
|---|---|
| `GET` | Shared joining date, current application stamp, academic-year bounds, and server-controlled `canEdit`, `canPreview`, `isLocked`, and `lockReason`. When `canSelectProrationPolicy` is true, also returns active policy options and `defaultProrationPolicyVersionId`. Requires Finance Fee Collections View and existing application/onboarding scope. |
| `POST preview` | Candidate `joiningDate` as `yyyy-MM-dd`, optional `prorationPolicyVersionId`, and existing variable-fee amounts. Returns Finance-calculated totals, optional proration result, optional `prorationPolicy` identity (`policyId`, `policyVersionId`, `policyName`, `policyVersion`, `source`) when a policy is applied, and warnings. Does not save the date, create an account, or persist dues. |
| `PUT` | Confirms `joiningDate` with `concurrencyStamp`; requires Finance Fee Collections Add plus Admission Applications Edit, or Student Onboarding Edit after finalization. Returns refreshed date state. |

Confirmation is available in an open current Payment stage or open Onboarding case after a fee structure is selected. The date is stored on the application and synchronized to its current Registration bound/explicit legacy date answers, captured applicant data, and already-created Student captured admission data. Submitted form snapshots remain immutable and explicit form/application audit records confirmation. Any prepared assignment or payment evidence locks date changes; ordinary Registration saves enforce the same guard. Invalid dates and dates after the academic-year end are rejected. Dates before the year start remain valid actual facts. The academic-year Start Date configured in Institute Setup is each school's proration eligibility cutoff: on or before it, Payment previews and new fee preparations use full scheduled charges with no proration policy attached; after it, the existing academic-year default and authorized override behavior applies. A policy version submitted for a joining date on or before the cutoff is rejected. Existing prepared snapshots and payment evidence remain unchanged. `POST /api/fee-collections/admission-applications/{applicationId}/prepare` accepts optional `prorationPolicyVersionId` and `policyOverrideReason`; Finance verifies the active current version and requires `Finance.Fees.StructureAssign.OverridePolicies` plus a reason for a non-default policy before pinning it. Collection preparation and payment still use the existing Finance authority.

## Managed Offer stage APIs

Eligibility, Review, and Offer are retired Admission Stage types. New drafts cannot select them, publication rejects them, application workspaces do not mount their working panels, and their direct admission operations reject unsupported stages. Existing enum numbers and stored audit records remain intact. Inquiry qualification, Student Records reviews, division placement, and Finance ownership are separate contracts.

Application counsellor list/assignment endpoints remain under `/api/student/enrollment/admissions/applications`, with current tenant, Offering hierarchy and concurrency enforcement. Retired Offer operations do not change application ownership.

## Managed Seat stage APIs

Base: `/api/student/enrollment/admissions/seats/applications/{applicationId}/stages/{stageId}`. Reads and mutations verify tenant, Offering UserScope, the application-stage relationship, the pinned managed policy, and action-specific permission.

| Method and relative route | Permission | Behavior |
|---|---|---|
| GET base | `Students.Admissions.Seats.View` | Return capacity, allocation status, expiry, waitlist position, blockers, capabilities and safe event history |
| POST `/reserve` | `Reserve` | Reserve within capacity or join the configured waitlist; capacity override requires `OverrideCapacity` |
| POST `/confirm` | `Confirm` | Convert an active reservation into a confirmed seat |
| POST `/renew` | `Renew` | Extend an active hold within policy bounds |
| POST `/release` | `Release` | Release an allocation; a confirmed allocation remains releasable after stage completion until finalization |
| POST `/waitlist` | `Waitlist` | Add the applicant to the offering FIFO waitlist |
| PUT `/capacity` | `ManageCapacity` | Change offering capacity; going below occupancy requires `OverrideCapacity` and a reason |

Commands carry the application stamp, allocation stamp when present, and an idempotency key. Capacity changes also carry the pool stamp. Workflow facts are `seat.status`, `seat.remainingCapacity`, `seat.isExpired`, and `seat.waitlistPosition`.
## Student dashboard live reads

Base route: `/api/students/dashboard`. DTOs and interface: `src/ShikshaMitra.Application.Contracts/Students/Dashboard/StudentModuleDashboardDtos.cs`.

| Method and path | Contract and authority |
|---|---|
| GET `/context` | Dashboard.View; active tenant database identity. Returns `{mode,displayName,scopeLabel,sections,links,myStudents}`. Links include their exact action/visibility grants. Sections appear only with destination access and academic scope. Portal-only context returns verified linked student names. |
| GET `/staff?academicYearId={guid}` | Dashboard View and Student Dashboard visibility. The context identifies eligible staff with `isCommonStaff`. Accepts `boardId`, `mediumId`, `standardId`, `divisionId`, and an optional attendance `date=YYYY-MM-DD`. Returns scoped filter options, class and division rows, and permitted attendance, active student and pending leave totals. `includeAdmissions=true` includes permitted current inquiry, pipeline and setup metrics; paired `from` and `to` include the scoped overlapping leave-status counts. |
| GET `/staff/filters`, `/staff/attendance-registers` | Same staff context and academic scope. Filters return the authorized hierarchy. The register queue additionally requires the attendance destination grants and returns only the caller's assigned register paths, with date, status and paging. |
| GET `/staff/activity`, `/staff/activity/{metric}` | Same staff identity, academic scope, date range and exact milestone destination grants. Returns scoped milestones, buckets, recent records and configured workflow stages when requested. The inquiry conversion cohort is excluded. |
| GET `/staff/analytics/attendance` | Common staff with Attendance Reports View and visibility. Uses the owning report paths with the selected filters and date range. |
| GET `/staff/tasks`, `/staff/tasks/{queue}` | Common staff with exact queue destination grants. Summary, record previews, search and paging share the academic and date scope; register tasks require assigned paths. Attendance corrections and retired record-change queues are excluded. |
| GET `/sections/{section}?academicYearId={guid}` | Dashboard.View plus context section eligibility, destination action/visibility, tenant-owned year and current academic scope. `section` is records/admissions/attendance. Optional `boardId`, `mediumId`, `standardId`, `divisionId` constrain the Admin and Principal projections. Their attendance sections also accept `date=YYYY-MM-DD`. For Records and Admissions, `summaryOnly=true` returns Today metrics without class breakdowns, workflow details or setup rows. |
| GET `/teacher?academicYearId={guid}` | Dashboard.View and persisted teacher mode. Optional `divisionId` selects an exact active class assignment, and optional `date=YYYY-MM-DD` defaults to the school date. The full authorized class options remain available after filtering. Domain counts require exact destination permission and visibility. |
| GET `/teacher/trend?academicYearId={guid}` | Same actor and assignment rules plus Attendance Reports View and visibility. Optional `divisionId`, `from=YYYY-MM-DD`, `to=YYYY-MM-DD`. The default range is the previous school week clipped to the selected year. Explicit ranges can be at most 31 days and stop at the school date. The result returns dated attendance percentages and register coverage, submitted and expected register totals, recorded present/absent/approved-leave student-day counts, selected division attendance and optional active student strength, a below-target count with identity-visible student rows, and scoped report links. |
| GET `/teacher/follow-ups?academicYearId={guid}` | Same teacher, active-assignment, Attendance Reports View and visibility checks. Optional `divisionId`, `schoolDate=YYYY-MM-DD` and `from=YYYY-MM-DD`. The default is the trailing 30 calendar days within the selected year through the school date, and explicit ranges can be at most 31 days. Returns `schoolDate`, `from`, `to`, `repeatedAbsenceDetailsVisible`, `repeatedAbsenceStudentCount`, `repeatedAbsences` and `reportHref`. The count is the number of distinct visible students with at least three consecutive verified school-day absences. Missing or draft marks, conflicting or provisional evidence, presence and approved leave interrupt a streak. Known non-working days do not interrupt it. The result and each row link use assigned-only reports and the same dates and class scope. The identity policy may withhold rows and count. |
| GET `/hod?academicYearId={guid}` | Dashboard View and persisted HOD mode. Uses active HR reportees' class-wide subject assignments and division-specific teaching allocations within the selected tenant year and caller's academic scope. Optional `subjectId`, `standardId`, and `divisionId` intersect that population. Optional `date=YYYY-MM-DD` selects the attendance day and defaults to the school date. Optional paired `from` and `to` select a register coverage range of up to 31 days within the academic year through the school date. |
| GET `/filters?academicYearId={guid}` | Dashboard.View, database-resolved Admin or Principal mode, a permitted section and authorized tenant year. Returns scoped `{boards,mediums,standards,divisions}` option arrays with `{id,name,parentId}` from the existing academic hierarchy. Directory View is not required. |
| GET `/attendance-registers?academicYearId={guid}` | Dashboard.View, Admin or Principal mode and permitted Attendance View/visibility. Accepts the same academic filters and optional `date=YYYY-MM-DD`, plus `skipCount` and `maxResultCount` (1–100). The default returns `{totalCount,items}` for the distinct missing/draft/submitted-needing-review registers. Optional `status=missing` filters both total and page. `status=all` is available in Principal mode. Items carry `{standardId,divisionId,className,divisionName,date,status,href}`. |
| GET `/class-strength?academicYearId={guid}` | Dashboard.View, Admin or Principal mode and Records Student List View/visibility. Same academic filters plus `skipCount` and `maxResultCount` (default 4, max 100). Rows carry `standardId`, `className`, `boys`, `girls`, `notRecorded`, `otherRecorded`, and `totalStudents`. Gender counts are null when the Records Identity policy masks them in the selected year or in a current record year represented in the cohort. |

The context and role-specific reads use the signed-in caller's persisted role, scope, and action permissions.

The common staff read uses the owning feature's View and navigation visibility. Its register statuses and links are restricted to the caller's existing attendance assignments. Draft and missing registers form the pending queue. Submitted registers that require review remain submitted. Active student counts use the Active Directory population with active enrollment in the selected year. Pending leave counts use the Leave list's academic scope and status rules. Leave lists and status counts compose the authorized Student membership as a database subquery before filtering and paging.

The Teacher endpoints intersect active employee-linked Class Teacher assignments with the caller's tenant, selected year, and UserScope. `/teacher` returns `schoolDate`, `schoolToday`, `availability`, `provisional`, `classes`, `activeStudents`, `registers`, `absentCount`, `absences`, `pendingLeaveCount`, and flags for Birthdays and Attendance Trend access. Register statuses are `missing`, `draft`, `submitted`, `review`, and `notScheduled`. Student marks reflect submitted registers, and the named absence preview is limited to 50 identity-visible rows under Records policy. Exact class links preserve the selected year and date where applicable.

The HOD endpoint returns authorized filter options, filtered class/division/subject rows, and at most one register per selected division. The HR department name labels the team. The persisted Reporting Manager relationship determines team membership. Each selected row returns `teachers` (`id`, `name`) from the active reporting employees with class-wide or division-specific subject assignments. `reportingTeachers` deduplicates these employees across all selected rows. Progress, evaluation, and attendance results each require their owning feature's effective view permission and navigation visibility. Evaluation task counts and the dashboard total use the same pending submission population. `behindChapterItems` (`id`, `title`, nullable `dueDate`) contains the exact chapters whose existing progress status is delayed in the selected division and subject. Syllabus and evaluation data reflect current work. On a permitted range read, `attendanceTrend` returns date-based `expectedRegisters` and `submittedRegisters` computed by the existing daily register projection across distinct selected divisions. Submitted registers requiring review remain submitted. Confirmed days without applicable registers return zero counts, and provisional school-day applicability returns null counts. Attendance links are available where the caller can open the exact register under existing attendance assignment rules.

Admin section additions are `workGroups`, `onboardingTasks`, `attentionItems`, `attentionTotalCount`, `classStrengthTotalCount`, `pipelineStages` (`id`, `label`, `value`) and nullable `attendanceToday`. The `pipeline` metric and its stages share the Admissions Pipeline population, including an explicit no-current-stage group when present. The stage breakdown includes zero-count stages from published or superseded workflow versions attached to offerings in scope. The `openInquiries` metric shares the scope and untransferred open population of the Inquiry list.

The Admin Admissions section also returns `admissionWorkflows` with `id`, `name`, `version`, and ordered `stages` (`id`, `label`, `value`). The list includes published or superseded workflow versions on scoped offerings or referenced by the scoped current stages. Each stage counts distinct applicants with an active application currently at that stage, including the decision phase. Configured stages with no matching applicants have a zero count.
Principal mode has four admissions and setup metrics: `openInquiries`, `pipeline`, `setup`, and `ready`. The `admissionDecisions` work group requires Applications Decide and uses the scoped active Approval-stage application list. The `overdueSetup` work group counts only unfinished cases past their due date. The `classStrengthActive` metric counts the scoped active-enrollment Directory population.
Work/task rows reuse the metric contract `{id,label,value,tone,href,permission}`.
Record requests are reviewed from the student's profile and use the existing Records change API. The dashboard omits record-approval work groups and shortcuts.
The setup preview is bounded to four cases and exposes only case/student identifiers, student/class/division names, the owning primary blocker, owner name, due time and owning-workspace link.
The compatibility `classStrength` section field remains bounded to 12 classes with complete division children. The dedicated read pages active scoped enrollments among Directory-eligible active students.
Unfilterable unassigned hierarchy rows have an empty link.
Attendance returns `schoolDate` for the evaluated day, `schoolToday` as the current school-local date in `YYYY-MM-DD` format, the school time zone, `availability` (`available`, `outsideYear`, `noExpected`), `provisional`, expected/missing/draft/submitted/review register counts, and dated links to both pending-register queues.
Principal attendance includes `studentAttendance` with `present`, `absent`, and `onApprovedLeave` while registers are expected. It counts one student per date from submitted registers, excluding missing marks and conflicting duplicate records. An absent student with approved leave appears only in `onApprovedLeave`. The Principal's `status=all` link opens all expected registers for the selected date and scope. Opening an individual register still requires the existing class assignment or administrator data access, so rows outside that authority have an empty `href`.
Omit `date` to use school today. Both reads reject a future date with HTTP 400. On a past date outside the selected year, the summary reports `outsideYear` with null counts and the queue is empty.
Review is a subset of submitted. Zero eligible students or holidays do not create pending registers.
Other role modes retain their existing section projections.

### Dashboard Phase 2 reads

These read-only endpoints enforce the persisted dashboard mode, tenant, academic year, selected Board/Medium/Class/Division and owning feature access. The selected scope and queue/date predicates are applied before paging. Activity and its owning-list presets admit Admin and Principal mode, using the same permission and scope checks for each operation.

| Endpoint relative to `/api/students/dashboard` | Response and filters |
|---|---|
| GET `/admin/activity` | Dated milestone counts, grouped activity buckets, recent milestones, inquiry cohort conversion, configured workflow stages and current stage age. Accepts `from`, `to`, `groupBy=day\|week\|month`, `module=all\|admissions\|onboarding`, `includeWorkflows` and `includeConversion`. Pass `includeConversion=false` to skip cohort aggregation. |
| GET `/admin/activity/{metric}` | Exact paged milestone, cohort or combined recent activity records. Accepts the same dates and scope, `search`, `skipCount`, and `maxResultCount`. |
| GET `/principal/enrollment-growth` | Principal mode and Records Student List View/visibility. Accepts the same academic scope, `from`, `to`, and `groupBy=day\|week\|month`. Returns dated `points` (`newEnrollments`, nullable `activeStudents`), `verifiedEnrollmentCount`, `unknownEnrollmentDates`, `currentActiveStudents`, nullable `netGrowth`, `headcountHistoryComplete`, and the exact current active directory `href`. |
| GET `/admin/analytics/attendance` | Persisted Admin or Principal mode, Attendance Reports View and navigation visibility. Accepts `from`, `to` and `groupBy=day\|week\|month`. Returns weighted register completion and attendance rates across date buckets, with class rows for Admin and class/division rows (`divisionId`, `divisionName`) for Principal. Percentages are 0–100 and unknown coverage/rates are null. Report links preserve the academic scope and date window. |
| GET `/principal/attendance-insights` | Persisted Principal mode with the same Attendance Reports authority and scope. Accepts `schoolDate` as the end/as-of date and optional `from`. The default window is 30 calendar days clipped to the selected year and school date. Returns `schoolDate`, `from`, `to`, `timeZone`, `generatedAt`, `reportHref`, `lowAttendanceClasses`, `lowAttendanceClassCount`, `repeatedAbsences`, `repeatedAbsenceStudentCount`, and `repeatedAbsenceDetailsVisible`. |
| GET `/admin/tasks` | Admin and Principal authorized task queues with priority (`overdue`, `dueToday`, `pending`), count and canonical owning list link. `date` controls the evaluated register day. |
| GET `/admin/tasks/{queue}` | Exact paged queue population and detail rows with optional search. Snapshot and onboarding-requirement detail queues reuse their owning predicates. |

Admin's `attendanceToday.studentAttendance` also includes student marks and, when coverage is known, expected, marked and not-marked counts. The default register queue remains pending. Admin status presets include `not-submitted`, `review`, `draft`, `submitted`, `pending`, and `admin-all`; existing `status=all` remains Principal-only.

Principal low-attendance rows require all expected division registers submitted, complete valid recorded credits and a weighted attendance rate below 90%. Repeated absence rows identify an uninterrupted run of at least three verified scheduled school days ending at the latest scheduled day in the selected window. Approved leave, including leave approved after submission, present marks, drafts, missing data, unresolved schedules and conflicting records break the run. Confirmed nonworking days are skipped. Rows identify the student, enrollment, class/division, consecutive day count, first/last absence date and scoped Attendance Reports link. Identity policy and current student scope restrict the named list, and the returned count is the number of permitted rows. When the selected year masks Identity, `repeatedAbsenceDetailsVisible` is false and the named list and count are empty and zero respectively. Class aggregates remain available with the Attendance Reports grant.

Principal Tasks exposes only the permitted `setup-overdue`, `admission-decisions`, `onboarding-ready`, `registers-not-submitted` and `leave-requests` categories. The four Principal dashboard summaries use the same scoped inquiry, pipeline, unfinished setup and ready-activation populations for their detail previews. The register queue is the exact missing plus draft population for the selected date. Register links preserve the owning assignment access checks.

Owning list filters for Phase 2 include `dashboardActivity`, `activityFrom` and `activityTo` for Admissions Inquiries, Applications and Student Setup, `dashboardFollowUpPriority` for Inquiries, `dashboardWorkflowId`, repeated `dashboardStageDefinitionIds` and `dashboardUnassignedStage` for Pipeline, and additional `due-today` and `blockers` dashboard queues for Onboarding. Overdue and due-today tasks use the school-local due boundary. Current stage age and onboarding requirements remain current-scope metrics. House assignments require a selected configured Board, Medium, Class and Division.

Principal enrollment growth counts official, stored `AdmissionEffectiveDate` starts for the selected current enrollment scope. Undated imported enrollments are surfaced by `unknownEnrollmentDates`. Historical headcount uses dated active placement evidence, is nullable where evidence or full academic-year current scope is incomplete, and uses the canonical active directory for the current school date. Net growth compares the last in-range snapshot with the day before the selected range only when both counts are verified. The directory link is a current snapshot drill-down.

Owning list additions keep dashboard counts and filtered worklists aligned before pagination:

| Owning list | Additive read input |
|---|---|
| Applications | `activeOnly`, `pendingDecisionOnly`, `divisionId`; pending decisions require an active workflow/current Approval stage and an undecided supported application state. |
| Pipeline | `divisionId` on the list and filters; this intersects the existing academic scope and narrows the pre-decision population before paging. |
| Onboarding | `dashboardQueue`: `unfinished`, `overdue`, `attention`, `ready`, `division`, `gr-number`, `roll-number`, `documents`, `credentials`; task queues reuse recorded requirements and the existing pending-task predicates. |
| Records changes | `approvableOnly` plus Board/Medium/Class/Division scalars; the shared predicate retains maker-checker, approval-stage role, prior-actor and current/snapshot masking checks. |
| Inquiries | `dashboardOpenOnly` restricts results to open, untransferred inquiries. The existing `dashboardFollowUpsDue` and `divisionId` reads preserve their scope. |
| Permanent Directory | `activeEnrollmentOnly=true` with `population=Active` and an explicit authorized year restricts the Directory to the Class-wise strength population. |
| Student leave | `boardId`, intersecting the existing year, Medium, Class, Division and leave-period filters. |

Records approval groups require Records Add, and Admission decision groups require Applications Add in addition to the destination read/visibility grants.
Frontend route presets and cache invalidation are owned by the [Student frontend](../../../../Shikshamitra-FE/docs/student/clients.md).

These live GET reads and frontend refresh repeat reads without readiness adoption, writes or jobs.
Legacy Reporting-backed preview refresh retains its separate Dashboard.Add command authority.
Unknown section raises `Students:Dashboard:InvalidSection` (400); denied identity/section/year raises authorization failure (403).
Anonymous callers receive 401; ABP rejects an unknown tenant before this controller, normally with 404.
The bounded authorized setup preview contains names; staff aggregates do not return contacts, compliance identifiers, credential content or full student records.

## Division roll-number batches

The authenticated controller root is `/api/students/roll-number-batches`.

| Method and suffix | Contract |
|---|---|
| GET `context` | Academic year, Class and Division IDs; returns capabilities, unassigned count and latest 20 non-preview batch summaries. |
| POST `preview` | Scope plus operation `assign-missing` or `renumber`; optional `caseIds` bounds `assign-missing` to 1–100 distinct, current-tenant onboarding cases in that scope. Omission retains full-division behavior. The server still owns ordering and proposed numbers and returns the first 25 proposal rows. |
| GET `{id}` | Scoped immutable proposal; `skipCount` and `maxResultCount` page display only, maximum 100 rows. |
| POST `{id}/submit` | Current stamp, stable idempotency key and reason; previews expire after 15 minutes. Direct-policy batches apply atomically; governed batches await approval. |
| POST `{id}/decision` | Current stamp, approve/reject and review note; requires Records Changes Add authority and the current configured stage role. |
| POST `{id}/apply` | Approved batch, current stamp and original submission key; revalidates roster, rules, policy, locks and approvers before atomic application. |

Reads require an active database identity, tenant and academic scope, plus Onboarding View or Records Student List View as applicable to every included row.
Writes additionally require Onboarding Add for pending cases and Records Changes Add for active enrollments; renumbering uses the same authorized student/division scope.
Active-enrollment batch history also requires Records Changes View.
Records eligibility, provisioning policy, required placement reasons and Identity masking remain enforced.
Conflicting or expired proposals use `Students:RollNumbers:StalePreview`; blocked rows, invalid states/rules and missing action/approver authority have localized errors in `StudentRollNumberErrorCodes`.
Committed replay returns the saved batch without a second assignment.
Case-targeted batches persist their target IDs and revalidate them on submit, approval and apply; assigned students are excluded rather than renumbered.
The full division remains the reservation and concurrency basis, including students not on the selected page.
Preview and batch responses expose `caseIds`, `reasonRequired`, `approvalRequired`, approval-stage role names and the policy version ID so clients show the applicable frozen policy before submission.
Identifier Unlock additionally requires database-resolved configured administrator membership and the existing Onboarding Add/Repair authority; Lock retains existing action and division-scope checks.
`GET /filter-options` returns `canUnlockIdentifiers` only when both administrator and action requirements pass.
An unassigned Roll remains null in storage; a client may display it as zero, but assigned numbers must remain positive.

## Onboarding app-login email edits

| Endpoint | Contract |
|---|---|
| PUT `/api/student/onboarding/{id}/credentials/email` | Onboarding Add/Update, case scope and current case stamp; `accountType`, saved `relationship` (`self`, `father`, `mother`, `guardian`), `expectedEmail`, new `email`, server `emailEditToken` and `confirmSharedParent`. Unlinked profile edits reject actual conflicting identities and Student/adult destination collisions before saving. Saved adult contacts may share a family mailbox; saving it never creates/links accounts. Eligible existing Parent addresses still need explicit confirmation/linking. Linked edits require Identity.Users.Update and owner verification, retaining the current login/password/child links until confirmation. |
| POST `/api/student/portal/email/confirm` | Owner-delivered protected token; requires matching `__tenant` header/body `tenantId`, `userId`, `requestId` and `token`. Opening the email link does not perform this write. Request/token auditing is disabled. |

Existing-account edits additionally require `AbpIdentity.Users.Update`, all linked students in scope, no pending guardian access review or processing credential delivery, exact account role/profile/link integrity, duplicate checks and explicit shared-parent confirmation.
The linked service checks Identity collisions and each linked child's canonical opposite-account saved recipients at request, verification send and confirmation. Student/adult collisions use the existing `PortalAccountInvalid` reason, `Student and adult app logins need different saved email addresses.` Adult/adult sharing remains allowed. The shared recipient reader preserves current-case Applicant binding; historical linked-child checks reuse bound Admissions own-email capture, scoped Onboarding capture and approved Records evidence instead of treating raw fallback contact as a Student recipient.
The response exposes recipient `canEditEmail`, `emailEditToken`, `hasLinkedAccount`, `linkedStudentCount`, `pendingEmail` and `emailChangeStatus` without passwords or verification tokens.
The existing identity retains its login email until owner verification; verification updates the email-as-username and linked profiles atomically, preserving password hashes and child links.
Existing sessions are revoked through the same token/cache pattern as controlled account-email changes; the owner signs in again with the new email and existing password.
Requests expire after 24 hours; manual replacement/resend has a two-minute cooldown and supersedes the old verification request.
The same scoped PUT accepts `cancelPendingChange: true` with the reviewed current email, case stamp and edit token to cancel pending verification. It does not require a new email or shared-change confirmation, changes no login/profile/password/link, and invalidates the previous owner-confirmation request.
Current case/profile/account/link stamps reject stale edits; tenant, staff authority and scope are rechecked before queued verification delivery and owner confirmation.
The existing persistent ABP background-job store delivers verification emails; it must be enabled operationally for those queued requests to send.
No new schema, Finance command, automatic credential preference or onboarding completion policy is introduced.

## Enable optional Student access for one case

`POST /api/student/onboarding/{id}/student-app-access/enable` accepts `reason` (3–400 characters) and the current `concurrencyStamp`, returning the credentials workspace. Both HTTP and direct application calls require the existing Onboarding Configure/Add authority and current tenant/case scope. The case must retain its reviewed readiness snapshot and a matching active enrolled Student/enrollment. Cancelled, unactivated, foreign and stale cases reject the command; completed cases remain Completed.

When Student access is disabled, the command changes only the saved `studentAccountAccess` to `optional` and `studentAccount` to `false`, with an actor/reason/before-and-after event. Existing Optional or Required access is preserved idempotently. The workspace exposes explicit `studentAccessEnabled` and `canEnableStudentAccess` booleans. Enabling does not prepare an identity, link an account, add a handoff, queue email, reopen setup or change automatic-email flags, Parent access, school/Offering rules, Admissions provenance or Finance. The existing explicit Send command separately applies all saved-owner, Identity Create and readiness checks.

## Archived workflow restoration

| Endpoint | Contract |
|---|---|
| POST `/api/student/enrollment/admissions/workflows/{id}/reopen?concurrencyStamp=...` | Workflow Publish (existing `Students.Admissions.Workflows.Add` alias), authenticated and tenant-filtered; a current nonempty stamp is required. Restores the same archived ID/version as Published or Superseded and returns the refreshed workflow DTO. |

Re-open records governance action `Reopened = 10` without changing stages, routes, publication metadata or Offering activation.
A stale/missing stamp uses `Admissions.WorkflowConcurrencyConflict`; invalid lifecycle transitions use the existing governance-transition error.
See [product.md](./product.md#workflow-builder-publication) for historical-status restoration and family serialization.

## School Exit clearance summary and outstanding approval

New transition creation through `POST /api/students/records/transitions/preview` and `/batches` accepts only `Withdraw`, `Transfer` and `Graduate`. The former transition options and return creation/preview routes have been removed. Scoped historical reads remain available. Renewal and return recovery endpoints are removed. Migrations 20261226130000 and 20261226140000 close pending legacy requests and provenance-matched unactivated owner journeys with audit events. Existing activated enrollments and Finance records are retained; only School Exit and its corrections permit new Records transition state changes.

`GET /api/students/records/transitions/school-exit-summary` accepts `studentId`, `academicYearId`, optional `outcome` (`Withdraw`, `Transfer`, `Graduate`) and optional `effectiveDate`. It requires `Students.Records.Transitions.View`, tenant/student/enrollment scope and Records eligibility. The normal Result envelope contains scoped identity, source concurrency stamps, `canSubmit`, server-derived `canExitDirectly`, `fees`, `library`, `documents` and `pendingTransitions`.

Fees expose `status`, `detail` and nullable `outstandingAmount`; amounts require canonical `Finance.Fees.FeeCollections.View` and Finance scope. Missing or invalid evidence is `Unavailable`, denied monetary access is `Restricted`, and neither implies a zero balance. Library returns only the internal readiness count and Clear/Pending state. Documents require Student List View and unmasked Identity; their items describe uploaded document-type evidence, never physical-original custody or return.

School Exit preview and batch submission use the internal Finance balance projection for clearance. Staff with scoped Records transition permissions can submit eligible exits. Preview proration amounts require `Finance.Fees.FeeCollections.View` and the existing Finance scope.

Existing preview/batch/decision routes remain authoritative. Preview rows expose `approvalRequired` and `outstandingItems`; transition rows expose `outstandingOverrideRequired` and `outstandingItems`. School Exit creation by a current database member of the protected tenant `admin` role uses direct execution, subject to the same permissions, scope, readiness and effective-date checks. The server records `DirectExitAuthorized`, the submitted reason and frozen owner evidence, and rechecks admin membership at execution. Other staff require the configured independent status approval stages even under a Direct policy. Approval input accepts `outstandingReason` (required, maximum 1000 characters, whenever pending money/books exist at that stage). Only owner-classified `OutstandingFees` and `OutstandingBooks` are reviewable. Malformed assignments, proration errors, reconciliation and other blockers remain blocking. Scheduling and application recheck recorded authority and exact outstanding evidence. Changed balances/new books require fresh review. Fee and library obligations remain with their owners.

Pending School Exit rows expose `readinessIssues` and the current blocking `lastError` on list/detail. A scoped request left in a previous academic year remains readable and cancellable with its existing stamp and permissions; `InvalidTransitionYear` identifies the outdated source and its clearance summary is Unavailable with `canSubmit: false`. Promote/Repeat preview, scheduled application and checklist activation check for pending exits in the source year, returning `ExitAlreadyPending` until the exit is resolved or cancelled.

Business errors include `Students:Records:OutstandingReasonRequired`, `OutstandingApprovalNotConfigured`, `OutstandingReviewRequired`, `OutstandingReviewChanged`, and `ExitAlreadyPending` (with the same prefix). Batch idempotency, concurrency stamps, serializable operations, frozen policy, effective dates and withdrawal proration retain their existing contracts. Approval evidence uses existing transition extra properties and immutable events; no migration or permission reseeding is required.

## Inquiry inheritance contracts

| Endpoint under `/api/student/enrollment/admissions` | Existing authority | Result |
| --- | --- | --- |
| `GET forms/{id}/inheritance/sources?skipCount=0&maxResultCount=25` | `AdmissionForms.ViewUsage` plus scoped Offering discovery | Paged exact Inquiry versions, approval status and accessible Offering connections. |
| `POST forms/inheritance/preview` | `AdmissionForms.Manage` | Read-only effective Registration definition, field issues and read-only Inquiry context for a selected source and optional unsaved Registration draft. |

Form DTOs and draft writes carry optional `inheritance` with `enabled` and source entries containing `inquiryFormDefinitionId`, reviewed `fieldMappings`, and optional `sectionPlacements` entries with `sourceSectionCode` and `targetStepCode`. A placement changes the Registration step for a whole section from that exact Inquiry version in a step-by-step layout. The retained `requiredFieldIdentities` and `layouts` properties are accepted for policy compatibility and remain inactive. Preview input contains `inquiryFormDefinitionId`, optional `registrationFormDefinitionId` and optional `draft`. A preview does not create a form/application, approve a source or modify routing. Effective fields carry `fieldIdentity` and optional `inheritedFrom` provenance, retaining the original source key for prefill even when a reserved legacy starter maps to a canonical Registration binding. The application-form response keeps the existing definition/value shape and adds safe source context.

New Registration drafts store `inheritance.useRegistrationSteps` after an inheritance write or version copy. Effective schemas place source sections at the start of the first Registration step and retain Inquiry step visibility as section visibility. Composed single-page definitions share a single `REGISTRATION_PAGE` group and retain their single-page layout type. An editable draft can set `inheritance.enabled` to false while retaining its approved sources. The existing published and frozen policies retain their saved layout. Historical policies without `useRegistrationSteps` continue to honor `inheritance.sources[].stepNames`, with at most 500 nonblank titles of at most 128 characters per source, keyed by the effective Inquiry step code.

Existing publish validates every approved source composition. Active routes and application start enforce compatibility; incomplete inactive drafts retain their existing save behavior. Published/base definitions stay immutable. Legacy requests without inheritance settings retain existing behavior. `Admissions.FormInheritance...` business failures identify invalid policy, incompatible source or unavailable frozen schema without weakening existing tenant, permission, ownership or concurrency checks.

Registration draft fields can carry `inquirySectionPlacements`, an optional object keyed by approved Inquiry version ID with the destination’s original section code as its value. The saved field keeps its own code and Registration binding. Composition places it after the source questions without marking it as inherited. Other Inquiry versions continue to use the field’s authored section unless they have their own placement. The mapping is saved in existing form metadata and counts as a change between form versions.

Each approved source can also store `sectionOrder` and `fieldOrder` for the effective Registration layout. Order entries distinguish original Inquiry codes from authored Registration codes. Inherited questions retain their source identity and rules. Moving one between sections requires always-visible, non-repeatable sections. The read-only Inquiry context stays separate from submitted answers even when displayed inside a Registration section.

Inheritance previews with a draft return `emptyInquirySections` as builder drop targets after their last question moves. An approved source can store `removedEmptySectionCodes` to dismiss those empty targets for that Registration and Inquiry version. The optional `removedEmptyRegistrationSectionCodes` suppresses empty authored Registration sections in the composition for that source only. Sections that contain composed fields or Inquiry context remain visible. Neither setting removes fields from the saved definitions or affects direct Registration.

Discovery includes exact versions captured by tenant inquiries on accessible connected Offerings. Archived source retention requires this captured history or an enabled previously Published/Archived Registration-family approval; an unsaved draft cannot manufacture that proof. New Offering source selection still requires Published. Discovery returns source/version and connection metadata, not applicant answers.

### Mobile student profile photo

The existing `GET /api/mobile/v1/students/{studentId}/profile` retains its portal association read contract and includes nullable `photo` metadata. Photo access is built into valid authenticated student-self and guardian associations; no web permission configuration is required.

Photo metadata contains `hasPhoto`, private `url`, opaque `version`, `maxBytes:3145728`, `allowedContentTypes:["image/jpeg","image/png"]`, `canView`, `canUpdate`, `requiresApproval`, `expectedSnapshot`, and `pendingChange`. Authorized linked accounts receive `canView:true`, `canUpdate:true`, `requiresApproval:false` and the current snapshot. Legacy photo grants/denials and Records onboarding, read-only modes and photo masks do not govern this mobile capability. Other profile fields and staff workflows keep their existing rules. Tenant, active-account and persisted-association checks apply on every operation, including application of the change.

| Method and route below `/api/mobile/v1/students/{studentId}/profile/photo` | Contract |
|---|---|
| GET root | Authenticated official image; 404 when no canonical photo; private, no-store response |
| POST `/drafts` | Multipart `file`; returns Result `{id,photoUrl}`; JPG/JPEG/PNG, declared MIME and file signature agree; decoded image bounded to 4096px per edge; inclusive 3 MiB limit and bounded HTTP stream |
| GET `/drafts/{draftId}` | Authenticated draft bytes; tenant/student/requester ownership checked |
| POST `/changes` | JSON `{photoDraftId,expectedSnapshot,clientKey}`; immediate zero-approval update; successful Result PhotoChange has status Applied |
| GET `/changes/{changeId}` | Result PhotoChange for the verified linked student and requesting portal actor |

PhotoChange contains `id`, `studentId`, native Records `status`, optional authenticated `proposedPhotoUrl`, `createdAt`, `rejectionReason`, and `exceptionCode`. Only Applied changes replace `Student.PhotoBlobName`. Exact actor/payload/snapshot retries return the original applied change; mismatched keys return `Students:Records:IdempotencyConflict`. An in-flight zero-approval change still prevents concurrent replacement until it finishes. Older approval-based requests are retained without blocking new mobile updates; their snapshot checks prevent overwriting a newer image. A nonapplied immediate command returns a business failure rather than a successful save. Other safe errors include `PhotoChangePending`, `InvalidPhoto`, `PhotoTooLarge`, `InvalidPhotoDraft`, `StaleSnapshot`, and `AuthorityChanged` under the `Students:Records:` prefix.

Metadata pendingChange reports an in-flight zero-approval photo change without exposing another actor's draft URL. When no immediate change is in flight, it reports the latest zero-approval photo change only if it is the caller's portal submission. Legacy approval-based requests remain in staff history rather than disabling the mobile picker.

## Parent Registration link APIs

Staff routes use `/api/student/enrollment/admissions/applications/{applicationId}/parent-registration`. Reads require existing Applications View; commands require existing Applications Add/Edit and application scope. Document delegation additionally requires the existing Documents Add/Upload authority. Application services repeat the authorization boundary; no new permission grant or reseeding is introduced.

| Method / suffix | Contract |
|---|---|
| GET root | Saved recipient choices, request/delivery/progress, concurrency stamp, correction choices and server capabilities; never the stored token |
| GET `/email-history` | Registration-link snapshots and recorded Communication attempts for this application; requires Applications View and returns safe provider guidance without protected links or raw provider diagnostics |
| POST `/send` | `{recipientRelationship, validityDays?, concurrencyStamp, idempotencyKey}`; create or replace an initial link and queue email |
| POST `/copy-link` | Send `{requestId, concurrencyStamp, idempotencyKey}` to copy the current writable initial link with its existing expiry, or `{recipientRelationship, validityDays?, concurrencyStamp, idempotencyKey}` to issue a link without email when no live link exists. Returns the private URL in a no-store response. |
| POST `/reactivate` | `{requestId, validityDays?, concurrencyStamp, idempotencyKey}`; set a new expiry on the latest eligible expired initial request and return refreshed context. The original URL works again. |
| POST `/email` | `{recipientRelationship, email, expectedEmail, reason?, concurrencyStamp, idempotencyKey}`; compare the saved adult email and application stamp, save an eligible draft contact, synchronize compatible draft answers, revoke prior links and return refreshed context without sending |
| POST `/corrections` | `{recipientRelationship, notes, fieldCodes, documents:[{stageInstanceId,requirementCode}], concurrencyStamp, idempotencyKey}`; grant only requested eligible changes |
| POST `/revoke`, `/takeover`, `/retry-delivery` | `{concurrencyStamp,idempotencyKey}`; retries retain the existing eligibility and uncertain-delivery safeguards |
| POST `/apply` | Command plus `{reason}`; apply a ready post-submission proposal through the audited form-correction owner |

Recipients expose `canChangeEmail` and `emailChangeBlockedReason`; submitted or linked/shared contact edits retain their governed owner. `canRequestDocumentCorrections` identifies the current eligible Documents stage; a document-only correction has empty `fieldCodes` and nonempty current-stage `documents`. `emailDeliveryBlockedReason` explains an explicitly unavailable Email setup without blocking staff form editing. Application-wide profile scope is revalidated for email changes, and exact command retries never restore an older email after a later edit.

New initial links and reactivations use a positive whole-number `validityDays`, defaulting to 7. Expiry is counted from the command time and must be a representable date. Copy-only links start with delivery status `NotSent`. The staff context exposes `canReactivate` when the latest initial request expired while `Invited` or `InProgress`, the saved recipient and original sender still pass authorization, and the current staff member has the applicable permissions and scope on the draft Registration Form. Revoked, superseded, handed-in and correction requests are ineligible.

Reactivation retains the token, grant ID, recipient, progress, answers, files and delivery history. It enqueues no email and cancels an expired invitation's queued attempt so it cannot dispatch after reactivation. Staff can share the original URL through Copy link when the protected token is retained. Eligible legacy links with a cleared protected token work again for parents who still have the original URL. The response and history include the new expiry and safe metadata. Existing expiry storage supports the new commands.

Public routes use `/api/public/admission-registration` and require exactly one `X-Admission-Registration-Token` header. They return raw context rather than the staff Result envelope. Responses are private/no-store. The frontend receives its token in a URL fragment, keeping it out of route/query logging.

Parent invitations include a common five-rule guide in the token-free campaign text. SMTP registration delivery creates an email-safe HTML body only in the transient gateway request, with an encoded saved-recipient greeting, application reference and private Complete Registration link. Ordinary SMTP messages retain plain-text delivery and link appending; other providers retain their existing payload. Capital-letter copy is guidance only where requested, not automatic normalization or a new form validator. The public frontend and API do not require a parent account. Email URLs come from `App:ClientUrl` (legacy fallback `App:AngularUrl`) and must point to the frontend for the issuing backend/database; changing a localhost email's hostname alone does not transfer its grant.

| Method / suffix | Contract |
|---|---|
| GET root | Public-safe frozen definition/values, school/applicant context, editable codes, requirements, capabilities and opaque `snapshotToken` |
| GET `/branding/logo` | Reauthorizes the private registration link and returns only the effective Institute Setup logo for the application's offering. Returns 204 when no logo is configured or the effective logo is hidden. |
| PUT `/draft` | `{snapshotToken,idempotencyKey,values:[{fieldCode,valueJson}]}`; initial shared draft save or restricted later proposal |
| POST `/hand-in` | `{snapshotToken,idempotencyKey}`; validate completeness and lock parent editing without formal submission |
| POST `/documents/{stageInstanceId}/{requirementCode}` | Multipart `file`, `snapshotToken`, `idempotencyKey`, optional `notes`; canonical file validation and new private evidence revision |
| GET `/files/{evidenceId}` | Private binary, reauthorized against this request/application/requirement |

Public schema omits protected identity, sibling and staff metadata. The allowlisted `runtimeBindingKey` preserves display/validation semantics only; it grants no write authority. Snapshot checks reject stale writes while exact retries reuse their operation. Error family `Admissions.ParentRegistration` includes `.Unavailable`, `.Conflict`, `.Invalid` and `.Incomplete`; field validation uses `data.FieldErrors`. Expired/revoked/unknown tokens share the unavailable response without applicant details.

Canonical evidence now permits a null staff `submittedBy` for a parent upload and supplies `parentRegistrationId`/`parentContactJson` to authorized staff history. Existing staff rows retain their attribution. Review and apply `20261104101347_AddAdmissionParentRegistration` before enabling these endpoints; source generation does not mean a database has been migrated. See [testing](./testing.md#parent-registration-validation).

## Configurable student identity-card designs

The existing Student I-Card template DTO adds `schemaVersion` (default 1), nullable `layoutJson` and `printSettingsJson`, and `backSideEnabled` (default false). Schema 2 accepts `classic-identity` alongside existing presets. New configuration stays in existing template JSON and immutable issued snapshots, without a database migration. Old saved/issued templates remain readable and use their existing renderer. Schema 1 does not accept new layout/back configuration.

Schema-2 layouts retain canvas `width`/`height`, orientation, colours and positioned `front.elements`/`back.elements`, and require physical `widthMm`/`heightMm` of 30–200 mm.
Student data bindings are `StudentName`, `GRNumber`, `Class`, `Division`, `AcademicYear`, `DateOfBirth` and `RollNo`.
`RollNo` is a schema-2 binding captured from the student's current placement under the existing scope and Identity masking checks.
`CardNumber`, school name/address, header/footer and static text are also supported.
A dynamic text element may include an optional `prefix` of up to 150 characters, applied before its resolved value in PDF output.
Layouts without `prefix` continue to use their saved label and separator settings.
The `fields`, photo and QR settings apply to both sides. Barcode elements use the existing card number.

The [employee identity-card print contract](../hr/api.md#configurable-employee-identity-cards) defines the shared millimetre settings, element/font limits, fixed-size A4 capacity, duplex reflection, back rotation/calibration and side selection. Student export uses those settings with the existing request's cards-per-page selection. Issued download/reprint uses card-sized output from the frozen configuration, preserving the existing school-identity snapshot and authorized photo/logo loaders. Disabled backs produce no empty pages. Class assignment preview, print, and issue reduce overflowing Student Name text to a fitting font size within the schema-2 limit. This adjustment belongs to each card snapshot. Text that still overflows returns an actionable configuration error. Existing scope, masking, cohort transfers, permissions, idempotency and document events remain authoritative.

Class assignment `/export` outputs A4 sticker sheets at the configured finished card dimensions, with trim marks outside the occupied grid and bleed. It uses at least 5 mm of layout margin to leave room for marks. The PDF omits missing asset and empty-field placeholders, unissued card-number content, and the repeated year on the classic front. Bulk export continues to use the selected students without issuing a card number.

The [visual studio contract](../hr/api.md#visual-studio-assets-and-personal-photo-edits) also defines static raster images, rotation/opacity, line and shape border styles, ellipse and typography styles, strict decoding and payload limits. `GET /api/students/records/ids/photos/{studentId}` returns the normal Result envelope with `{recordId,imageData,sourceHash}` in `data`; the hash covers the current original photo bytes. I-Card View, active tenant/actor, Student Records eligibility, current student UserScope and Identity masking are checked before the photo blob is read.

Student `POST /api/students/records/ids/export` and `POST /api/students/records/ids/issue` accept optional `photoEdits: [{recordId,sourceHash,imageData}]` under their existing Add action. All selected students are authorized before validating edits; IDs must belong to that cohort and hashes must match their own current original photos. The shared 512 KB per processed raster, 2048 × 2048 dimensions and 8 MB batch limits apply. Any invalid or stale edit rejects the request before issuance writes. Each issued card freezes only its own processed photo in private `_ProcessedPhotoData` inside its existing `StudentSnapshotJson`. Download/reprint use that frozen raster even if the original blob later changes or is removed. The original profile photo, reusable template and other students' snapshots are untouched; public card/history DTOs omit private snapshot keys and template reads contain no personal photo overrides. No database migration is required.

The shared original-reader compatibility and safe decode/normalization rules apply to student photos as well. Photo responses disable browser/proxy caching. `photoEdits` and nested `imageData` are excluded from action audit parameters, and `StudentSnapshotJson` is excluded from entity property-change audit payloads. Selected students, document identifiers/status, operator metadata and explicit issuance/download/reprint events retain their existing auditing.


## Student Records report history

`GET /api/students/records/reports` lists the active caller’s own Records export jobs in the current tenant and requires Reports View.
Optional `reportType` matches an exact Records report key.
Optional `search` accepts up to 128 characters and matches part of a display title, generated filename prefix or current job status, ignoring case.
Expired jobs match the `Expired` status even when they previously completed.
Both filters apply before `totalCount` and paging.
Optional `sorting` accepts one column and an `asc` or `desc` direction for `reportType`, `fileName`, `creationTime`, `completedAt`, `expiresAt`, `rowCount` or `status`.
The default is newest creation time first, and job ID breaks ties for every order.
`completedAt` comes from the audit timestamp of completed jobs and remains available after expiry when recorded.
Download requires current Records Reports View and Add grants, ownership, per-report authority, saved subject scope where applicable, and an unexpired job.

## Student Records report export formats

`POST /api/students/records/reports` accepts optional `format` with the exact values `pdf` and `excel` for every supported Records report type.
When it is omitted, `AddressLabels` and `StudentDetailForm` default to PDF and all other types default to Excel.
Invalid format strings return `Students:Records:InvalidReport`.
The saved request keeps the explicit format and filters, and existing jobs without a saved format use the same defaults.
A replay with the same `clientKey` and equivalent default format returns the original job, while a different format triggers `Students:Records:IdempotencyConflict`.
The job's resolved `format` and `fileName` match the download media type and extension (`application/pdf` and `.pdf`, or `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet` and `.xlsx`).
PDF uses the A4 label and detail layouts for those two printable reports and the school-branded table layout for other reports.
Both formats reuse the same scoped and masked rows and publication and download checks.

## Student Records summary reports

The existing `/api/students/records/reports` preview and export job endpoints support five summary types.

| Type | Columns |
|---|---|
| `DivisionStrength` | Board, Medium, Class, Division, Active students |
| `GenderStrength` | Board, Medium, Class, Division, Gender, Active students |
| `GenderSummary` | Gender, Active students |
| `MotherTongueSummary` | Mother tongue, Active students |
| `AgeSummary` | Age (years), Active students |

All five require `academicYearId`. Optional `boardId`, `mediumId`, `standardId` and `divisionId` narrow the authorized cohort. The population is Directory-eligible active students with an active enrollment in the selected year, counted once. `studentId` and `status` are unsupported.
Reports View and Student List View authorize the scoped read. Reports Add is required for queueing, cancellation and download. Existing job ownership, authority checks and expiration apply.
Preview `totalCount` is the number of groups and `grandTotal` is the full-filter active student count, independent of paging. Both export formats include every group and a Grand total row.

`AgeSummary` requires `ageAsOf` as a school calendar date in `YYYY-MM-DD`. The same saved date controls preview, queued generation and the workbook sheet name. The other summary types do not accept this field.
Demographic summaries read stored profile fields. Missing values and dates of birth that cannot be used on the reference date are reported as Not recorded. Existing Records field masks can make the demographic report unavailable with `Students:Records:RestrictedFields`.

The seven Summaries reports support enhanced `listFilters` academic multi-selection arrays, with empty arrays meaning all permitted values. Existing requests without enhanced filters retain their legacy schemas. Additional enhanced criteria and output are:

| Report | Criteria and output |
|---|---|
| `DivisionStrength` | `capacityStatuses` (`Available`, `Full`, `OverCapacity`, `Unassigned`), `includeEmptyDivisions` (defaults to true). Board, Medium, Class, Division, Active Students, Capacity, Occupied Seats, Available Seats, Occupancy %. Capacity is configured division strength; occupied seats count active scoped enrollments. Unassigned placements have no capacity. |
| `AgeSummary` | `birthDateAvailability` (`Recorded`, `Missing`), `minimumAge`, `maximumAge` (inclusive completed years, 0–150), `ageAsOf`. Age (Years), Students, Percentage. |
| `AgeStudentList` | Same age criteria and optional `genders`. GR Number, Student, Class, Division, Gender, Age in years, months and days. Raw birth dates are not exposed and masks apply. |
| `GenderStrength` | `genders` (`Male`, `Female`, `Other`, `NotRecorded`). Board, Medium, Class, Division, Male, Female, Other, Not Recorded, Total. One row per placement. |
| `GenderSummary` | `genders`. Gender, Students, Percentage of the filtered cohort. |
| `AdmissionCategoryList` | `admissionTypes` (`General`, `Rte`, `Management`, `Staff`, `NotRecorded`). GR Number, Student, Board, Medium, Class, Division, Admission Type from the original recorded admission. |
| `StudentDataVerification` | `verificationIssues` (`GrNumber`, `BirthDate`, `Division`, `PrimaryPhone`, `Gender`, `RollNumber`). GR Number, Student, Class, Division, Missing Details, Issue Count. Any selected issue matches; all visible issues are listed for the matched student. Missing roll number is checked for assigned divisions. |

Summaries count matching students or divisions across all pages. Age filters apply to visible usable birth dates, with Missing available when no numeric range is selected. All export columns and saved criteria follow preview; existing scope, mask, job ownership and manifest checks apply.

## Student Records list reports

The existing preview and export job endpoints accept four individual student lists. Each requires `academicYearId` and accepts optional board, medium, class and division filters. Reports View and Student List View are required. Left Student List also requires Transitions View. Queueing and cancellation additionally require Reports Add.

| Type | Population and output |
|---|---|
| `DivisionStudentList` | Active Directory-eligible students with active enrollment in the selected year. Student, GR number, Board, Medium, Class and Division, with a serial that restarts per division and the saved enrollment roll number. |
| `GrNumberStudentList` | Same active population and placement columns, ordered by the school GR number. Excel retains the GR number as text. |
| `AgeStudentList` | Same active population and placement columns with age in completed years on required `ageAsOf`. Missing or unusable values display Not recorded. |
| `LeftStudentList` | Directory-eligible students whose current lifecycle is Left and whose latest effective, applied school exit belongs to the selected academic year's date window. Uses the exit's scoped source enrollment for placement. The optional `exitFrom` and `exitTo` bounds are inclusive. Columns include the exit date. |

`ageAsOf`, `exitFrom` and `exitTo` use calendar dates in `YYYY-MM-DD`, and are retained for regeneration. Open exit date bounds use the corresponding end of the selected academic year. The named lists respect Records field masks. Preview `totalCount` counts matching students. Exports contain every page in the same deterministic order.

The job stores a private subject-scope manifest for the completed export. Publication and download recheck those students against the original report scope, their current visibility, and their originally exported enrollment or exit. The existing owner, grant, policy and expiration guards also apply.

## Contact, Birthday, and demographic reports

| `reportType` | Source and output |
|---|---|
| `StudentContactList` | Scoped active Records enrollment. Student, GR number, class, division and primary phone. Identity and contact masks apply and Excel preserves phones as text. |
| `BirthdayWishList` | Existing Birthday roster, including its assignment restriction, Identity policy and leap-day convention. Student, class, division and birthday day/month. |
| `ReligionSummary` | Scoped active Records enrollment, counts by recorded religion. |
| `CasteCategorySummary` | Scoped active Records enrollment, counts by recorded caste category. |
| `BloodGroupSummary` | Scoped active Records enrollment, counts by recorded blood group. |

All five require `academicYearId` and support optional board, medium, class and division filters. Birthday requires `birthdayFrom` and `birthdayTo` in `YYYY-MM-DD`, with inclusive bounds and the roster's existing date range limit. Birthday View is the Birthday source grant. Student List View is the source grant for the other four. Reports View controls preview, and Reports Add controls queueing and cancellation.

The demographic reports return counts, a Not recorded group when needed, and the full-scope student total. The relevant Records policies apply before demographic fields are used. Named contact and Birthday exports recheck their saved subject scope and access before file publication and download. The private Birthday scope records each date and class placement, so two included occurrences for one student can be rechecked independently.

For Religion Distribution (`ReligionSummary`), Caste Category Distribution (`CasteCategorySummary`), Blood Group Distribution (`BloodGroupSummary`) and Mother Tongue Distribution (`MotherTongueSummary`), enhanced `listFilters` accepts `demographicValues` as a multi-selection of the corresponding recorded category values plus `NotRecorded`. The mother tongue API accepts `Malayalam` for the existing stored `Malyalam` enum value. Empty selections include all permitted categories. `showClassDivisionBreakdown` defaults to false, returning the demographic field, Students and Percentage. When true, the columns begin with Board, Medium, Class and Division and the denominator is the matching population within each placement. The summary contains Total Students, Recorded and Not Recorded. Blood Group Distribution also returns Rh Positive and Rh Negative counts, using normalized recognized blood group values. Percentages and totals use the filtered cohort across all pages. Missing and unusable source values count as Not Recorded; recorded caste categories are read from the student profile. The existing demographic field policies and source-year checks apply to both layouts before reading values. Requests without enhanced filters retain the legacy columns.

Student Birthdays (`BirthdayWishList`) and Student Exits (`LeftStudentList`) also accept the enhanced `listFilters` academic arrays. For Student Birthdays, supply `ageAsOf` as a fixed school calendar reference date. The columns are Student, Class, Division, Birthday Date, Day and Age (completed years, months and days). Age is available only with readable profile access and unmasked general fields; the export manifest rechecks age visibility. Summary counts cover all matching occurrences and use the reference date for today's and upcoming birthdays. Student Exits accepts `listFilters.exitTypes` with `Withdraw`, `Transfer` and `Graduate`. These filter the latest effective applied exit, with columns GR Number, Student, Class, Division, Exit Type, Exit Date and Exit Reason (subject to transition field masks), and full-scope counts by outcome. Legacy requests without `listFilters` keep their original columns.

## Operational Student Records reports

The existing Records report routes accept the following types. All require `academicYearId` and support optional `boardId`, `mediumId`, `standardId` and `divisionId`.

| `reportType` | Selection and output | Default format |
|---|---|---|
| `AddressLabels` | One label per active student with a visible, printable local address. The permanent address is used as fallback. The preview returns `skippedCount` for students without a printable label. | A4 PDF |
| `StudentDetailForm` | Requires `studentId`. Returns the permitted basic information, placement, GR number, guardian, contact and address fields as section, field and value rows. | A4 PDF |
| `StudentRegister` | Operational register for the selected year, ordered by GR number. Displays recorded enrollment placement and status, including eligible former students. | Excel |
| `StudentRegisterWithAddress` | Same register, with separate local and permanent address columns subject to field visibility. | Excel |
| `NewStudentAdmissions` | Fresh admissions with a persisted activation event, including eligible direct registrations. Requires inclusive `admissionFrom` and `admissionTo` school calendar dates in `YYYY-MM-DD`. | Excel |
| `AdmissionCategoryList` | Active students grouped by saved original Admission Track. Optional `admissionTrack` accepts `General`, `Rte`, `Management`, `Staff` or `NotRecorded`. | Excel |
| `StudentDataVerification` | Read-only list of active students with missing visible DOB, GR number, division or primary phone. | Excel |

Reports View and Student List View gate preview. Queueing and download require Reports Add. The admission category list also requires Applications View. New admissions requires Applications View and Onboarding View. Registers show Transfer outcomes when Transitions View allows them; other users see the general Left status. All reports reuse academic scope and Records field masks. The saved subject scope is checked again on publication and download.

The Student Detail picker uses the existing Directory endpoint with `requireEnrollment=true` and the selected academic year. The option limits results to Records-eligible students with a matching scoped enrollment, and applies Identity masks from both the selected and profile year.

Address labels and student detail exports require at least one matching row in either format.

The eight reports in the Student Lists category accept optional `listFilters` for the enhanced layout. Its `boardIds`, `mediumIds`, `standardIds`, and `divisionIds` are multi-selection arrays, applied to the scoped enrollment in the selected academic year. Values within a field match any selection and separate fields apply together. Empty arrays mean all permitted values. Existing requests without this object retain their historical columns and scalar filters.

| Enhanced report type | Additional criteria and output |
|---|---|
| `DivisionStudentList` | `genders` and `rollNumberAvailability`; per-division serial, GR Number, Student, Gender, Class, Division, Roll Number and division totals. |
| `GrNumberStudentList` | `grNumberAvailability`; GR Number, Student, Board, Medium, Class, Division, Roll Number and missing GR total. |
| `StudentContactList` | `contactAvailability`; Primary Phone and Alternate Phone with the identity and placement columns and contact totals. |
| `AddressLabels` | `addressAvailability`; Student, Address, Address Source. All includes printable labels. Selecting Missing includes visible missing-address records for audit and uses a tabular PDF when missing rows are present. The totals describe the full academic scope. |
| `StudentDetailForm` | `sections` selects permitted personal, placement, guardian, contact and address rows for the required student. |
| `StudentRegister` | `statuses`; enrollment status, roll number and consistent identity/placement columns with status totals. |
| `StudentRegisterWithAddress` | `statuses` and `addressAvailability`; register columns plus Local Address and Permanent Address. |
| `NewStudentAdmissions` | `admissionTypes` and required activation date range; register identity/placement, Admission Type, Activation Date and Source, with class totals. |

The existing GET preview binds nested array fields by indexed query keys such as `listFilters.standardIds[0]` and `listFilters.enhanced=true`; POST creation saves the nested object. The same filtered readers and named subject guards serve preview and both exports. The Records field masks govern both the rows and filters on gender, identifiers, phones and addresses. Missing-field totals count only visible data.

## Compliance report projections

The existing `/api/students/records/reports` family accepts four additional string `reportType` values; the Directory, Changes, Documents and Transitions contracts remain supported.
No new controller or storage migration is required: job type storage is an existing string and scope remains the existing request JSON.

| Type | Factual output beyond Student / GR number / Board / Medium / Class / Division |
|---|---|
| `UdiseBaseline` | Masked Aadhaar, APAAR, PEN and UDISE code; saved identity verification, APAAR consent, UDISE sync and last recorded export |
| `GujaratCompliance` | Same columns, limited to the saved `EducationBoardType.GSEB` |
| `IdentityExceptions` | Masked Aadhaar/APAAR, saved verification and consent; includes absent compliance rows, either verification other than Verified, or consent other than Granted |
| `EligibilityTracking` | Saved RTE flag, scholarship status/scheme, masked application/caste-certificate references and certificate verification |

All four require nonempty `academicYearId`; optional `boardId`, `mediumId`, `standardId`, `divisionId` and `studentId` narrow the permitted current active Records population.
Current saved Student placement must match that year and the supplied filters; these outputs do not reconstruct historical identity snapshots.
`status` is unsupported, preview pages are 1–100 rows, and export uses the complete deterministic Student-ID-ordered scope.
Existing Reports View and Student List View plus `Students.IdentityCompliance.View` authorize preview/source reads; Reports Add additionally authorizes job creation and cancellation.
The worker and download path retain per-user tenant ownership, permission/policy/UserScope authority snapshots, cancellation, expiry and full-scope PDF and XLSX generation.

Canonical Records `general` policy masking applies to baseline identity/location and identity-status columns (Identity and Contact mask groups); `additional` policy masking applies to benefit tracking (Identity, Medical and Contact groups).
Identity Exceptions fails with `Students:Records:RestrictedFields` when the general section is masked, avoiding disclosure through exception membership/counts.
Visible identifiers expose at most their final four characters; Aadhaar uses only the stored last-four value, never the encrypted value or hash.
Missing compliance uses canonical not-provided/not-asked states and unavailable fields; no eligibility, state certification or official submission result is inferred.
Preview and export are reads and never update UDISE/verification statuses.

Enhanced `listFilters` is supported for all four Compliance types. Its academic selection arrays apply to authorized current student placement, and empty arrays include all permitted values. UDISE+ Student Status (`UdiseBaseline`) and GSEB Compliance (`GujaratCompliance`) accept Aadhaar/APAAR verification and APAAR consent plus UDISE sync status arrays. UDISE+ additionally accepts `penAvailability`, `udiseCodeAvailability` (`Recorded`, `Missing`), and optional inclusive `lastUdiseExportFrom` and `lastUdiseExportTo` school calendar dates. GSEB Compliance accepts `complianceMissingFields` (`MissingRecord`, `Aadhaar`, `Apaar`, `Pen`, `UdiseCode`) and limits its population to the stored GSEB board type. Aadhaar & APAAR Issues (`IdentityExceptions`) accepts the identity verification and consent arrays plus `identityIssueTypes` (`MissingRecord`, `AadhaarVerification`, `ApaarVerification`, `ApaarConsent`), returning every visible issue and its count for matched exception students. Benefits & Certificates (`EligibilityTracking`) accepts `rteStatuses` (`Yes`, `No`, `NotRecorded`), `scholarshipStatuses` (stored statuses and `NotRecorded`), and `casteCertificateStatuses` (stored verification statuses).

Selections within each filter use any-of matching; separate filters apply together. Enhanced preview and files share the new ordered columns, readable status labels, masked values and full filtered summary totals. UDISE export timestamps display school time. Missing compliance rows retain the canonical not-provided/not-asked states; benefit status remains Not Recorded for missing rows. Restricted fields suppress status-derived summaries and sensitive filtering is denied when the required fields are masked. Enhanced compliance exports also recheck the saved student subject scope before publication and download. Legacy requests without `listFilters` retain their original schemas and file access behavior.

## Student setup guide

`/api/student/setup` exposes authenticated school configuration guidance using existing exact Student View/Add grants.
No new permission, schema, migration, or configuration-write endpoint is introduced.

| Endpoint | Contract |
|---|---|
| `GET visit-status` | Returns `canAccessSetup`, `hasVisitedConfiguration`, and `firstVisitedAt`; reading never records a visit. |
| `POST visit` | Optional `settingKey`; verifies that setting's exact View grant and records the first school-wide entry atomically. |
| `GET {academicYearId}` | Optional `academicMediumId` and `standardId`; returns shared year progress and permission-filtered configuration states. |
| `PUT {academicYearId}/progress` | Saves guide metadata with required `concurrencyStamp`, `currentStageKey`, optional `currentSettingKey`, `deferredSettingKeys`, and `finishReview`; stale writes return 409. |

Stages are `welcome`, `admissions`, `numbering`, `records`, `workflows`, and `review`.
Settings are `admission-periods`, `admission-forms`, `admission-stages`, `admission-offerings`, `public-inquiry-links`, `assessment-slots`, `gr-number`, `roll-number`, `i-card-templates`, `houses`, and `certificate-settings`.
`canManage` requires both View and Add plus the owning configuration's data scope.
Periods use Admissions; Forms use Admission Forms; Stages use Admission Workflows; Offerings and Public Inquiry Links use Admission Offerings; Assessment Slots use Admission Assessments; numbering uses Onboarding; I-Card Templates use Student I-Card, Houses use House Management, and Certificate Settings use Certificate Templates View/Add.
Hidden settings remain `unavailable`, are not queried for configuration, and cannot be submitted as current/deferred settings.
Hidden saved deferrals are preserved and omitted from the caller's response.
States are `configured`, `empty`, `context-required`, or `unavailable`; presence is advisory and never certifies complete class coverage.
Numbering requires medium and class context and an applicable effective published rule; `configurationSource` identifies `school` or `academic-year` inheritance.
Assessment Slots are configured when the school has at least one saved, non-deleted slot template. Slots are school-wide and require no class or medium selection.
I-Card Templates are configured when the school has a usable non-deleted saved design. Certificate Settings are configured when an unarchived template has a published current revision. Houses use the selected medium catalogue and medium management scope. Saved progress referencing the retired `records-policy` key keeps its stage, other deferrals and review metadata; new progress writes accept only current keys.
Invalid input returns `ShikshaMitra:StudentSetup:Invalid`; malformed persisted guide metadata returns `ShikshaMitra:StudentSetup:InvalidStoredState` without resetting data.

## Certificate selection context

With `includeActiveStudentList=true` and an academic year, directory rows report `isCurrentAcademicYear` from the permanent Student record. A historical enrollment can still supply the displayed class and division for history. This flag lets clients withhold generation for a past placement while the server retains its issuance year guard.

Directory requests with `includeActiveStudentList=true` additionally match the full student name and admission/registration form number case-insensitively. Matches remain inside the existing tenant, user scope, year and Identity-visibility predicate; the flag still requires Certificates.View.

Certificate preview and creation accept optional `expectedAcademicYearId`. When supplied, it must match the permanent Student current academic year; a mismatch, including an unset current year, returns `Students:Records:CertificateYearMismatch` before preview or issuance. Creation rechecks this within the issuance transaction and before recovering an existing request. The selected-student client supplies its retained source year; omitted values preserve existing client compatibility. The guard does not create historical-placement certificates or limit all-date per-student history. GET `/api/students/records/certificates/students/{studentId}/history` returns metadata for all certificate types; GET `/api/students/records/certificates/{certificateId}` returns its saved snapshot. Reprint, duplicate and void retain their existing permissions, reasons, numbering and snapshot rules.

Original Leaving Certificate issuance allows one non-voided original per tenant, Student and eligible exit. The existing request key recovers the saved certificate; a different request for an exit with an active original returns HTTP 400 with `Students:Records:LeavingOriginalAlreadyIssued`, including when the requested issue year differs. The absence check and insert run in one Serializable transaction with bounded persistence retries. Reprint uses the original identifier, and the reasoned Duplicate operation creates a linked copy with its own number. A new original can be generated once the prior active original has been voided. Historical certificate records and their audit events remain available.

### Certificate design settings

`/api/students/records/certificates/design-templates` lists named designs by `certificateType`. `{id}` reads a template, and `{id}/versions/{revisionId}` reads a frozen published revision. `starter` returns the built-in layout for the type, and `placeholders` returns approved `{{Key}}` fields. `POST preview` renders a synthetic sample PDF with a validity watermark. Reads and sample preview require `Students.Records.CertificateTemplates.View`. Save draft (`POST` collection), publish, set default and archive (`POST {id}/publish`, `{id}/default`, `{id}/archive`) also require `CertificateTemplates.Add`. Existing template writes require both template-management grants. Mutations use a concurrency stamp for existing templates. A draft never replaces the current published version until publication.

`GET options?certificateType=…` requires `Students.Records.Certificates.View` and returns published revision IDs, names and the default flag. Issuing clients can send one `templateRevisionId` to Preview and Create. Omitting it retains the current standard design for existing clients. `includePdfPreview: true` on a custom preview and `includePdfPreview=true` on a saved custom read request the shared renderer's PDF. Custom previews return a `previewFingerprint` that issuance may pass as `expectedPreviewFingerprint`. A source or branding change rejects a stale issuance before writing. A confirmed request still replays its existing certificate even after the design is retired. Pre-issuance PDFs have a validity watermark and omit signature image bytes.

The design migration adds template and revision tables. It preserves existing header/footer configuration and issued snapshot data. Template revisions, resolved wording, official particulars and captured School Identity asset references are frozen in the issued snapshot. Changing a default, republishing, or archiving applies to future issuance.

The `particulars` block's optional `text` controls the presentation of GR number, class, division and academic year. `null` or an omitted value uses the standard rows. Custom text replaces those rows and resolves `{{GRNo}}`, `{{Class}}`, `{{Division}}` and `{{AcademicYear}}`. An empty string omits the four rows. The remaining official particulars render from the certificate snapshot. Sample preview and issued PDFs use the same layout rules.

For the standard design, focused certificate previews may request `includeBranding: true`. Saved reads may use `GET /api/students/records/certificates/{certificateId}?includeBranding=true`. Under the existing Certificates.View and student scope checks, the optional `branding` response contains PNG/JPEG `logoDataUrl` and `bannerDataUrl` resolved from the template's captured SchoolIdentity asset IDs. The `branding` object excludes signature bytes. Plain reads and previews, generation and batch history remain image-free in their JSON responses. Missing configured assets leave branding absent. Saved and duplicate reads retain their original assets after Institute Setup defaults change. Existing explicit template overrides and Hidden choices retain precedence for the standard design.

Preview and generation also accept optional `omitSchoolBranding`. With `true`, the certificate omits logo and banner after resolving its effective school assets and template overrides. School name, address and the PDF signature retain their existing behavior. The issued snapshot stores the choice for saved View, Download, Reprint and Duplicate. Omission defaults to `false` for existing callers and snapshots. A retry with the same choice recovers the existing issuance; reusing that key with the opposite choice returns `Students:Records:DocumentIdempotencyConflict`. `includeBranding` continues to control only whether the response carries image bytes.

## Admission Reports

All routes below use `/api/student/enrollment/admissions/reports`. They require `Students.Admissions.Reports.View` and an active tenant staff identity. Generation and download also require `Students.Admissions.Reports.Add`.

| Route | Contract |
|---|---|
| `GET /options?academicYearId=...` | Report types and document sections permitted by source grants, scoped period/offering/counsellor options, and generation access. |
| `GET /document-types?academicYearId=...&documentSection=...` | Document names from accessible checklist rows for the selected year and permitted Admissions or Student Setup section. |
| `POST /preview` | Named columns, filtered rows, total count and report-specific summary. Applies a required year and optional academic/report filters to the scoped data. |
| `POST /exports` | Saves the normalized request and queues the full report. Send `format` as `pdf` or `excel`. Omitted format defaults to Excel. The client supplies a UUID `clientKey` to retry the same request. |
| `GET /exports` | Paged, requester-owned history with file format, status, file availability and saved filters. Previously generated Excel jobs report `excel`. |
| `GET /exports/{id}/download` | Authenticated PDF or XLSX download for an unexpired completed job. Checks ownership, current source permissions and the captured academic scope. Detailed reports also recheck exported records against their live source scope. |

Source View grants are Inquiry for `Inquiry`, Applications for `Applications`, Applications and Onboarding for `Decisions`, and Inquiry, Applications and Onboarding for `Overview`. `Documents` authorizes Admissions document verification or Onboarding separately according to the selected section. Generation and preview use the same report readers. Preview returns up to 100 rows per request and generation limits the full result to 100,000 rows. PDF uses the school’s configured report branding. Overview exports include separate activity and current-queue totals. Document Verification exports include document and case totals. Files are available for seven days. Admission and Student Records histories are separated in the shared job store. Student report workers stop after three abandoned generation leases. Hourly retention removes expired completed files and private scope manifests while preserving job history.

Inquiry requests accept an optional `inquiryFilters` object with arrays for `cycleIds`, `boardIds`, `mediumIds`, `standardIds`, `tracks`, `offeringIds`, `sources`, `inquiryStatuses`, `followUps`, `handlerIds`, and `followUpActorIds`. Values within an array match any selection. Separate fields combine, and an empty array applies no restriction for that field. Older scalar filters remain valid when the corresponding array is omitted or null. The existing `isTransferred` scalar remains available. Options provide `inquiryHandlers` and `followUpActors` from the authorized inquiry scope for the selected year. Preview and new exports use the same ordered columns.

Application requests accept `applicationFilters` with the same scope arrays plus `stageNames`, `statuses`, `pendingWith`, and `dateFields`. Empty scope and status arrays match all authorized values. An empty `dateFields` matches applications with a start or submission in the selected date range. Older scalar filters retain their behavior if the corresponding array is omitted. Options include current application stage names by offering within the authorized year.

Decisions requests accept `decisionFilters` with the same scope arrays plus `outcomes`, `finalizationStatuses`, `activationStatuses`, `dateFields`, and an optional `queue` of `decision`, `finalization`, or `activation`. Empty categorical arrays include all authorized values. An empty `dateFields` includes either event in a selected range. Preview returns `decisionQueues` counts after the report filters and before the queue restriction. Preview and new exports apply the same selected queue and return the same columns. Requests saved without `decisionFilters` keep their historical criteria and column layout.

Documents & Verification requests accept `documentFilters` with the common scope arrays plus `documentTypes` (document names), `statuses` and `requirements`. The required section uses `admissions` or `setup`. The two sections retain their independent source grants. Empty arrays include all authorized values. `statuses` accepts `missingRequired`, `missingOptional`, `pendingReview`, `accepted`, `replacementRequested`, `waived`, and legacy `missing`. Requirements accept `required` and `optional`. The preview and exports return the same five columns and two pending totals across the filtered rows before pagination. Requests saved without `documentFilters` retain their historical layout and filters.

Admissions Overview requests accept `overviewFilters` with the common scope arrays. `groupBy` accepts `day`, `week`, or `month` and defaults to `week` for new requests. Calendar weeks start on Monday in school local time. Activity is grouped by calendar period and class across selected admission tracks. The date range filters each event before aggregation. Current pending decision, finalization and activation counts use the selected academic scope independently of the date range. Preview and new exports use the same period column and four activity metrics. Older requests without `overviewFilters` retain their original track-based columns and monthly default.

## Student Diary

All routes use `/api/app/student-diary`.

| Route | Permission / portal rule | Purpose |
|---|---|---|
| `GET /students` | `Academics.StudentDiary.View` | Paged student roster within staff assignment scope. |
| `GET /students/{studentId}/subjects` | `Academics.StudentDiary.View` | Assigned subjects and whether a general remark is allowed. |
| `GET /remarks` | `Academics.StudentDiary.View` | Paged staff history within both historical remark assignment and current student placement access. Ineligible rows are filtered before total and paging. |
| `GET /categories?includeArchived=false` | Staff `View` capability and `Academics.StudentDiary.View` | Read saved categories without initializing or recreating entries. Archived categories can be included; deleted categories stay hidden. |
| `POST /categories`, `PUT /categories/{id}`, `DELETE /categories/{id}` | Principal or school-administrator role | Create/update categories; delete unused categories or archive used categories. Deleted unused names can be explicitly reused. |
| `POST /students/{studentId}/remarks` | Employee `Create draft` capability when `SaveAsDraft=true`, otherwise `Create and publish`, plus `Academics.StudentDiary.Add` | Create a structured remark with `incidentDate`, `categoryId`, `title`, and `text`. `SaveAsDraft=true` keeps it staff-only; otherwise it is immediately published to linked student and family accounts. `subjectId` and `nextStep` remain accepted for older clients, but the new staff form omits both. Text-only legacy requests can be posted without a category; unstructured drafts remain invalid. |
| `POST /remarks/{id}/send` | Employee `Create and publish` capability and `Academics.StudentDiary.Add` | Publish an existing draft to all linked student and family accounts. The legacy recipient field is ignored. |
| `GET /students/{studentId}/guardians` | Staff `View` capability and student scope | Legacy recipient lookup retained for older clients; new staff forms do not require or select a guardian. |
| `PUT /remarks/{id}` | Author, employee `Edit own` capability and `Academics.StudentDiary.Add` | Edit before any shared guardian action. |
| `POST /remarks/{id}/withdraw` | Author, employee `Withdraw` capability and `Academics.StudentDiary.Delete` | Withdraw and post replacement. |
| `GET /capabilities/me` | Authenticated staff identity | Return role-derived Student Diary capabilities for UI presentation. These flags do not replace action permissions or server-side class/subject scope checks. |
| `GET /family/remarks?studentId=...&skipCount=...&maxResultCount=...` | Verified student or guardian portal link | Paged published remarks for the linked student, without recipient filtering. Omit paging fields for the old all-items response. Withdrawn text and comment are suppressed. Returns `authorName` and optional `authorRole`, resolved from current staff roles and matching class-teacher assignments. |
| `POST /family/remarks/{id}/acknowledge` | Verified guardian link | Record shared acknowledgement actor/time once. |
| `POST /family/remarks/{id}/comment` | Verified guardian link | Record one comment (max 1,000 chars) and shared acknowledgement in the same operation. |

Remark description is limited to 2,000 characters; title to 160 and comment to 1,000. Status is one of Draft, Sent, Acknowledged, Replied, Withdrawn, or Legacy. Family requests resolve the student through `StudentPortalAccessService`; a submitted student ID alone grants no access. Student-self links can read but only guardian links can acknowledge/comment. Staff operations require the applicable `Academics.StudentDiary.View/Add` grant and the caller's class/subject assignment scope; withdraw also requires Delete. Class teachers and subject teachers receive role-derived capabilities, while principals and school administrators receive school-wide scope. No per-employee overrides are stored.
