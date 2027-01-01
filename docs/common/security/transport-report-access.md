# Transport report access

Use the signed-in school and academic year. Check the current database identity, report permission, source permissions and scope together. A report job belongs to the staff member who requested it.

## Report workspace

The routes under `/api/transport/report-workspace` require Transport Reports View. The following are additional requirements.

| Action | Additional check |
|---|---|
| Options and preview | Filter the catalogue by source permissions and academic scope. Preview checks the selected report. |
| Queue PDF or Excel | Transport Reports Add, normalized criteria and a client UUID for retries. |
| Worker generation | Rebuild the requester's identity and check current Add, View, source access, role membership, scope and the exported subjects before publication. |
| History | Limit jobs to the requester and permitted reports in the school year. Without Add the download action is unavailable. |
| Download | Check Add again, then verify ownership, completion, seven-day expiry, authority and the saved student, employee and finance subjects. |

Expired links remain unusable during a school hold. See [report preservation](../../../scripts/deployment/report-preservation.md) for the per-school transport cleanup rollout and the seven-day backlog review.

The following source permissions apply to workspace reads and exports. Each named source requires View. Full-year requirements come from the report definitions. An attendance source also requires office attendance access.

| Report group | Source permissions |
|---|---|
| Route register, sheet, readiness | Route Management |
| Capacity | Route Management and Application Management |
| Stop distribution, zone demand | Stop Management and Application Management |
| Student allocations, requests and class summaries | Application Management |
| Daily attendance and exceptions | Attendance |
| Daily route operations | Attendance and Route Management |
| Vehicle register, documents, maintenance and availability | Vehicle Management |
| Staff register and documents | Transport Staff Management and HR Employee List |
| Pricing | Fee Configuration, Route Management and Stop Management |
| Finance sync and student fares | Application Management and Finance Structure Assign |
| Collections | Finance Fee Collections |
| Monthly summary | Route, stop, application, attendance, vehicle and transport staff access |

## Legacy preview and CSV

The routes under `/api/transport/reports` require year-wide scope. The catalogue and report planner use the same source rules as the preview and CSV endpoints. CSV also requires Transport Reports Add. Staff reports require Transport Staff Management and HR Employee List. Named employee rows are limited by HR scope. Passenger records are limited by student or employee scope. Finance reports require Fee Collections access. The performance report also requires dashboard access.

Legacy report projections omit passenger phone numbers, driving licence numbers, compliance reference numbers, maintenance notes and assignment or application remarks. Expiry dates and status remain available. CSV text beginning with a formula marker after leading whitespace is prefixed with an apostrophe. Recheck downstream imports that depend on the removed fields.

## Audit and release

The ABP action service name is `TransportReportExport`. Queued reports record `Generated` and `Released`. A direct supported CSV records `Released` with a null job ID. The school and user are on the audit entry. Action parameters contain the job ID, report type as the operational purpose, format and row count. Release records the decision to return a file. It cannot prove receipt.

Before rollout, confirm school role assignments, the restricted audit destination, retention, and response times under load. Exercise actual crew, route, HR and finance roles across two schools. Verify that revocation blocks saved links and that only the permitted people and routes appear in the output.
