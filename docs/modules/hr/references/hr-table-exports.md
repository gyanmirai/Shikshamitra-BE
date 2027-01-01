---
module: hr
domain: references
content_type: Reference
status: canonical
updated_on: 2026-12-28
owner: backend-team
audience: humans-and-agents
---

# Complete HR table exports

HR table exports capture the complete authorized population matching a supported table query.
They reuse the owning domain readers and the reporting capture, storage, document writer and seven-day retention infrastructure.
The frontend keeps Minimals and attendance register presentation contracts in its DESIGN.md.

## Actors and preconditions

An authenticated tenant user needs the exact owning screen View permission, actor access and current UserScope.
Complete table exports also require `HR.Reports.Export`. A user with the source permission alone can still read authorized rows.
The API checks access at submission, status, cancellation and download. Workers check the owner before capture and recheck the export grant before marking a file ready.
A successful file opening records `report_file_released` with the school, actor, run, source, format and row count. The event records release to the response, not confirmation that the transfer finished.
Before rollout, review payroll, HR and school roles individually. Verify an authorized download, revoke Export, then confirm that the same file is denied and the source view still works.
Reports View remains required for generated report history and captured report rows.
Build remains required to capture an unsaved designer definition.
Private exports and generated results belong to their creator.
Template sharing never grants data access.
No grants are seeded or broadened by this change.

## Interfaces

| Method and route | Behavior |
|---|---|
| POST /api/hr/table-exports | Validate allowlisted table, typed query, ordered data columns and excel/pdf format; enqueue private capture |
| GET /api/hr/table-exports/{id} | Return status, friendly name, row count, failure and expiry after current-access checks |
| GET /api/hr/table-exports/{id}/download | Return authenticated completed output after owner, tenant and current-source/scope checks |
| POST /api/hr/table-exports/{id}/cancel | Cancel queued or running work safely |
| POST /api/hr/reports/designer-export | Build-protected capture of an unsaved definition and parameters without saving a template |
| GET /api/employees/{employeeId}/documents/checklist | Page configured staff document types, including missing uploads, with canonical employee access |

Query values deserialize into the owning domain DTO and invalid values return actionable validation errors.
The table catalogue in HrTableExportSources is an explicit allowlist of fields and readers.
Clients cannot select a database table, join, service or sensitive field.
Client page limits are replaced by bounded server batches.
Unsupported source sorting is not executed as arbitrary dynamic input.
Action controls are excluded and sensitive values retain the owning reader masking.

## Scheduling across schools

The report run is the durable record of work.
Each accepted capture, table export or file preparation sends a payload-free PostgreSQL `NOTIFY hr_report_ready` in the same transaction.
Only committed submissions wake listeners.
PostgreSQL admits up to four waiting items per school.
A request above the limit returns a validation error and can be resubmitted when the queue clears.
The dispatcher chooses the oldest waiting run for each school and favors schools with the least recent service.
It reads routing metadata across schools, then restores the chosen school and rechecks the owner's current access in the job.
Session advisory locks allow two simultaneous jobs in a shared PostgreSQL database and one per school.
Enable both background jobs and background workers on each processing host.
Each such host reserves one additional unpooled session for `LISTEN`, scans after subscription, coalesces signals and drains eligible work serially.
A 30-second scan covers missed signals and a disconnected listener triggers a scan and reconnect every five seconds.
Keep session-based connections for listeners and advisory locks.
Drain old workers and upgrade all API readers before allowing new workers to publish block-based files.
Old readers cannot serve the new format.
Database serialization failures and deadlocks retry the complete affected transaction up to twice with jitter.
Ambiguous database commits are excluded from that retry policy.
This queue covers the report workspace and shared table exports.
The older report delivery service has its own queue.

## Capture and state transitions

