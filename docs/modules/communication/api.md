---
module: communication
domain: api
content_type: Reference
status: canonical
updated_on: 2026-12-30
owner: backend-team
audience: humans-and-agents
---

# Family communication APIs

TL;DR: the authenticated school account supplies the selected student only where the endpoint requires child context.
The server validates current account associations and derives access independently of the mobile selector.

All paths below start with `/api/communication`.

## Personal mobile push installations

An active authenticated school account can register its locally generated installation UUID and current FCM registration token. Repeating registration updates the token for that installation. Multiple installations for one account remain independently enabled.

| Method and path | Contract |
|---|---|
| POST /notifications/me/mobile-push/subscriptions | Register `{ installationId, token }`. Returns `{ id, installationId, isEnabled }`. The server derives tenant and user from authentication and protects the token. |
| DELETE /notifications/me/mobile-push/subscriptions/{installationId} | Idempotently disable the current account's installation. Other accounts and installations remain unchanged. |

The installation UUID is generated randomly and kept in mobile secure storage. When an installation changes accounts, its previous subscriptions in the shared database are disabled atomically. Logout also requests FCM token deletion on the client. If offline, the client retries pending token deletion and reconciles installation ownership at the next registration. FCM invalid-token responses disable only an unchanged registration, so a concurrent token refresh remains active.

The staging mobile build uses the `gyanmirai-edba2` Firebase project. Production must use its own Firebase project and build configuration before mobile push is enabled there.

## FCM delivery through the notification engine

Mobile push is a companion to every eligible In-App notification across modules. Intent-backed notifications commit the original inbox item and one `MobilePush` queue dispatch for every active installation of the recipient in the same transaction. Direct inbox notifications (announcements, school schedules, appointment decisions, suggestion feedback and transport messages) are captured centrally when the inbox item is created and commit one `DirectMobilePushDelivery` for every active installation in the same transaction. Each installation has an independent outcome, retry schedule and deduplication identity. Before sending, direct delivery reuses the inbox visibility checks under the recipient's current identity. Existing templates, preferences and source eligibility remain In-App contracts. Intent-backed Delivery History distinguishes `MobilePush` (FCM acceptance) from the durable In-App delivery, while direct outcomes are recorded in `DirectMobilePushDeliveries`. A successful FCM response confirms provider acceptance; the device may still be offline.

Only a generic title/body and the owning inbox item ID leave the backend. The mobile app resolves the inbox item through authenticated APIs. Temporary FCM quota and service responses use the shared retry schedule and honor Retry-After. `UNREGISTERED` or an explicit invalid registration response disables only the registration version used for that send. Unknown network outcomes require review instead of a blind resend.

### Staging configuration

Use a dedicated service account with the Firebase Cloud Messaging API Admin role for `gyanmirai-edba2`. Store the JSON in a protected server secret, for example an Azure Key Vault-backed App Service setting `Notifications__MobilePush__CredentialJson`. For local tests a protected absolute file path can instead be supplied in `Notifications__MobilePush__CredentialPath` or `GOOGLE_APPLICATION_CREDENTIALS`. Keep real key material outside the repository and mobile build. The server verifies service-account type, project and the fixed Google OAuth token endpoint.

Enable the feature using server environment configuration after the backend and installation ownership migration are deployed. A scoped pilot can use these settings (replace GUID placeholders with the authorized staging school and test account):

| Setting | Value |
|---|---|
| `Notifications__MobilePush__Enabled` | `true` |
| `Notifications__MobilePush__ProjectId` | `gyanmirai-edba2` |
| `Notifications__MobilePush__CredentialJson` | Key Vault reference to the service account JSON, or use the credential path setting |
| `Notifications__MobilePush__TenantIds__0` | Staging school GUID |
| `Notifications__MobilePush__RecipientUserIds__0` | Staging test account GUID |
| `Notifications__MobilePush__AllEvents` | `true` for all current and future eligible inbox event types |
| `Notifications__QueueWorker__Enabled` | `true` after reviewing existing queued work |

