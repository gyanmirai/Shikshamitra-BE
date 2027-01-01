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
The account check uses the authentication reader, including active, lockout, tenant and portal verification checks.
The owner probe and ordinary counts use a read-only `NotificationReadDbContext` with shared mappings and explicit tenant filters.
This lets an empty inbox, dispatches, announcements and Finance audit notices run without waiting for the full application model.
Audit visibility checks current event grants in one batch and still applies year, payer and family restrictions.
Direct Transport request messages use the same current placement and historical enrollment scope rules as the full inbox.
Guardian messages require a current link.
For student recipients the portal service may also load the application model to resolve legacy student associations and revoked explicit links.
The final visibility query stays on the compact context for the entire mixed inbox.
The probe can exclude irrelevant queries but cannot authorize an item or supply a positive count.
The database counts only the IDs from the applicable visibility queries, with disjoint branches for dispatches and direct sources.
Staff Transport messages join the currently scoped messages directly, while guardian and student messages require their own association checks.
An item arriving in a previously absent category between the two reads may appear at the next refresh.
The server retains neither the count nor the authorization result across requests.
Persisting the last total could expose revoked access even if no message changed.
For successful counts taking at least one second, `SlowUnreadCount` records durations for account verification, query preparation, source probing, visibility composition and count execution.
These are elapsed intervals inside the action, including any scheduling waits.
Compare them with the request, MVC and database timings, which overlap them.
The event omits identities, message details, grant names and the total.

