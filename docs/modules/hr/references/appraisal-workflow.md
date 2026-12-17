---
module: hr
domain: appraisal-workflow
content_type: Reference
status: canonical
updated_on: 2026-12-17
owner: backend-team
audience: humans-and-agents
---

# Configure appraisal feedback, approvals and improvement plans

TL;DR: a school can add feedback contributors per assignment, require several independent sign-offs per cycle and track an improvement plan beyond publication.
All commands use the [staff appraisal API](../api.md#staff-appraisals) and its existing HR visibility, tenant, academic-year, employee scope and active account checks.

## Launch choices

Set `approvalLevels` to 1 through 4 on the cycle.
The default is one independent publisher.
For higher levels, each additional level needs another independent account with Manage.
The school must have enough eligible managers and a separate resolver available in case of disputes.
Managers sign in sequence and the school does not need to name them when launching.
The required count is fixed at launch.

Pass optional `contributors` on each assignment with up to eight distinct `employeeId` and `relationship` pairs.
Use Peer, DirectReport, Supervisor or Colleague to describe their perspective.
Each contributor must have Review access to the employee and cannot also be the subject or assigned reviewer.
Invited accounts cannot manage the same review, publish it or decide a dispute.

## Commands

Use POST under `/api/hr/professional-management/appraisals/reviews/{id}`.
Submit the current `expectedRevision` on every change and reload after conflicts.
Notes, strengths, suggestions and plan text fields must each contain 1 through 2,000 characters.

| Path | Actor and inputs | Result |
| --- | --- | --- |
| `/contribute` | Invited reviewer with `strengths`, `suggestions` | One submission during AwaitingReflection or AwaitingReview, then contributor access ends. |
| `/review` | Assigned reviewer with existing assessment fields and optional `improvementPlan` | Plan requires `objective`, `successMeasure`, `support` and a `dueDate` on or after the cycle start. |
| `/approve` | Independent manager with `note` | Records a distinct sign-off while AwaitingApproval and moves to AwaitingPublication when one level remains. |
| `/publish` | Independent manager who did not approve an intermediate level | Publishes the review including its improvement plan. |
| `/follow-up` | Assigned reviewer or independent manager with `note`, `completed` and conditional `nextDate` | Open plans require a date after today in India, completed plans omit it and cannot be reopened. |

## Privacy and disputes

Invited reviewers see summary and criteria only until contributing or the assessment closes.
Feedback is optional and does not change the weighted score automatically.
Only managers and the assigned reviewer can read raw contributions and approval notes.
Feedback shows the relationship without the account name, but its content and role may still identify a contributor.
Internal history retains actor identity.
The subject sees the improvement plan and progress after publication.
Follow-up pauses during a dispute and resumes after resolution.
The resolver cannot be an intermediate approver, publisher, invited contributor, subject or assigned reviewer.

## Checks

Run `StaffAppraisal_Tests` and `AppraisalApi_Tests` as described in [HR testing](../testing.md#staff-appraisal-checks).
The workflow tests exercise role overlap, privacy, repeat submissions, stale revisions, independent signatures, dispute restrictions and plan completion.

## Reports and reminders

The report includes reviews in the current manager’s employee scope for each academic year.
It uses current department names and excludes reviews in which the manager is the subject, reviewer or invited contributor.
Acknowledged and resolved reviews supply the latest weighted scores and competency means.
A criterion with the same name can have different guidance across cycles.
Check comparability before interpreting a trend.
Improvement plan counts start at publication.
Only authorized school-wide CPD worksheet readers see the credited minutes of currently verified school claims.
Reports contain no evidence, feedback text or individual review identifiers.

The deadline query recalculates actionable counts on each read.
It uses the cycle end date for reflection, contributions, assessment, approvals, publication, response and dispute resolution.
Assigned reviewers also receive the next check-in date for a published, undisputed plan.
No reminder is sent outside the authenticated application.

## Database rollout

Apply `20261217041441_CompletePerformanceManagement` before deploying the UI.
Existing reviews require one publisher and start with no invited contributors.
Archive shared templates to remove them from future selections without changing frozen cycles.
Preserve the upgraded schema when rolling application code back.
Reversing the migration drops feedback, approvals, follow-up history and the library, and the former single-cohort index cannot represent multiple years.
