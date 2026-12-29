---
module: student
domain: product
content_type: Reference
status: canonical
updated_on: 2026-11-19
owner: backend-team
audience: humans-and-agents
---

# Understand Student Enrollment Admissions behavior

TL;DR: an Admission Offering is the tenant-scoped, auditable configuration that connects one cycle and academic hierarchy to published workflow and form versions.

## Editing a published Admission form or stage

Saving an edit updates a successor draft. Applying the reviewed draft switches every linked offering to the new version for future intake. Each offering keeps its active or inactive status. A closed offering retains its workflow and inquiry routing, while a Registration form update advances the layout available to Student Records. Existing applications keep their captured form and workflow. Any incompatible linked offering blocks the entire publication, with the affected rule and offering shown in the review.

Drafts can retain unfinished sections. Publication validates authored visibility and required rules, including their references to answer-bearing questions, stored manual Select or Radio option values, and dependency cycles. Corrections to malformed definitions use the existing validation response. Required multi-select and address-group answers must contain meaningful content at submission. Hidden repeatable sections do not enforce their entry limits, and unanswered numeric controllers do not satisfy numeric comparisons in the Admission form runtime. Retained Student Record layouts keep their established visibility evaluation behavior.

## Registration print settings and saved answers

Registration forms retain Simple, Boxed Grid or Structured Classic print templates with independent Compact/Spacious spacing and A4/A5/Letter/Legal paper in their existing experience metadata, including school header, photo-space and signature-area flags. Existing definitions without a template retain Simple; new-client forms explicitly choose Boxed Grid.
Historical definitions receive defaults; updates from older clients retain previously saved settings.
Clone and new-version drafts copy the settings, and version comparison includes presentation changes.
Inquiry inheritance uses the Registration settings while retaining source-owned questions and frozen Inquiry context.
Existing frozen application definitions keep their captured settings rather than following a later publication.
Advanced print presentation configures page orientation/margins, border and typography, school-image positioning, header/footer, photograph, step/section flow, authored section/field overrides, translated instructions/checklists/declaration/signatures/office-use areas and blank/filled copy display. These options do not change the online form, Inquiry ownership, validation or saved answers. Empty advanced settings explicitly reset presentation; older updates that omit them retain it. Unsupported values and oversized content are rejected before mutation.

