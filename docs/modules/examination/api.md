---
module: examination
domain: api
content_type: Reference
status: canonical
updated_on: 2026-12-18
owner: backend-team
audience: humans-and-agents
---

# Find Examination seating APIs

TL;DR: V2 exposes an exam plan-group workspace, idempotent one-or-many subject plan creation, and reviewed-preview apply while retaining existing lifecycle and compatibility routes.

| Method and route | Permission | Purpose |
|---|---|---|
| `GET api/academics/exams/{examId}/seating-plan/v2/workspace` | View | Return available exam subjects, plan groups, counts, rooms, capacity, issues, selected plan, version, and the legacy session projection |
| `POST api/academics/exams/{examId}/seating-plan/v2/plans` | Add | Create or return one individual/shared plan for the exact selected exam-subject IDs |
| `POST api/academics/exams/{examId}/seating-plan/v2/session` | Add | Compatibility route for older session-first clients |
| `POST api/academics/exams/{examId}/seating-plan/v2/validate-examination` | View | Validate subject coverage and every plan before the single publish action |
| `POST api/academics/exams/{examId}/seating-plan/v2/reset-draft` | Delete | Audit and remove every draft plan, subject link, and seat assignment |
| `POST api/academics/exams/{examId}/seating-plan/v2/publish` | Publish | Atomically finalize, publish, audit, and lock the complete examination seating |
| `POST api/academics/exams/{examId}/seating-plan/scopes` | Add | Create or edit a subject group; changing a populated group requires explicit allocation reset intent |
| `DELETE api/academics/exams/{examId}/seating-plan/scopes/{planId}` | Delete | Delete an empty draft plan |
| `PUT api/academics/exams/{examId}/seating-plan` | Add | Save selected rooms and allocation rules with version checking |
| `POST api/academics/exams/{examId}/seating-plan/auto-allocate` | Auto Allocate | Generate a read-only proposal |
| `POST api/academics/exams/{examId}/seating-plan/v2/apply-preview` | Auto Allocate | Merge the reviewed proposal idempotently |
| `POST api/academics/exams/{examId}/seating-plan/validate` | View | Return authoritative blockers and warnings |
| `POST api/academics/exams/{examId}/seating-plan/finalize` | Finalize | Compatibility plan-level validation/lock; it does not publish the examination |
| `POST api/academics/exams/{examId}/seating-plan/publish` | Publish | Compatibility route that delegates to complete examination publication |
| `GET api/academics/exams/seat-allocation` | View | Return one exam envelope with subject names, subject coverage, plan count, progress, lifecycle, and compatibility session summaries |

V2 clients send `Version` on draft and apply writes.
A mismatch returns code `SEATING_PLAN_CONCURRENCY_CONFLICT` and requires a refresh.

Workspace plans expose saved `allocationRulesJson`, and room options expose the assigned `divisionIds` for the plan's subjects. When `mixDivisions` is false, automatic preview and apply enforce division-specific room assignments. A selected room outside the plan's subjects is rejected, and insufficient permitted capacity leaves students in `unallocatedStudentIds`.
User scope and tenant filters still apply in addition to endpoint permissions.
Creating or editing a plan fails when any selected subject already belongs to another plan or has an incomplete schedule. Mutations after publication return code `EXAMINATION_SEATING_PUBLISHED`; incomplete global publication returns `EXAMINATION_SEATING_NOT_READY` with blocker details.

Active seat allocation only includes enrolled students. Validation and publication check both sibling plans and other examinations for overlapping room and seat assignments. Existing published assignments are retained. A conflicting seat must be reassigned before publication.

## Scheduled room assignments

`GET api/academics/exams/{examId}/rooms` requires Schedule Exam View and the existing exam scope check. The response includes the saved subject/division room IDs and capacity plus `roomNames`, keyed by assigned room ID. Only rooms in the exam's tenant are resolved. The `isRoomAssigned` flag indicates whether any room IDs are saved. Student seating completion and publication are reported independently in the seating workspace's `readiness` object under Seating Allocation View.