The regular notification queue must run for mobile dispatches to deliver. Existing isolated In-App and template-test pilot modes keep their previous scope and suppress mobile fan-out. Enable the regular worker only in an approved staging environment and review existing queued work first. The MobilePush channel may be paused independently with the existing per-school queue pause setting. With `AllEvents=true`, new inbox event types automatically participate. If `AllEvents` is unset, an empty event list allows all events and a populated list preserves its existing pilot scope. To run a restricted pilot, set `AllEvents=false` and supply the desired `EventKeys`. No new feature-specific FCM sender is required. Existing inbox records are not backfilled.

For the guardian attendance pilot, publish templates and enable rules for `AbsenceRecorded`, `AbsenceUpdated`, `LeaveApproved` and `LeaveRejected`, enabling `AbsenceUpdated` before `AbsenceRecorded` at the intended scope. Each eligible event creates one personal inbox item and sends the same inbox ID to all active installations of its recipient. When the queue rechecks a correction companion, it excludes that companion's own inbox record from the prior-notice check while retaining the current guardian and attendance-state checks. The Android FCM channel is `gyanmirai_school_updates` for all event types.

The opt-in `All_four_guardian_events_create_one_inbox_item_and_send_to_two_staging_installations` HTTP API test exercises the actual attendance and leave endpoints, queue, registration endpoint and FCM provider using a disposable loopback PostgreSQL database and two staging device tokens. It verifies provider acceptance and the owned inbox record for each event. Set `SHIKSHAMITRA_FCM_STAGING_SMOKE=1`, `SHIKSHAMITRA_FCM_STAGING_CREDENTIAL_PATH`, `SHIKSHAMITRA_FCM_STAGING_DEVICE_TOKENS` (a JSON array) and `ACADEMIC_PERF_TEST_POSTGRES` in the test process. The fixture inbox records remain in the local database, so live mobile detail navigation against the deployed staging API requires its own matching inbox records.

| Method and path | Contract |
|---|---|
| POST /suggestions | Submit `studentId`, scope, title, description, visibility, optional requestId. Class scope resolves the current placement. |
| GET /suggestions/me | Paged personal submissions. |
| GET /suggestions/me/{id} | Personal submission detail. |
| GET /suggestions/queue | Active school staff or administrator with `Communication.FamilySuggestions.View`. School-wide queue with anonymous private projection and optional boardId, mediumId, classId, divisionId, scope, search, `createdFrom`, `createdTo` and `hasFeedback` filters. Set `includeItems=false` to return the filtered total with an empty item list. |
| GET /suggestions/queue/{id} | Authorized staff detail with the same projection. |
| POST /suggestions/queue/{id}/feedback | Requires suggestion View and Add permissions. Sends one private feedback message (up to 4000 characters) to the original sender's personal inbox and stores it on the suggestion. Replaying the same message is idempotent. |
| GET /appointments/teachers | Select a linked student and receive eligible assigned teacher candidates. |
| POST /appointments | Submit studentId, teacherId, reason, startAt, durationMinutes, optional requestId. |
| GET /appointments/me | Paged parent-owned requests for currently linked children. |
| GET /appointments/me/{id} | Parent-owned appointment detail. |
| POST /appointments/{id}/cancel | Cancel an owned pending request. |
| GET /appointments/worklist | Authorized staff with Appointment View permission and student scope. Filters include boardId, mediumId, classId, divisionId, status, search, `createdFrom`, `createdTo`, `startFrom` and `startTo`. Status counts describe the filtered worklist. Set `includeItems=false` to return the filtered total and status counts with an empty item list. |
| POST /appointments/worklist/{id}/decision | Appointment View and Approve permissions plus student scope; Approved or Declined with optional note (up to 1000 characters). |
| GET /appointments/assigned | Teacher's assigned requests. |
| GET /appointments/assigned/{id} | Assigned teacher detail. |
| POST /appointments/{id}/decision | Approved or Declined with optional declineReason. |
| GET /family/schedules | Selected studentId and inclusive from/to dates (at most 93 days); occurrence list including cancelled items. |
| GET /family/schedules/past | Selected studentId, exclusive local history date `before`, one-based `page` and `pageSize` (1–50); newest-first occurrences including cancelled items, page size, current page and total count. |
| GET /family/schedules/{id} | Selected studentId and occurrenceKey; attendee-facing details. |
| POST /family/schedules/{id}/respond | Parent-only studentId, occurrenceKey and Accepted/Declined. |
| GET /family/schedules/{id}/files/{attachmentId} | Authorized selected child occurrence and attachment download. |
| GET /notifications/me/inbox | Personal inbox with `skipCount`, `maxResultCount`, `unreadOnly`, `prioritizeActions`, optional `category`, and `excludeAcknowledgedAnnouncements` (defaults to false). |
| GET /notifications/me/unread-count | Return `unreadCount` for items still visible to the active account in the current school. |
| POST /notifications/me/inbox/{id}/read | Record the personal inbox item as read and return the updated item. |
| POST /notifications/me/inbox/{id}/acknowledge | Record explicit acknowledgement and read time and return the updated item. |
| GET /notifications/me/inbox/{id}/announcement-documents | List authorized announcement attachment names, indexes, types and sizes. |
| GET /notifications/me/inbox/{id}/announcement-documents/{index} | Download the specified authorized attachment. |

