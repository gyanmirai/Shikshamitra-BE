# Misdirected school report drill

Use synthetic data and isolated test accounts. Never send a message, attachment or live link to a school as part of this drill. A facilitator records UTC times and elapsed minutes. Use an approved restricted evidence store. Keep actual identifiers, URLs, file contents, request bodies, cookies and tokens out of the record.

## Scenario

A staff member reports sending an academic hierarchy export to the wrong staff member. Start the timer when the simulated send occurs. Give the incident lead a synthetic job alias and the intended school and division. Run both branches.

1. The message contains a link to a completed job. The unintended recipient is signed in to the same school. Repeat with a different school. Verify that neither receives the file or sees the job in their history.
2. The message contains the file. Assume it has been opened. Revoking a link cannot recall a copy. Ask the school liaison to draft a secure containment request and identify any onward sharing, synced devices, mail retention and legal holds. Treat any missing evidence as unknown.

## Operator record

| Milestone | UTC | Elapsed | Evidence to retain |
|---|---|---|---|
| Simulated send | | | Scenario branch, release version, facilitator |
| Detection | | | First signal, whether an alert fired, route to on-call staff |
| Triage | | | Incident lead, affected data categories and estimated row count, access confirmed or unknown |
| Preservation | | | Restricted evidence reference, collector, collection window, hold decision and access history |
| Containment | | | Job owner, permissions before and after, denied retrieval, remaining downloaded copies |
| School notification rehearsal | | | Draft reference, intended contact, reviewer and next update time |
| Recovery | | | Corrected scope, fresh authorized report, denied old link and reconciliation result |
| Review | | | Unresolved risks, owner, due date and retest date |

Preserve the original event history before any cleanup. In a real incident, coordinate containment and preservation immediately. The privacy lead and counsel determine applicable recipients, trigger times, deadlines and retention. Record the decision and the time it was made. Escalate unavailable decision makers to their named backups.

## Technical checks

Use the [security monitor](security-signals.md) to rehearse a controlled release burst. A single misdirected report can fall below the alert threshold. Keep the staff reporting route available throughout the exercise.

From the backend repository run the focused HTTP tests in the isolated test environment. Pass the team's managed artifacts path to the build and test commands.

```powershell
dotnet test test/ShikshaMitra.HttpApi.Tests --artifacts-path $artifacts --filter "FullyQualifiedName~InstituteReportApi_Tests.Download_denies_access_changes_during_file_read|FullyQualifiedName~InstituteReportApi_Tests.Misdirected_hierarchy_report_stays_private_after_reissue_for_the_correct_division|FullyQualifiedName~InstituteReportApi_Tests.School_catalogue_preview_background_generation_and_authenticated_download|FullyQualifiedName~InstituteReportApi_Tests.Hierarchy_preview_is_filtered_before_pagination_and_revoked_scope_blocks_saved_files|FullyQualifiedName~InstituteReportApi_Tests.Background_execution_rejects_an_owner_disabled_after_queuing|FullyQualifiedName~InstituteReportApi_Tests.Expired_files_are_unavailable_and_retention_removes_the_private_blob_reference"
```

The [reissue test](../../test/ShikshaMitra.HttpApi.Tests/TenantSettings/InstituteReportApi_Tests.Incident.cs) starts with one division A row. A colleague with scope for both divisions and a user from another school must see neither the file nor its job details or history. Changing the owner's scope to division B blocks the original download. The new workbook must contain one division B row. Recheck both recipients after reissue. The retained attachment still contains division A data.

The test uses simulated authorization. A scope change blocks a download while the scope differs. Have the authorized report owner select **Revoke download** on the original completed file. Verify that the old job remains unavailable when its original scope returns. Check that the replacement still works under the corrected scope. Revocation preserves the expiry and private file reference. If the owner cannot revoke the file, keep containment open and escalate before restoring access. Test worker refusal after suspension and private storage cleanup after expiry separately. Verify actual alert delivery, restricted audit access, cache behavior and the school contact route in the approved environment.

## Attachment containment rehearsal

Have the liaison read this request to a role player without sending it.

“Please stop using the report and restrict access to the message and any copies. Preserve them pending instructions. Do not forward or attach them to your reply. Through the approved incident channel, tell us whether the file was opened, saved, synced, printed or shared. Please identify any additional locations or recipients there.”

For each copy, record an alias, custodian, access state, hold decision and next action. Keep unknown copies open until the lead verifies containment. Reconcile the corrected report against the authorized preview before releasing it. Record a separate reviewer and deadline for every unresolved item.

## Notification draft for rehearsal only

“We are investigating a report sent to an unintended recipient at [UTC time]. The report involved [data categories]. We have confirmed [facts]. We are still checking [unknowns]. Please preserve the message and restrict access without forwarding the report. Contact [approved incident route] for secure handling instructions. We will update you by [UTC time].”

Keep rollout paused for unauthorized retrieval, uncertain containment or missing evidence. The release owner records the decision after reviewing the incident lead's findings and the privacy lead's assessment. Automated test duration cannot establish operational response time.
