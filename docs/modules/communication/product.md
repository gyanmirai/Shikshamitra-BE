---
module: communication
domain: product
content_type: Reference
status: canonical
updated_on: 2026-12-22
owner: backend-team
audience: humans-and-agents
---

# Family communication behavior

TL;DR: family roles determine actions, and persisted school membership and student associations determine accessible data.

| Feature | Parent | Student |
|---|---|---|
| Suggestion Box | Submit and view own history | Submit and view own history |
| Appointment | Request, view own history, cancel pending request | Unavailable |
| Meetings and events | View invited child occurrences and RSVP when enabled | View own invited occurrences |
| Announcements | View eligible personal history and acknowledge receipt | View eligible personal history and acknowledge receipt |

Suggestion Box permits school or class feedback with title, description, and public or private visibility.
Public submissions show the sender name only in authorized staff views.
Private submissions hide the sender name and identifiers from staff projections; the sender can still view their submitted history.
The initial workflow consists of submission and read-only history; staff acknowledgment and review status are outside this scope.

Appointments are requests to a teacher currently assigned to the selected child.
A pending request can become Approved or Declined by the assigned teacher, or Cancelled by its parent requester.
A decline may include a reason.
An approved or declined request is final and requires a fresh request to choose another time.
Approvals and declines notify the parent through the personal inbox.

The school schedule's meeting/event category, occurrence, location, audience, and configured response mode are authoritative.
A parent's RSVP is independently stored for each invited linked child; students have read-only access in the family schedule API.
The existing schedule delivery, reminder, cancellation, and event registration behavior continues to use the schedule domain.

Announcements are personalized and delivered to eligible recipient accounts. Opening a message records read time. Explicit acknowledgement records its own timestamp once and also marks the item read if needed. Each guardian and student account has its own receipt. Acknowledged announcements remain in eligible history and administrator receipt totals while pending-only inbox queries omit them. Attached files remain available to the authorized recipient while the campaign and account association are eligible.

