---
module: communication
domain: overview
content_type: Landing
status: canonical
updated_on: 2026-12-22
owner: backend-team
audience: humans-and-agents
---

# Family communication

TL;DR: authenticated families can submit suggestions, parents can request teacher appointments, and families can view school schedule occurrences.
The existing school schedule owns meeting and event creation.

## Read order

| Page | Purpose |
|---|---|
| [product.md](./product.md) | Role boundaries and product behavior |
| [api.md](./api.md) | Family and staff API contracts |
| [architecture.md](./architecture.md) | Domain, persistence, and source ownership |
| [workflows.md](./workflows.md) | Request, decision, and RSVP flows |
| [testing.md](./testing.md) | Focused verification |

## Source of truth

| Layer | Path |
|---|---|
| Family contracts | `src/ShikshaMitra.Application.Contracts/Communication/FamilyCommunicationDtos.cs` |
| Family schedules | `src/ShikshaMitra.Application.Contracts/Communication/FamilySchoolScheduleDtos.cs` |
| Application | `src/ShikshaMitra.Application/Communication/` |
| HTTP | `src/ShikshaMitra.HttpApi/Controllers/Communication/` |

## For agents

Read [product.md](./product.md) and [api.md](./api.md) before changing recipient access or UI actions.
The staff web and mobile management interfaces will use these shared contracts in a future phase.

## Validation

Run the focused commands in [testing.md](./testing.md) and `git diff --check`.

