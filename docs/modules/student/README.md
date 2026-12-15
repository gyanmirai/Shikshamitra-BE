---
module: student
domain: overview
content_type: Landing
status: canonical
updated_on: 2026-11-16
owner: backend-team
audience: humans-and-agents
---

# Understand the Student backend module

TL;DR: use this page for Admissions, Onboarding, Student Records, and daily Student Attendance behavior, APIs, ownership, and validation.

The Student setup guide shares school-first-visit and academic-year progress metadata while reusing existing configuration owners.
See its [product rules](./product.md#student-setup-guide), [API](./api.md#student-setup-guide), [ownership](./architecture.md#student-setup-guide-ownership), and [validation](./testing.md#student-setup-guide-validation).

## Student Attendance

Attendance supports one daily Present/Absent observation, optional Late/Half-day details, dated school policy, individual schedules, leave reconciliation, audited corrections, and a common reporting calculation.
Source implementation is available; the local verification gates in [testing.md](./testing.md) still govern release readiness.
Use [frontend Student documentation](../../../../Shikshamitra-FE/docs/student/README.md) for the four visible Attendance tasks and screen/cache behavior.

| Source | Location |
|---|---|
| Contracts and HTTP | `src/ShikshaMitra.Application.Contracts/Students/Attendance/`, `src/ShikshaMitra.HttpApi/Controllers/Student/Attendance/` |
| Runtime reads and commands | `src/ShikshaMitra.Application/Students/Attendance/` |
| Policy, schedules, calculation and journal | `src/ShikshaMitra.Domain.Shared/Students/Attendance/`, `src/ShikshaMitra.Domain/Students/Attendance/` |
| Dated enrollment membership | `src/ShikshaMitra.Domain/Students/StudentEnrollments/Aggregates/StudentEnrollment.Attendance.cs` |
| Persistence and migration | `src/ShikshaMitra.EntityFrameworkCore/Students/Attendance/`, `src/ShikshaMitra.EntityFrameworkCore/Migrations/20261001043143_AddUniversalStudentAttendance.cs` |

## Student Diary

Student Diary records staff remarks for an enrolled student and shares them with linked parent/student portal accounts. Staff web placement is Academic → Curriculum → Student Diary; family access is in the mobile Student Diary module. Parents share one acknowledgement and one comment per remark. Students read the remark and family follow-up without actions. See [product rules](./product.md#student-diary), [API](./api.md#student-diary), [architecture](./architecture.md#student-diary), [workflows](./workflows.md#student-diary), and [validation limits](./testing.md#student-diary).

| Source | Location |
|---|---|
| Contracts and HTTP | `src/ShikshaMitra.Application.Contracts/Students/StudentDiary/`, `src/ShikshaMitra.HttpApi/Controllers/Student/StudentDiaryRemarkController.cs` |
| Assignment checks and family portal access | `src/ShikshaMitra.Application/Students/StudentDiary/StudentDiaryRemarkAppService.cs` |
| Remark rules | `src/ShikshaMitra.Domain/Students/StudentDiary/Aggregates/StudentDiaryRemark.cs` |
| Persistence and migration | `src/ShikshaMitra.EntityFrameworkCore/Students/StudentDiaryRemarkConfiguration.cs`, migration `20261211100000_AddStudentDiaryRemarks` |

## Student Records

House Management provides medium-wise houses, cross-class enrolled membership, one optional leader per house, and one optional Division leader per division. See [product rules](./product.md#house-management), [API](./api.md#house-management) and [frontend integration](../../../../Shikshamitra-FE/docs/student/routes.md#house-management).

The Records implementation connects completed onboarding to a permanent profile, governed changes, documents and IDs, year-end transitions, reports, and published school policy. Initial enrollment activation remains owned by Onboarding. Use the six canonical pages below for backend behavior; frontend routes and presentation remain owned by [frontend Student documentation](../../../../Shikshamitra-FE/docs/student/README.md).

| Source | Location |
|---|---|
| Runtime contracts and controllers | `Application.Contracts/Students/Records/`, `HttpApi/Controllers/Student/Records/` |
| Governance, scope, transitions, renewal, documents, reports | `Application/Students/Records/` |
| Published school policy | `Domain.Shared/Students/StudentRecords/StudentRecordsPolicy.cs`, `Domain/Students/StudentRecords/`, `Application/Students/StudentRecords/Settings/` |
| Records persistence | `EntityFrameworkCore/Students/Records/` |
| Focused scenarios | `test/ShikshaMitra.Application.Tests/Students/Records/`, Domain policy/transition tests |

These source locations are under `src/` unless explicitly prefixed with `test/`. Source implementation and local tests do not establish that migrations, authenticated school walkthroughs, or deployment gates have passed.

## Read order

| Step | File | Use it to |
|---|---|---|
| 1 | [product.md](./product.md) | Understand shipped Admissions behavior and invariants |
| 2 | [api.md](./api.md) | Find endpoint families, permissions, commands, and errors |
| 3 | [architecture.md](./architecture.md) | Locate source paths and ownership boundaries |
| 4 | [workflows.md](./workflows.md) | Trace setup, inquiry, application, clone, and bulk flows |
| 5 | [testing.md](./testing.md) | Run focused Student Admissions validation |

## Source of truth

| Need | Source |
|---|---|
| Contracts | `src/ShikshaMitra.Application.Contracts/Students/Enrollments/Admissions/**` |
| Application logic | `src/ShikshaMitra.Application/Students/StudentEnrollments/Admissions/**` |
| Domain rules | `src/ShikshaMitra.Domain/Students/StudentEnrollments/Admissions/**` |
| Shared enums and errors | `src/ShikshaMitra.Domain.Shared/Students/StudentEnrollments/Admissions/**` |
| Persistence | `src/ShikshaMitra.EntityFrameworkCore/Students/StudentEnrollments/Admissions/**` |
| HTTP controllers | `src/ShikshaMitra.HttpApi/Controllers/Student/Enrollment/Admissions/**` |
| Focused tests | `test/ShikshaMitra.*.Tests/Students/Enrollment/**` |

## For agents

| Question | First file |
|---|---|
| What makes an offering available? | [product.md](./product.md) |
| Which endpoint or permission applies? | [api.md](./api.md) |
| Where is readiness or hierarchy validated? | [architecture.md](./architecture.md) |
| How are runtime versions frozen? | [workflows.md](./workflows.md) |
| Which tests prove the behavior? | [testing.md](./testing.md) |

## Validation

Run from `Shikshamitra-BE`:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/docs/validate-docs.ps1 -Module student
git diff --check
```
## Student dashboard

The shared dashboard supplies role-prioritized, permission- and scope-constrained live summaries. Use [product.md](./product.md#student-dashboard) for definitions, [api.md](./api.md#student-dashboard-live-reads) for contracts and [testing.md](./testing.md#student-dashboard-validation) for verification. Frontend presentation remains owned by the [Student frontend](../../../../Shikshamitra-FE/docs/student/README.md).