## Grade filter options

`GET api/academics/exams/marks/grade-options` requires `Academics.Examination.RecordMarks.View` and the existing exam user-scope check. It returns a string array for grade filters without loading mark feedback or student profiles.

| Query | Rule |
|---|---|
| `ExamId` | Required exam ID |
| `SubjectId` | Optional; omitted includes all exam subjects |
| `DivisionId` | Optional; omitted includes permitted exam divisions |
| `StandardId` | Optional consistency filter; a different standard returns an empty array |

Only enrolled, approved students and their applicable locked elective selections contribute marks. Subject grading scales use their configured total and inclusive ranges, matching Grade Entry; an unmatched custom range contributes no label. Nonempty labels are trimmed and ordinal-distinct, with their case preserved. There is no result cap. Missing subjects, divisions, eligible marks, or labels return an empty array.

## Marks entry and approval

Routes are relative to `/api/academics/exams/{examId}`. All grants use the prefix `Academics.Examination.RecordMarks`. Exam, subject, and division scope still apply.

| Operation | Grant | Routes |
|---|---|---|
| Enter and submit marks | `Add` | `PATCH /students/{studentId}/marks`, `PATCH /students/{studentId}/attendance`, `POST /marks/bulk-save`, `POST /marks/draft`, `POST /marks/submit` |
| Review a submission | `Verify` | `POST /marks/verify`, `POST /marks/request-changes` |
| Publish verified marks | `Publish` | `POST /marks/publish`, `PATCH /publish-marks` |
| Unlock published marks | `Unlock` | `POST /marks/unlock` |

A second staff member must review a submission. For older submissions, the workflow uses the saved audit actor when available. If the submitter is unknown, a reviewer can request corrections so the marks can be resubmitted.

Marks and attendance writes reject an existing mark owned by a different examination division and preserve its original ownership. Examination administrators must reconcile the record before the marks can be entered in the new division. Published marks require the applicable unlock workflow.

Apply the `TrackExamMarksSubmitter` migration before serving these APIs. Existing configurable role grants are preserved. School administrators assign the new actions to existing reviewer, publisher, and unlock roles through the permission editor.

## Exam progress

`GET /api/academics/results/readiness` accepts `examId`, `divisionId`, and optional `includeSubjectProgress=true`. It uses the Result Creation View grant and the existing exam and division scope. The opt-in `subjectProgress` array groups required entries for the selected exam by subject, using the same enrollment and elective applicability as result generation.

Each row contains `subjectId`, `subjectName`, `requiredEntries`, `marksEntered`, `recordedAbsences`, `otherAttendance`, `missingEntries`, `awaitingReview`, and `workflowStatus`. Zero is a valid mark. Recorded absence, medical leave, and exemption complete the entry. A blank entry for a present student counts as missing and blocks result generation. `awaitingReview` counts completed entries for a subject whose marks are submitted or under verification. Its count overlaps the completed-entry columns.

## Result PDF

The result and report-card PDF endpoints return `application/pdf` with no-store caching and require Result Creation View. They use the existing exam, division, student and tenant scope.

| Method | Route | Input |
|---|---|---|
| GET | `/api/academics/results/student-details/pdf` | `examId`, `studentId`, optional `divisionId` |
| GET | `/api/academics/results/report-card-pilot/demo/pdf` | None |
| POST | `/api/academics/results/report-card-pilot/pdf` | Exam, division, student and optional remarks |

The server renders the Learner Passport document for web and mobile. A published report card uses its stored snapshot, including grouped subjects and remarks. An ordinary released exam result uses the scoped result details and released marks. Mobile downloads retain the linked-student and enrolled-year checks described in the [mobile academics API](../mobile-academics/api.md).
## Report card pilot

The routes under `/api/academics/results/report-card-pilot` use Result Creation View. `GET /demo` returns synthetic data for one Class 9 term card. `POST /preview` accepts `examId`, `divisionId`, `studentId`, and optional `remarks`. It reads a generated result within the existing tenant and exam scope and returns the card, any publication blockers, and a preview token when the user can publish. Remarks are limited to 500 characters.

