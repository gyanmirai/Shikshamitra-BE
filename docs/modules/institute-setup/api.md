---
module: institute-setup
domain: api
content_type: Reference
status: canonical
updated_on: 2027-01-01
owner: backend-team
audience: humans-and-agents
---

# Find Institute Setup backend APIs

TL;DR: Institute Setup APIs cover initial progress, completion, buildings, room types, and rooms.
Use controllers for route truth and contracts for request and response shapes.

## Bounded setup reads and binary room commands

`GET /api/app/education-board/hierarchy?academicYearId={id}` returns the complete permitted hierarchy for one year.
Generic board, medium, stage, standard and division lists apply tenant and UserScope predicates before counting and paging; child DTOs contain only permitted descendants.
Single-record board, medium, stage, standard and division reads enforce the same visibility rules.
Hierarchy projections omit stage banner bytes; School Identity owns the separate asset APIs.

Room lists support server pagination/search/sorting and bounded `columnFilters` JSON.
Up to ten filters combine OR within one column and AND across columns; string operators are `contains`, `equals`, `startsWith` and `endsWith`, and numeric operators are `equals`, `greaterThan`, `lessThan` and `between` with `min`/`max`.
Supported text columns are room, building, floor, room-type names and the comma-joined features; numeric columns are capacity and total benches.
Room list and detail responses resolve floor names through the room's tenant-visible building.
An invalid legacy floor reference leaves the room visible with a null floor name, and its unrelated floor name cannot match a text search or column filter.
Unsupported filters and sorting fields fail validation instead of filtering only a returned page.

`POST /api/institute-setup/rooms` and `PUT /api/institute-setup/rooms/{id}` accept multipart form field `input` containing room-command JSON and optional binary `image`.
JSON metadata is limited to 16 KiB, image files to 5 MiB, and the request to 6 MiB; metadata and image changes share the application transaction.
Existing JSON room commands remain compatible.
`GET /api/institute-setup/rooms/{id}/image/file` returns authenticated binary bytes or 204 when absent, with private no-store and nosniff headers.
Building floors expose grouped `roomCount`. Room placement conflicts use `RoomFloorLimitReached` under the Tenant Settings error prefix.
Division room references are validated against the current tenant.
Room deletion returns `ShikshaMitra.TenantSettings:RoomInUse` while a current division or lecture slot template uses the room.
Archived divisions, lecture slot configurations and slot groups still block deletion when they retain a room reference.

### Building floor capacity errors

`PUT /api/institute-setup/buildings/{id}` rejects changes to an occupied floor's name, number or capacity and rejects removal of an occupied floor. Unchanged floor details can accompany a building update.
`FloorInUse` and `FloorRoomLimitBelowUsage` return HTTP 400 `application/problem+json` with the `ShikshaMitra.TenantSettings:` error prefix, localized `detail` and `data` containing `BuildingId`, `FloorId`, `FloorName`, `RoomLimit` and `RoomCount`. The second code applies to capacity reductions below the saved room count.
Removing the first saved floor returns `FirstFloorCannotBeRemoved` when the floor is empty. The first floor is determined by saved floor number, with floor ID as the tie-breaker.
Every saved room on the floor counts. Moving or deleting the last room allows floor details to be edited again.

## Education board edit impact

`GET /api/app/education-board/{id}/edit-impact` returns a list of `{ label, count }` entries for the board's current uses. An empty list means the board can be edited. A medium of instruction represents the hierarchy attached through that medium.

Preview and update require Academic Setup Edit and scope covering the whole board. The update rechecks usages in its transaction and returns HTTP 409 with `ShikshaMitra.TenantSettings:EducationBoardInUse` when any remain.

## Academic date updates

`POST /api/app/academic-year` requires Academic Setup Add and tenant-wide scope to create a new year.
`PUT /api/app/academic-year/{id}` requires Academic Setup Edit and scope covering the whole target year.
`DELETE /api/app/academic-year/{id}` requires Academic Setup Delete and scope covering the whole target year.
All three actions require a current school, and update and delete address only years owned by that school.

