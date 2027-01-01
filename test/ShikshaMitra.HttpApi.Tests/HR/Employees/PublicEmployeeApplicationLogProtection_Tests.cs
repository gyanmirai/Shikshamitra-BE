using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ShikshaMitra.Controllers.HR.Employees;
using ShikshaMitra.Controllers.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.HR.Employees.Onboarding;
using Shouldly;
using Volo.Abp.Auditing;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public class PublicEmployeeApplicationLogProtection_Tests
{
	[Fact]
	public void Authentication_logs_keep_failure_reasons_without_identifiers_or_codes()
	{
		var sink = new RecordingSink();
		using var logger = new LoggerConfiguration()
			.Filter.With<AuthenticationLogProtection>()
			.Enrich.With<AuthenticationLogProtection>()
			.WriteTo.Sink(sink)
			.CreateLogger();

		logger.Warning("Failed username {username}, id {Id}, reason {Reason}", "private-name", "private-id", "locked");
		logger.ForContext("RequestPath", "/connect/token")
			.ForContext("QueryString", "?private-data")
			.Information("Rejected {UserId} {RecoveryCode} {TwoFactorCode} {access_token}",
				"private-user", "private-recovery", "private-factor", "private-access");
		logger.Information("Job {Id}", "job-42");
		logger.Warning("The user is not active therefore cannot login! (username: private-name, id:private-id)");
		sink.Events.Count.ShouldBe(3);

		sink.Events[0].RenderMessage().ShouldContain("locked");
		sink.Events[0].RenderMessage().ShouldNotContain("private");
		sink.Events[1].RenderMessage().ShouldNotContain("private");
		sink.Events[1].Properties["QueryString"].ShouldBe(new ScalarValue("[redacted]"));
		sink.Events[2].RenderMessage().ShouldContain("job-42");
	}

	[Fact]
	public void Updating_staff_bank_details_redacts_the_whole_action_at_every_boundary()
	{
		using var services = new ServiceCollection().BuildServiceProvider();
		var method = nameof(PayrollController.UpdateProfileDetailsAsync);
		foreach (var type in new[] { typeof(PayrollController), typeof(Payroll.IEmployeePayrollAppService), typeof(Payroll.EmployeePayrollAppService) })
		{
			var action = new AuditLogActionInfo
			{
				ServiceName = type.FullName!, MethodName = method, Parameters = """{"request":{"bankDetails":{"accountNumber":"synthetic"}}}"""
			};
			var audit = new AuditLogInfo { Actions = [action] };
			new PublicEmployeeApplicationLogProtection().PostContribute(new AuditLogContributionContext(services, audit));
			action.Parameters.ShouldBe("{}");
			action.MethodName.ShouldBe(method);
		}
	}

	[Theory]
	[InlineData(typeof(CreateSalaryBankSheetDto), nameof(CreateSalaryBankSheetDto.BankRevisions))]
	[InlineData(typeof(RecordSalaryPaymentsDto), nameof(RecordSalaryPaymentsDto.Reference))]
	[InlineData(typeof(RecordPayslipPaymentDto), nameof(RecordPayslipPaymentDto.Reference))]
	[InlineData(typeof(OpenSalaryPaymentExceptionDto), nameof(OpenSalaryPaymentExceptionDto.Reason))]
	[InlineData(typeof(ResolveSalaryPaymentExceptionDto), nameof(ResolveSalaryPaymentExceptionDto.ResolutionNote))]
	[InlineData(typeof(ResolveSalaryPaymentExceptionDto), nameof(ResolveSalaryPaymentExceptionDto.Reference))]
	[InlineData(typeof(SalarySlip), nameof(SalarySlip.PaymentReference))]
	public void Sensitive_payment_fields_are_excluded_from_framework_audits(System.Type type, string property) =>
		type.GetProperty(property)!.IsDefined(typeof(DisableAuditingAttribute), inherit: true).ShouldBeTrue();

	[Theory]
	[InlineData(nameof(RunPayrollController.CreateAdjustmentAsync))]
	[InlineData(nameof(RunPayrollController.UpdateAdjustmentAsync))]
	public void Salary_tax_inputs_are_removed_from_adjustment_audits(string method)
	{
		using var services = new ServiceCollection().BuildServiceProvider();
		foreach (var type in new[] { typeof(RunPayrollController), typeof(IRunPayrollAppService), typeof(RunPayrollAppService), typeof(PayrollAdjustmentAppWorkflow) })
		{
			var action = new AuditLogActionInfo
			{
				ServiceName = type.FullName!, MethodName = method,
				Parameters = """{"request":{"salaryTds":{"annualSalary":1675000,"priorWithholding":24800}}}"""
			};
			var audit = new AuditLogInfo { Actions = [action] };
			new PublicEmployeeApplicationLogProtection().PostContribute(new AuditLogContributionContext(services, audit));
			action.Parameters.ShouldBe("{}");
			action.MethodName.ShouldBe(method);
		}
	}

	[Theory]
	[InlineData("/api/public/employee-applications/candidate-secret", "/api/public/employee-applications/{token}")]
	[InlineData("/API/PUBLIC/EMPLOYEE-APPLICATIONS/candidate-secret/submit", "/api/public/employee-applications/{token}/submit")]
	public void Request_log_keeps_the_event_but_redacts_the_invitation_path(string requestPath, string safePath)
	{
		var sink = new RecordingSink();
		using var logger = new LoggerConfiguration()
			.Enrich.With<PublicEmployeeApplicationLogProtection>()
			.WriteTo.Sink(sink)
			.CreateLogger();

		logger.ForContext("RequestPath", requestPath)
			.Information("Request {Path}{QueryString} returned {StatusCode}", requestPath, "?value=candidate-secret", 200);
		logger.Information("Staff request {Path}{QueryString}", "/api/employees/options", "?page=1");

		sink.Events[0].RenderMessage().ShouldNotContain("candidate-secret");
		sink.Events[0].Properties["RequestPath"].ShouldBe(new ScalarValue(safePath));
		sink.Events[0].Properties["StatusCode"].ShouldBe(new ScalarValue(200));
		sink.Events[1].RenderMessage().ShouldContain("/api/employees/options");
		sink.Events[1].RenderMessage().ShouldContain("?page=1");
	}

	[Fact]
	public void Audits_preserve_public_request_and_action_evidence_without_the_invitation_token()
	{
		var audit = new AuditLogInfo
		{
			Url = "/api/public/employee-applications/candidate-secret/submit?value=candidate-secret",
			HttpMethod = "POST",
			Actions =
			[
				new AuditLogActionInfo
				{
					ServiceName = typeof(EmployeeApplicationAppService).FullName!,
					MethodName = nameof(EmployeeApplicationAppService.SubmitPublicAsync),
					Parameters = """{"token":"candidate-secret","input":{"firstName":"Maya"}}"""
				},
				new AuditLogActionInfo
				{
					ServiceName = typeof(PublicEmployeeApplicationController).FullName!,
					MethodName = nameof(PublicEmployeeApplicationController.SubmitAsync),
					Parameters = """{"token":"candidate-secret"}"""
				}
			]
		};
		using var services = new ServiceCollection().BuildServiceProvider();

		new PublicEmployeeApplicationLogProtection().PostContribute(new AuditLogContributionContext(services, audit));

		audit.Url.ShouldBe("/api/public/employee-applications/{token}/submit");
		audit.HttpMethod.ShouldBe("POST");
		audit.Actions.Count.ShouldBe(2);
		audit.Actions[0].Parameters.ShouldBe("{}");
		audit.Actions[1].Parameters.ShouldBe("{}");
	}

	[Fact]
	public void Sensitive_staff_actions_keep_audit_metadata_without_serialized_arguments()
	{
		var audit = new AuditLogInfo
		{
			Actions =
			[
				new AuditLogActionInfo
				{
					ServiceName = typeof(PersonalInfoController).FullName!,
					MethodName = nameof(PersonalInfoController.CreateAsync),
					Parameters = """{"request":{"data":"serialized personal info"}}"""
				},
				new AuditLogActionInfo
				{
					ServiceName = typeof(Payroll.EmployeePayrollAppService).FullName!,
					MethodName = nameof(Payroll.EmployeePayrollAppService.UpdatePayrollContractAsync),
					Parameters = """{"input":{"bankDetails":{"accountNumber":"sensitive"}}}"""
				},
				new AuditLogActionInfo
				{
					ServiceName = typeof(EmployeeApplicationController).FullName!,
					MethodName = nameof(EmployeeApplicationController.FinalizeAsync),
					Parameters = "malformed data"
				}
			]
		};
		using var services = new ServiceCollection().BuildServiceProvider();
		new PublicEmployeeApplicationLogProtection().PostContribute(new AuditLogContributionContext(services, audit));
		audit.Actions.Count.ShouldBe(3);
		audit.Actions.ShouldAllBe(action => action.Parameters == "{}");
	}

	private sealed class RecordingSink : ILogEventSink
	{
		public List<LogEvent> Events { get; } = [];

		public void Emit(LogEvent logEvent) => Events.Add(logEvent);
	}
}
