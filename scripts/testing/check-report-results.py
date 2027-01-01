"""Require passing student and transport report cases in fresh VSTest result files."""

from pathlib import Path
import sys
import xml.etree.ElementTree as ET


def check(path, required):
    results = ET.parse(path).findall(".//{*}UnitTestResult")
    if any(item.get("outcome") != "Passed" for item in results):
        raise SystemExit(f"{path.name}: a report test failed or was skipped")
    for name, minimum in required.items():
        count = sum(name in item.get("testName", "") for item in results)
        if count < minimum:
            raise SystemExit(f"{path.name}: expected at least {minimum} cases for {name}, got {count}")
    print(f"{path.name}: {len(results)} report tests passed with required coverage")


if __name__ == "__main__":
    directory = Path(sys.argv[1])
    check(directory / "application.trx", {
        "Record_report_release_completed_download": 1,
        "Record_report_release_database_role_removal": 1,
        "Record_report_release_stricter_mask": 1,
        "Record_report_release_expired_completed": 1,
        "Record_report_release_async_runner": 1,
        "Record_report_release_revocation_after_real_workbook": 2,
        "Record_report_release_expiry_after_real_workbook": 1,
        "Student_contact_report_exports_only_visible_primary_phone": 1,
        "Student_list_reports_keep_roll_order": 1,
    })
    check(directory / "http.trx", {
        "HrTableExportApi_Tests.Table_Export_Requires_Source_And_Export_Grants_Throughout": 1,
        "TransportReportWorkspaceApi_Tests.Retention_requires_valid_school_configuration": 1,
        "HrOperationalTableQueryApi_Tests.Typed_Filters_Count": 1,
        "HrOperationalTableQueryApi_Tests.Worker_Denies_Export": 1,
        "HrReportingWorkspaceApi_Tests.Report_View_And_Source_Allow_Reading_But_Not_Export": 1,
        "TransportReportWorkspaceApi_Tests.Approved_catalog": 1,
        "TransportReportWorkspaceApi_Tests.View_only_user": 1,
        "TransportReportWorkspaceApi_Tests.Queue_is_idempotent": 1,
        "TransportReportWorkspaceApi_Tests.Queued_reports_generate_downloadable_files": 2,
        "TransportReportWorkspaceApi_Tests.Legacy_transport_reports": 1,
        "TransportCoreApi_Tests.Transport_Reports_Should": 1,
        "Teacher_register_download": 1,
        "View_only_attendance_staff_cannot_queue": 1,
        "Queued_attendance_export_generates_downloadable_file": 2,
        "Enhanced_attendance_reports_share_filtered_preview": 1,
        "Report_view_alone_cannot_collect_files": 3,
        "Admission_report_view_only_staff_can_preview": 1,
        "Admission_report_view_cannot_generate": 1,
        "Admission_source_access_alone_cannot_open": 1,
        "Report_permissions_match_at_both_boundaries": 1,
    })
