---
module: hr
domain: permissions
content_type: Reference
status: canonical
updated_on: 2026-12-25
owner: backend-team
audience: humans-and-agents
---

# HR permission mapping from FE to canonical BE

TL;DR: use this page only when frontend and backend HR permission keys need to be compared.

## Purpose

This document is the integration contract for HR permission keys consumed by FE and defined by BE.
BE canonical keys are the single source of truth.
Use [api.md](../api.md) for endpoint-level permission requirements.

## Canonical namespaces

- `HR.Employee.*`
- `HR.PayrollManagement.*`
- `HR.AttendanceAndLeave.*`
- `HR.ProfessionalManagement.*`
- `HR.Reports.*`
- `HR.Notification.*`

## Mapping matrix

| FE key | Canonical BE key | Status | Notes |
|---|---|---|---|
| `HR.Dashboard` | `HR.Dashboard` | Canonical | No change. |
| `HR.Employee` | `HR.Employee` | Canonical | Used as module/root guard. |
| `HR.Employee.EmployeeList` | `HR.Employee.EmployeeList` | Canonical | No change. |
| `HR.Employee.ICard` | `HR.Employee.ICard` | Canonical | No change. |
| `HR.Employee.Settings` | `HR.Employee.Setting.DocumentTypes` | Mapped | No dedicated canonical `HR.Employee.Settings` key exists. |
| `HR.Employee.Setting.DocumentTypes` | `HR.Employee.Setting.DocumentTypes` | Canonical | No change. |
| `HR.Payroll` | `HR.PayrollManagement` | Mapped | Root normalized to canonical family. |
| `HR.PayrollManagement` | `HR.PayrollManagement` | Canonical | No change. |
| `HR.PayrollManagement.RunPayroll` | `HR.PayrollManagement.RunPayroll` | Canonical | No change. |
| `HR.PayrollManagement.RunPayroll.Lock` | `HR.PayrollManagement.RunPayroll.Lock` | Canonical | Required to lock reviewed payroll rows. |
| `HR.PayrollManagement.RunPayroll.ViewAudit` | `HR.PayrollManagement.RunPayroll.ViewAudit` | Canonical | Required to view payroll lock audit events. |
| `HR.PayrollManagement.GenerateSalarySlip` | `HR.PayrollManagement.GenerateSalarySlip` | Canonical | No change. |
| `HR.Payroll.Settings` | `HR.PayrollManagement.Settings.EarningComponents` | Mapped | FE settings root mapped to canonical settings tree. |
| `HR.PayrollManagement.Settings.EarningComponents` | `HR.PayrollManagement.Settings.EarningComponents` | Canonical | No change. |
| `HR.PayrollManagement.Settings.DeductionComponents` | `HR.PayrollManagement.Settings.DeductionComponents` | Canonical | No change. |
| `HR.PayrollManagement.Settings.PfRule` | `HR.PayrollManagement.Settings.PfRule` | Canonical | No change. |
| `HR.PayrollManagement.Settings.PayrollPolicies` | `HR.PayrollManagement.Settings.PayrollPolicies` | Canonical | Payroll policy management. |
| `HR.AttendanceManagement` | `HR.AttendanceAndLeave` | Mapped | Root normalized to canonical family. |
| `HR.AttendanceAndLeave.MarkAttendance` | `HR.AttendanceAndLeave.TakeAttendance` | Mapped | Mark Attendance behavior aligns with Take Attendance capability. |
| `HR.AttendanceAndLeave.BiometricAttendance` | `HR.AttendanceAndLeave.ImportAttendance` | Mapped | Biometric/import flows align with Import Attendance capability. |
| `HR.AttendanceManagement.Settings` | `HR.AttendanceAndLeave.AttendanceTracking` | Mapped | FE settings root mapped to existing canonical key. |
| `HR.AttendanceAndLeave.Setting.ShiftManagement` | `HR.AttendanceAndLeave.Setting.ShiftManagement` | Canonical | No change. |
| `HR.AttendanceAndLeave.Evaluations` | `HR.AttendanceAndLeave.Evaluations` | Canonical | Attendance policy evaluation lifecycle. |
| `HR.AttendanceAndLeave.Evaluations.ViewAudit` | `HR.AttendanceAndLeave.Evaluations.ViewAudit` | Canonical | Required to view evaluation audit events. |
| `HR.Policies.ViewAudit` | `HR.Policies.ViewAudit` | Canonical | Required to view policy, policy version, and scoped assignment audit events. |
| `HR.LeaveManagement` | `HR.AttendanceAndLeave.LeaveManagement` | Mapped | Leave area is under AttendanceAndLeave family in BE. |
| `HR.LeaveManagement.ApplyLeave` | `HR.AttendanceAndLeave.LeaveManagement` | Mapped | No separate canonical key per leave page action. |
| `HR.LeaveManagement.Approvals` | `HR.AttendanceAndLeave.LeaveManagement` | Mapped | No separate canonical key per leave page action. |
| `HR.LeaveManagement.LeaveBalance` | `HR.AttendanceAndLeave.LeaveManagement` | Mapped | No separate canonical key per leave page action. |
| `HR.LeaveManagement.LeavePolicySetup` | `HR.AttendanceAndLeave.Setting.LeavePolicy` | Mapped | Canonical leave policy setup key. |
| `HR.LeaveManagement.Settings` | `HR.AttendanceAndLeave.Setting.LeavePolicy` | Mapped | FE settings root mapped to canonical setting key. |
| `HR.LeaveManagement.Setting.LeaveType` | `HR.AttendanceAndLeave.Setting.LeaveType` | Mapped | Namespace normalized. |
| `HR.LeaveManagement.Setting.LeavePolicy` | `HR.AttendanceAndLeave.Setting.LeavePolicy` | Mapped | Namespace normalized. |
| `HR.ProfessionalManagement` | `HR.ProfessionalManagement.PerformanceReview` | Mapped | No top-level canonical root key exists in BE submodule list. |
| `HR.Reports` | `HR.Reports` | Canonical | No change. |
| `HR.Notification` | `HR.Notification` | Canonical | No change. |

