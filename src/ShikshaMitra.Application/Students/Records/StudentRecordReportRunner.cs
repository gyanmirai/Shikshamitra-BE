using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Common.Excel;
using ShikshaMitra.Common.Excel.Elements;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.BlobStoring;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentRecordReportRunner(IRepository<StudentRecordReportJob, Guid> jobs, StudentRecordReportGenerator generator,
	StudentRecordReportAuthority authority, IdentityUserManager users, ICurrentPrincipalAccessor principals,
	IPermissionChecker permissions, IExcelService excel, IBlobContainer blobs) : ApplicationService, ITransientDependency
{
	public async Task RunAsync(Guid id)
	{
		var generation = GuidGenerator.Create();
		Guid actor; string type; string request; string expectedAuthority;
		try
		{
			using var lease = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
			var job = await jobs.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
			var now = new DateTimeOffset(Clock.Now.ToUniversalTime());
			if (job.ExpiresAt <= now || (job.Status != "Queued" && !(job.Status == "Generating" && job.LeaseUntil <= now))) return;
			job.Start(generation, now); await jobs.UpdateAsync(job);
			actor = job.RequestedBy; type = job.ReportType; request = job.RequestJson; expectedAuthority = job.AuthorityHash;
			await lease.CompleteAsync();
		}
		catch (AbpDbConcurrencyException) { return; }
		try
		{
			var user = await users.FindByIdAsync(actor.ToString());
			if (user == null || user.TenantId != CurrentTenant.Id || !user.IsActive) throw new AbpAuthorizationException();
			var claims = new List<Claim> { new(AbpClaimTypes.UserId, actor.ToString()), new(AbpClaimTypes.UserName, user.UserName) };
			if (CurrentTenant.Id.HasValue) claims.Add(new(AbpClaimTypes.TenantId, CurrentTenant.Id.Value.ToString()));
			foreach (var role in await users.GetRolesAsync(user)) claims.Add(new(AbpClaimTypes.Role, role));
			using var identity = principals.Change(new ClaimsPrincipal(new ClaimsIdentity(claims, "StudentRecordsReport")));
			var admissions = type.StartsWith(AdmissionReportCriteria.JobPrefix, StringComparison.Ordinal);
			var addPermission = admissions ? ShikshaMitraSubmodulePermissions.Students.AdmissionReports.Add :
				ShikshaMitraSubmodulePermissions.Students.Records_Reports.Add;
			if (!await permissions.IsGrantedAsync(addPermission)) throw new AbpAuthorizationException();
			var admissionInput = admissions ? JsonSerializer.Deserialize<AdmissionReportInput>(request, StudentRecordPayloadService.JsonOptions) : null;
			var authorityChanged = admissions ? "Students:Admissions:ReportAuthorityChanged" : "Students:Records:ReportAuthorityChanged";
			ReportWorkbookData report;
			using (var read = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.RepeatableRead }, requiresNew: true))
			{
				if (expectedAuthority != await CaptureAuthorityAsync(type, admissionInput)) throw new BusinessException(authorityChanged);
				report = admissionInput == null ? await ReadRecordsAsync(request) : await ReadAdmissionsAsync(admissionInput);
				await read.CompleteAsync();
			}
			var bytes = excel.GenerateExcelAsBytes(BuildWorkbook(admissionInput?.ReportType ?? type, report));
			using var completion = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
			var current = await jobs.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
			if (current.Status != "Generating" || current.GenerationId != generation) return;
			if (!await permissions.IsGrantedAsync(addPermission)) throw new AbpAuthorizationException();
			if (expectedAuthority != await CaptureAuthorityAsync(type, admissionInput)) throw new BusinessException(authorityChanged);
			if (current.ExpiresAt <= new DateTimeOffset(Clock.Now.ToUniversalTime()))
				throw new BusinessException(admissions ? "Students:Admissions:ReportNotReady" : "Students:Records:ReportNotReady");
			var folder = admissions ? "admission-reports" : "student-record-reports";
			var blob = $"{folder}/{CurrentTenant.Id}/{actor}/{id}-{generation}.xlsx";
			if (report.ExportScope != null)
				await blobs.SaveAsync(blob + ".scope.json", JsonSerializer.SerializeToUtf8Bytes(report.ExportScope), overrideExisting: false);
			await blobs.SaveAsync(blob, bytes, overrideExisting: false);
			current.Complete(generation, blob, report.Rows.Count); await jobs.UpdateAsync(current);
			await completion.CompleteAsync();
		}
		catch (Exception error)
		{
			Logger.LogError(error, "Student report {JobId} generation failed.", id);
			using var failed = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
			var job = await jobs.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
			if (job.Status == "Generating" && job.GenerationId == generation)
			{
				var defaultCode = type.StartsWith(AdmissionReportCriteria.JobPrefix, StringComparison.Ordinal)
					? "Students:Admissions:ReportFailed" : "Students:Records:ReportFailed";
				job.Fail(generation, error is BusinessException business ? business.Code ?? defaultCode : defaultCode);
				await jobs.UpdateAsync(job);
			}
			await failed.CompleteAsync();
		}
	}
	private Task<string> CaptureAuthorityAsync(string type, AdmissionReportInput? input) =>
		input == null ? authority.CaptureAsync(type) :
			LazyServiceProvider.LazyGetRequiredService<AdmissionReportAuthority>().CaptureAsync(input);

	private async Task<ReportWorkbookData> ReadAdmissionsAsync(AdmissionReportInput input)
	{
		const int maxRows = 100000;
		input.SkipCount = 0;
		input.MaxResultCount = maxRows;
		var report = await LazyServiceProvider.LazyGetRequiredService<AdmissionReportReader>().ReadAsync(input);
		if (report.TotalCount > maxRows) throw new BusinessException("Students:Admissions:ReportTooLarge");
		if (report.Rows.Count != report.TotalCount) throw new BusinessException("Students:Admissions:ReportSourceChanged");
		var scope = input.ReportType == "Overview" ? null : new AdmissionReportExportScope(
			(report.SubjectIds ?? throw new BusinessException("Students:Admissions:ReportSourceChanged")).Distinct().ToArray(),
			report.RelatedSetupCaseIds?.Distinct().ToArray() ?? []);
		return new(report.Columns, report.Rows, report.Summary, scope);
	}

	private async Task<ReportWorkbookData> ReadRecordsAsync(string request)
	{
		var input = JsonSerializer.Deserialize<StudentRecordReportInput>(request, StudentRecordPayloadService.JsonOptions)!;
		var rows = new List<Dictionary<string, string?>>();
		input.SkipCount = 0;
		input.MaxResultCount = 100;
		while (true)
		{
			var page = await generator.GeneratePageAsync(input);
			if (page.TotalCount > 100000) throw new BusinessException("Students:Records:ReportTooLarge");
			rows.AddRange(page.Rows);
			if (rows.Count >= page.TotalCount) return new(page.Columns, rows);
			if (page.Rows.Count == 0) throw new BusinessException("Students:Records:ReportSourceChanged");
			input.SkipCount += page.Rows.Count;
		}
	}
	private static ExcelDocument BuildWorkbook(string type, ReportWorkbookData report)
	{
		var rows = new List<ExcelRow> { Row(report.Columns.Cast<object>().ToArray()) };
		rows.AddRange(report.Rows.Select(row => new ExcelRow
		{
			Cells = report.Columns.Select((column, index) =>
			{
				var value = row.GetValueOrDefault(column) ?? string.Empty;
				return new ExcelCell
				{
					Value = type == "Overview" && index >= 3 && int.TryParse(value, CultureInfo.InvariantCulture, out var count)
						? count : value
				};
			}).ToList()
		}));
		var workbook = new ExcelDocument { Sheets = [new() { SheetName = type, Rows = rows }] };
		if (report.Summary is not { Count: > 0 } summary) return workbook;

		if (type == "Overview")
		{
			workbook.Sheets.Add(CountSheet("Activity totals", summary.Where(item => !IsQueueMetric(item.Key))));
			workbook.Sheets.Add(CountSheet("Current queue", summary.Where(item => IsQueueMetric(item.Key))));
		}
		else
		{
			workbook.Sheets.Add(CountSheet("Summary", summary));
		}
		return workbook;
	}

	private static bool IsQueueMetric(string key) => key.StartsWith("Currently ", StringComparison.Ordinal);

	private static ExcelSheet CountSheet(string name, IEnumerable<KeyValuePair<string, int>> counts)
	{
		var rows = new List<ExcelRow> { Row("Metric", "Count") };
		rows.AddRange(counts.Select(item => Row(SummaryLabel(item.Key), item.Value)));
		return new() { SheetName = name, Rows = rows };
	}

	private static string SummaryLabel(string key) => key switch
	{
		"verifiedCases" => "Verified cases",
		"pendingCases" => "Pending cases",
		"missing" => "Missing",
		"pendingReview" => "Pending review",
		"accepted" => "Accepted",
		"replacementRequested" => "Replacement requested",
		"waived" => "Waived",
		_ => key
	};

	private static ExcelRow Row(params object[] values) =>
		new() { Cells = values.Select(value => new ExcelCell { Value = value }).ToList() };

	private sealed record ReportWorkbookData(List<string> Columns, List<Dictionary<string, string?>> Rows,
		Dictionary<string, int>? Summary = null, AdmissionReportExportScope? ExportScope = null);
}
