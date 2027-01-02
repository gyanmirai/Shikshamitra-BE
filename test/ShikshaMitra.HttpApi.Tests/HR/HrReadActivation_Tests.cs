using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autofac;
using Castle.DynamicProxy;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Controllers.HR.Payroll;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Dashboard;
using ShikshaMitra.HR.Employees;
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
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Notifications;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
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
	[InlineData(typeof(IHRDashboardAppService), typeof(IRepository<PayrollPolicy, Guid>))]
	[InlineData(typeof(IHRDashboardAppService), typeof(IRepository<WorkCalendarPolicy, Guid>))]
	[InlineData(typeof(IHRDashboardAppService), typeof(IRepository<EmployeeApplication, Guid>))]
	[InlineData(typeof(IAttendanceRegisterAppService), typeof(IRepository<EducationMediumStage, Guid>))]
	[InlineData(typeof(IAttendanceRegisterAppService), typeof(HrUserScopeAccessService))]
	[InlineData(typeof(IAttendanceRegisterAppService), typeof(HrEmployeeScopeQueryService))]
	[InlineData(typeof(ITakeAttendanceAppService), typeof(TakeAttendanceSaveWorkflow))]
	[InlineData(typeof(ITakeAttendanceAppService), typeof(HrPolicyResolver))]
	[InlineData(typeof(Setup.IHrSetupReadinessAppService), typeof(Setup.HrSetupPolicyReadinessReader))]
	[InlineData(typeof(Setup.IHrSetupReadinessAppService), typeof(Setup.HrSetupPayrollReadinessReader))]
	[InlineData(typeof(IHrDeliveryAppService), typeof(HrDeliveryRetryService))]
	[InlineData(typeof(IHrNotificationSettingsAppService), typeof(HrNotificationDefaults))]
	[InlineData(typeof(INotificationInboxAppService), typeof(IRepository<LessonPlan, Guid>))]
	[InlineData(typeof(INotificationInboxAppService), typeof(IAttendanceDayRepository))]
	[InlineData(typeof(INotificationInboxAppService), typeof(IStudentLeaveRepository))]
	[InlineData(typeof(INotificationInboxAppService), typeof(StudentNotificationRecordReader))]
	[InlineData(typeof(IDeductionComponentAppService), typeof(DeductionComponentMutationService))]
	[InlineData(typeof(IEarningComponentAppService), typeof(EarningComponentMutationService))]
	[InlineData(typeof(IProfessionalTaxAppService), typeof(PayrollStatutoryRuleInvalidator))]
	[InlineData(typeof(IProfessionalTaxAppService), typeof(IPayrollInputRevisionStore))]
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
	[InlineData(typeof(IPayslipSettingsAppService), typeof(IPayrollInputRevisionStore))]
	[InlineData(typeof(IPayslipSettingsAppService), typeof(SalarySlipAccessService))]
	[InlineData(typeof(IPayslipSettingsAppService), typeof(PayslipLogoService))]
	[InlineData(typeof(IPayslipSettingsAppService), typeof(PayslipPdfService))]
	[InlineData(typeof(IPayslipSettingsAppService), typeof(ShikshaMitra.TenantSettings.SchoolIdentity.SchoolIdentityDocumentService))]
	[InlineData(typeof(IPayslipDeliveryAppService), typeof(PayslipIssuanceService))]
	[InlineData(typeof(ISalaryTemplateAppService), typeof(SalaryTemplateCalculationService))]
	[InlineData(typeof(ISalaryTemplateAppService), typeof(IRepository<SalaryStructureTemplate, Guid>))]
	[InlineData(typeof(ISalaryTemplateAppService), typeof(IRepository<SalaryStructureTemplateVersion, Guid>))]
	[InlineData(typeof(ISalaryTemplateReadStore), typeof(IRepository<SalaryStructureTemplate, Guid>))]
	[InlineData(typeof(ISalaryPaymentAppService), typeof(EmployeeBankAudit))]
	[InlineData(typeof(ICompensationRevisionAppService), typeof(PayrollSnapshotReviewInvalidator))]
	[InlineData(typeof(ICompensationRevisionAppService), typeof(SalaryTemplateEsiContextResolver))]
	[InlineData(typeof(IEmployeeStatusAppService), typeof(SalaryTemplateEsiContextResolver))]
	[InlineData(typeof(IEmployeeStatusAppService), typeof(EmployeeExitRecorder))]
	[InlineData(typeof(IEmployeeStatusAppService), typeof(EmployeeAccountExit))]
	[InlineData(typeof(IEmployeeStatusAppService), typeof(EmployeeManager))]
	[InlineData(typeof(IEmployeeStatusAppService), typeof(EmployeeLifecycleLock))]
	[InlineData(typeof(IEmployeeStatusAppService), typeof(ShikshaMitra.Library.Clearance.LibraryStaffClearanceReader))]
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
	public async Task Template_lists_and_catalog_keep_tenant_filters_without_activating_crud_or_employee_services()
	{
		using var scope = Without(typeof(IRepository<SalaryStructureTemplate, Guid>),
			typeof(IRepository<SalaryStructureTemplateVersion, Guid>), typeof(IEmployeeAuthorizationService),
			typeof(IPayrollInputRevisionStore), typeof(IEarningComponentRepository), typeof(IDeductionComponentRepository));
		var tenant = scope.Resolve<ICurrentTenant>();
		using var school = tenant.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var controller = scope.Resolve<SalaryTemplateController>();
		var catalog = await controller.GetComponentCatalogAsync();
		Assert.Contains(catalog.Items, item => item.LineKind == "EARNING");
		Assert.Contains(catalog.Items, item => item.LineKind == "DEDUCTION");
		Assert.NotEmpty((await controller.GetListAsync()).Items);
		using (tenant.Change(Guid.NewGuid()))
		{
			Assert.Empty((await controller.GetComponentCatalogAsync()).Items);
			Assert.Empty((await controller.GetListAsync()).Items);
			Assert.Empty((await controller.GetActiveListAsync()).Items);
		}
	}

	[Fact]
	public async Task Employee_calculation_still_checks_scope_before_calling_the_template_service()
	{
		var employeeId = Guid.NewGuid();
		var access = Substitute.For<IEmployeeAuthorizationService>();
		access.CheckEmployeeScopeAccessAsync(employeeId).Returns(Task.FromException(new AbpAuthorizationException()));
		var service = Substitute.For<ISalaryTemplateAppService>();
		var controller = new SalaryTemplateController(service, new Lazy<IEmployeeAuthorizationService>(() => access));

		await Assert.ThrowsAsync<AbpAuthorizationException>(() =>
			controller.CalculateAsync(Guid.NewGuid(), new CalculateSalaryTemplateRequestDto { EmployeeId = employeeId }));
		await access.Received(1).CheckEmployeeScopeAccessAsync(employeeId);
		Assert.Empty(service.ReceivedCalls());
	}

	[Fact]
	public async Task Template_reads_observe_request_cancellation()
	{
		var cancellation = Substitute.For<ICancellationTokenProvider>();
		cancellation.Token.Returns(new CancellationToken(canceled: true));
		using var scope = factory.Services.GetRequiredService<ILifetimeScope>().BeginLifetimeScope(builder =>
			builder.RegisterInstance(cancellation).As<ICancellationTokenProvider>());
		var store = scope.Resolve<ISalaryTemplateReadStore>();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetListAsync(activeOnly: false));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetComponentsAsync("excluded"));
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
	public void Empty_submission_summary_does_not_activate_detail_or_issuance_services()
	{
		using var scope = Without(typeof(PayrollSubmissionReader), typeof(IPayrollInputRevisionStore),
			typeof(IRepository<PayrollSubmissionEmployee, Guid>));
		scope.Resolve<PayrollSubmissionHistory>();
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