The application-form read exposes persisted Registration answers separately from automatic editor suggestions.
Printing saved details consumes the stored answers, including an explicitly empty collection, together with the pinned definition and frozen Inquiry context.
It does not promote sibling/relationship suggestions into authored answers, save a draft, create a submission or advance a stage.
Optional printed academic labels come only from the authorized application's linked offering and cycle. School contact information uses the current persisted Institute Setup branding read; missing contact or website information stays empty.
An explicit save before printing remains governed by the existing draft command, permission, validation and concurrency rules.
Settings reuse existing extra-property storage; no schema migration or new print permission is introduced.
See the [API contract](./api.md#registration-print-contract), [validation](./testing.md#registration-print-validation) and [frontend print workflow](../../../../Shikshamitra-FE/docs/student/workflows.md#registration-print-workflow).

## House Management

Houses belong to an academic medium and can contain any number of active enrolled students across its classes. Membership belongs to the operational enrollment. Each house has one optional House leader across all its divisions. Each division has one optional Division leader. A candidate must be an active enrolled member of the house or division they will lead. A student can hold both roles.

View reads scoped rosters, counts and visible leaders. Add/Update controls house configuration, membership changes and leader appointment, replacement or removal. Delete removes only empty houses. Shared house configuration and House Leader appointments require medium-wide or broader scope. Division Leader appointments require division scope. Each appointment uses the current concurrency stamp of its house or division. Tenant, active identity, academic scope and concurrency checks remain server enforced.

Each membership change batch is scoped to one division. Staff can target selected enrollments or assign a destination house across the entire division. Entire-division assignment targets unassigned students by default. Including students assigned to other houses requires an explicit choice. Assignment previews identify departing House leaders. The reviewed batch applies atomically and clears a departing House lead while retaining the student's Division lead. A same-medium division change retains house membership and House leadership and clears the former Division leadership. A medium change or deactivation clears appointments for the roles the student leaves. Stale previews require fresh review. See the [API contract](./api.md#house-management).

## Resume an ended admission

Resume admission restores an eligible End Journey withdrawal within its original offering, cycle and unended academic year. The application ID/number, pinned workflow/form, completed or skipped evidence and Finance records remain unchanged. End Journey saves a versioned immutable decision-history snapshot; Resume appends its own actor/reason/closure event. Earlier withdrawal history is retained.

Closed/unavailable intake, expired offers, finalized/enrolled cases and cancelled Records return handoffs are blocked. Legacy withdrawals are reconstructed only from unambiguous recorded pre-decision stage/form evidence; unclear cases require review. Seat resources are reacquired through the seat owner under current capacity and saved policy. Cancelled assessment bookings and follow-ups remain cancelled.

## Archive and restore admission forms

Archiving Inquiry or Registration forms retains their offering, workflow, inherited-source and public-link references. Existing inquiry answers and pinned application schemas are not migrated or rewritten. New intake that requires an archived form is blocked; other offering, cycle and scope restrictions remain authoritative.

The archive impact read identifies tenant-owned workflow/default/stage, public-link and inherited Registration references, visible linked offerings and scoped saved Inquiry/Application counts. Related feature View permissions govern names, IDs and counts; denied feature reads are skipped and `hasRestrictedDependencies` indicates incomplete visibility. Restricted offering names and IDs are omitted with `hasRestrictedOfferings`. Public-link tokens and student answers are never returned.

Restore returns only an Archived form to Published after current definition validation and exact concurrency checks. Its ID, version, schema and original publication metadata remain fixed; the action appends a Restored audit entry. Restore does not reactivate an offering or bypass workflow approval, registration-source approval or dates. Replacement forms affect future intake; retained inquiries continue using their original form unless staff explicitly change the inquiry's offering.

Creating another form version requires a non-Draft source and no existing Draft in that code family. Conflicts identify the existing draft rather than returning a deletion message. Version drafts retain their family code; a separate form uses Clone as Draft. Comparison reads meaningful question, section, layout, translation, rule and Inquiry-source approval changes, ignores generated record/audit identifiers, and treats equivalent JSON formatting as unchanged. These operations do not migrate saved inquiries, application schemas or offering references. Current offering configuration locks still govern where a newly published version can be selected.

Inquiry and Registration drafts can be saved even when they match the highest-numbered Published version in their form family. Publishing requires a definition change from that version. A draft restored from history can publish as a new version when its older definition differs from the latest Published version. Restoring an Archived version in place uses the existing restore rules.

## Student identity at runtime

Editing ordinary pre-enrollment General Details preserves the Student's saved compliance evidence. Registration can capture explicitly supplied identity numbers with the existing sensitive-data grant; blank or masked fields retain prior values. A new identifier resets only its own verification or affected sync state. Consent, RTE, scholarship, caste evidence and previously recorded export history remain under their existing compliance owner.

Student name, date of birth and a supported gender are checked against saved identity when the admission form is submitted.
Partial drafts remain allowed.
Single-name students are supported: system-bound Middle name and Last name questions are optional, including historical required flags; custom questions and adult identity rules retain their configured validation.
Finalization and Onboarding use the same core identity rule.
Admission and Student gender supports canonical `Male`, `Female`, and `Other` values; persisted Student enum values remain `0`, `1`, and `2` respectively. Configured display labels may be translated without changing those values. Unknown values remain invalid.
Draft writes and publication repair only the known System `Applicant.Gender` choice-editor mistake: exactly canonical Male/Female choices plus `OPTION_3` labeled `Other`. Readiness validates a temporary normalized view without writing; publication repairs the draft only after all validation succeeds under its concurrency stamp. Historical published definitions, pinned schemas, answers, and custom survey choices are never rewritten.

Repair keeps the draft's translated choice labels, default and field/section/step conditions aligned with canonical Other. Direct Registration stores canonical enum names for accepted input, and retries compare the same normalized gender without creating another applicant. Genuine stale form revisions remain rejected before repair or persistence.
Surname-first roll ordering uses the available saved name for single-name students without inventing a surname or renumbering existing students.
Explicit Offering activation and new or changed journey configuration require reachable, required, correctly mapped Student name, DOB and Gender questions across the published Inquiry and effective Registration forms. A required full-name question can supply the Student name without splitting it; surname is optional. Writable full-name and separate-name Registration questions cannot compete. Inactive Offering list/detail readiness uses the same identity checks as activation, so missing fields are reported before confirmation. Existing active Offering runtime remains compatible, and submission, finalization and Onboarding retain their saved-identity checks.

## Inquiry context during Registration

Inquiry-only answers such as Relationship to student remain separate, immutable context when reused in Registration. They are displayed in their source position and never become Registration write targets. New Registration versions place the ordered source sections, including context-only sections, at the start of the first Registration step. A single-page Registration stays on one page. Historical published and frozen schemas retain their original step grouping and captured answers.

## Parents and the main school contact

Parents are the normal intake path; both parents are not compulsory. New version-1 Inquiry definitions supply six canonical questions: required First name, optional Last name, required Parent name, Parent contact number, Parent email, and Relationship to student (Father, Mother or Guardian). The form builder and update API protect the saved labels, translations, settings and placement of core questions. Applicants can enter their answers. Core questions remain visible and nonrepeatable. A new Guardian primary/main-contact choice requires authenticated staff acknowledgment that neither parent handles school-contact responsibility. Blank parent answers do not prove this condition. The UI uses a confirmation dialog, not a parents-unavailable checkbox. Existing saved Guardian selections and linked accounts remain readable; adding an unselected optional guardian does not itself change the primary contact.

The server persists the versioned core policy for new definitions; updates and persisted inheritance previews retain that saved policy even if a client omits its marker.
Cloning or creating a new version upgrades only the new draft and preserves compatible labels/choices.
Historical published definitions, frozen schemas and captured full names are not rewritten or split.
Registration reuses Inquiry definitions first.
Direct Registration owns relationship through its fixed entry workflow and supplies core identity/contact questions plus required DOB/Gender; it does not add a second relationship question.
Inherited DOB/Gender can replace local questions when the effective Registration composition guarantees the correct type, requiredness, editability and unconditional nonrepeatable placement.
If Registration requires DOB or Gender, composition applies that requirement to the inherited Registration copy even when the Inquiry question is optional; the published Inquiry definition and its intake behavior remain unchanged.
Other inherited questions keep their Inquiry requiredness.
Hidden or conditionally placed identity questions remain invalid and are not made visible automatically.

Primary-contact responsibility is separate from Father/Mother sibling-account provenance. Public capture can record configured parent details without establishing trusted sibling proof; a public Guardian contact remains pending staff confirmation and cannot qualify, start an application or finalize before confirmation. Visible selected-role email fields own their values, including clears; generic contact aliases are used only when that role's visible field is absent. Hidden and opposite-parent answers cannot supply primary contact data. New/changed journey configuration and explicit activation check combined Inquiry/Registration identity requirements; untouched active legacy Offering runtime remains compatible.

The main-contact preference belongs to the child and never grants app access, changes a shared family identity, resets a password, or relabels an existing sibling relationship. Records changes keep the existing school approval policy and snapshot checks. A preference-only change or an added unlinked guardian does not suspend an unchanged linked parent's access; changing a linked person's identity/contact retains access review.

Inquiry messaging uses the captured selected person's own contact snapshot while the original parent phone remains the duplicate/family identity. Student-based parent-first Communication audiences use an explicit saved main contact; older records without a choice retain parent recipients, with a generic guardian fallback only when no parent is present. Missing contact details never borrow another person's email or phone. Existing Communication consent, approval and provider checks remain authoritative.

Explicit non-parent Communication audience mode retains its existing general Student contact destination; the main school contact preference changes only the parent-first recipient path.

New guardian app access requires explicit staff recipient authorisation. Automatic preparation remains parent-first and does not turn an optional guardian contact into an account. Existing verified adult links remain authoritative; changing the main contact does not replace them. Father/Mother sibling-account reuse retains its separate confirmed-family proof, and an explicit case-only guardian choice leaves the source sibling's accounts unchanged.

The credentials workspace exposes whether adult access is enabled by the saved account policy independently of whether it is required. Not needed remains disabled. An explicitly confirmed case guardian choice suppresses automatic new-parent creation even in a legacy case without sibling candidates; an unchecked main-contact suggestion has no such effect.

## Add or update an app-login email during onboarding

Authorized staff can add or update the selected Student, Father, Mother or Guardian email directly from App Login, including when Admission did not capture it.
Before account creation, the narrow edit saves the current profile and explicit Student-recipient provenance without sending credentials or granting portal access.
Discovering an existing Parent match does not confirm access: its unlinked profile email remains editable, and activation without a link does not require Identity Users Update. A persisted reviewed selection and an existing linked login retain their stronger change checks.
Manual Send Credentials retains saved account-access policy, activation/readiness checks, identity permissions, cooldown and durable delivery rules.
An email already used by an existing account never silently merges families or grants that account access to another child.
Father, Mother and Guardian contact profiles may retain the same family mailbox; saving it grants no access and creates no identity. App Login selects one adult. Student and adult app-login destinations must remain distinct, and actual conflicting identities still block the edit.
For an already-linked account, an authorized identity updater requests owner verification of the new email; the old login remains unchanged until that verification succeeds.
A shared parent change requires confirmation and applies to all existing child links atomically, keeping the same identity, password and relationships.
Pending guardian-access reviews, out-of-scope children, stale profiles, changed links, invalid/expired tokens and email collisions block the change rather than partially rewriting profiles.
Linked email changes recheck canonical opposite-account saved recipients for every linked child when requested, before verification delivery and when the owner confirms. This rejects a Student/adult destination collision even before the opposite identity exists. Legacy raw contact fallback without Student-own-email provenance remains ineligible as a Student login and does not create a new collision rule.
Saved Student, Father, Mother and Guardian recipients remain distinct. Guardian login email changes use the same owner verification, shared-child confirmation, expiry, cooldown and all-child scope checks; wider identity or relationship replacement still requires Records review.

An eligible existing Parent can be explicitly confirmed and linked after activation inside Onboarding without Admissions family confirmation. The saved relationship/email/user ID, active Parent-only identity, exact verified existing-child association, target/source scope, pending access reviews, current stamp and saved access policy are rechecked. Onboarding records its own confirmation and audit; historical Admissions evidence is unchanged. Existing adult links cannot be switched through this command. Unconfirmed parents require their exact source-child initial setup evidence.

Linked reused parents can receive explicit sign-in help through the current durable outbox. This sends a protected owner recovery/setup link and never generates, adds, resets or replaces a password. Automatic and ordinary credential sends remain suppressed for reused accounts; original failed account setup retains its separate retry path. Each selected recipient remains an independent email intent with its own status, cooldown and failure.

## Automatic application numbers

Schools may configure a common application-number format across all admission offerings. Allocation occurs at the existing application lifecycle entry point, including Inquiry handoff, RTE/Management/Staff registration and returning students. The offering's Admission Period identifies the academic year; the server clock is used only for explicit calendar-year formats. Schools without a saved rule retain `APP-YYYY-000001` generation.

Rule changes are immutable creation-audited revisions for future allocations. Previously issued application numbers remain unchanged across Pipeline, Applications and Onboarding. Counters are tenant/scope-specific and serialized with PostgreSQL transaction-level advisory locks; issuing an application and its number participates in the same transaction. Replay returns the existing application before allocation. Default-to-custom format changes carry the legacy sequence forward even when the prefix changes. Calendar reset uses that calendar's legacy counter, continuous uses the highest legacy counter, and academic reset uses issued default numbers in the selected academic year. Matching historic numbers (including soft-deleted applications), the existing custom counter and the configured starting minimum prevent rewinds. Starting number and reset policy lock after first custom issuance. Previews use the same calculation and show the actual next available number without saving or reserving it; concurrent registrations can change the next number. The existing tenant/application-number unique index remains authoritative.

## Staff data scope

The browser Student module uses the authenticated staff member's existing Academic UserScope assignments. It does not require a student browser login or a separate Student assignment table. Action permissions, tenant ownership and data scope are checked independently; Academic subject access does not confer Student action permissions.

| Boundary | Rule |
| --- | --- |
| Academic placement | Ancestor IDs on a division assignment describe its path. Only explicit wildcard grants authorize descendants; a division assignment cannot authorize sibling divisions. |
| Attendance | Year, class and division must match the stored hierarchy. Lists use the same strict division boundary, and batches reject missing or inaccessible student IDs. |
| Registration | An allocated placement requires its exact division scope. A placement without a division requires class-wide or broader scope. |
| Applicant identity | Reads and notes require an accessible linked application or inquiry. Applicant 360 includes only scoped applications and activity references. Shared profile changes reject links outside scope, including family links when guardian contact is edited. |
| Unallocated inquiries | Year-wide staff can read the year backlog. Narrow staff can read their own created or assigned unallocated inquiries within an authorized year. |
| Offerings | Lists, details and existing-offering commands share the canonical class-level offering scope. A division grant makes its class offering accessible because pre-enrollment admissions have no division placement. |
| Linked applications | Offering access governs pre-placement applications. Saved Onboarding placement and current cycle-year enrollment add the student division boundary. Current enrollment overrides completed Onboarding snapshots after a Records move. Converted inquiry/identity reads cannot bypass an outside placed application. |
| Admission cycles | List/detail counts include only scoped offerings/applications. Whole-cycle lifecycle, history, validation, impact and capacity operations require year-wide scope. |
| Shared settings | Academic-term changes require year-wide scope. House configuration changes require medium-wide or broader scope; scoped staff may read their medium's catalogue. |

Existing student/guardian portal association and credential provisioning remain separate from staff browser scope. Manual Academic assignments are retained.

Admission event instants use UTC and timezone-aware persistence parameters. Previously shifted stored audit data is not automatically rewritten; historical correction requires reviewed evidence. Attendance returns canonical `GrNumber` alongside legacy numeric `GrNo` for identifier compatibility.

## Onboarding credential emails and portal access

| Rule | Behavior |
|---|---|
| Configuration | Admission supplies common readiness and published workflow documents. Onboarding Settings contains GR/Roll numbering. App access is optional and selected per student; saved school login policies remain compatibility data and cannot trigger automatic accounts or emails. |
| Mandatory readiness | Current Offering cases require confirmed admission, complete operational Student name/date of birth/gender, applicable required workflow documents verified, Division and GR/Roll. Reusing an incomplete Student cannot bypass the identity check through a complete Applicant. Admission owns approval; there is no separate default onboarding approval. Fee assignment, payment and legacy blanket service-consent/profile requirements do not gate activation or completion. Fee confirmation remains separately visible and pending until genuinely confirmed; activation never marks it Paid or Waived. Credential preparation failure leaves an active enrollment with access pending. |
| Required documents | Canonical published workflow policy determines upload/original evidence and verification. Waivers and document-complete overrides cannot satisfy required evidence. Accepted admission evidence remains available during Onboarding. |
| Account ownership | Email is mandatory. Student gets its own identity; a selected adult uses the Parent role. Confirmed Father/Mother reuse can link multiple children while preserving the existing password. Optional other guardians require explicit authorisation; existing identities/colliding emails retain reviewed repair. Automatic preparation does not create new generic-guardian access. |
| Retained parent links | A verified existing Father/Mother link is validated against the current child's saved owner, tenant, active Parent-only identity and any pinned sibling selection. It does not depend on another child's link remaining eligible for new sibling discovery. The first account prepared for a confirmed-family child remains ordinary manual credential delivery, not sibling reuse; its own link never becomes a new-link candidate. New links still require confirmed family/source provenance and eligible source evidence. Existing identities, passwords and other child links are not rewritten. |
| Delivery | A durable tenant-owned request tracks Pending/Sent/Failed/Cancelled; dispatch rechecks current actor grants/scope, owner mailbox, links, settings and readiness. A new passwordless account receives a cryptographically random 10-character initial password containing uppercase and lowercase letters, numbers and a symbol, and must change it on first sign-in; temporary secrets are encrypted until transport acceptance or cancellation. The configured Identity password policy is still enforced. Existing passwords, including previously issued longer passwords, are not shortened or reset on resend. Staff responses never return secrets. Existing identities keep their password; repeats use owner recovery. |
| Email presentation | The module-local `StudentCredentialEmailTemplate` renders an encoded, responsive Arial credential card with the school code, username, available temporary password and linked Student. It uses the existing primary/info/grey palette and an official, non-clickable Google Play badge while no published app destination is configured. Ordinary credential messages have no verification button, School login link or coming-soon banner. Existing accounts do not receive a replacement password; recovery-only messages retain a small text setup/reset link when needed. Rendering does not change the generated password, authentication, recipient checks or delivery semantics. |
| Account and delivery settings | Student and Parent access are available on staff request after activation, including completed active cases. No selection creates no account or email; retired required-account handoffs do not hold setup open. Actual optional delivery remains visible and retryable. Cancelled cases remain closed. |
| Selected recipients | Staff selects Student, Parent or both and confirms adult access. Save & Activate commits enrollment before preparing/linking selected accounts and requesting emails. Existing verified sibling parents link without a new password or duplicate initial email. Automatic delivery is retired. |
| One-click staff delivery | The scoped credentials command validates the current saved owner, explicit adult confirmation, enrollment, identifiers, documents and identity permissions. It prepares or safely reuses the selected account and records durable staff intent. Missing/unlinked emails can be saved in App Login; linked email changes retain owner verification and Records repair. Guardian-fallback Student email is not eligible. Delivery failure never reverses enrollment. |
| Exit | Applied Withdraw/Transfer/Graduate transitions set Left and revoke only that child's portal links. Current portal reads and token renewal deny departed children; shared Parent identities retain access to other children. Reviewed corrections restore only recorded links that still match the owner profile and exclusive role. |
| Verification boundary | Sent means the configured email sender accepted delivery. Inbox arrival and the separately maintained mobile-app UI require their own acceptance checks. |

## Universal daily Student Attendance

| Area | Implemented rule |
|---|---|
| Observation | The register offers Full day, Half day, Absent and Pending. The stored observation is Present or Absent, with a HalfDay flag for Half day; Pending means unmarked. |
| Daily visibility | On both current and past dates, Daily Attendance and its work queue show only students eligible for the current Active Student Directory, within the selected dated class and staff scope. Inactive, departed or no-longer-directory-eligible students cannot be marked through Daily Attendance. This filter does not activate or repair Onboarding records. |
| Membership | Formal enrollment and a school-confirmed AttendanceStartDate determine dated eligibility within that visible population. For the current school date, an active student in the selected class may be marked before an imported attendance start date is confirmed. Dated placement/activation/exit history remains authoritative for historical eligibility and saved attendance. Fee or portal provisioning does not independently block operational attendance. |
| Saved history | Removing a student from Daily visibility preserves saved Present/Absent observations, details, credits and enrollment revisions for Reports/History and existing audited corrections. Saving or resubmitting visible students leaves hidden saved observations untouched. Hidden Pending drafts do not block visible submission. |
| School days | Existing published Academic Calendar owns working days, holidays, vacations and emergency closures. The current school date remains expected when calendar or working-day setup is missing, and its unsnapshotted reports remain provisional. Other dates with missing setup and ambiguous calendars fail closed; an explicit holiday is a confirmed exclusion. |
| Settings | Staff manage student leave types by name, color and active status. Marking and individual-schedule rules continue to use their existing defaults and submitted snapshots. |
| Save and submit | Partial drafts are allowed. Submit checks all eligible students, including persisted draft rows, and pins policy/credits/membership/roll snapshots. No unmarked row may be submitted. |
| Corrections | Assigned active class teachers and configured admins can request corrections within academic scope and with the existing correction action grant. All correction requests require a reason and independent approval, including same-day requests. Submitted marks cannot be changed through ordinary register saves. Independent active office reviewers or configured admins with the existing review action grant and correction scope can approve or reject. Active assigned class teachers cannot review unless they are configured admins. A locked-day correction also requires lock-management authority. |
| Leave | Approval annotates the roster without fabricating an observation. The fixed leave treatment changes denominator credit after explicit attendance marking. Leave approved after submission requires an audited correction, even when Present/Absent stays unchanged; existing credits remain pinned until application. Conflicting Present observations require a reason; overlapping approved school-day leave is rejected. |
| Reports | Register, profile, daily cumulative metrics and dashboards use the same calculation. Percentage uses recorded eligible credit; unknown days remain separate with completeness/provisional flags. No recorded denominator produces null, never an invented zero percent. The below-target report and trend count include provisional percentages below the threshold, with row-level completeness evidence. |
| Cutoff | The fixed 14:00 school-local cutoff supplies a reminder for expected unsubmitted days; it does not silently lock attendance. |
| Concurrency | Revision/roster checks and serializable commands reject stale writes. Matching actor/payload retries reuse durable operation results. Enrollment/date uniqueness prevents recording the same student in two divisions. |

For 17 Present, one Absent and two unmarked expected days, the recorded percentage is 94.44%, completion is 18/20, and the result is provisional.
Attendance percentage on Academic 360, student/parent and reporting dashboards, and examination results uses submitted eligible credits, excluding approved leave where the recorded policy excludes it. Exam results include the student's recorded attendance across divisions in the exam academic year. A draft contributes no percentage credit. For 18 Present and two policy-excluded leave days, the percentage is 100%.
Legacy migration retains original observations and ambiguous conflicts, bridges valid enrolled identities only when formal enrollment is absent, and leaves attendance-start dates unconfirmed.
It never invents historical presence, activation dates, calendar definitions, policy snapshots or provisioning completion.
Offline marking and biometric/RFID integrations remain outside the attendance rollout.

### Admissions and Onboarding staff notifications

Schools publish an In-App template and enable a scoped rule in Student Notifications. Events start without enabled rules. An active staff account must have the source feature's View permission and academic access to the exact record.

| Event | Saved trigger | Staff destination |
|---|---|---|
| Registration ready for review | A parent hands in a registration or correction for staff review | The application |
| Student setup ready | An admission is finalized and its first onboarding case is created | The setup case |
| Login email needs follow-up | A staff-requested credential email has a known permanent failure | App Login in the setup case |

The worker rechecks the source revision and recipient eligibility before delivery. Replaying a command does not duplicate its alert. An interrupted send or an unknown email outcome does not create a failure alert. The alerts themselves contain no portal token, email address, password, document or decision details. Staff open the existing record for details. Registration invitations and credential emails use their existing delivery workflows.

### Admissions family emails

Admission decisions and their reasons remain in the application history. Retired admission decision email campaigns remain available through authorized Communication history.

Staff can prepare a document reminder when the latest authorized parent request can still accept a required upload. The reminder uses the adult on that request. When its protected link is still available, the sender attaches it at delivery time. For a previously sent request whose token was discarded, the email directs the parent to the link in the earlier email. Fulfilled requirements, changed recipients, replaced requests and expired links block sending.

Preparing a document reminder saves a draft or a request pending approval. Communication owns approval, provider and consent checks, delivery attempts and history. Staff explicitly send after reviewing the draft. These emails use an enabled Communication Email provider. The private upload URL never appears in the saved draft or the staff preview.

### Attendance and leave notifications

Student attendance notifications use the shared personal inbox. Schools publish an In-App template for the event’s recipient and enable a scoped rule. New rules start disabled. Configure **Absence updated** before enabling **Absence recorded** for the same audience.

| Event | Saved source and recipient |
|---|---|
| Absence recorded | A submitted daily mark, or applied correction, that records an unexcused absence for the current school date. The verified linked primary guardian receives the notice. |
| Absence updated | An applied correction of an absence already communicated. The original recipient must still have access. A queued absence that becomes invalid is suppressed. |
| Leave approved or rejected | The final saved leave decision. A portal-origin request goes to the verified linked requester. A staff-entered request goes to the verified linked primary guardian. Requests with no saved origin are excluded with an unverified-requester reason. |
| Attendance register unsubmitted | At the 14:00 school-local marking cutoff, the scheduler checks that the school day and at least one roster member are expected. Active class teachers with scope and permission to take attendance receive an in-app reminder for a missing or draft register. The reminder opens Take Attendance for that class, division and date. |

The worker checks the current attendance or leave state and guardian access before delivering. Guardian attendance notices depend on changes to submitted observations. The starter messages keep leave reasons, attachments and staff remarks in the source record. Existing records do not receive a historical backfill. The register reminder is captured once per division and school date. Submission or loss of recipient access before delivery suppresses it. Undelivered register reminders expire at school-local midnight.
Guardians can open the exact attendance entry or leave decision from an owned notification. The inbox checks current access to the child before returning the record. The mobile app uses the notice's school date to open the linked attendance day or leave request in the child's enrolled academic year. Eligible absences still offer the existing reason action.
Local tests and source availability do not certify deployment or authenticated browser verification.

## Student birthdays

Birthday uses current placement from the selected academic year's Active Student List, including eligible legacy students. The occurrence uses the school calendar date of the saved birth value, including records entered at school midnight and stored as UTC timestamps. The roster orders occurrences by date and student name and honors the published Records Identity policy.

The server resolves Today and other date presets in Asia/Kolkata. Next 7 days starts tomorrow and This month includes dates earlier in the month. February 29 occurs on February 28 in common years. Historical date selections still show current placement in the selected academic year.

## Permanent Student Records behavior

| Area | Backend rule |
|---|---|
| Entry | Persisted activated enrollment permits the permanent profile even when credentials remain pending. Completed onboarding, an explicitly approved historical override or an audited verified CSV migration grants historical access. Unactivated cases follow the school's OnboardingOnly/Summary/Full policy. |
| Identity | The same Student ID and GR record remain across promotion, repetition, graduation, withdrawal, transfer, and return. Historical overrides are audited; duplicate review does not merge profiles. |
| Changes | Action policy chooses audited direct execution or one to three ordered central-role approval stages. Optional conditions narrow approval. Pending requests pin the published policy and source evidence; self-approval is prohibited. |
| Inline profile form | The retained original Registration schema displays safe current answers. Authorized staff can save supported mapped and school-specific fields immediately as one atomic actor/time/reason/before/after audit, without an approval step. This explicit profile command leaves generic correction/approval policy unchanged; original submissions, protected identities, placement and fields outside the form remain intact. |
| Sensitive data | Current database roles govern field groups. Current and historical-year school policy both constrain history and export reads. Free-text reasons and event remarks are withheld when relevant groups are restricted. |
| Parent / guardian changes | A changed linked person's saved profile uses the published SuspendUntilReview or KeepUntilReview policy. Main-contact-only preferences and added unlinked guardians keep unchanged adult links. Resolution uses verified identity and preserves sibling relationships. |
| Documents | IDs and certificates retain issued snapshots, numbering, issue history, reasoned reprint/void actions, and idempotency. Certificates may be generated for all active Student List students in staff scope; onboarding or historical entry approval is not required for their certificate operations. Other Records operations and former-student certificate eligibility retain their existing approval rules. Certificate APIs retain grouped generation-month history and all-type, all-date per-student history. Selected-student generation rejects a mismatch with the permanent Student year. Leaving certificates for withdrawal/transfer require the configured ApprovedExit or EffectiveExit point. Graduation requires an Applied case whose effective date has arrived, including when ApprovedExit is selected. |
| School Exit | Graduate, Withdraw and Transfer are the supported new transition requests. ReadyOnly applies eligible rows independently. HoldAll waits until every applicable row is approved and due, then applies the whole batch in one transaction. A failed apply rolls back all rows in that attempt and records the failing row's exception. |
| Historical transitions and renewals | Promotion, repeat, hold, renewal and return operations are retired. Pending legacy requests are cancelled with system audit events. Stored policies, placement, enrollment, and linked history remain readable. |
| Historical return closure | The retirement migrations close pending Records returns and provenance-matched unactivated linked Admissions and Onboarding work, releasing unused holds and retaining audit history. Activated enrollments and Finance history remain intact. Existing activated enrollments retain normal owner provisioning. |
| Corrections | A correction retains the applied original and records its own school-governed request. Changed placement/status evidence, downstream attendance/documents, or new-year Finance assignment block reversal. Records never reverses money. |

Retained Records policies are school defaults with optional academic-year overrides. Only published immutable versions affect runtime. The former policy administration surface is retired; existing versions, drafts, and request snapshots remain stored. Current approval stages still require eligible roles in the tenant's central Security catalogue. The safe starter requests approval for identity, guardian, placement, status, medical, bank, corrections, and historical overrides.

The authorized offline DDVS CSV migration writes a distinct `MigrationVerified` historical-entry status for new records after CSV validation and tenant admin verification. It records the verifying administrator, timestamp, source fingerprint, CSV record and verification remarks together with the student and formal enrollment. This makes imported students eligible for the scoped Records directory, profile and global people search. Ordinary historical requests retain independent approval and existing pending requests retain their state. Migration verification establishes historical Records access while identity compliance and other domain verification retain their own rules.

Transition dates use the same institution calendar as Admissions (`Asia/Kolkata`). Exit roster removal follows Approval or EffectiveDate. Scheduled apply rechecks current permission, active identity, every recorded approval's database role, scope, placement snapshot, capacity, roll uniqueness, and owner checks. Failed apply becomes an explicit Exception requiring staff retry.

Required academic evidence comes from a published/frozen source-class result; this is evidence availability, not an inferred promotion decision. Finance uses the canonical collection ledger and immutable assignment evidence. Library requires outstanding issues to be returned; Transport requires the current active route assignment to be closed. Required evidence is never accepted from a client-supplied pass flag.


Admissions return integration is implemented in source and remains under verification. A fresh Inquiry is a real New inquiry and must complete the configured Admissions journey; it is never marked contacted or qualified by Records. Fresh DirectRegistration creates a new applicant journey linked to the permanent Student. Initial completed Onboarding history remains intact, while finalization creates a separately tagged return case. A reviewed same-year return reopens the original inactive enrollment and preserves its origin case and permanent GR; a reviewed historical profile without enrollment requires independent approved legacy authority before its first real enrollment. Governed profile and guardian changes remain separate from intake. Automated and live verification limits are recorded in [testing.md](testing.md).


## Reserved Student identity

Creating an applicant through Inquiry reserves a server-generated `ReservedStudentId` GUID without inserting an `AppStudents` row.
The reservation belongs to the applicant, so all applications for that applicant share it.
It is immutable, nonempty, globally unique across tenants and soft-deleted applicants, and is not a Student foreign key or an operational GR/roll number.
Profile edits, offers, rejection, withdrawal, and failed finalization never replace or recycle it.

Actual Student creation remains at Finalize Admission after the existing accepted/unexpired-offer, completed-workflow, identity, guardian, evidence, eligibility, review, seat, permission and scope checks.
A new Student uses the reservation as `AppStudents.Id`; an explicitly resolved existing Student retains its real ID and leaves the reservation unused.
`AdmissionApplication.StudentId` remains null until successful finalization and then identifies the actual Student, not necessarily the reservation.
Applicant linking, Student creation, document handoff, onboarding case creation and audit writes participate in the same finalization unit of work.
Repeated successful finalization returns the existing Student/case; collisions never silently link another Student or generate a replacement reservation.
Operational enrollment and placement remain in Student Onboarding.

## Admission Cycle governance

An Admission Cycle is the school-controlled season for accepting applications, for example
`Fresh Admission 2027-28`. It belongs to one Academic Year but its application dates may begin
before that year starts. This supports schools that open admissions during the preceding term.

Lifecycle and time window are deliberately separate:

| Lifecycle | Meaning |
|---|---|
| `Draft` | Editable setup; never accepts applications |
| `Published` | Approved for use; accepts applications only while the date window is `Open` |
| `Closed` | Manually or automatically stopped; can be reopened with a reason and valid end date |
| `Archived` | Retained historical configuration; cannot be reopened or edited |

| Window | Meaning |
|---|---|
| `Upcoming` | Institution-local date is before the open date |
| `Open` | Institution-local date is inclusively between open and close dates |
| `Ended` | Close date has passed, even if lifecycle remains Published |
| `Closed` / `Archived` | Lifecycle overrides the calendar window |

Cycle codes are tenant-unique and normalized to uppercase. The close date must be on or after the
open date. Draft details are editable. Use **Revise Application Window** to correct published or
closed cycle dates, including past dates. Linked Offering date overrides must fit within the revised window.

Application-window boundaries are calendar dates. Create/edit, clone, window revision and the
optional reopen end date preserve the date written by the client, including offset-bearing
midnight payloads, independently of the API server timezone. UTC midnight is their existing
storage/wire representation; it does not convert the selected date to another timezone.
Scheduled publish/close actions and lifecycle/audit timestamps remain actual instants.
This fix does not infer or automatically shift dates already saved incorrectly; repair a confirmed
affected record through the existing governed edit/window-revision flow.

Publishing performs a readiness check. Closing and archiving require a reason and show dependency
counts. Closing a cycle with enabled Offerings requires explicit acknowledgement; existing
applications remain available but new inquiries/applications stop. Archiving is allowed only after
closure and only when no Offering remains active. Unused periods can be deleted after linked
settings and saved records are checked. Every create, update, publish, close, reopen,
archive, clone, and schedule change appends tenant-scoped history. Concurrency stamps reject stale
commands.

Schools may schedule future publication and closure. A background worker evaluates due actions in
UTC every minute; business availability continues to use the institution date (`Asia/Kolkata` /
India Standard Time). If the Academic Year is removed or the application window expires before a
scheduled publication, the worker cancels that schedule and records the reason instead of exposing
an invalid cycle. Cloning creates a new Draft and never copies Offerings or Applications.

Admission Cycle uses exactly three assignable permissions: `View` for lists/details/impact/history,
`Add` for create/edit/publish/reopen/clone/window/schedule, and `Delete` for close/archive/permanent
deletion.

## Delete unused admission settings

Admission Periods, Forms, Stages, Offerings, Public Inquiry Links, and Assessment Slots share a deletion review. Draft and published settings are eligible when no saved record or linked setting protects them. Staff confirm one setting at a time. Newer versions and other linked settings are removed first, and the original setting requires its own confirmation. A saved inquiry or application protects its settings even after intake advances. A linked assessment session, including a cancelled session, continues to protect its slot. Separately configured seat capacity protects its offering.

## Workflow Builder publication

Workflow names are unique across independent workflow families within a school, ignoring case and surrounding whitespace. Archived workflows reserve their names; soft-deleted drafts do not. Versions and rollback drafts within the same code family may retain the same name so historical versioning remains intact. Create, clone, rename, publication and Re-open restoring Published status reject another family's name with `Admissions.WorkflowNameAlreadyExists`. Name checks serialize through a PostgreSQL transaction-scoped advisory lock; existing duplicate records are retained and must be renamed before a draft can publish. Re-open restoring Superseded status and successful idempotent retries retain their existing behavior.

Admission workflows publish immediately through the existing Workflow Add-authorized command after
server validation and concurrency checks. Stored maker-checker settings do not gate this command.
The compatibility governed-publish endpoint uses the same immediate command and ignores its old
optional effective time. Workflow-specific notifications are no longer generated, and the Workflow
schedule worker is no longer registered. Historical approval, schedule, notification and audit data
remain stored; a historical scheduled version changes only through an explicit publish command.

New Version and rollback can save a copy as an editable draft. To publish while the same workflow family has a Published version, the saved definition must differ from that version. Changes to workflow details, linked forms, stages and routes count. Generated record identifiers, version numbers, audit details and equivalent JSON formatting do not. An older definition can publish as a rollback when it differs from the currently published workflow.

Publication continues to record actor/time/status history and supersede a previously published
version of the same workflow. Reviewed publication updates linked offerings in open cycles.
Saved inquiries and applications keep their assigned versions. Validated workflows can still be edited. The first saved change returns them to Draft and
clears old validation evidence. Published and historical versions remain immutable. Compatibility
approval/recovery endpoints retain their existing authorization; they are absent from the current
builder UI and do not gate immediate publication.

Archived workflows support explicit Re-open of the same ID and version; published content stays immutable.
The latest archive history restores its prior Published or Superseded status; a different currently Published version forces Superseded, preserving that current version.
Legacy archives without prior history restore to Published only when no other Published version exists.
Re-open does not activate Offerings, migrate Applications, create a draft or update original publication metadata.
Publish and Re-open serialize by tenant and workflow code through a PostgreSQL transaction-scoped advisory lock held through commit.
The existing per-record concurrency stamp is checked after acquiring that lock; repeated successful restores with the current stamp do not duplicate audit history.

## Offering identity

The active identity is Admission Cycle, optional Campus, Board, Medium, Stage, Standard, and
admission Track (General, RTE, Management, or Staff). A class may therefore have one offering
per track with a distinct process, while a second offering for the same track and identity is rejected.
Division is not part of Admission Offering identity.
RTE offerings must use direct Registration entry and a published workflow without Inquiry or
Assessment stages. Fresh General admission requires Inquiry evidence.
RTE, Management, and Staff offerings configured for DirectRegistration (or retained Both for Management/Staff) can start through the authorized special Registration command, then continue the same common application workflow, decision and onboarding lifecycle.
Inquiry-first Management/Staff offerings remain compatible with Inquiry intake, not the special Registration command.
New starts and family lookup require an active, open, published-ready Offering in the caller's tenant and academic scope.
The command requires system-owned applicant/primary-guardian identity, explicit scoped family linking and a stable retry request ID; selecting RTE does not automatically approve or finalize admission.
An inactive RTE draft may omit
published references, but cannot save an incompatible entry mode or workflow.
The database prevents duplicate non-deleted identities with separate filtered indexes for Campus and no-Campus records.
The Offering code is a normalized operational label, not a second identity key. It may repeat for
different Campus or academic-hierarchy combinations, and runtime APIs never resolve an Offering by
code alone. This keeps annual and cross-campus naming practical while the full identity remains
unambiguous.
Campus is backed by the tenant-scoped Admission Campus source. Campus codes are unique per tenant,
and only active campuses can be selected for an offering. Deactivating a campus does not delete
history, but offerings that reference it become configuration-incomplete until an active campus is
selected or the campus is cleared.

## Admission window

`UseCycleDates` expresses whether an offering inherits its cycle window.
Inherited dates are persisted as null overrides.
Explicit dates must be ordered and fall inside the Admission Cycle.
API payload dates use `DateTimeOffset` while cycle inheritance remains date-based.
New Offering clones always inherit the target cycle's dates, even when the source has custom overrides.
The source remains unchanged, and later controlled target-cycle revisions automatically change the clone's effective dates.
Generic Offering create/update API calls retain validated custom-date compatibility.

## Readiness and availability

Readiness is computed from the cycle, academic hierarchy, dates, published workflow, published inquiry form, and published application form.
It is never stored as an editable flag.

| Availability | Meaning |
|---|---|
| `ConfigurationIncomplete` | Required configuration is missing or no longer published |
| `NotOpenYet` | The cycle or effective window has not opened |
| `Open` | Inquiries and applications may start |
| `Closed` | The cycle or effective window is closed |
| `Inactive` | An administrator deactivated the offering |

## Runtime integrity

Starting an application freezes its workflow definition and application form definition references.
Workflow and Inquiry/Registration form references can change only while an Offering is inactive and has never been used by an Inquiry or Application. An active but unused Offering must first be deactivated. Once intake has started, deactivation does not unlock its setup; operational edits with unchanged references remain available under the existing validation rules.
First successful Inquiry capture/Offering confirmation or Application creation records a permanent usage marker in the Offering's existing extra properties. Reassigning an Inquiry preserves the source Offering's marker and marks the target. Legacy references, including soft-deleted records, also lock configuration without disabling tenant isolation. First uses serialize per Offering through the existing PostgreSQL transaction-lock pattern and refresh the tracked aggregate before recording the marker; matching concurrent intake reuses the marker. A changed captured setup is rejected for refresh. Source/target transfers acquire locks in stable ID order. The write participates in the same transaction and optimistic concurrency as intake, preventing a concurrent setup edit from committing against that first use.
Legacy links moved away or permanently removed before marker tracking, with no surviving reference, are not reconstructed or backfilled. A missing/soft-deleted source Offering does not prevent an otherwise authorized retained Inquiry reassignment; the live target is still marked. This retains existing deletion rules without introducing a restore or migration workflow.
Published replacement versions do not automatically relink a used Offering or rewrite existing applications.
Once an application references an offering, its cycle and academic identity cannot change.
An offering with applications cannot be deleted and must be deactivated instead.
Published workflow and form versions are immutable; changes require cloning a new version.

## Security and audit

Backend authorization is required for every offering operation.
ABP tenant filters and academic UserScope restrict reads and hierarchy writes.
Concurrency stamps protect update, activate, deactivate, and delete commands.
Soft deletion preserves historical references and uniqueness semantics.

## Managed Inquiry stages

Inquiry stages can opt into version 1 of the `inquiry` policy inside `ConfigurationJson`.
Missing configuration or `enabled: false` preserves the existing Basic inquiry and application-start behavior.
Intake setup, automatic/manual counsellor assignment and Onboarding case ownership are retired. New cases carry no designated owner; authorized staff act within their existing tenant and academic scope. Legacy assignment columns and audit records remain intact.
All intake profiles, workflow policies, and persisted snapshot reads use standard behavior: contact and qualification do not gate application start, source detail is optional for every source, and policy-level guardian email and applicant date-of-birth requirements are disabled.
Stored historical JSON and entered data are preserved; published form requirements remain authoritative.
Automatic duplicate detection remains enabled; a separate family on an actual current-cycle duplicate requires a reason, while an eligible sibling can link to its existing family.
Anonymous public capture retains a different child's same-contact inquiry in a separate unconfirmed family for staff review. It omits school-sibling questions while retaining Single-parent child. An exact retry is acknowledged without exposing existing identities; a matching contact never establishes sibling proof. Staff creation's existing duplicate and explicit-family policies remain in force.
The explicit sibling flow supports Father/Mother only and treats a matching saved parent email/mobile as a family suggestion, not proof of relationship or portal authorization.
Staff confirms the existing family and source parent; a changed mobile with the same email is allowed after this confirmation without changing the shared parent's stored details.
Staff may also confirm one already-created pending inquiry against an accessible saved Father/Mother. The original family must contain only that untouched target; application, Student, Onboarding, account or financial evidence prevents reassignment. The command moves no other child or guardian, preserves captured Inquiry evidence and records the actual staff/source. Both target and selected source identity are fenced against concurrent confirmation and application start. Existing parent account/password and sibling access remain under their current Onboarding policy.
Each child retains a separate admission identity; generic historical family links and public submissions do not gain trusted sibling-account provenance.
After explicit staff sibling confirmation, compatible saved Father/Mother details can fill empty Registration fields automatically at application creation or a later draft read. Only Name, Mobile, Email, Occupation, Qualification, Designation and Employer are eligible; generic primary-parent aliases follow the explicitly confirmed role. Current scoped Student parent data takes precedence over older applicant data. Conflicting identities, authored answers/clears, read-only/frozen fields and unsaved frontend edits are preserved. Address reuse, child details, documents and credentials are separate policies. Reads do not write; ordinary draft Save persists a target-only snapshot and attribution without updating source siblings, shared parents, passwords or account access.
An independently captured Guardian retains that person's profession and binding; it is not treated as the confirmed Father's/Mother's occupation. Generic aliases require compatible identity and no distinct-Guardian conflict. Ambiguous old source Guardian-only profession data is left for normal manual entry rather than promoted to a parent by inference.
Current parent profiles take precedence over stale captured admission contact values; existing duplicate and finalization identity policies remain unchanged rather than treating a matching name/date of birth as conclusive identity.
First-contact and qualification deadlines are snapshotted when the inquiry is created.
Follow-ups retain purpose, due time, completion/cancellation, actual actor and audit timestamps without requiring an assignee. Historical follow-up timing settings remain readable. New activity/event/transition writes capture staff ID and display name on the server; completed steps expose their recorded handler. Anonymous/system actions and missing historical names remain explicit.
Inquiry staff can create a linked family communication for WhatsApp, SMS, or Email. The CRM records the campaign handoff in admission activity while the shared Communication module owns approval, consent, providers, delivery attempts, retries, and usage; no duplicate Admissions messaging store is introduced.

Application Experience creates Inquiry and Registration forms. Correction requests reopen the submitted Registration form, and consent questions may be included in that form. Offering activation accepts only a published Inquiry form in the inquiry slot and a published Registration form in the application slot. Admission lifecycle content is stored as `Admissions lifecycle` Communication templates for inquiry acknowledgement, application receipt, missing documents, exam schedule, hall ticket, result, offer, payment reminder, and finalization. Communication remains the delivery owner.
Qualification uses a versioned checklist and records Qualified, Nurture, Not interested, Lost, or Duplicate with a reason where required.
Application start rechecks the linked inquiry, offering, and scope on the server.
Existing inquiries and workflows remain compatible; management is created only for an enabled policy attached to the selected offering's published workflow.

## Managed assessment stages

New saved Assessment settings enable managed results by default, with optional scheduling, attendance, aggregate marks/pass thresholds, Maximum attempts, bounded retakes and existing authorized waivers. Independent result review is disabled. The frozen policy and attempt history remain authoritative.

Assessment catalog classes follow saved academic stage order, then saved class order, with name and identity tie-breakers at each level. This matches the Student directory; it does not infer class level from display names or change scope eligibility.

Subject-wise marks are an opt-in version 2 mode inside the existing Assessment stage.
Each Board/Medium/class has exactly one profile, containing mandatory school or custom entrance subjects and their maximum marks.
Published Academic subject assignments are suggestions only; any active subject in the profile's Medium may be selected.
The school selects overall marks, every subject, or both passing rules.
One combined exam retains one booking, attendance and attempt, including when a shared session serves different class profiles.
The Offering determines the applicant's profile; booked attempts freeze names, subjects, marks and pass rules.
Partial draft scores do not complete the assessment and blanks are never zero.
Final submission requires every configured subject and calculates the outcome on the server.
Retakes create a fresh whole-exam attempt without carrying forward subject scores.
Existing version 1 single-score and qualitative outcomes retain their behavior.

Sessions belong to the Offering and workflow stage; booking enforces capacity and application/session concurrency. Scheduled sessions must have started before attendance/results. Scored results are derived by the backend; unscored results need an explicit outcome. Failed, absent and retake outcomes require matching routes to leave the stage. Recording a result does not advance automatically.

Assessment does not approve admission or create a Student. Approve, Waitlist and Reject belong to the active Admission decision stage. Approved plus a completed journey can finalize without Offer acceptance, preserving guardian/identity, duplicate, capacity, tenant, academic scope and concurrency checks. Finalization links the Student and Onboarding case; activation owns operational enrollment. Current Offering-linked Onboarding confirms a fee structure without payment or service-consent gates. Historical route-based Onboarding retains its documented owner rules.

Approve & Finalize combines the final Admission decision, final-stage completion and Student/Onboarding handoff in one atomic command. Staff review readiness and resolve possible existing-Student matches before applying it. Earlier stages and conditional routes cannot be skipped. Saved primary-contact validity and any separate guardian-responsibility confirmation remain required; this action does not claim mailbox/mobile ownership verification. New combined-flow cases therefore leave contact-verification time unrecorded. Existing approved/completed journeys can use the same finalization command, and successful retries do not create another Student, case or handoff.

## Managed document verification

New saved Documents settings enable one upload checklist by default. Requirements are Required or Optional, with class applicability, PDF/JPEG/PNG formats, upload limits and optional Student document category. Hidden requirement codes are generated uniquely by the backend and remain stable on later saves. Independent review, waivers, earlier Form collection and physical-original/evidence-mode setup are disabled.

Every upload/replacement and acceptance/rejection remains audited against the current application stamp and latest revision. A replacement requires fresh acceptance. Applicable required uploads block advance, skip and override until accepted; optional evidence does not block completion. Class applicability uses the Offering Standard, not an applicant-typed answer. Finalization rechecks visited evidence and preserves idempotent finalized retries.

Documents may precede the Registration form. An active Draft application can complete that stage when its applicable required evidence is resolved and exactly one next-stage route is eligible; form submission is not a prerequisite. Draft journeys cannot defer unresolved document requirements to Onboarding. Completing Documents leaves the application Draft and the form unsubmitted; the Form stage retains its own submission validation. Closed applications and historical document stages remain blocked.

Accepted mapped uploads remain canonical and can satisfy corresponding Onboarding upload requirements without overwriting existing Student documents. Unmapped custom evidence does not satisfy an independently mandatory onboarding category. Historical revisions remain readable within record scope.

## Managed eligibility

Eligibility, Review, and Offer are retired Admission Stage types. New drafts cannot select them, publication rejects them, application workspaces do not mount their working panels, and their direct admission operations reject unsupported stages. Existing enum numbers and stored audit records remain intact. Inquiry qualification, Student Records reviews, division placement, and Finance ownership are separate contracts.

## Managed Review

Eligibility, Review, and Offer are retired Admission Stage types. New drafts cannot select them, publication rejects them, application workspaces do not mount their working panels, and their direct admission operations reject unsupported stages. Existing enum numbers and stored audit records remain intact. Inquiry qualification, Student Records reviews, division placement, and Finance ownership are separate contracts.

## Managed Form stages

Form defaults to managed Submission with rules with applicant Save Draft retained. Optional responsibility, deadlines, late submission and corrections use existing validators. Submission limits remain backend safeguards, not an editor field. Separate section verification is retired: new stage normalization clears its flags and effective runtime policy ignores legacy verification requirements. Valid submissions advance when configured; legacy manual-continuation settings still allow Continue after authoritative validation.

## Managed Payment stages

Payment is a fixed Finance collection checkpoint. Published structures must match the tenant and Offering academic-year/Board/Medium/Class. Selection saves the versioned structure and mandatory/optional heads with application concurrency, without creating Finance obligations. Ordinary continuation requires a valid selection plus any confirmed Finance payment or Finance-verified zero payable. Missing/unprepared balances and historical/unverified payment flags alone are insufficient. Active-stage collection deferral is available with its mandatory reason. Partial/Full and allowCollectionLater configuration are retired: runtime ignores old saved settings, new draft normalization strips them, and existing published definitions/history are not rewritten. Finance module code, permissions and monetary contracts remain unchanged.

Actual fee assignment and collection remain Finance-owned. Offering-linked Onboarding reads/selects/confirms the existing structure only. This confirmation is never a Paid status. Admission payer, purpose, independent amount, collection settings and financial transaction actions are removed from the supported stage.

## Managed Offer stages

Eligibility, Review, and Offer are retired Admission Stage types. New drafts cannot select them, publication rejects them, application workspaces do not mount their working panels, and their direct admission operations reject unsupported stages. Existing enum numbers and stored audit records remain intact. Inquiry qualification, Student Records reviews, division placement, and Finance ownership are separate contracts.

## Managed Seat stages

Admission Inquiry and Registration intake has no seat-count limit. Room assignments, active enrollment totals and historical Seat-pool occupancy do not close intake or block Inquiry-to-Registration handoff. Offering availability, published configuration, entry-route, identity, duplicate, tenant and user-scope checks still apply. Room-derived admission capacity and its setup/read APIs are retired. Legacy room-allocation records and schema remain for migration compatibility and have no runtime effect. Actual division placement retains its existing strength, active-enrollment and live-reservation checks in Student Setup. Historical managed Seat stages retain their later workflow operations below.

Seat stages opt into `configurationJson.seat` version 1. Schools set the offering capacity, choose manual reservation or reservation on stage entry, define hold duration and staff override limits, enable bounded renewals and FIFO waitlisting, control authorized capacity exceptions, require release reasons, and choose which outcomes may complete the stage. Missing or disabled settings preserve the basic workflow step.

One tenant-scoped pool owns reserved and confirmed counts for each Admission Offering. Each application and frozen Seat stage owns at most one reservation record. Confirmed seats remain allocated after stage completion until admission finalization or an authorized reasoned release. Expired holds stop consuming effective capacity and are reconciled into permanent history on the next Seat command.

For an open application with a completed historical managed Seat stage, staff with the existing Seat action permissions may reserve, renew or confirm the same reservation and release a recovered hold. Confirmation is required before finalization. Capacity, existing override permissions, concurrency stamps and history remain authoritative; recovery does not reopen or advance a completed stage.

Managed Seat cannot be skipped. Confirmation is always an allowed completion outcome; waitlisted, released, or expired completion requires both policy permission and an explicit matching `seat.status` transition. Every mutation checks application, pool, and reservation concurrency, and repeats with the same idempotency key return the recorded result.

The Form-stage definition must equal the Offering application form. Applications still pin the published definition and record immutable submission snapshots. Managed submit enforces visible required fields, deadline, and attempt limits. Automatic advancement occurs only when configured. Historical verification and reasoned revocation records remain auditable but do not gate current Form completion. A correction request reopens the same form; the applicant must resubmit within the remaining attempt limit. Normal completion cannot bypass unresolved Form blockers.
## Division roll-number batches

Published Onboarding roll rules support Mixed, Boys First and Girls First grouping, first-name-first or surname-first names, and ascending/descending name, GR, admission-date or admission-number ordering.
Mixed ignores gender; grouped ordering blocks missing or unsupported genders rather than guessing.
Missing selected source values block the full proposal with actionable row feedback.
The same ordering evaluator serves initial Onboarding, active Records and annual transition cohorts.

Each academic-year Class-Division starts independently at 1.
Assign Missing reads the complete division on the server, preserves assigned numbers and appends after the persisted last-issued cursor; exits and cancelled reservations do not free that cursor.
An optional bounded onboarding-case target list limits assignment to eligible unassigned cases on the chosen page; omitted targets retain full-division behavior.
Published ordering, full-division reservations, freshness checks and active-enrollment approval remain authoritative for either scope.
The upgrade cursor baseline uses retained enrollment, onboarding, renewal, transition and placement audit history; records deleted before this release cannot be reconstructed.
Only an explicit authorized Renumber Division resets the current sequence, requires a reason, and respects individual/group identifier locks.
Existing Records placement approval applies once to a mixed or active-enrollment batch, with independent current-role approvers and atomic application after approval.
Renumbering uses the application day's school-local date and does not rewrite submitted attendance, issued documents or historical enrollment facts.
Existing active enrollments and current Onboarding reservations govern safe renumbering. Historical issued-number evidence remains retained.
Finance ownership and monetary behavior are unchanged.

## Student dashboard

One dashboard serves all authorized identities. Persisted roles select Admin, Principal, leadership, teacher or common priorities. Admin takes precedence on mixed-role accounts. Existing Dashboard View, exact destination action grants, submodule visibility, active database identity, tenant and current UserScope constrain every section read.

| Section | Definitions |
|---|---|
| Records | Enrolled, inactive and left permanent records eligible through activated enrollment, completed onboarding, an approved legacy override or audited migration verification; selected-year scoped enrollment membership. Access-pending activated students remain visible. Left legacy records without enrollment retain their own-year directory fallback. Class strength counts distinct eligible active students in active scoped enrollments, bounded to the 12 largest classes. |
| Admissions | Open inquiry statuses New/Contacted/Interested/FollowUp; selected-year scoped cycles. Active applications in scoped offerings exclude terminal outcomes. All staff modes summarize their permitted tenant and academic scope; retired counsellor/case assignments do not restrict dashboard visibility, and ownerless rows remain eligible. Applications remain scoped and are labelled as visible applications. |
| Student setup | Unfinished excludes Completed/Cancelled; ready means ReadyForActivation; attention means NeedsAttention or an overdue unfinished case. Provisioning remains unfinished. |
| Attendance | Saved register counts grouped by submitted/draft status and pending leave requests within selected-year enrollment/division scope. These are year work summaries, not daily completeness or attendance percentages. |

Student/Parent-only database roles receive names and relationships from persisted verified portal associations, including existing self-link revocation rules; they receive no staff sections or shortcuts. Mixed staff/portal roles follow staff grants and scope. No grants, seeders, snapshots or migrations are created by a dashboard read. Existing Attendance reports remain authoritative for credit, percentage, cutoff, provisional and missing-day behavior.

The Admin workspace uses the open untransferred Inquiry and pre-decision Pipeline owning populations. Stage counts cover that entire Pipeline, including eligible rows without a recorded stage. Today's attendance groups expected registers into submitted, draft and not started. Submitted registers needing review remain inside submitted and also appear in the pending worklist. The Birthday preview uses today's authorized active roster. The class table counts distinct active enrollments among Directory-eligible active students, with the same cohort available through its Directory link. The Active students KPI retains the Directory's selected-year membership rule for historical records. Recorded Other, missing gender and policy-masked breakdowns stay distinct.

The Principal workspace shares these scoped Inquiry, Pipeline and class-strength populations. It summarizes unfinished and ready setup counts, flags unfinished cases past their due date, and links authorized decision makers to the scoped active Approval-stage application list. The class-strength header counts the same active-enrollment population as its Directory link.

The Common staff and other leadership workspace has Today, Analytics and Tasks with capability-dependent cards. Current inquiry, pipeline, onboarding and active-student metrics use their owning populations. Register snapshots and pending register work use assigned class/division paths; attendance analytics require report access and preserve the report population. Leave analytics counts requests overlapping the selected period in the school timezone, with status-specific links to the owning list. No new permissions are granted by the dashboard.

The HOD workspace follows the active employees reporting directly or indirectly to the signed-in HOD, intersected with their subject/class/division allocations and the caller's authorized academic scope. Teacher counts deduplicate employees and attendance counts deduplicate divisions. The attendance date range uses the same daily roster calendar and register status as each dated snapshot. Delayed chapter and pending evaluation counts come from current authorized chapter progress and pending submission records; each total has matching task details. The attendance range does not change the current academic-work population.

The Class Teacher workspace uses active employee-linked class and division assignments for the selected academic year. Attendance shows dated register status and student counts from submitted registers. Named absence follow-up honors Records visibility and identity masking. Pending leave uses the owning Leave population, and Attendance Trend uses the owning report's credit, completeness and threshold rules. Birthdays reuse the assigned-class view of the active roster. The signed-in role's permissions govern every destination and action.

## Inquiry-to-Registration field inheritance

Inheritance is an explicit versioned Registration setting. Offering references still determine Inquiry and workflow; the workflow supplies the one Registration form. Multiple Inquiry forms can share Registration, and separate routes can use other Registration forms. Approved source versions are checked against the application's exact captured Inquiry, rather than names, class ranges or the latest published version.

Composition uses questions from that exact source and additional Registration questions. Staff can switch reuse off in an editable Registration draft and retain its approvals and adjustments. Registered Student bindings and reserved legacy starter identity aliases are deduplicated. Unrelated custom questions retain lineage or explicit reviewed equivalence. In a step-by-step Registration, inherited sections start in the first step and can be placed in another Registration step as a whole. Each section retains its Inquiry question definitions, validation, order, visibility and repeatability. Duplicate Registration controls and the sections emptied by suppression are omitted only from the effective schema. A captured full Student name remains a read-only reference beside separate Registration name parts in historical schemas. Inquiry-only bindings remain read-only source context.

Application start freezes the effective schema and safe source context in the existing form instance's extra properties. Rendering, writes, submission validation and retained Records evidence use that schema. Existing applications without a snapshot remain legacy; a corrupt enabled snapshot fails visibly. Registration edits and explicit clears are retained, source-only questions do not leak between paths, and later publications do not rewrite existing instances or submission history. No schema migration or automatic historical backfill is introduced.

An explicit Class selector uses linked Board, Medium and Class questions backed by the current academic year's permitted Institute Setup hierarchy. It stores record IDs and uses the actual parent field codes. The complete source group is reused by Registration before local class-interest slots, including a legacy single-class source; the Inquiry connections remain authoritative. Board/Medium label edits do not turn those controls into class-interest questions, and a final class-applied question remains a separate meaning. Legacy single-class questions retain their stored Class answer and use Board/Medium context only as filters.

## Parent-assisted Registration

Parent assistance is optional on an existing admission application. Staff sends a private seven-day link to a saved Father, Mother or authorized Guardian from the current draft Registration stage. Replacement links revoke earlier access. This does not create a portal account or verify mailbox ownership.

The parent uses the application's frozen form. Allowed initial answers save into its existing draft and remain visible to staff before hand-in. The saved recipient and confirmed shared-family provenance govern access; parent capture cannot change the authorization email, confirm sibling links, mutate linked identities or bypass Finance-owned fields. Safe runtime metadata retains the configured form layout, conditional/repeated sections, translations and address behavior.

Parent hand-in requires the exposed applicable answers and the still-applicable required documents delegated when staff issued the invitation. It locks parent editing and marks the request ReadyForReview; staff still owns formal application submission and workflow continuation. Unknown future branches do not require speculative uploads; staff requests newly applicable documents afterward. After formal submission, document applicability follows accepted application answers until staff applies a parent proposal. Staff-only fields retain the normal full submission checks.

Staff edits registration details directly through the existing draft or audited form-correction owner. A narrow saved-parent email change is available in the active draft Form; it compares the expected contact and application stamp, synchronizes compatible draft answers, records history, revokes old links and never sends implicitly. Submitted and linked/shared contact updates retain their existing governed owners. Staff may still revoke access, take over or review an already requested parent proposal. After formal submission, parent answer changes remain proposals until authorized staff applies them through the audited correction owner; a changed canonical snapshot refuses stale proposals. A reopened, previously submitted Draft retains the existing staff editing path.

Parents complete form answers and delegated uploads in one private Registration flow. Staff manages document display, replacement requests, verification and approval in the Documents stage. That stage can issue a strictly document-only parent request with no editable form fields, including an eligible draft currently at Documents. Accepted files are replaced only through an explicit eligible correction, and every new evidence revision requires fresh staff review. Existing pending-stage preparation remains compatible; completed/cancelled document stages close document-only links and retries for both draft and submitted applications. Completed stages are never reopened by this feature.

Private uploaded evidence keeps its original versions and explicit parent-request/contact provenance. Staff acceptance/rejection and the finalization-to-Onboarding handoff retain their canonical owners. Parent links do not expose other applicants, sibling search, staff-only audit content or public blob URLs.

Durable delivery retains Communication's history, consent and approval controls. For an explicit transactional Registration invitation when the tenant has never configured an Email provider, it reuses the same ABP `IEmailSender` and SMTP settings as Student Onboarding without creating provider settings. Any persisted Email configuration, including disabled/suspended/removed setup, prevents that fallback; enabled providers retain their opt-in and template rules. Explicit recipient withdrawal and campaign approval remain authoritative. Ordinary campaigns do not inherit this fallback. Status distinguishes queued, sent, failed, approval-pending and uncertain acceptance. Sent means provider acceptance, not inbox delivery. Only known skips or explicit SMTP rejections permit a retry campaign; timeouts/disconnects remain Unknown and require history review/new-link handling. An invalid/expired/revoked token, changed recipient, lost sender authority or terminal admission state blocks public access. Source and test availability do not certify real mailbox delivery or deployment.

## Future backlog: shared class capacity

Deferred; not implemented. A future read-only class capacity view may derive the selected academic year and class total from division strengths, account for active enrollments and accepted/finalized admissions awaiting enrollment without double counting, and share the count across admission tracks. This future work does not authorize a seat-count limit on Inquiry or Registration intake. Its pending-admission semantics, scope and staff UI require a separate implementation decision.

## Student setup guide

The six-stage guide helps staff configure Admissions (including school-wide Assessment Slots), Student Numbering and Student Records Settings, then review Student workflows.
It reuses existing configuration owners and saves only navigation, deferrals and review metadata.
The first authorized guide or configuration entry is recorded once per school, independently of academic-year progress.
Completion does not create students, enrollments, credentials, payments, finance records or attendance operations.
Published configuration presence is advisory for the selected context; a matching numbering rule does not establish readiness for all classes.
Records settings cover I-Card Templates, House settings and Certificate Settings. A saved usable I-Card design and an unarchived published certificate design count as configured; houses require selected medium context. Attendance has no separate setup stage.

## Admission Reports

The Admissions workspace provides the Admissions Overview, Inquiries & Follow-ups, Applications & Pending Actions, Documents & Verification, and Decisions & Finalization reports and requester-owned PDF and XLSX history.

Inquiries & Follow-ups shows one row per inquiry. **Last Handled By** uses the most recent recorded inquiry handling action with a staff identity, including registration handoff. **Latest Follow-up By** uses the latest recorded follow-up note or completion. Scheduling and cancellation have their own history. **No Open Follow-up** means there is no scheduled reminder remaining.

**Admissions Overview** applies the inclusive school-calendar dates to each event's own timestamp. It groups Inquiries, Applications Submitted, Decisions Recorded, and Students Activated by class and day, Monday-starting week, or month. Week is the default. Current Pending Work describes the current decision, finalization, and activation queues within the selected academic scope at the time the report runs. The activity counts decision-history events, while the Decisions register shows each application's current outcome. The application submission date uses the first recorded staff submission, with the saved application timestamp as a legacy fallback. Activation counts operational enrollment. Direct registrations participate in application events without an inferred Inquiry.

Applications distinguish observed parent hand-in from staff submission. **Pending With** identifies the responsible party during active Registration drafts. **Current Stage** displays the saved current workflow stage. **Next Action** is blank for finalized, enrolled, rejected, and withdrawn applications. **Last Handled By** displays the staff member responsible for the latest recorded application activity. Parent hand-in, inquiry activity, and evidence downloads are excluded from this column. In Admissions reports, **Student Number** displays the saved application reference.

**Decisions & Finalization** shows current decision, finalization, and activation queues within the selected report filters. **Days Waiting** counts school calendar days since entry to the active decision stage, the recorded approval for finalization, or finalization for activation. Rows without a recorded start date show no value. **Decision By** and **Finalized By** use the recorded actors for those events when a staff name is available.

**Documents & Verification** displays Admissions and Student Setup as separate sections, applying each owner's requirement and evidence rules. The preview and exports count distinct students with pending documents and the matching pending document rows. Missing required evidence, review or replacement work, and unresolved required verification contribute to pending totals. Unsubmitted optional documents do not contribute. Next Step describes the outstanding work for the recorded evidence state.

## Student Diary

Staff remarks capture an incident date, category, title, description, optional next step, and optional subject. The date must be in the student's academic year and cannot be in the future. Existing free-text rows remain visible as `Legacy` with their original text and dates; missing categories and incident dates are not inferred. School setup initializes ID card, Uniform, Classroom conduct, School rules, and Other once. Unused categories can be deleted and their names deliberately reused; used categories are archived so existing remarks retain their saved category label. Listing categories preserves the school's edits and deletions, including an empty list.

Class teachers can create general or subject remarks for their assigned class; subject teachers must choose an assigned subject; principals and school administrators use their school-wide student scope. Role defaults are adjustable per employee for view, draft, send, edit own, withdraw, and category management, and server checks remain authoritative. A draft stays private to staff until sent to an eligible guardian. All linked guardians can see sent remarks; one shared acknowledgement and one shared comment are recorded per student/remark. A reply also records acknowledgement. Students can read the remark, status, and parent comment but cannot act. Authors may edit before any family action; after acknowledgement or comment, the author must withdraw and repost. Family views hide withdrawn content and show the replacement link. Staff history records lifecycle events and response details.
