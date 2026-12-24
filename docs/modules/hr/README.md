---
module: hr
domain: overview
content_type: Landing
status: canonical
updated_on: 2026-12-18
owner: backend-team
audience: humans-and-agents
---

# Understand the HR backend module

TL;DR: Backend HR owns product rules, permissions, contracts and persistence.
[Frontend HR](../../../../Shikshamitra-FE/docs/hr/README.md) owns routes, screens, clients and browser flows.

## Read order

| Task | Guide | Repository path |
|---|---|---|
| Verify business rules | [Product](./product.md) | `src/ShikshaMitra.Domain/HR/` |
| Check payloads and errors | [API](./api.md) | `src/ShikshaMitra.Application.Contracts/HR/` |
| Locate persistence | [Architecture](./architecture.md) | `src/ShikshaMitra.EntityFrameworkCore/HR/` |
| Trace operations | [Workflows](./workflows.md) | `src/ShikshaMitra.Application/HR/` |
| Select regression tests | [Testing](./testing.md) | See `test/ShikshaMitra.HttpApi.Tests/HR/` |

## Source of truth

Check [permission mappings](./references/permissions.md) against `src/ShikshaMitra.Domain.Shared/Constants/Permissions/SubmodulePermissions/HR/`.
Related DTOs, validators and enums may share a feature file.
Search by type name.

## For agents

- Check [policy interactions](./references/policy-architecture.md) and [export authorization](./references/hr-table-exports.md) before changing shared behavior.
- Configure [employee field protection](./references/employee-field-protection.md) before reading or seeding employee data.
- Consult [ESIC](./references/esic-compensation-design.md) and [payslip requirements](./references/payslip-design.md) for payroll design and pending work.
- HR owns [employee shifts](product.md#employee-work-shifts), [shift APIs](api.md#employee-work-shift-apis) and [cutover](workflows.md#employee-work-shift-cutover).
  Institute Setup owns school shifts.

## Validation

Run from the repository root after restoring the solution.
The quality check flags unused private members, unnecessary assignments and repeated blocks of 30 substantive production lines, excluding comma-separated lists.

```powershell
python scripts/hr/check-quality.py
pwsh -NoProfile -File scripts/docs/validate-docs.ps1 -Module hr
git diff --check
```
