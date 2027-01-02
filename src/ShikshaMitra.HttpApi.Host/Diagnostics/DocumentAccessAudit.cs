using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.Controllers.HR.Employees;
using ShikshaMitra.Controllers.HR.Payroll.SalarySlips;
using ShikshaMitra.Controllers.TenantSettings;
using ShikshaMitra.HttpApi.Controllers.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Diagnostics;

public sealed class DocumentAccessAudit : AuditLogContributor
{
	private static readonly Dictionary<string, string> Downloads = new(StringComparer.Ordinal)
	{
		[typeof(SchoolDocumentsController).FullName!] = nameof(SchoolDocumentsController.FileAsync),
		[typeof(InstituteReportController).FullName!] = nameof(InstituteReportController.Download),
		[typeof(EmployeeDocumentController).FullName!] = nameof(EmployeeDocumentController.DownloadAsync),
		[typeof(PayslipDocumentController).FullName!] = nameof(PayslipDocumentController.GetPdfAsync),
		[typeof(StudentAdmissionEvidenceController).FullName!] = nameof(StudentAdmissionEvidenceController.DownloadAsync),
		[typeof(AdmissionDocumentVerificationController).FullName!] = nameof(AdmissionDocumentVerificationController.DownloadAsync)
	};

	public static Task<bool> ShouldSaveAsync(AuditLogInfo info) => Task.FromResult(IsDownload(info));

	private static bool IsDownload(AuditLogInfo info)
	{
		if (info.HttpMethod != "GET") return false;
		foreach (var action in info.Actions)
			if (action.ServiceName != null && Downloads.TryGetValue(action.ServiceName, out var method) &&
				action.MethodName == method)
				return true;
		return false;
	}

	public override void PostContribute(AuditLogContributionContext context)
	{
		var info = context.AuditInfo;
		if (!IsDownload(info)) return;
		var query = info.Url?.IndexOf('?') ?? -1;
		if (query >= 0) info.Url = info.Url![..query];
		foreach (var action in info.Actions)
			action.Parameters = "{}";
	}
}
