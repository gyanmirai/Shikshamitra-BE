---
module: communication
domain: api
content_type: Reference
status: canonical
updated_on: 2026-12-22
owner: backend-team
audience: humans-and-agents
---

# Family communication APIs

TL;DR: the authenticated school account supplies the selected student only where the endpoint requires child context.
The server validates current account associations and derives access independently of the mobile selector.

All paths below start with `/api/communication`.

| Method and path | Contract |
|---|---|
| POST /suggestions | Submit `studentId`, scope, title, description, visibility, optional requestId. Class scope resolves the current placement. |
| GET /suggestions/me | Paged personal submissions. |
| GET /suggestions/me/{id} | Personal submission detail. |
| GET /suggestions/queue | Active school staff or administrator with `Communication.FamilySuggestions.View`; school-wide queue with anonymous private projection. |
| GET /suggestions/queue/{id} | Authorized staff detail with the same projection. |
| GET /appointments/teachers | Select a linked student and receive eligible assigned teacher candidates. |
| POST /appointments | Submit studentId, teacherId, reason, startAt, durationMinutes, optional requestId. |
| GET /appointments/me | Paged parent-owned requests for currently linked children. |
| GET /appointments/me/{id} | Parent-owned appointment detail. |
| POST /appointments/{id}/cancel | Cancel an owned pending request. |
| GET /appointments/assigned | Teacher's assigned requests. |
| GET /appointments/assigned/{id} | Assigned teacher detail. |
| POST /appointments/{id}/decision | Approved or Declined with optional declineReason. |
| GET /family/schedules | Selected studentId and inclusive from/to dates (at most 93 days); occurrence list including cancelled items. |
| GET /family/schedules/{id} | Selected studentId and occurrenceKey; attendee-facing details. |
| POST /family/schedules/{id}/respond | Parent-only studentId, occurrenceKey and Accepted/Declined. |
| GET /family/schedules/{id}/files/{attachmentId} | Authorized selected child occurrence and attachment download. |
| GET /notifications/me/inbox | Personal inbox with `skipCount`, `maxResultCount`, `unreadOnly`, `prioritizeActions`, optional `category`, and `excludeAcknowledgedAnnouncements` (defaults to false). |
| GET /notifications/me/unread-count | Count unread notifications in the current account. |
| POST /notifications/me/inbox/{id}/read | Record the personal inbox item as read and return the updated item. |
| POST /notifications/me/inbox/{id}/acknowledge | Record explicit acknowledgement and read time and return the updated item. |
| GET /notifications/me/inbox/{id}/announcement-documents | List authorized announcement attachment names, indexes, types and sizes. |
| GET /notifications/me/inbox/{id}/announcement-documents/{index} | Download the specified authorized attachment. |

Suggestion and appointment list routes use `skipCount` and `maxResultCount` (1–100) and return `items` and `totalCount`.
Appointment startAt is a DateTimeOffset-compatible ISO 8601 value and durationMinutes is positive, up to 120.
Family schedule list returns `items`; item status is Upcoming, Ongoing, Past, or Cancelled, with response and canRespond for the parent.
Schedule dates use the schedule's time zone.
Existing schedule and registration routes keep their existing contracts.
Managed schedule details include `responseOpportunityCount` for RSVP opportunities alongside the unique invitee count.
Existing guardian callers with multiple invited children must provide a student ID when the response target is ambiguous.

For announcement history, set `category=Communication.Announcement`. For pending announcements, additionally set `excludeAcknowledgedAnnouncements=true`. Both filters apply before totals and pagination. The exclude option also works in the mixed inbox and retains other notification categories. The self service returns the recipient inbox item ID, rendered title and body, priority, receipt timestamps, acknowledgement requirement and attachment flag. Direct announcement source and student IDs may be null. Cancelled or deleted campaigns are excluded from eligible history. All attachment and receipt actions use the personal inbox item ID and current tenant/account authorization.

Source contracts live in `src/ShikshaMitra.Application.Contracts/Communication/FamilyCommunicationDtos.cs` and `src/ShikshaMitra.Application.Contracts/Communication/FamilySchoolScheduleDtos.cs`.
The personal inbox contract is in `src/ShikshaMitra.Application.Contracts/Communication/Notifications/NotificationSelfDtos.cs`.