School-wide `HR.Notification.View` reads the HR event notification settings and `HR.Notification.Add` changes them in either direction.
School-wide View also reads consolidated delivery history.
Retrying a failed delivery or sending a test email to yourself requires both View and Add.
Receiving a notice needs no notification permission, but the recipient must still be allowed to act on or read the record.

HR audit lists and entity history accept only classified policy, attendance evaluation and payroll event types.
Delegated attendance reads require both the employee and the recorded attendance stage to be in scope.
Policy assignments use current employee and group visibility.
Payroll events require school-wide HR access.
Policy reports include only authorized events and restrict delegated audit rows to visible policy assignments.
The worker checks the captured audit grants before generation.
History, rows, render and download require the owner to retain those grants.
Regenerate policy reports captured before audit grants were recorded.

## Non-goals

- Old Payroll Configuration and Attendance Configuration permission families are removed.
- Existing grants require an approved, audited repair, never automatic reseeding.

## Exact payroll and ESI actions

Use the [canonical security standard](../../../common/security/permission-consistency.md) for enforcement, seeding, scope, and review requirements.
The mapping table above describes legacy route families, not permission aliases accepted by mutation APIs.
Action checks use exact catalogue names.

| Namespace | Independently grantable actions | Boundary |
| --- | --- | --- |
| `HR.Employee.EmployeeList` | `View`, `Add`, `Edit`, `Delete` | Employee profile operations and employee scope |
| `HR.PayrollManagement.Settings.SalaryTemplates` | `View`, `Add`, `Edit`, `Publish`, `SetDefault`, `Archive` | Published template history remains immutable |
| `HR.PayrollManagement.RunPayroll` | `View`, `Add`, `Delete`, `Lock`, `ViewAudit`, `Adjustments`, `Submit`, `ManageWorkflow`, `ReviewSection`, `ExportReview` | Payroll scope plus the exact action |
| `HR.PayrollManagement.Settings.StatutorySchemes` | `View`, `Edit`, `ManageEnrollment`, `ApproveOverride`, `Activate` | Setup/activation retains HR-wide checks; employee operations also enforce employee scope |

The [payroll overview](../api.md#payroll-overview) opens with any one of Run Payroll `View`, Salary Slip `View` and Payroll Dashboard `View`, and returns only the sections that grant covers.
Payroll Dashboard `View` alone shows staff counts and never an amount.
For [payroll approvals](../api.md#payroll-register-and-approval), grant `ReviewSection` to section reviewers who should see attendance, leave and payable days only.
The reviewer also needs current membership of the assigned role and scope over the section and every employee in the batch.
Adding `View` exposes salary data and the register within the user’s scope.
Existing `View` plus `Add` users can continue reviewing assigned sections.
`ReviewSection` alone never grants register, settings, export or payroll issuance access.
Workflow changes require `View` plus `ManageWorkflow` and school-wide HR scope.
The primary and alternate need `View`, `Lock` and `HR.PayrollManagement.GenerateSalarySlip.View` for designation.

Enrollment changes require `ManageEnrollment` without requiring unrelated `HR.Employee.EmployeeList.Edit`.
Overrides require `ApproveOverride` and the existing reason/audit rules.
Controller and direct application-service calls enforce the same ESI action.
Module visibility does not grant any of these actions.
