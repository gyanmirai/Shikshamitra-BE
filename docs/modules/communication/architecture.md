---
module: communication
domain: architecture
content_type: Reference
status: canonical
updated_on: 2026-12-31
owner: backend-team
audience: humans-and-agents
---

# Family communication architecture

TL;DR: new suggestion and appointment aggregates share the existing portal identity, academic context, and notification infrastructure.
Family schedule APIs adapt the existing schedule domain.

| Concern | Source |
|---|---|
| Suggestion persistence | `src/ShikshaMitra.Domain/Communication/FamilySuggestion.cs` |
| Appointment persistence | `src/ShikshaMitra.Domain/Communication/FamilyAppointment.cs` |
| Entity configuration | `src/ShikshaMitra.EntityFrameworkCore/Communication/FamilyCommunicationConfiguration.cs` |
| Family application services | `src/ShikshaMitra.Application/Communication/FamilySuggestionAppService.cs`, `src/ShikshaMitra.Application/Communication/FamilyAppointmentAppService.cs` |
| Assigned teacher candidates | `src/ShikshaMitra.Application/Communication/AppointmentTeacherReader.cs` |
| Family schedule reads and RSVP | `src/ShikshaMitra.Application/Communication/FamilySchoolScheduleAppService.cs` |
| Schedule aggregate and state | `src/ShikshaMitra.Domain/Communication/SchoolSchedule.cs`, `src/ShikshaMitra.Application/Communication/SchoolScheduleState.cs` |

Tenant isolation and active student/guardian links are enforced before family operations.
The existing schedule JSON state stores child associations and responses alongside its account-level state.
Existing responses and legacy invitation records remain readable under the existing account-level contract; missing historical sibling associations must not be inferred from today's enrollment.
New private suggestions have a restricted ownership linkage for personal history and an anonymous staff DTO.
Appointment state transitions use persistence concurrency controls.

## Personal notification counts

`NotificationInboxAppService` shares the inbox visibility predicates with the [unread badge](api.md).
The badge first verifies the current account and reads the distinct source categories and access requirements of that owner's unread items in the school.
The probe can exclude irrelevant queries but cannot authorize an item or supply a positive count.
The database counts only the IDs from the applicable visibility queries, with disjoint branches for dispatches and direct sources.
Staff Transport messages join the currently scoped messages directly, while guardian and student messages require their own association checks.
An item arriving in a previously absent category between the two reads may appear at the next refresh.
The server retains neither the count nor the authorization result across requests.