`PUT /api/app/education-board/{id}` accepts `startDate` and `endDate` for unused boards. `PUT /api/app/academic-year/{id}` accepts `startYear` and `endYear`. Boards inheriting the old year range and their calendars follow the updated dates. See [product rules](./product.md#academic-dates-and-calendars).

`Academic:Calendar:DatesExcludeMarkers` rejects a range that would exclude active calendar entries, with `Calendar` in the exception data. `Academic:Calendar:BoardOutsideAcademicYear` rejects a year range that excludes a custom board range, with `Board` in the exception data. These failures preserve the existing records through the application transaction.

## Paged report history

`GET /api/app/institute-setup-report/history?skipCount={n}&maxResultCount={n}` returns compact rows and a scoped total.
Optional `filter`, allowlisted `sorting` and `columnFilters` apply before counting and paging.
History pages contain at most 100 rows.
Complete table exports can set `exportBatch=true` and request up to 500 rows per page using the same filters, sort and ownership checks.
Each page checks the current permissions again.
At most ten column filters are accepted.
Date filters use UTC minute boundaries after the frontend normalizes local table input.
Optional `timeZone` identifies the browser timezone for global searches of displayed dates; omitted values use UTC and invalid identifiers fail validation. Date-like global searches compare permitted job IDs and timestamp metadata in memory before SQL counting/paging. Ordinary history reads and text criteria keep the bounded SQL path; this compatibility path does not load job requests or file bytes.
`POST /api/app/institute-setup-report/statuses` accepts a bounded list of pending job IDs; detail and regeneration use the existing single-export endpoint.
These endpoints preserve requester ownership, tenant isolation and current source grants.
The legacy exports endpoint remains compatible.
Default previews and supported numeric predicates use SQL counts and pages.
Text comparisons, derived strings, formatted times/hours, identity JSON selections and precision-sensitive values retain the existing projection semantics through an explicit fallback; full exports are not truncated.

## Reports

Base route: `/api/app/institute-setup-report`. `InstituteReportController` delegates to `IInstituteReportAppService`; application methods enforce access for direct calls too.

`POST /api/app/institute-setup-report/exports/{jobId}/revoke` disables future downloads of a completed, unexpired file. The signed-in owner must be active in the same school and have report View, Add and source permissions. The action does not read the file or require access to the previous division. A successful request and a repeat return 204. Other users receive 403. Pending, failed or expired files cannot be newly revoked. A revoked file stays unavailable after previous division grants return. Normal expiry and school holds still govern the stored copy. Files already delivered to a device require separate containment.

| Method / suffix | Purpose | Report permission |
| --- | --- | --- |
| GET `options` | Permitted catalogue and scoped filter choices | View |
| POST `preview` | Current data, 1-based page and pageSize 1-100 | View |
| POST `exports` | Queue normalized request | View + Add |
| GET `exports` | Current user's history | View |
| GET `exports/{jobId}` | Job metadata and saved request | View |
| GET `exports/{jobId}/download` | Authenticated file bytes | View |
| POST `ai/plan` | Clarification or validated plan and approval token | View + Add |
| POST `ai/preview`, `ai/exports` | Preview/queue exact approved plan | View + Add |

All operations also enforce applicable source View permissions. `InstituteReportRequest` contains reportType, format (`pdf`, `excel`, `csv`), filters, columns, conditions, sortField, descending and preview pagination. Report IDs are `academic-hierarchy`, `class-division-summary`, `division-capacity`, `rooms-inventory`, `shift-register`. Academic filters follow year/board/medium/stage/standard/division; class summaries omit the division filter and expose numeric `divisionCount` plus `divisions`. For classes with exactly one permitted division, use a `divisionCount` condition with operator `eq` and value `"1"`. Physical filters are building/floor/roomType; shift and roomAssignment apply only to their supported reports. Conditions are ANDed and allow eq/contains plus numeric gt/lt. Unsupported source, fields, operators and unrelated filters are rejected.

AI requests contain a 10-2000 character prompt, optional current academic year and up to six clarification answers. Approved calls contain `{ plan, approvalToken }`. Error families use `InstituteReports:*`; `AiInvalidResponse` identifies unusable provider output and `AiResponseIncomplete` identifies truncated output. Institute Setup owns response parsing and never emits Curriculum planner errors. Unavailable files and expired approval produce actionable messages. Downloads do not expose blob keys. The new additive `AppInstituteReportJobs` migration must precede deployment.

`shift-register` supports columns `shift`, `start`, `end` and calculated `totalHours`. Include `totalHours` in `columns` to request it, or leave `columns` empty for all four. `totalHours` supports numeric `eq`, `gt`, `lt` conditions and sorting. It contains decimal hours rounded to two places; next-day end times wrap across midnight and equal times produce zero, without break deductions. Unknown computed fields and formula expressions are rejected. Existing saved requests with explicit three-column selections retain that selection; generate a new plan to add hours.

Additional report datasets:

| Report ID | Source grants in addition to Reports View/Add as applicable | Data |
| --- | --- | --- |
| `school-document-register` | `InstituteSetup.SchoolDocuments.View` | Active entry and attachment metadata |
| `school-document-counts` | School Documents View | Category counts, attachment counts and bytes, plus All categories total |
| `school-identity-register` | `InstituteSetup.SchoolIdentity.View` | Scoped saved logo/letterhead configuration |
| `school-identity-counts` | School Identity View | Saved profile/custom-selection counts, plus All scopes total |
| `school-identity-signatures` | School Identity View and `InstituteSetup.SchoolIdentity.AccessSignature` | Scoped saved signature selection, principal name and designation |

Options include `requiredPermissions` on each definition and string filter `values`. `filters.documentCategory` accepts `GovernmentApproval`, `PermissionNoc`, `BoardAffiliation`, `Registration`, `Other` only for document reports. `filters.identityScope` accepts `school`, `board`, `medium`, `organization` only for identity reports. Identity reports optionally accept academicYearId/boardId/mediumId/stageId, where stageId selects the identity organization; standard/division filters are rejected. File contents, blob keys, image data and signature fields outside the signature report cannot be selected. Counts and byte totals support numeric filtering/sorting.

## School Documents

Base: `/api/institute-setup/school-documents`. Tenant context comes from the authenticated server context; payloads do not select a tenant. DTOs live under `Application.Contracts/TenantSettings/SchoolDocuments`, and multipart binding is in `HttpApi/Models/SchoolDocumentWriteRequest.cs`.

| Method / suffix | Contract and permissions |
| --- | --- |
| `GET /` | View; `search` (name, up to 200 characters), optional numeric `category`, `skipCount`, `maxResultCount` (capped at 100), `sorting` (`name asc/desc` or `creationTime asc/desc`). Newest first by default; returns `items`/`totalCount`. |
| `GET /{id}` | View; metadata, creator username snapshot, creation time, current `concurrencyStamp`, and attachment metadata. No blob keys or public URLs. |
| `POST /` | View + Add; multipart `name`, `category`, optional `notes`, and repeated `files`. At least one file required. Returns saved record. |
| `PUT /{id}` | View + Add; same fields, required current `concurrencyStamp`, repeated `retainedFileIds`, and optional new `files`. Omitting a saved ID removes that attachment and additionally requires Delete. Total retained/new count must remain 1-5. |
| `DELETE /{id}` | View + Delete; soft deletes record and attachments; 204. |
| `GET /{id}/files/{fileId}` | View; authenticated PDF/image bytes for that record only. `download=true` returns attachment disposition with the original safe filename. Private/no-store and nosniff headers. |

Action names are `InstituteSetup.SchoolDocuments.View`, `.Add` and `.Delete`; visibility is `ShikshaMitra.Module.InstituteSetup.SchoolDocuments`. Categories are stable numeric values: 0 Government Approval, 1 Permission / NOC, 2 Board Affiliation, 3 Registration, 4 Other.

Validation errors return 400, missing actions or host context 403, missing/cross-tenant/deleted records or mismatched file parents 404, and stale stamps 409. Upload endpoints accept at most 30 MiB including multipart overhead; each file remains limited to 5 MiB. Align reverse-proxy request limits with this endpoint. `ShikshaMitra:SchoolDocuments:InvalidDetails`, `InvalidFiles` and `InvalidFile` are localized business codes.

## Institute form field formatting

`InstituteFieldFormattingController` exposes tenant-owned formatting settings independently of the Academic Setup settings. The application service checks the owning scope's existing permissions even when called directly. Host callers cannot read or write tenant settings. No migration or new permission grant is required.

| Method and route | Contract |
| --- | --- |
| `GET /api/app/institute-field-formatting/{scope}` | Returns `{ fields: { fieldKey: textCase } }`; absent tenant settings return Default for every field |
| `PUT /api/app/institute-field-formatting/{scope}` | Accepts and returns the complete scope settings object. Applies changed nondefault rules to saved tenant records together with the settings write. Invalid rules and conflicting names reject the save. |
| `POST /api/app/institute-field-formatting/{scope}/preview` | Accepts `{ value, textCase }`, up to 2000 characters, and returns `{ value }` using the server formatter |

| Scope | Field keys | Read/preview permission | Write permission |
| --- | --- | --- | --- |
| `buildings` | `buildingName`, `floorName`, `description` | Building Management View | Building Management Add |
| `roomTypes` | `roomTypeName`, `shortName` | Room Type Management View | Room Type Management Add |
| `rooms` | `roomName`, `featureName` | Room Management View | Room Management Add |
| `shifts` | `shiftName` | Shift Management View | Shift Management Edit |
| `schoolIdentity` | `principalName`, `designation` | School Identity View | School Identity ManageDefaults and AccessSignature |
| `schoolDocuments` | `name`, `notes` | School Documents View | School Documents Add |

Modes use the existing `AcademicTextCase` values. 0 is Default, 1 is Capitalize each word, 2 is camelCase, 3 is PascalCase, and 4 is Uppercase. Settings use separate tenant-only ABP setting values per scope. A rule change formats the current stored text. Unchanged rules are skipped, and Default preserves the stored text. The Rooms scope also updates feature labels held by rooms and text-based division references to renamed rooms.

School Identity bulk updates require tenant-wide scope. When an affected signature is an override, the caller also needs ManageOverrides. Signature assets and historical revisions retain their original contents. The update records a new revision for each changed profile.

Creates continue to normalize text on the server and validate required values and maximum lengths after formatting. New floors, new catalogue entries, and changed signature fields use the current settings through their ordinary edit flows.

## Academic field formatting

`GET /api/app/academic-field-formatting` reads the current school's rules with Academic Setup View.
`PUT /api/app/academic-field-formatting` writes all five rules atomically with Academic Setup Edit and tenant-wide scope. It returns the saved rules.
Both the controller and application service enforce these actions, and host context is rejected with 403.
The server chooses the tenant; requests cannot select another school.

The request/response has numeric properties `board`, `medium`, `stage`, `standard`, and `division`.
Modes are `0` Default, `1` Capitalize each word, `2` camelCase, `3` PascalCase, and `4` Uppercase.
Missing saved rules default to `0`; the board value must remain `0` because CBSE/GSEB are canonical catalogue values.
Unsupported modes and a nondefault board rule return 400 without saving any part of the request.
Rules are stored as one tenant-provider ABP setting. Changed nondefault rules format existing tenant names within the same transaction. New collisions within a sibling group reject the update with HTTP 400.

`POST /api/app/academic-field-formatting/preview` requires the same View action and tenant context, accepts `{ "value": "raw name", "textCase": 2 }`, and returns `{ "value": "rawName" }` without changing settings or school records.
Values may be empty but cannot be null or exceed 512 UTF-16 characters; `textCase` must be 0-4.
This read-only calculation uses the same .NET invariant Unicode casing as creation, avoiding browser/server differences for Turkish dotted I, Greek sigma, sharp S, and other non-ASCII names.
Uppercase changes letter case only and preserves whitespace; Default returns the preview value exactly as entered.

Create requests must send the raw name; the server performs one transformation before domain duplicate and entity-length validation.
Clients may preview the result but must not pre-format their payload, because camelCase and PascalCase are not idempotent under repeated word normalization.
Medium, stage, standard, and division names use the selected rule when created or when their rule is changed. Reads return the persisted name.

## Academic Setup validation

Standards use the ABP routes `POST /api/app/standard` and `PUT /api/app/standard/{id}`. Duplicate names within the same medium stage return HTTP 409 with the existing ProblemDetails format: `errorCode: ShikshaMitra.TenantSettings:DuplicateStandardName`, `detail: A standard named 'Class 3' already exists in this academic stage.`, and `data.name`. Names are compared literally after trimming and case normalization; editing excludes the current standard. Repository tenant filters remain enabled. The same name is allowed in another stage.

Division create and update use `/api/app/division` and `/api/app/division/{id}`. Omit `roomNumber` or send null to keep the existing assignment on update or create an unassigned division. Send an empty string to clear the room. When assigning a new room, the API initializes division strength from its positive seating capacity. An update retaining the same room saves the submitted positive division strength independently of seating capacity. Room list and detail responses expose scoped `assignedDivisions` with current division strength; `capacity` continues to represent physical seating. New room assignments require a valid class shift. The API returns HTTP 400 with `ShikshaMitra.TenantSettings:DivisionRoomShiftRequired` when a class needs a shift.

Divisions can share a room in the same academic year when their class shifts have no overlap. A shift may start when another ends. An overlapping room assignment, class shift change, or edit to the shift hours returns HTTP 409 with `ShikshaMitra.TenantSettings:DivisionRoomAlreadyAssigned`. The detail is `Room already booked for [Division] in [Shift]` when the conflict is in the user's academic scope. Existing assignments without a valid class shift stay in place and block reuse until their shift is resolved.

For the division room picker, `GET /api/app/room?divisionStandardId={standardId}` returns rooms with positive capacity and adds `divisionBookingConflict` to rooms booked during the class shift. Include `divisionId` on edit to exclude that division's own assignment. Search and pagination include booked rooms. The list is empty until the class has a valid shift. Conflict details outside the user's scope use a generic message.

Division creation without a room requires `name`, `strength` (a whole number from 1 to 500), and `standardId`. Within the current tenant and standard, names are trimmed and compared case-insensitively as literal text. Duplicate creation or renaming returns HTTP 409 with `errorCode: ShikshaMitra.TenantSettings:DuplicateDivisionName` and `detail: A division named '{name}' already exists in this standard.` Editing excludes the current record, including case-only name changes.

## Academic hierarchy order

| Operation | Route |
| --- | --- |
| Reorder stages within a medium | `PUT /api/education-mediums/{mediumId}/stages/order` |
| Reorder classes within a stage | `PUT /api/education-medium-stages/{stageId}/standards/order` |
| Reorder divisions within a class | `PUT /api/standards/{standardId}/divisions/order` |

All three routes accept `{ "ids": ["<first-id>", "<second-id>"] }` and return 204 after a successful atomic write.
The list must contain every current sibling exactly once, with no duplicates, omitted, foreign or unrelated IDs.
The controller and application services require `InstituteSetup.AcademicSetup.Edit`.
The parent must belong to the current tenant, and UserScope must permit every sibling being reordered.
Invalid sequences use `ShikshaMitra.TenantSettings:InvalidAcademicOrder`; rejected requests do not change saved positions.

Stages, standards and divisions expose a persisted `sortOrder` in read DTOs.
Hierarchy responses, default lists and class-with-division lookups use the saved sibling order, including stage groups within a medium; explicit supported list sorting still takes precedence when requested.
New siblings append after existing positions.
The ordering migration backfills the existing creation sequence once; subsequent default reads use saved positions with deterministic name/ID ties.
Apply all pending migrations before starting the updated backend, then deploy the frontend.
`20261026110754_RepairAcademicStageOrderColumn` repairs databases that applied the earlier class/division version of `20261026051530_AddAcademicSiblingOrder` before stage ordering was added.
It adds and backfills the stage column only when missing, creates the stage order index when needed, and preserves existing saved positions.
`20261201120000_RepairLegacyAcademicGradeOrder` corrects the saved positions of standard grade bands and Nursery, LKG, UKG, and classes 1–12 still in creation order. Custom entries retain their positions, and groups whose saved order differs from creation order retain that order.
An already-recorded migration ID is skipped by EF; restarting the API alone cannot repair PostgreSQL error `42703` for a missing `academic_EducationMediumStages.SortOrder` column.
The [frontend guide](../../../../Shikshamitra-FE/docs/institute-setup/workflows.md#academic-hierarchy-standard-and-division-dialogs) owns the dialog workflow.

## Shift Management API

ABP conventionally exposes `ShiftManagementAppService` at `/api/app/shift-management`: GET/POST collection and GET/PUT/DELETE `/{id}`. Its DTOs contain name and start/end times; tenant ownership comes from the authenticated server context, never a client payload. Authentication is required. The existing action-permission model is unchanged.

Lists and their total counts use the current tenant. Foreign and host-only IDs return 404 to school callers for reads, updates and deletes. Standard writes reject foreign shift references with `HR:Attendance:020310`. Equal or overnight time ranges and deletion of assigned shifts remain rejected.

## School Identity API

The base route is `api/institute-setup/school-identity`. Configuration operations explicitly check actions in the application service. Host identities are rejected; board/medium/organization references must belong to the current tenant and match their parent hierarchy. `organizationId` identifies an education medium stage and requires both `boardId` and `mediumId`.

| Method and suffix | Permission and contract |
| --- | --- |
| GET collection | `InstituteSetup.SchoolIdentity.View`; optional boardId/mediumId/organizationId, choices, stamp, effective assets, sources and canManage capability |
| PUT collection | View plus ManageDefaults or ManageOverrides; choices and concurrencyStamp |
| POST assets | Corresponding management grant; multipart file/kind/context; immutable asset ID and image metadata |
| GET assets/{id} | View, authorized origin/effective context or the caller's draft; signatures additionally require AccessSignature |
| POST preview | View; draft previews additionally require management; returns PDF without saving |
| GET history | View; latest 100 revisions with tenant-owned creator usernames; signature selections redacted without AccessSignature |
| POST copy | View, ManageOverrides and AccessSignature; explicit source/target, differing years, matching levels and target stamp |
| GET branding | Authenticated current-school defaults; schoolName, addressLines, schoolPhone, schoolEmail, schoolWebsite and nullable logo/banner metadata containing id, contentType, width and height |
| GET branding/logo | Authenticated school-default logo bytes, or 204 when absent/hidden |
| GET branding/logo?navigation=true | Same checks and empty response, with a smaller copy when available and a separate ETag |
| GET branding/banner | Authenticated school-default banner bytes, or 204 when absent/hidden |

School Identity upload audit records include the operation and asset context, and omit the original filename and image bytes.

Branding metadata reads the current tenant's persisted Institute Setup name, postal address and public school contact text, omits empty address components, and normalizes legacy location objects to display text. `schoolPhone` and `schoolEmail` reuse `ContactNumber` and `Email`; `schoolWebsite` reads the optional existing `Website` key. A missing institute name falls back to the tenant name; missing address/contact/website data remains empty. The existing tenant load supplies these fields without another query. It requires no School Identity management grant and exposes no setup drafts, private account credentials or principal signature.

Branding images use `Cache-Control: private, no-cache`, tenant-and-asset-specific ETags, and `Vary: Authorization, Cookie, __tenant`.
Every conditional request authenticates and resolves the current tenant before returning 304 for an unchanged image.
Replacing an image changes its immutable asset ID and ETag.
When a new logo is first retained as the school default, the service prepares a proportional copy for the 40-pixel header if the original exceeds 120 pixels on either edge.
It retains the copy only when it saves bytes.
Previously retained logos and small images use the original without resizing during the GET.
Metadata and empty image responses use `private, no-store`.
Numeric branding routes and signature branding routes do not exist.

Action prefixes are `InstituteSetup.SchoolIdentity`; navigation visibility is separately `ShikshaMitra.Module.InstituteSetup.SchoolIdentity`. ManageDefaults additionally requires tenant-wide data scope. Resetting choices records a revision; there is no Delete permission.

Override writes require full scope over the selected board, medium or organization. Descendant-only scope permits inheritance reads, not changes to a whole parent profile. Organization context also applies to multipart uploads, history, downloads and previews. Copy accepts optional sourceOrganizationId/targetOrganizationId; both contexts must have the same override level. The read response's canManage combines exact action permission and full-context scope; it is a UI capability, not a replacement for write authorization. Reusing retained immutable assets checks readable origin scope; attaching an unsaved draft additionally requires management scope at its origin.

Modes are Inherit=0, Custom=1 and Hidden=2. Custom signatures include principalName and designation. An omitted signature choice preserves it for callers without signature access. Missing configuration is optional. Invalid content, sizes, dimensions, asset kinds/references and copy contexts use `SchoolIdentity:*` errors; stale stamps use ABP concurrency errors.

Public admission image routes are `api/public/admission-inquiries/{token}/branding/{kind}` with optional offeringId. They validate the existing link, cycle and permitted offering before resolving its tenant context, allow only logo/banner, and never return signature data.

Staff ID previews read `GET api/employees/i-card/templates/school-logo` with optional mediumStageId. It requires `HR.Employee.ICard.View`, validates tenant and board/medium scope for the stage, and resolves the same shared logo as the exported card. It returns image bytes with the stored content type, or 204 when the effective logo is absent. School Identity configuration grants are not required to view an authorised card preview.

## Initial setup API

All operations use `api/institute-setup/initial` and require authenticated identity whose tenant matches the server's current tenant.
Host identities cannot enter this school API.

| Method and suffix | Input | Behavior |
| --- | --- | --- |
| GET collection | None | Current progress; users without setup grants receive masked draft/user details |
| PUT `draft` | `currentStep`, typed `draft`, `concurrencyStamp` | Persist partial entries within available steps |
| PUT `profile` | Profile fields and stamp | Update the current tenant's whitelisted details and confirm step 1 |
| PUT `academic-year` | Name, start/end dates, optional existingYearId, createNew, stamp | Create, select or update a tenant-owned year and confirm step 2 |
| PUT `structure` | Typed draft and stamp | Create/reuse the academic branch and confirm step 3 |
| PUT `advance` | Step and stamp | Advance Welcome (0), optional Users (4), or optional School Identity (5) |
| POST `users` | Identity create input, requestId, stamp | Create optional staff through the standard Identity service |
| PUT `complete` | Stamp | Verify readiness and record completion; already complete returns current status |

Writes require both `InstituteSetup.BasicInformation.Edit` and `InstituteSetup.AcademicSetup.Add`.
Mutating existing academic records additionally requires `InstituteSetup.AcademicSetup.Edit`; reusing unchanged records does not.
Creating staff additionally requires `AbpIdentity.Users.Create`, with Identity enforcing role and password rules.
An authorized duplicate user name or email returns HTTP 400 with `errorCode` set to `ShikshaMitra:InitialSetup:DuplicateUserName` or `ShikshaMitra:InitialSetup:DuplicateEmail`.
Duplicate validation leaves the request ID unused and saves neither progress nor a user.
Correct the indicated field and retry with the same concurrency stamp.
The form issues a new request ID after an edit.
Replaying a successful request with its original ID and matching account details returns current progress without creating another account.
The school session context at `api/host/session-context` exposes `setupCompleted` and `canManageSetup`; its existing host capabilities remain separate.

| Response or error | Meaning |
| --- | --- |
| Progress response | isCompleted, canManageSetup, currentStep, furthestStep, stamp, schoolCode, year/division IDs, completedAt, draft, createdUsers and pendingSteps |
| 401 / 403 | Missing authentication, wrong tenant/host identity or missing exact action permission |
| 404 | Referenced record is not owned by the current tenant |
| 409 | Stale concurrency stamp |
| 400 with `ShikshaMitra:InitialSetup:*` | Invalid order, incomplete profile/structure, unconfirmed edits or invalid request reuse |
| Identity business errors | Password, username, email or role validation failure |

Contracts live in `src/ShikshaMitra.Application.Contracts/TenantSettings/InitialSetup/InitialSetupDtos.cs`.
Draft navigation accepts steps 0-6. Review is step 6 and completed progress is step 7. Identity uploads and profile saves reuse the School Identity API with its existing permissions and concurrency stamp; no identity fields are added to setup drafts. Frontend and backend step numbering must be released together.
Localized error codes live in `src/ShikshaMitra.Domain.Shared/TenantSettings/InitialSetup/InitialSetupErrorCodes.cs`.

## Rooms Management endpoint families

Room creation, renaming and moving to another building require a unique room name or number within the selected building and current tenant.
Names are compared after trimming and case-insensitive normalization, across all floors and room types in the building.
The JSON and multipart room write endpoints return HTTP 409 ProblemDetails with `errorCode: ShikshaMitra.TenantSettings:DuplicateRoomName`, `detail: Room '{name}' already exists in this building. Enter a different room name or number.`, and `data.name` for a duplicate.
Existing duplicate records can retain their current building and name while being edited, or be renamed to resolve the duplicate.

Building list/detail and mutation responses include `floors[].roomCount`, the current tenant's saved room count on that floor, alongside the configured `totalRoom` limit.
Room creation and floor moves reject a destination whose count has reached its limit; room updates exclude that room from the count, so an existing room can be edited on a full floor.
Building updates reject a floor limit below its saved room count.
These validations require no schema migration.

| Capacity error code | Meaning |
| --- | --- |
| `ShikshaMitra.TenantSettings:RoomFloorLimitReached` | The selected floor is full. Choose another floor or move an existing room to free a place. |
| `ShikshaMitra.TenantSettings:FloorRoomLimitBelowUsage` | The requested floor limit is below the number of saved rooms |

Both business errors use HTTP 400 ProblemDetails with `errorCode`, a localized `detail`, and `BuildingId`, `FloorId`, `FloorName`, `RoomLimit` and `RoomCount` in its top-level `data` object.
Room writes use Room Management Add.
Building list and detail require `ShikshaMitra.Module.InstituteSetup.BuildingManagement.View`, create and update require `ShikshaMitra.Module.InstituteSetup.BuildingManagement.Add`, and removal requires `ShikshaMitra.Module.InstituteSetup.BuildingManagement.Delete`.
The Building application service checks these actions directly, and callers with Add receive the saved building and its floor counts after a create or update.

Room create/update DTOs accept optional `columnRows`, an ordered array of bench-row counts per column.
When supplied, the domain allows 0 to 50 columns and 0 to 20 students per bench; each configured column still requires 1 to 100 rows.
It derives `benchesPerColumn` from the array length and `benchesPerRow` from its maximum, using zero for both dimensions when `columnRows` is explicitly `[]`.
If the array is empty or `benchCapacity` is zero, both `totalBenches` and `capacity` are zero.
With positive students per bench, `totalBenches` is the row-count sum and `capacity` is that sum times `benchCapacity`.
Configured rows remain saved when students per bench is zero, so a later positive value restores their calculated totals.
Null or omitted `columnRows` preserves the legacy rectangular-layout fallback.
Responses return `null` for legacy rectangular layouts, including older records that stored an empty array with positive rectangular columns.
Rooms saved with an explicitly empty layout return `[]` and zero seats.
This behavior requires no schema migration.

| Feature catalogue operation | Contract | Permission |
| --- | --- | --- |
| `GET /api/institute-setup/rooms/features` | `{ items: [{ id, name }] }` for the current tenant | Room Management View |
| `POST /api/institute-setup/rooms/features` | `{ name }`, trimmed, 1 to 100 characters; returns `{ id, name }` | Room Management Add |
| `PUT /api/institute-setup/rooms/features/{id}` | `{ name }` with the same limits as create. Returns `{ id, name }` and renames the feature on every assigned room. | Room Management Add |
| `DELETE /api/institute-setup/rooms/features/{id}` | Returns 204 for an unused feature. An assigned feature returns `ShikshaMitra.TenantSettings:RoomFeatureInUse`. | Room Management Delete |

Feature names are unique per tenant after case normalization. Adding an existing name returns the existing entry. Renaming to another active name raises `ShikshaMitra.TenantSettings:DuplicateRoomFeature`. Room selections remain string arrays in `features`; saving resolves them to catalogue names and rejects unknown names with `Rooms:UnknownFeature`. Invalid column layouts raise `Rooms:InvalidColumnLayout`. Read and write policies also run on direct room app-service calls.

Migration `20261019063242_AddRoomColumnLayoutAndFeatures` adds the layout array, the tenant-owned audited feature catalogue, the ten default feature names for existing tenants and the host, and valid legacy room feature names. `RoomFeatureDataSeedContributor` initializes new catalogues and preserves subsequent edits and deletions. Defaults are available choices; rooms do not automatically select every feature.

This table maps the active routes to controllers and contracts.

| Surface | Route family | Controller | Contract owner |
|---|---|---|---|
| Buildings | `api/institute-setup/buildings` | `BuildingController` | `IBuildingAppService` |
| Room types | `api/institute-setup/rooms-management/room-types` | `RoomTypeController` | `IRoomTypeAppService` |
| Rooms | `api/institute-setup/rooms` | `RoomController` | `IRoomAppService` |

## Route operations

Each Rooms Management controller exposes the standard collection and item operations.

| Controller | Operations |
|---|---|
| `BuildingController` | `GET`, `GET {id}`, `POST`, `PUT {id}`, `DELETE {id}` |
| `RoomTypeController` | `GET`, `GET {id}`, `POST`, `PUT {id}`, `DELETE {id}` |
| `RoomController` | `GET`, `GET {id}`, `POST`, `PUT {id}`, `DELETE {id}` |

### Room order within a floor

`GET /api/app/room` and `GET /api/institute-setup/rooms` accept `useFloorRoomOrder=true` with `floorId`. The server applies the saved order before paging. An explicit column sort takes precedence. Rooms with no saved position follow the positioned rooms, ordered by creation time descending and ID ascending.

`PUT /api/institute-setup/rooms/buildings/{buildingId}/floors/{floorId}/order` requires Room Management Add and returns `204`. Send `roomIds` in the desired order and `expectedRoomIds` in the order loaded by the editor. The request must cover every room on the selected tenant's floor exactly once. A stale request is rejected before applying changes. Retrying an order that already took effect succeeds.

Migration `20261215120000_AddRoomFloorSortOrder` adds nullable positions for existing rooms. Moving a room to another floor clears its position so it joins the destination's unpositioned rooms.

## Request and response sources

Use these paths before changing payload shape.

| Surface | DTO path |
|---|---|
| Buildings | `src/ShikshaMitra.Application.Contracts/TenantSettings/RoomsManagement/Buildings/**` |
| Room types | `src/ShikshaMitra.Application.Contracts/TenantSettings/RoomsManagement/RoomTypes/**` |
| Rooms | `src/ShikshaMitra.Application.Contracts/TenantSettings/RoomsManagement/Rooms/**` |

## Source inspection rule

Inspect controllers and DTOs when this page does not include enough request or response detail.
Do not restore raw generated exports under `docs/`.

## Independent school shift authorization

The existing /api/app/shift-management API remains the school-shift API.
List/read, create, update and delete enforce the existing InstituteSetup.ShiftManagement.View/Add/Edit/Delete actions respectively.
HR shift permissions do not authorize these operations.
Employee selectors and HR reports use the separate [HR work-shift API](../hr/api.md#employee-work-shift-apis).
