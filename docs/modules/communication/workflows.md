---
module: communication
domain: workflow
content_type: Reference
status: canonical
updated_on: 2026-12-26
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
3. A pending request may be cancelled by the requesting parent, or approved/declined by its designated teacher or authorized web staff with access to the student.
4. The decision and optional decline reason appear in parent history; the inbox reports the decision. Web staff can review approval and rejection notes in the appointment worklist.

## School schedule

1. School staff create and publish schedules using the existing school schedule workflow.
2. Family list/calendar and details query occurrences for the selected authorized child.
3. A parent accepts or declines a future RSVP-enabled occurrence for that child; other invited children's answers are independent.
4. Existing reminders and cancellations appear in the family inbox. Students can view occurrences but do not respond via the family API.
5. Email invitations and reminders greet recipients by name, identify the student separately for non-private guardian notices, and include clickable attachment filenames. Opening a link requires a signed-in recipient with access to the schedule.
6. WhatsApp notices also require an enabled `Academic.SchoolSchedule.Notice` rule with a published template.
   The template can use the school name, schedule title, action, start time and a link to the schedule.
   Only an organizer or co-organizer who can still manage the schedule can open its rule delivery history, and these notices cannot be sent manually.


## Staff announcement delivery

1. An announcement is Draft until scheduled, Scheduled until publish time, Delivered from publish time and Completed from due time. A removed announcement is Deleted.
2. Delivered shows Sending, Sent and Failed delivery counts. Completed shows Sent and Failed, with Sending while deliveries are pending.
3. Staff with full audience scope can inspect delivery rows with GR number and class/division for student recipients. Staff with Announcement Send may retry individual or all eligible failed deliveries even after the due time.
4. Retries preserve the lifecycle status, update channel outcomes, and record previous attempt outcomes. Deliveries with unconfirmed provider acceptance are excluded from retry to avoid duplicates.
   Announcement email jobs process at most five sends concurrently per batch. Confirmed temporary SMTP rejections are retried automatically after one and five minutes, and known daily sending quota rejections after six and 24 hours, with staggered timing. Automatic retries stop after three total attempts or when the announcement is due. Before a delayed send, the worker rechecks the requesting staff member's access, the original recipient's current identity and destination, and channel and consent eligibility. Eligible failures can still be retried manually.
   Notification channel settings exclude SMS because SMS delivery is unavailable. Legacy SMS selections in saved announcement drafts can be edited, but publishing or scheduling requires removing SMS.

5. Announcement email greets the recipient by name and includes a separate student and class line for guardians. The Attachments section uses clickable filenames and the existing authenticated file service. Delivery history displays the guardian and student names separately.
