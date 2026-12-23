---
module: communication
domain: workflow
content_type: Reference
status: canonical
updated_on: 2026-12-22
owner: backend-team
audience: humans-and-agents
---

# Family communication workflows

TL;DR: use the shared application services and let the server determine eligible recipients and actions.

## Suggestion

1. Parent or student submits title, description, school/class scope, visibility and any selected student context.
2. The service verifies current portal membership and class placement if relevant.
3. The submission appears in the sender's history; authorized staff can read it from the restricted queue.
4. Public staff projections expose the sender name; private staff projections omit that name and identity.

## Appointment

1. Parent selects an active linked child and an eligible assigned teacher.
2. Parent requests the date/time, duration, and reason; the service saves Pending.
3. A pending request may be cancelled by the requesting parent, or approved/declined only by its designated teacher.
4. The teacher decision and optional decline reason appear in parent history; the inbox reports the decision.

## School schedule

1. School staff create and publish schedules using the existing school schedule workflow.
2. Family list/calendar and details query occurrences for the selected authorized child.
3. A parent accepts or declines a future RSVP-enabled occurrence for that child; other invited children's answers are independent.
4. Existing reminders and cancellations appear in the family inbox. Students can view occurrences but do not respond via the family API.

