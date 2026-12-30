---
module: academic
domain: architecture
content_type: Reference
status: canonical
updated_on: 2026-11-19
owner: backend-team
audience: humans-and-agents
---

# Locate Academic guide implementation

TL;DR: the guide adds bounded metadata to existing audited Tenant and AcademicYear aggregates and reads existing configuration records; it adds no entity table, migration, permission catalogue or seeder.

## Source ownership

Academic Insights is an additive read model under `Application/Academic/Dashboard/AcademicInsights*.cs`.
`AcademicInsightsContextReader` validates the tenant-owned hierarchy and resolves allowed divisions before feature readers run.
Separate teaching, task, student, operational, and personal readers own bounded projections; `AcademicInsightsAppService` checks exact section permissions and composes the response.
`AcademicInsightsSectionAccess` prevents denied sources from being invoked.
`HttpApi/Controllers/Academic/Dashboard/AcademicInsightsController.cs` delegates the additive GET route, and `Application.Contracts/Academic/Dashboard/AcademicInsightsDtos.cs` owns its payload.

`AcademicInsightsClassOverviewReader` owns the staff-only division option and metric projection.
It reads the context once, applies the same per-source grants and administrator-only lesson log rule, and batches division-level aggregates through the existing source readers.
`Application.Contracts/Academic/Dashboard/AcademicClassOverviewDtos.cs` owns the class overview response. It contains no personal staff or student records.
The personal reader reuses persisted portal association and mobile placement/services. The read model adds no persistence, migrations, permission definitions, or seeders.

| Layer | Source | Responsibility |
|---|---|---|
| HTTP | `src/ShikshaMitra.HttpApi/Controllers/Academic/Setup/AcademicSetupController.cs` | Four explicit routes and DTO delegation |
| Contracts | `src/ShikshaMitra.Application.Contracts/Academic/Setup/**` | Visit, context, progress and state shapes |
| Application | `src/ShikshaMitra.Application/Academic/Setup/AcademicSetupAppService.cs` | Year progress orchestration and response filtering |
| Authorization | `src/ShikshaMitra.Application/Academic/Setup/AcademicSetupAccess.cs` | Active identity, exact actions and hierarchy context |
| First visit | `src/ShikshaMitra.Application/Academic/Setup/AcademicSetupVisitService.cs` | Read-only gating and fresh-UOW compare-and-swap retry |
| Configuration query | `src/ShikshaMitra.Application/Academic/Setup/AcademicSetupConfigurationReader.cs` | Sequential authorized existence projections |
| Domain metadata | `src/ShikshaMitra.Domain/Academic/Setup/Services/**` | Versioned storage and invariants |
| Shared definitions | `src/ShikshaMitra.Domain.Shared/Academic/Setup/AcademicSetupKeys.cs` | Exact stages, keys and business error codes |

## Persistence and concurrency

| Aggregate and repository | Extra property | Stored data |
|---|---|---|
| Tenant through `ITenantRepository` | `AcademicConfigurationFirstVisitV1` | Version 1, first actor ID and visit time; at most 1024 characters |
| AcademicYear through `IRepository<AcademicYear, Guid>` | `AcademicSetupGuideProgressV1` | Version 1, cursor, deferred keys, review actor/time; at most 4096 characters |

The visit helper preserves an existing valid marker unchanged.
The visit service uses the tenant aggregate's optimistic concurrency and starts a fresh transactional unit of work for each of at most three attempts.
A losing write reloads the winning marker and returns `firstVisit: false`.
Exhausted concurrency conflicts remain retryable HTTP 409 responses.

Year writes compare the submitted stamp with the current AcademicYear stamp and then save transactionally.
The existing aggregate stamp also protects unrelated year changes and HR review metadata, so a conflict may require refetching even when only another year property changed.
The code changes only its own ExtraProperties key and preserves sibling metadata.
Unknown versions, missing required stored progress fields and malformed JSON raise a business error instead of being replaced with defaults.

The pattern follows existing `src/ShikshaMitra.Domain/TenantSettings/AcademicSetups/AcademicYears/AcademicYearHrSetupReview.cs`.
No migration or database reset is needed because both owner aggregates already persist ExtraProperties and concurrency stamps.

## Configuration projections

Year ownership follows medium to education board to academic year.
Class ownership follows standard to medium stage to medium.
Unauthorized settings are skipped before any configuration query.
EF operations run sequentially in the request's unit of work.

| Keys | Existing records and qualification |
|---|---|
| Subjects, elective groups | Selected medium and active `SubjectMasterStatus` |
| Weekly lectures, lecture slots | Selected class's `WeeklyLectureSlot` or `LectureSlotConfig` |
| Homework types, assignment types | Selected medium and active `TaskTypeStatus` |
| Rubrics | Selected medium, reusable template, nonarchived/nonsuperseded, institution visibility or caller ownership; null class or selected class |
| Grading scales, exam types | Selected medium and active or system-default `SettingStatus` |

These projections report record existence only.
They do not load usage graphs or replace domain-specific readiness checks.
Existing configuration services in `src/ShikshaMitra.Application/Academic/**` continue to own creates, updates, validation, archive rules and their action permissions.
Frontend wiring remains documented in the [frontend clients guide](../../../../Shikshamitra-FE/docs/academic/clients.md).

## Website push delivery

The notification queue plans one Web Push dispatch for each active browser subscription on the authorized recipient account.
It pins the subscription ID in the protected dispatch payload and rechecks ownership, activity and VAPID key version before sending.
The push payload carries an opaque notification ID.
School content and links stay in the authenticated application.
`src/ShikshaMitra.Application/Communication/Notifications/WebPushProviderClient.cs` owns VAPID and encrypted delivery.
`src/ShikshaMitra.Application/Communication/Notifications/WebPushEndpointClientFactory.cs` connects directly to the validated public address over TLS and disables redirects.
Provider acceptance records Sent, and the delivery result stays independent of user read state.

| Setting | Deployment responsibility |
|---|---|
| `Notifications:WebPush:PublicKey`, `PrivateKey`, `KeyVersion` | Load a stable P-256 key pair from server configuration and expose only the public key and version through the authenticated API. Change the version when rotating the pair so browsers can renew their subscriptions. |
| `Notifications:WebPush:AllowedOrigins` | List the exact HTTPS origins of the browser push services in use, including any custom port. Supply a DNS hostname for each origin and leave out credentials, paths, queries and fragments. |
| `Notifications:WebPush:Subject` | Supply an optional HTTPS or mail address URI for the operator contact in VAPID tokens. |
| `Notifications:WebPush:PilotTenantId` | Restrict push readiness, registration and sending to this school GUID during an isolated pilot. An invalid value disables push readiness. Omitting it retains the regular configuration for schools. |
| ASP.NET Core Data Protection | Use one protected, persistent key repository and a stable application discriminator across web and worker replicas in each environment. Restrict access to deployment identities and retain earlier keys after rotation so existing registrations stay readable. |

The Academic channel catalogue and the authenticated public-key API both require at least one usable origin before reporting push as configured. The server checks the endpoint's exact origin and resolves it to public addresses during registration and delivery.

Before enabling delivery in production, verify that a registration created by one replica can be read after a restart and across replicas using the deployed key repository.
Keep separate Data Protection repositories for environments that should be isolated. [Configure ASP.NET Core Data Protection](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-9.0)

## HR shift integration

Attendance-derived teacher unavailability resolves employee work-shift assignments for the availability date.
Class sessions continue to use Institute Setup school shifts.
See [HR ownership](../hr/architecture.md#work-shift-ownership).
