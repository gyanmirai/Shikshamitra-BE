using System;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Controllers.HR.Employees;
using ShikshaMitra.Controllers.HR.Payroll.SalarySlips;
using ShikshaMitra.Controllers.TenantSettings;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.HttpApi.Controllers.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Volo.Abp.Auditing;
using Xunit;

namespace ShikshaMitra.Middleware;

public sealed class DocumentAccessAudit_Tests
{
	[Theory]
	[InlineData(typeof(SchoolDocumentsController), "FileAsync")]
	[InlineData(typeof(InstituteReportController), "Download")]
	[InlineData(typeof(EmployeeDocumentController), "DownloadAsync")]
	[InlineData(typeof(PayslipDocumentController), "GetPdfAsync")]
	[InlineData(typeof(StudentAdmissionEvidenceController), "DownloadAsync")]
	[InlineData(typeof(AdmissionDocumentVerificationController), "DownloadAsync")]
	public async Task Download_actions_keep_context_without_payloads(Type controller, string method)
	{
		controller.GetMethod(method)!.GetCustomAttribute<AuditedAttribute>().ShouldNotBeNull();
		var audit = new AuditLogInfo
		{
			HttpMethod = "GET", Url = "/api/synthetic/file?private=value",
			Actions = [
				new AuditLogActionInfo { ServiceName = controller.FullName!, MethodName = method, Parameters = "private" },
				new AuditLogActionInfo { ServiceName = "Nested", MethodName = "Read", Parameters = "private" }
			]
		};
		(await DocumentAccessAudit.ShouldSaveAsync(audit)).ShouldBeTrue();
		using var services = new ServiceCollection().BuildServiceProvider();
		new DocumentAccessAudit().PostContribute(new AuditLogContributionContext(services, audit));
		audit.Url.ShouldBe("/api/synthetic/file");
		audit.Actions.ShouldAllBe(action => action.Parameters == "{}");
		audit.Actions[0].MethodName.ShouldBe(method);
		audit.HttpMethod = "POST";
		(await DocumentAccessAudit.ShouldSaveAsync(audit)).ShouldBeFalse();
		audit.HttpMethod = "GET";
		audit.Actions[0].MethodName = "ListAsync";
		(await DocumentAccessAudit.ShouldSaveAsync(audit)).ShouldBeFalse();
	}
}
