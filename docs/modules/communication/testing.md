---
module: communication
domain: testing
content_type: Reference
status: canonical
updated_on: 2026-12-31
owner: backend-team
audience: humans-and-agents
---

# Family communication verification

Run `NotificationSelfApi_Tests` for the unread badge used on HR pages.
Run `NotificationReadModel_Tests` for the compact mappings, tenant filters and write guard.
Run `NotificationUnreadPostgres_Tests` against a dedicated disposable database using the Academic performance fixture.
Check that ordinary dispatches, announcements, audit notices and staff and guardian Transport counts do not query the application model.
Verify current placement and historical enrollment separately.
When the student account still has a legacy association, deleting its explicit link must revoke access.
Exercise a cold authenticated request immediately after listener readiness and again on a new host after model preparation.
Measure the full HTTP response separately from sign-in and repeat requests.
For slow counts, compare the five `SlowUnreadCount` intervals with MVC method time and database command time.
Check an empty inbox, an inactive login, cancelled navigation and a mixture of visible and restricted messages.
The owner check must run before the empty result, and item visibility must be evaluated for any positive count.
For a nonempty inbox, verify one query identifies direct sources, dispatches, Finance sources and Transport recipient contexts together.
Only a second, visibility-filtered query can return a positive count.
Compare the badge with the unread inbox for mixed dispatches and direct announcements before and after marking an item read.
For staff-only Transport notices, verify the count query excludes campaigns, family communication, portal links and template dispatches.
Revoking staff permission must remove a staff notice even when the same user has a valid guardian link.
Payment notices require checking the applicable payment or receipt grant, while fee and guardian audit notices use the payment grant.
An unrelated notice must not activate these Finance checks.
Guardian-only Transport messages must use the guardian link in the count query without a separate student account lookup or staff enrollment read.
Check current staff scope for staff messages, current student associations for student messages and a zero count immediately after the last valid family link is revoked.
Cancel the HTTP request during the first inbox read and verify server status 499, no further inbox query and the correct count on retry.
Repeat with the request token replaced after disconnect, as in in-process IIS.
Cover a disconnect between model binding and the first action instruction as well as one during the database read.
Cancellation of the original action token still maps to 499, while an independent cancellation or a query failure during disconnect must retain its error status.
An unrelated cancellation on a connected request must still surface as a server error.

TL;DR: verify family scope and independent RSVP alongside existing school schedule and inbox regression suites.

Run from the backend root:

```powershell
dotnet build src/ShikshaMitra.HttpApi.Host/ShikshaMitra.HttpApi.Host.csproj
dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter FullyQualifiedName~NotificationSelfApi_Tests
dotnet test test/ShikshaMitra.Application.Tests/ShikshaMitra.Application.Tests.csproj --filter FullyQualifiedName~SchoolSchedule
dotnet test test/ShikshaMitra.Domain.Tests/ShikshaMitra.Domain.Tests.csproj --filter FullyQualifiedName~FamilyCommunication_Tests
dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter 'FullyQualifiedName~Family_suggestion_history|FullyQualifiedName~Student_cannot_create_appointment|FullyQualifiedName~Family_schedule_responses|FullyQualifiedName~Designated_teacher_decision'
dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter FullyQualifiedName~SchoolScheduleCalendarApi_Tests
dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter 'FullyQualifiedName~Parent_And_Student_Keep_Independent_Announcement_Receipts_And_History|FullyQualifiedName~Published_InApp_Announcement_Is_Acknowledgable_Only_In_The_Recipients_Inbox|FullyQualifiedName~Direct_announcement_priorities_and_registered_categories_are_projected_for_owned_inbox_items'
dotnet test test/ShikshaMitra.HttpApi.Tests/ShikshaMitra.HttpApi.Tests.csproj --filter 'FullyQualifiedName~AnnouncementDashboardApi_Tests|FullyQualifiedName~Family_suggestion_queue_filters_creation_period_and_feedback|FullyQualifiedName~Appointment_worklist_filters_created_and_start_periods_before_status_counts' --logger 'console;verbosity=detailed'
powershell -ExecutionPolicy Bypass -File scripts/docs/validate-docs.ps1 -Module communication
git diff --check
```

The dashboard integration tests use the isolated in-memory SQLite API fixture. Cold startup includes EF model creation and the complete demo-school seed, which can take several minutes before the first assertion. Use detailed console logging to observe startup progress before diagnosing a stalled test. The running local application and its database are independent of this fixture.

Acceptance covers personal and cross-tenant suggestion reads, anonymous staff projections, assigned teacher checks, final appointment transitions and parent-only notifications.
Verify linked siblings have independent parent responses, students cannot RSVP, uninvited children cannot view or respond, and old web schedule behavior is compatible.
Check recurrence, cancelled occurrences, reminder and attachment eligibility, and current relationship revocation.
The staff Web and mobile management user interfaces are a later phase.