A new export starts Queued, claims an attempt and transitions to Running.
The job rebuilds the current database principal, rechecks access and reads a serializable database snapshot.
Every matching row is processed before publishing Completed metadata and file bytes atomically.
Filters and counts run before pagination in the owning source.
Generated report exports read materialized captured rows and never rerun source calculations.
Excel exports from generated reports stage the selected fields in batches of at most ten 200-row pages in the capture transaction.
Without a requested sort, matching rows flow directly into these batches in capture order.
A requested sort builds consecutive runs of up to 4,096 matches, also starting a new run when the previous one reached 4 MiB of source JSON.
For larger results the worker merges sorted runs, breaking ties by capture order, and projects the selected fields as it consumes each row.
Each merge reads at most 16 runs at once, with one block per run.
Blocks close after reaching 32 KiB at a row boundary.
Additional merge passes use additional temporary disk space.
The renderer reads staged pages in order and writes the compressed ZIP into 256 KiB blocks in the school's database blob container.
A wide row can queue more than one block before the next drain.
PostgreSQL workbook writes require the report and blob contexts to share the same database transaction.
The block store checks that transaction before writing so a failed commit cannot leave a block that collides with the retry.
Keep both contexts on the same school database and preserve ABP connection sharing when configuring EF.
Each saved block is detached from EF tracking within the transaction.
The run records `excelBlockLengthV1` and becomes ready only after the final block and ZIP directory succeed.
Rollback discards all staged blocks.
Downloads check ownership and access, set the length and read one block at a time in short units of work.
For database-backed workbook blocks, one query joins the default container to its blob and selects only the content.
Both records must belong to the current school.
The query finishes before the response writes that block, so a slow client does not hold a block reader open.
Report access checks resolve the readers required for that dataset on demand.
Retention removes every numbered block under the run's `.excel/v1/` prefix.
Existing single-blob files and PDF keep their original storage path.
Large sorts and workbooks with many escaped strings require a writable temporary directory with enough free space for the job.
Each scratch file uses exclusive access, delete on close and block protection with an in-memory key unique to that operation.
Scratch I/O failures fail the attempt without publishing a partial file.
Cancellation and failed attempts cannot publish an incomplete file.
Retry creates a new export using the current screen query.
Rows and files expire after seven days through the report retention worker.
Expired history remains identifiable in the report workspace.

## Invariants and limits

The population limit is 500,000 rows.
An incomplete source page fails explicitly.
PDF is limited to 10,000 rows and 200,000 cells; use Excel or narrower filters when exceeded.
No limit silently truncates output.
Excel preserves numeric and date types, monetary precision, readable labels, filters, frozen identifiers and supported totals.
PDF repeats school identity, period, filters, capture time, headers and page numbers.
Wide PDF registers repeat identifiers across readable column sections.
Unavailable historical values remain unavailable.
Reporting never recalculates payroll.

## Source and scope details

The grouped attendance export always selects summaries.
Validation checks register view access, date range, selected stages and staff scope without building daily rows.
The worker captures the grouped population once and serves export pages from it.
The interactive register can still expand individual days.

Attendance report capture reads projected punches without tracking, preferring resolved UTC instants over legacy values.
Workbook rendering applies the reporting time zone once.
A capture processes whole employees in windows of at most 2,000 staff-dates within the supported period.
Detail layouts without report-level sorting or charts stage these windows inside one repeatable-read transaction.
Report-level sorts, charts, summaries and matrices still retain the combined input.
Staff identities, leave intervals and shift assignments remain scoped to the selection.

Staff directory reads use current database UserScope rather than role-name claims.
The existing own-record exception is preserved.
Attendance import details filter scoped staff before counting and paging; unresolved staff codes are visible only with HR-wide scope.
Performance report readers use the existing review scope service for pending actions, outcomes, training, SQAA dashboards and audit packs.
Policy impact returns the complete affected collection rather than a 25-person sample.
Policy versions and assignments apply search and filter conditions before counting and paging.
The document checklist represents one configured document type for the selected employee, including absent uploads.
Current record access is rechecked before serving captured employee identifiers or salary staff codes.

## Validation and release

