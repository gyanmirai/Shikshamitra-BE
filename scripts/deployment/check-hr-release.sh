#!/usr/bin/env bash
set -euo pipefail

# Only create fresh databases. Existing databases are never reused or reset.
[[ ${PGHOST:?} == 127.0.0.1 ]] || { echo 'Use a disposable loopback PostgreSQL instance.' >&2; exit 1; }
: "${PGUSER:?}" "${PGPASSWORD:?}"
suffix=$(date +%s)_$$
for name in preview workflow close sections combined slips; do
    createdb --maintenance-db=postgres "payroll_tests_${name}_$suffix"
done
createdb --maintenance-db=postgres "smtp_startup_tests_$suffix"
connection="Host=$PGHOST;Port=${PGPORT:-5432};Username=$PGUSER;Password=$PGPASSWORD"
export PAYROLL_TEST_POSTGRES="$connection;Database=payroll_tests_preview_$suffix"
export PAYROLL_WORKFLOW_TEST_POSTGRES="$connection;Database=payroll_tests_workflow_$suffix"
export PAYROLL_REGISTRATION_TEST_POSTGRES="$connection;Database=payroll_tests_close_$suffix"

export PAYROLL_COMBINED_TEST_POSTGRES="$connection;Database=payroll_tests_combined_$suffix"
export PAYROLL_SECTION_REVIEW_TEST_POSTGRES="$connection;Database=payroll_tests_sections_$suffix"
export PAYROLL_PAYSLIP_DIRECT_GUARD_TEST_POSTGRES="$connection;Database=payroll_tests_slips_$suffix"
export SMTP_STARTUP_TEST_POSTGRES="$connection;Database=smtp_startup_tests_$suffix"

results=$(mktemp -d)
check_suites() {
    local project=$1 report=$2
    shift 2
    local filter=""
    for suite in "$@"; do
        filter+="${filter:+|}FullyQualifiedName~$suite"
    done
    dotnet test "test/ShikshaMitra.$project.Tests" -c Release --no-build \
        --filter "$filter" --results-directory "$results" --logger "trx;LogFileName=$report.trx"
    python3 - "$results/$report.trx" "$@" <<'PY'
import sys
import xml.etree.ElementTree as ET

tests = ET.parse(sys.argv[1]).findall(".//{*}UnitTestResult")
for suite in sys.argv[2:]:
    if not any(suite in test.get("testName", "") for test in tests):
        sys.exit(f"No results for {suite}")
if any(test.get("outcome") != "Passed" for test in tests):
    sys.exit(f"Skipped or unsuccessful tests in {sys.argv[1]}")
PY
}

check_suites Application calculations AttendanceRegisterAdjustmentMapper_Tests PayrollRunItemPreview_Tests \
    Update_Preview_Hash_Should_Expire_When_Linked_Slip_Status_Changes
check_suites HttpApi authorization HrMaintainabilityGuard_Tests EmployeeOptionsApi_Tests \
    EmployeeOnboardingPermissionApi_Tests AttendanceImportApi_Tests TakeAttendanceApi_Tests \
    AppraisalApi_Tests.Grants_are_distinct CompensationRevisionApi_Tests.Compensation_permissions_should \
    PayrollSectionReviewerApi_Tests
check_suites HttpApi smtp-startup SmtpStartupConcurrency_Tests
check_suites HttpApi sections PayrollSectionReviewPostgres_Tests PayrollCombinedPostgres_Tests
check_suites HttpApi slips PayslipDirectGuard_Tests
check_suites HttpApi workflow RunPayrollApi_Tests
check_suites HttpApi close PayrollCloseReconciliation_Tests
check_suites HttpApi preview PayrollPreviewPostgres_Tests