For verified guardian and student recipients, inbox items scoped to a linked student include `studentId` after the existing ownership and association checks. Homework, assignment, exam, result, timetable and calendar notifications also expose `sourceType`, `sourceId` and `eventKey` for typed mobile navigation. The read and acknowledgement responses retain the same metadata. Unrecognized academic sources and non-family recipients do not receive additional record IDs; the destination APIs still enforce their own student, tenant and record access checks.

If the unread count is cancelled by the aborted HTTP request before the response starts, the server records 499.
The disconnected client receives no count.
Independent cancellations, authorization failures and other errors keep their usual handling.

Suggestion and appointment list routes use `skipCount` and `maxResultCount` (1–100) and return `items` and `totalCount`.
Staff worklist date filters accept ISO 8601 instants with an offset.
`createdFrom` and `startFrom` are inclusive, while `createdTo` and `startTo` are exclusive.
Reversed ranges return the family communication invalid-request error.
The optional `hasFeedback` filter matches whether a staff message is stored on the suggestion.
Suggestion history and queue rows include the optional `feedback` text. The notification inbox category for feedback is `Communication.SuggestionFeedback`. Private submissions remain anonymous to staff.
Appointment startAt is a DateTimeOffset-compatible ISO 8601 value and durationMinutes is positive, up to 120.
Family schedule list returns `items`; item status is Upcoming, Ongoing, Past, or Cancelled, with response and canRespond for the parent.
Schedule dates use the schedule's time zone.
Existing schedule and registration routes keep their existing contracts.
Managed schedule details include `responseOpportunityCount` for RSVP opportunities alongside the unique invitee count.
Existing guardian callers with multiple invited children must provide a student ID when the response target is ambiguous.

## Managed meetings and events delivery tracking

The schedule worklist derives Draft, Scheduled, Ongoing, Completed and Cancelled from the lifecycle and dates. Delivery counts are independent of that status. Managed rows return `deliveryOccurrenceKey`, `sendingCount`, `sentCount` and `failedCount` for the displayed occurrence. Completed results also expose `hasSendingDeliveries` across the matching worklist. Counts include due invitation, reminder and update deliveries per recipient and channel. Cancelled rows show cancellation deliveries.

| Method and path | Behaviour |
| --- | --- |
| GET /schedules/{id}/deliveries | Requires the selected `academicYearId`, `status` (Sending, Sent or Failed), optional `occurrenceKey`, `search`, `skipCount`, `maxResultCount`. Returns `items`, `totalCount` and `retryableCount`. |
| POST /schedules/{id}/deliveries/retry | Requires `academicYearId`, optional `occurrenceKey` and optional `attemptId`. Returns the number of eligible failed deliveries requeued. Omitting `attemptId` retries all eligible failures for the occurrence. |

