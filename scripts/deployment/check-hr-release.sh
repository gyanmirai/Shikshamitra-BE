#!/usr/bin/env bash
set -euo pipefail

# Only create fresh databases. Existing databases are never reused or reset.
[[ ${PGHOST:?} == 127.0.0.1 ]] || { echo 'Use a disposable loopback PostgreSQL instance.' >&2; exit 1; }
: "${PGUSER:?}" "${PGPASSWORD:?}"
suffix=$(date +%s)_$$
for name in preview workflow close sections combined slips payments corrections leave staff rehire notifications onboarding encashment mixed correction_read continuity esi approvals; do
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

export PAYROLL_SALARY_PAYMENT_TEST_POSTGRES="$connection;Database=payroll_tests_payments_$suffix"
export PAYROLL_CORRECTION_AMOUNTS_TEST_POSTGRES="$connection;Database=payroll_tests_corrections_$suffix"
export HR_NOTIFICATION_TEST_POSTGRES="$connection;Database=payroll_tests_notifications_$suffix"
createdb --maintenance-db=postgres "reporting_tests_$suffix"
export HR_REPORTING_TEST_POSTGRES="$connection;Database=reporting_tests_$suffix"
for month in 02 03 08 09; do
    database="payroll_tests_boundary_${month}_$suffix"
    createdb --maintenance-db=postgres "$database"
    export "PAYROLL_SETTLEMENT_BOUNDARY_${month}_TEST_POSTGRES=$connection;Database=$database"
done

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

check_suites Application calculations NotificationSourceRegistration_Tests NotificationSourceActivation_Tests SalaryPaymentRules_Tests HrNotificationCatalogue_Tests.Transactional_capture_and_shared_delivery \
    AttendanceRegisterAdjustmentMapper_Tests PayrollRunItemPreview_Tests \
    Update_Preview_Hash_Should_Expire_When_Linked_Slip_Status_Changes
# Bug6564 uses the dedicated Family Finance PostgreSQL harness. Run it separately as documented.
check_suites Application staff-workflows EmployeeWorkAssignmentValidator_Tests \
    EmployeeApplicationAppService_Tests.CreateAsync EmployeeApplicationAppService_Tests.Finaliz \
    EmployeeApplicationAppService_Tests.Get EmployeeApplicationAppService_Tests.Invite \
    EmployeeApplicationAppService_Tests.Missing EmployeeApplicationAppService_Tests.Public \
    EmployeeApplicationAppService_Tests.RegenerateLinkAsync EmployeeApplicationAppService_Tests.School \
    EmployeeApplicationAppService_Tests.SubmitPublicAsync \
    EmployeeApplicationListQuery_Tests EmployeeOnboardingAcademicScopeAssigner_Tests EmployeeApplicationUploadPolicy_Tests \
    LeaveYearEndSettlementWorkflow_Tests EmployeePayrollComponentAmountPlanner_Tests SalaryDocumentAndVariance_Tests \
    SalaryTemplateCalculator_Tests SalaryTemplateComposerAppService_Tests SalarySlipAppService_Tests
check_suites HttpApi contracts HrWorkflowOwnership_Tests SalaryPaymentContract_Tests PayrollComponentEvidence_Tests \
    EmployeeApplicationPublicApi_Tests PublicEmployeeApplicationLogProtection_Tests LeaveYearEndSettlementPreviewWorker_Tests \
    PayslipCorrectionCalculation_Tests PayslipCorrectionLines_Tests PayslipSettlementProjection_Tests EsiHistoricalConfigurationApi_Tests.June_initial_setup
check_suites HttpApi authorization OpenIddictCertificateStore_Tests HrMaintainabilityGuard_Tests EmployeeOptionsApi_Tests \
    EmployeeOnboardingPermissionApi_Tests AttendanceImportApi_Tests TakeAttendanceApi_Tests \
    AppraisalApi_Tests.Grants_are_distinct CompensationRevisionApi_Tests.Compensation_permissions_should \
    PayrollSectionReviewerApi_Tests HrEndpointContractSnapshotGuard_Tests HrPayrollFinanceBoundary_Tests \
    HRDashboardApi_Tests.Payroll_Overview \
    HrReportingWorkspaceApi_Tests.Revoking_Source_Access HrTableExportApi_Tests.Another_User_Or_Tenant \
    HrTableExportApi_Tests.Legacy_ICard_Export HrTableExportApi_Tests.Role_Claims_Should_Not_Override
# The startup fixture opens Npgsql before the API configures its process-wide timestamp mapping.
# Keep it in a separate test host so running it first cannot change payroll's date handling.
check_suites HttpApi smtp-startup SmtpStartupConcurrency_Tests
check_suites HttpApi sections PayrollSectionReviewPostgres_Tests PayrollCombinedPostgres_Tests
check_suites HttpApi slips PayslipDirectGuard_Tests
check_suites HttpApi workflow RunPayrollApi_Tests
check_suites HttpApi close PayrollCloseReconciliation_Tests HrReportingPostgres_Tests.Payroll_Registers_Should_Reconcile
check_suites HttpApi preview PayrollPreviewPostgres_Tests
check_suites HttpApi payments SalaryPaymentPostgres_Tests PayslipCorrectionAmounts_Tests
check_suites HttpApi settlement PayslipSettlementBoundary_Tests
# Each independent fixture needs a fresh school even when it uses the same connection variable.
PAYROLL_TEST_POSTGRES="$connection;Database=payroll_tests_leave_$suffix" \
    check_suites HttpApi leave LeaveRequestConcurrencyPostgres_Tests HrNotificationDeliveryApi_Tests.First_leave
PAYROLL_TEST_POSTGRES="$connection;Database=payroll_tests_staff_$suffix" \
    check_suites HttpApi staff EmployeeIntegrityPostgres_Tests
PAYROLL_TEST_POSTGRES="$connection;Database=payroll_tests_rehire_$suffix" \
    check_suites HttpApi rehire EmployeeRehirePostgres_Tests
PAYROLL_TEST_POSTGRES="$connection;Database=payroll_tests_onboarding_$suffix" \
    check_suites HttpApi onboarding EmployeeApplicationFinalizationPostgres_Tests
PAYROLL_WORKFLOW_TEST_POSTGRES="$connection;Database=payroll_tests_encashment_$suffix" \
    check_suites HttpApi encashment LeaveEncashmentPayroll_Tests
PAYROLL_REGISTRATION_TEST_POSTGRES="$connection;Database=payroll_tests_mixed_$suffix" \
    check_suites HttpApi mixed PayrollMixedClose_Tests
PAYROLL_PAYSLIP_CORRECTION_READ_TEST_POSTGRES="$connection;Database=payroll_tests_correction_read_$suffix" \
    check_suites HttpApi correction-read PayslipCorrectionReadOrder_Tests
PAYROLL_TEST_POSTGRES="$connection;Database=payroll_tests_continuity_$suffix" \
    check_suites HttpApi continuity EsiContinuityInvalidationPostgres_Tests
PAYROLL_REGISTRATION_TEST_POSTGRES="$connection;Database=payroll_tests_esi_$suffix" \
    check_suites HttpApi esi EsiPayrollWorkflowApi_Tests
PAYROLL_APPROVAL_TEST_POSTGRES="$connection;Database=payroll_tests_approvals_$suffix" \
    check_suites HttpApi approvals PayrollApprovalPostgres_Tests