The demo uses 33% as the passing threshold. Its grade minimums are 90 for A+, 80 for A, 70 for B+, 60 for B, 50 for C+, 40 for C, and 33 for D. Lower scores receive F. Physics `24/30`, Chemistry `28/35`, and Biology `26/35` produce Science `78/100`. Mathematics `86/100` brings the total to `164/200`, or 82%. School cards use the existing exam and paper grading settings.

`POST /publish` also requires Result Creation Publish and the token from the reviewed preview. It requires a published or frozen underlying result that is eligible for release. Released paper entries must reconcile with the stored result totals, grade, and pass status. The card displays marks to at most two decimal places and checks the rounded paper totals against the stored result before publishing. Edits after preview require a fresh token. The first successful publication stores the full card, template version, timestamp, and publisher. A retry of the same preview returns the stored card. The new publication stores an audit entry with the result and division.

For classes without an active template, the pilot groups Physics, Chemistry, and Biology into Science when all three scored papers are present and the result has no separate Science paper. With an active template, unpublished cards group the configured subject IDs and display their papers in the saved order. The composite uses the exam grade scale and carries a failed component into the composite status. If a paper is inapplicable or unscored, or a composite label matches a remaining subject, the card shows the original papers. The underlying result supplies the overall grade and totals.

An unpublished card includes the active `templateRevisionId` when one exists. The preview token covers this ID, so activation requires a fresh preview even when the displayed groups are identical. A published card returns its saved snapshot and does not resolve the active template.

The existing `/api/mobile/v1/results/{id}/report-card/download` uses the stored card for the verified student or guardian. Withheld results are excluded. Legacy results continue through the existing download workflow.

## Class report card templates

The routes under `/api/academics/report-card-templates/{standardId}` require a tenant user, **Report Card Templates View**, and scope covering the whole class. The write routes also require **Report Card Templates Manage**. A division assignment, including a division assignment with the class in its hierarchy, does not grant class template access.

| Operation | Request and response |
| --- | --- |
| `GET` | Returns the class's available subjects with their IDs, names, and configured colors, plus draft groups, the active revision, the concurrency stamp, and whether the user can manage the template. A class without a saved draft returns a null stamp. |
| `PUT /draft` | Saves ordered `groups` with a `label` and ordered `subjectIds` for each. Send `concurrencyStamp` from the last read or write. Use null for the first save. The response includes the new stamp and the current active revision. |
| `POST /activate` | Send the saved draft's `concurrencyStamp`. Activation writes an immutable numbered revision with its activation time and actor. A retry with the same stamp returns the same revision while it remains active. |

The draft accepts up to 12 groups, with 2–8 class-assigned subjects per group and labels up to 80 characters. Duplicate labels, repeated subjects, and names matching standalone subjects return HTTP 400. Activation revalidates class subject assignments. A stale stamp returns HTTP 409. Saving a draft leaves the active revision in place. An empty group list can be saved and activated.

Activation applies to unpublished cards for the selected class, including cards for earlier exams. An empty active revision displays individual papers. Apply `20261211170000_AddReportCardTemplates` after the published snapshot migration to add the two settings tables.
## Staff examination report publication labels

Staff examination reports can include working marks before publication. When the authorized report source contains unpublished marks, the preview and export contain a `MarksPublication` column and a publication notice in the filter summary. The check is restricted to the requested examination or student history and its authorized class and division filters.

Overall result lists, examination summary reports, and student examination history use saved result outcomes when available. Otherwise, they calculate the total and status from applicable papers using the same examination result rules, including excused attendance and per-paper passing thresholds. Preview and export use the same outcome calculation.
## Result consistency safeguards

The overall result list and the compact result list use the saved result for the student's exam division where available. Otherwise, they use the result service's paper-level outcome rules, including excused papers and configured passing marks. Marks and attendance edits and unlock requests are rejected once a published or frozen official result exists. The coordinated authorized result-correction workflow is still required before those records can be changed.