Run HrTableExport_Tests, HrTableExportApi_Tests, HrReportingEngine_Tests, HrReportingWorkbook_Tests and HrReportingWorkspaceApi_Tests.
Run employee list/options/document, attendance-import, policy and professional-management regression cases for changed readers.
Run HrReportingPostgres_Tests against a fresh disposable loopback reporting_tests_* database.
The PostgreSQL acceptance population exceeds 25,000 records and checks immutable downloads, date cells, capture retention and saved payroll evidence.
Run HR docs validation and canonical executable security checks.
Finish with frontend signed-in browser review and inspection of freshly generated Excel/PDF files.
Deliver backend before the dependent frontend and obtain explicit approval before merging.
Preserve deployment files, attendance, employee records, payroll evidence and official payslips.

## Operational-query population capture

The read-only operational endpoint and table export share the owning authorized readers, server field catalog and projection.
A transactional snapshot covers each interactive query, including the count and page.
Reader ordering has stable ID ties and preserves numeric enums in the editing response.
ESI calculates one authorized model per capture and slices that model for source batches.
Its existing view and configuration draft permissions still apply.

For interactive staff onboarding, `EmployeeApplicationAppService.GetListAsync` checks the school scope and counts the native search and status results before applying any header criteria.
Within the framework page limit, `EmployeeApplicationTableInput` supports status alternatives, one school-local minute comparison per timestamp and ordering on submission and expiry.
Both before and after include the selected minute.
Ascending submission order puts missing times first, and equal keys retain creation time descending and ID ascending.
Global display search, composite fields, status sorting, repeated timestamp predicates and ambiguous or nonexistent local minutes keep the entire request on the capture path.
Complete exports keep the same display comparison and full population capture.

The configured cap is 500,000 source rows.
Staff directory capture uses batches of up to 1,000 rows within the framework paging limit and retains the directory's first name, last name and ID ordering.
Other sources continue to use batches of 100 rows.
Interactive directory reads without table criteria still request only the selected page.
An over-cap population, changing total or incomplete page sequence during criteria capture returns an error with no partial result.
For criteria that require display capture, narrow the period, staff, organization or domain search first.
Each request rechecks its authorized population.
The XLSX writer streams worksheet XML into the compressed package, avoiding a second in-memory workbook model.
Text stays literal, including formula-like values.
Only strings requiring SpreadsheetML escapes use the shared string part.
The writer spills these strings to protected scratch at 64 Ki characters and replays them in insertion order.
Operational captures, staff sets, sort metadata and PDF buffers can still grow with export size.
Successful jobs log the allowlisted table, format, row and byte counts and elapsed capture, render and persistence times without query content or staff identifiers.

Synthetic owning-reader measurements on this Windows host: 10,000 rows / 100 pages / 288 ms / about 50.5 MB allocated; 25,000 rows / 250 pages / 544 ms / about 120.4 MB allocated. Both return ten response rows and reuse the same captured population for export within the operation. These measurements exclude production database latency and are allocation totals, not peak resident memory. They do not establish performance at 500,000 rows. Changed-population and over-cap tests explicitly verify failure rather than partial answers. No migration, permission grant, hierarchy expansion or production data mutation is required.

Column criteria retain their displayed meaning: staff names include the identifiers/context shown in their cell, onboarding candidate contact uses the visible email/mobile/application fallback, calendar ranges and custom weekdays use the frontend labels, and performance sections include SQAAF domains. Composite identity/range predicates preserve primary name/start-date ordering. Imported Attendance names include their displayed staff code; labels prioritize statusCode and normalize legacy text exactly as the editor does, so aliases cannot make a contradictory raw status match. Enum choices accept existing native zero/false codes as well as visible labels except where a status is deliberately derived.

The I-card selection source is query-only: it reuses the authorized staff reader and exposes only name/designation/readiness criteria. Generic table-export creation rejects it, and captured-export access rejects legacy selection artifacts before scope/captured-identity checks, including old artifacts with empty identity lists. The existing selected-card/PDF workflow and its permissions remain authoritative. Adding a query source does not grant export admission.

The capture fixture includes a unique visible email per onboarding row and its composite query value.
Its allocation totals exceed the earlier name-only fixture (about 37 MB / 99 MB) because the payload changed.
The capture path still reads every scoped row before global criteria, so source-reader latency and large DTOs can dominate.
The population limit does not guarantee interactive latency.
