using System;
using System.Linq;
using System.Threading.Tasks;
using Autofac;
using Castle.DynamicProxy;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Dashboard;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.SalaryStructure;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Notifications;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR;

[Collection(ApiTestCollection.Name)]
public class HrReadActivation_Tests(ShikshaMitraApiTestFactory factory)
{
	[Theory]
	[InlineData(typeof(IEmployeeApplicationAppService), typeof(EmployeePersonalInfoCreationWorkflow))]
	[InlineData(typeof(ILeaveManagementAppService), typeof(LeaveRequestCreationWorkflow))]
	[InlineData(typeof(ILeavePolicyAppService), typeof(LeavePolicyMutationWorkflow))]
	[InlineData(typeof(IAttendanceImportLogAppService), typeof(AttendanceImportRowsSaveWorkflow))]
	[InlineData(typeof(IAttendanceImportLogAppService), typeof(AttendanceImportDownloadService))]
	[InlineData(typeof(IHrPolicyAssignmentAppService), typeof(HrPolicyAssignmentWorkflow))]
	[InlineData(typeof(IAttendancePolicyAppService), typeof(AttendancePolicyMutationService))]
	[InlineData(typeof(IWorkCalendarPolicyAppService), typeof(WorkCalendarPolicyWorkflow))]
	[InlineData(typeof(IPayrollPolicyAppService), typeof(PayrollPolicyWorkflow))]
	[InlineData(typeof(ITeacherPerformancePilotAppService), typeof(IRepository<TeacherPilotCommandReceipt, Guid>))]
	[InlineData(typeof(ISchoolCpdAppService), typeof(IRepository<SchoolCpdSession, Guid>))]
	[InlineData(typeof(IHRAttendanceDashboardAppService), typeof(EmployeeShiftResolver))]
	[InlineData(typeof(IHrDeliveryAppService), typeof(HrDeliveryRetryService))]
	[InlineData(typeof(IHrNotificationSettingsAppService), typeof(HrNotificationDefaults))]
	[InlineData(typeof(INotificationInboxAppService), typeof(IRepository<LessonPlan, Guid>))]
	[InlineData(typeof(INotificationInboxAppService), typeof(IAttendanceDayRepository))]
	[InlineData(typeof(INotificationInboxAppService), typeof(IStudentLeaveRepository))]
	[InlineData(typeof(INotificationInboxAppService), typeof(StudentNotificationRecordReader))]
	[InlineData(typeof(IDeductionComponentAppService), typeof(DeductionComponentMutationService))]
	[InlineData(typeof(IEsiConfigurationAppService), typeof(EsiStatutoryAppService))]
	[InlineData(typeof(IEsiConfigurationAppService), typeof(EsiConfigurationPeriodGuard))]
	[InlineData(typeof(IEsiStatutoryAppService), typeof(EsiStatutoryPreviewReader))]
	[InlineData(typeof(IEsiStatutoryAppService), typeof(EsiPolicyResolver))]
	[InlineData(typeof(IEsiStatutoryAppService), typeof(IRepository<StatutoryEstablishment, Guid>))]
	[InlineData(typeof(IEsiStatutoryAppService), typeof(IRepository<EmployeeStatutoryEnrollment, Guid>))]
	[InlineData(typeof(IEsiPolicyAppService), typeof(EsiPolicyArchiveDependencyReader))]
	[InlineData(typeof(IEsiPolicyAppService), typeof(EsiConfigurationPeriodGuard))]
	[InlineData(typeof(IPfCoverageAppService), typeof(EsiConfigurationPeriodGuard))]
	[InlineData(typeof(IPfCoverageAppService), typeof(PfEligibilityResolver))]
	[InlineData(typeof(IProvidentFundAppService), typeof(PayrollStatutoryRuleInvalidator))]
	[InlineData(typeof(ISalarySlipAppService), typeof(SalarySlipPdfWorkflow))]
	[InlineData(typeof(IPayslipDocumentAppService), typeof(PayslipCommandReceipts))]
	[InlineData(typeof(IPayslipDeliveryAppService), typeof(PayslipIssuanceService))]
	[InlineData(typeof(ISalaryTemplateAppService), typeof(SalaryTemplateCalculationService))]
	[InlineData(typeof(ISalaryPaymentAppService), typeof(EmployeeBankAudit))]
	[InlineData(typeof(ICompensationRevisionAppService), typeof(PayrollSnapshotReviewInvalidator))]
	[InlineData(typeof(IEmployeeSalaryStructureAppService), typeof(EmployeeSalaryStructureUpdateWorkflow))]
	public void Read_activation_keeps_interception_without_constructing_unrelated_dependencies(Type contract, Type unrelated)
	{
		using var scope = Without(unrelated);
		var service = scope.Resolve(contract);
		var proxy = Assert.IsAssignableFrom<IProxyTargetAccessor>(service);
		Assert.Contains(typeof(UnitOfWorkInterceptor),
			proxy.GetInterceptors().SelectMany(interceptor => interceptor.GetType().GetGenericArguments()));
	}

	[Fact]
	public async Task Disabled_esi_preview_does_not_resolve_the_payroll_roster_or_calculation_services()
	{
		using var scope = Without(typeof(PayrollScopedEmployeeResolver), typeof(EsiEnrollmentResolver),
			typeof(PayrollCompensationRevisionResolver), typeof(PayrollEsiPolicyCompensationRecalculator));
		using var unit = scope.Resolve<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var preview = await scope.Resolve<EsiStatutoryPreviewReader>().CalculateAsync("12-2026",
			new EsiConfigurationDraftDto { EffectiveMonth = "2026-12", Enabled = false });
		Assert.Empty(preview.Items);
		Assert.True(preview.Summary.CanActivate);
		Assert.Equal("DISABLED", preview.PreviewFingerprint);
		await unit.CompleteAsync();
	}

	[Fact]
	public void Submission_summary_workflow_can_be_activated_without_the_command_receipt_repository()
	{
		using var scope = Without(typeof(IRepository<PayrollCommandReceipt, Guid>));
		scope.Resolve<PayrollSubmissionWorkflow>();
	}

	// Use the actual host registrations. A sentinel catches eager resolution anywhere in the dependency graph.
	private ILifetimeScope Without(params Type[] unrelated) =>
		factory.Services.GetRequiredService<ILifetimeScope>().BeginLifetimeScope(builder =>
		{
			foreach (var dependency in unrelated)
				builder.Register<object>(_ => throw new InvalidOperationException($"Unnecessary dependency: {dependency}")).As(dependency);
		});
}