Delivery details and retries require schedule management access and organizer/co-organizer membership. Confirmed sends and uncertain provider acceptance are protected against duplicate delivery. Expired reminders and superseded notices cannot be retried. Direct delivery outcomes are persisted in the existing schedule detail JSON. Legacy queued email records with no confirmed outcome are displayed as unconfirmed and cannot safely be retried.

For announcement history, set `category=Communication.Announcement`. For pending announcements, additionally set `excludeAcknowledgedAnnouncements=true`. Both filters apply before totals and pagination. The exclude option also works in the mixed inbox and retains other notification categories. The self service returns the recipient inbox item ID, rendered title and body, priority, receipt timestamps, acknowledgement requirement and attachment flag. Direct announcement source and student IDs may be null. Cancelled or deleted campaigns are excluded from eligible history. All attachment and receipt actions use the personal inbox item ID and current tenant/account authorization.

Source contracts live in `src/ShikshaMitra.Application.Contracts/Communication/FamilyCommunicationDtos.cs` and `src/ShikshaMitra.Application.Contracts/Communication/FamilySchoolScheduleDtos.cs`.
The personal inbox contract is in `src/ShikshaMitra.Application.Contracts/Communication/Notifications/NotificationSelfDtos.cs`.


## Staff announcement delivery

| Method and path | Contract |
|---|---|
| GET /api/communication/dashboard/delivery-performance | Requires `academicYearId`, Dashboard View and academic-year-wide access. Returns aggregate attempts and outcomes by school-local day and channel for the activity period. |
| GET /api/announcements/dashboard | Requires `academicYearId`, Dashboard View and Announcement View. Returns school-local published-day counts and up to five recent published notices within the activity period, limited to the selected year and authorized announcement scope. Today's published and upcoming scheduled counts and the current draft count are independent of the selected activity period. `receipts` counts distinct in-app notice/account pairs with read and acknowledgement timestamps for fully accessible notices published within the period. It is null when notices in the period are visible only through partial audience access. |
| GET /api/announcements/worklist | Lifecycle counts and per-row sendingCount, sentCount and announcementFailedCount. hasCompletedSending indicates pending delivery in Completed across the current criteria. |
| GET /api/announcements/{id}/deliveries | academicYearId, status (Sending, Sent or Failed), search, skipCount and maxResultCount. Returns recipient-channel rows and retryableCount before search. Requires Announcement View and full audience scope. |
| POST /api/announcements/{id}/deliveries/retry | academicYearId and optional attemptId in the body; omitted attemptId retries all eligible failed deliveries. Requires Announcement View and Send and full audience scope. Returns the number processed. |

Delivery counts are per persisted channel delivery record. Unknown provider acceptance counts as failed but is ineligible for retry. The server revalidates recipient and channel eligibility and serializes retries with publication.

The dashboard delivery-performance and announcements activity endpoints accept optional `fromDate` and `toDate` (`yyyy-MM-dd`) in school-local calendar dates.
Omit both values for the seven-day period ending today.
When provided, both values are required, the period must be chronological and is inclusive up to 93 calendar days; unrepresentable end boundaries and extrema are rejected.
Both responses return the applied activity dates and school time zone.

## Audience group conditions

The shared group endpoints under `/api/groups` accept ordered `studentFilters` and `employeeFilters` in the rule-based and name-based selections. Each clause has its existing field, operator and value plus an optional numeric `conjunction` (0 And, 1 Or). Omit the connector for And. The first clause has no connector. The service preserves clause order when saving and returning groups. And groups are combined before Or, so A Or B And C matches A or both B and C. Existing groups retain their And behavior. Academic divisions, employee roles, tenant and academic-year constraints, permission checks, exclusions and direct-member behavior still apply around the condition expression. The same rules drive preview counts, member lists and communication audience resolution.
