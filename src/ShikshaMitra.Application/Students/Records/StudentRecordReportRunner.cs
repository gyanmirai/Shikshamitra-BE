using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Academic.Reports;
using ShikshaMitra.Common;
using ShikshaMitra.Common.Excel;
using ShikshaMitra.Common.Excel.Elements;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Attendance;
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
			var started = job.TryStart(generation, now); await jobs.UpdateAsync(job);
			if (!started) { await lease.CompleteAsync(); return; }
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
			var attendance = type.StartsWith(AttendanceRegisterExportService.JobPrefix, StringComparison.Ordinal);
			var addPermission = attendance ? ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.Add
				: admissions ? ShikshaMitraSubmodulePermissions.Students.AdmissionReports.Add : ShikshaMitraSubmodulePermissions.Students.Records_Reports.Add;
			await EnsurePermissionAsync(addPermission, attendance);
			var attendanceExports = attendance ? LazyServiceProvider.LazyGetRequiredService<AttendanceRegisterExportService>() : null;
			var attendanceInput = attendance ? JsonSerializer.Deserialize<AttendanceRegisterExportInput>(request, StudentRecordPayloadService.JsonOptions)! : null;
			var admissionInput = admissions ? JsonSerializer.Deserialize<AdmissionReportInput>(request, StudentRecordPayloadService.JsonOptions) : null;
			var recordsInput = !attendance && !admissions ? JsonSerializer.Deserialize<StudentRecordReportInput>(request, StudentRecordPayloadService.JsonOptions)! : null;
			var isPdf = recordsInput != null
				? StudentRecordReportFormats.Resolve(type, recordsInput.Format) == StudentRecordReportFormats.Pdf
				: attendance ? attendanceInput!.Format == AttendanceRegisterExportService.Pdf : admissionInput?.Format == AdmissionReportCriteria.PdfFormat;
			var authorityChanged = attendance ? AttendanceRegisterExportService.AuthorityChanged
				: admissions ? "Students:Admissions:ReportAuthorityChanged" : "Students:Records:ReportAuthorityChanged";
			Task<string> CaptureAsync() => attendanceExports != null ? attendanceExports.CaptureAsync(attendanceInput!) : CaptureAuthorityAsync(type, admissionInput);
			ReportWorkbookData? report = null;
			AttendanceExportData? attendanceRows = null;
			AcademicReportPreviewDto? attendanceBranding = null;
			using (var read = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.RepeatableRead }, requiresNew: true))
			{
				if (expectedAuthority != await CaptureAsync()) throw new BusinessException(authorityChanged);
				if (attendanceExports != null)
				{
					attendanceRows = await attendanceExports.ReadAsync(attendanceInput!);
					if (isPdf) attendanceBranding = await attendanceExports.PreparePdfAsync(attendanceInput!);
				}
				else report = admissionInput == null ? await ReadRecordsAsync(recordsInput!, isPdf) : await ReadAdmissionsAsync(admissionInput);
				await read.CompleteAsync();
			}
			var bytes = attendanceExports != null ? attendanceExports.Render(attendanceInput!, attendanceRows!, attendanceBranding)
				: await RenderFileAsync(type, admissionInput, report!, isPdf);
			using var completion = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
			var current = await jobs.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
			if (current.Status != "Generating" || current.GenerationId != generation) return;
			await EnsurePermissionAsync(addPermission, attendance);
			if (expectedAuthority != await CaptureAsync()) throw new BusinessException(authorityChanged);
			if (current.ExpiresAt <= new DateTimeOffset(Clock.Now.ToUniversalTime()))
				throw new BusinessException(attendance ? AttendanceRegisterExportService.NotReady
					: admissions ? "Students:Admissions:ReportNotReady" : "Students:Records:ReportNotReady");
			var folder = attendance ? "attendance-reports" : admissions ? "admission-reports" : "student-record-reports";
			var extension = isPdf ? "pdf" : "xlsx";
			var blob = $"{folder}/{CurrentTenant.Id}/{actor}/{id}-{generation}.{extension}";
			if (attendanceExports != null)
			{
				var subjects = attendanceRows!.Subjects;
				await attendanceExports.EnsureSubjectsAsync(attendanceInput!, subjects);
				await blobs.SaveAsync(blob + ".scope.json", JsonSerializer.SerializeToUtf8Bytes(subjects), overrideExisting: false);
			}
			if (report?.ExportScope != null)
				await blobs.SaveAsync(blob + ".scope.json", JsonSerializer.SerializeToUtf8Bytes(report.ExportScope), overrideExisting: false);
			if (report?.NamedScope is { } namedScope)
			{
				var guard = LazyServiceProvider.LazyGetRequiredService<StudentListReportExportScopeGuard>();
				await guard.EnsureAsync(namedScope.Request, namedScope.Subjects);
				await blobs.SaveAsync(StudentListReportExportScopeGuard.ScopeBlobName(blob),
					JsonSerializer.SerializeToUtf8Bytes(namedScope.Subjects, StudentRecordPayloadService.JsonOptions), overrideExisting: false);
			}
			await blobs.SaveAsync(blob, bytes, overrideExisting: false);
			current.Complete(generation, blob, attendanceRows?.Rows.Count ?? report!.Rows.Count); await jobs.UpdateAsync(current);
			await LazyServiceProvider.LazyGetRequiredService<StudentReportExportAudit>().GeneratedAsync(current, isPdf);
			await completion.CompleteAsync();
		}
		catch (Exception error)
		{
			Logger.LogError(error, "Student report {JobId} generation failed.", id);
			using var failed = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
			var job = await jobs.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
			if (job.Status == "Generating" && job.GenerationId == generation)
			{
				var defaultCode = type.StartsWith(AttendanceRegisterExportService.JobPrefix, StringComparison.Ordinal) ? AttendanceRegisterExportService.ReportFailed
					: type.StartsWith(AdmissionReportCriteria.JobPrefix, StringComparison.Ordinal) ? "Students:Admissions:ReportFailed" : "Students:Records:ReportFailed";
				job.Fail(generation, error is BusinessException business ? business.Code ?? defaultCode : defaultCode);
				await jobs.UpdateAsync(job);
			}
			await failed.CompleteAsync();
		}
	}

	private async Task EnsurePermissionAsync(string addPermission, bool attendance)
	{
		if (!await permissions.IsGrantedAsync(addPermission) || (attendance &&
			!await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.View)))
			throw new AbpAuthorizationException();
	}

	private Task<string> CaptureAuthorityAsync(string type, AdmissionReportInput? input) =>
		input == null ? authority.CaptureAsync(type) :
			LazyServiceProvider.LazyGetRequiredService<AdmissionReportAuthority>().CaptureAsync(input);

	private Task<byte[]> RenderFileAsync(string type, AdmissionReportInput? admissionInput, ReportWorkbookData report, bool isPdf)
	{
		report = report with { Rows = ReportDateTimeDisplay.FormatRows(report.Rows, report.Columns.Select(column => (column, column))) };
		if (!isPdf)
			return Task.FromResult(excel.GenerateExcelAsBytes(BuildWorkbook(admissionInput?.ReportType ?? type, report, admissionInput?.OverviewFilters != null)));
		if (admissionInput != null)
			return LazyServiceProvider.LazyGetRequiredService<AdmissionReportPdfExporter>()
				.GenerateAsync(admissionInput, report.Columns, report.Rows, report.Summary);
		return LazyServiceProvider.LazyGetRequiredService<StudentRecordReportPdfExporter>()
			.GenerateAsync(type, report.Columns, report.Rows, report.GrandTotal, report.AgeAsOf, report.PrintBranding, report.Summary);
	}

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

	private async Task<ReportWorkbookData> ReadRecordsAsync(StudentRecordReportInput input, bool isPdf)
	{
		var rows = new List<Dictionary<string, string?>>();
		List<StudentRecordReportSubject>? subjects = StudentListReportExportScopeGuard.IsNamedList(input) ? [] : null;
		input.SkipCount = 0;
		input.MaxResultCount = 100;
		while (true)
		{
			var page = await generator.GeneratePageAsync(input);
			if (page.TotalCount > 100000) throw new BusinessException("Students:Records:ReportTooLarge");
			if (subjects != null)
			{
				if (page.ExportSubjects == null || page.ExportSubjects.Count != page.Rows.Count)
					throw new BusinessException("Students:Records:ReportSourceChanged");
				subjects.AddRange(page.ExportSubjects);
			}
			rows.AddRange(page.Rows);
			if (rows.Count >= page.TotalCount)
			{
				AcademicReportPreviewDto? branding = null;
				if (input.ReportType == StudentOperationalReportTypes.DetailForm && subjects != null)
				{
					subjects = subjects.Distinct().ToList();
					if (subjects.Count != 1 || subjects[0].StudentId != input.StudentId)
						throw new BusinessException("Students:Records:ReportSourceChanged");
					if (isPdf)
						branding = await LazyServiceProvider.LazyGetRequiredService<StudentRecordReportPdfExporter>()
							.PrepareDetailBrandingAsync(input, subjects[0]);
				}
				if (rows.Count == 0 && StudentRecordReportFormats.UsesPrintLayout(input.ReportType))
					throw new BusinessException("Students:Records:ReportNoRows");
				return new(page.Columns, rows, Summary: page.Summary, GrandTotal: page.GrandTotal, AgeAsOf: input.AgeAsOf,
					NamedScope: subjects == null ? null : new(input, subjects), PrintBranding: branding);
			}
			if (page.Rows.Count == 0) throw new BusinessException("Students:Records:ReportSourceChanged");
			input.SkipCount += page.Rows.Count;
		}
	}
	private static ExcelDocument BuildWorkbook(string type, ReportWorkbookData report, bool overviewLayout)
	{
		var rows = new List<ExcelRow> { Row(report.Columns.Cast<object>().ToArray()) };
		rows.AddRange(report.Rows.Select(row => new ExcelRow
		{
			Cells = report.Columns.Select((column, index) =>
			{
				var value = row.GetValueOrDefault(column) ?? string.Empty;
				var numeric = (type, column) switch
				{
					("AgeSummary" or StudentActiveListReportQueryService.AgeReport, StudentActiveListReportQueryService.AgeColumn) => true,
					(StudentActiveListReportQueryService.DivisionReport, StudentActiveListReportQueryService.SerialColumn or StudentActiveListReportQueryService.RollColumn) => true,
					(_, "Sr. No." or "Roll Number") => true,
					_ => report.GrandTotal.HasValue && column == StudentDivisionStrengthReportQueryService.ActiveStudentsColumn ||
						report.Summary != null && StudentSummaryReportDisplay.IsNumericColumn(column)
				};
				if (numeric &&
					long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
					return new ExcelCell { Value = number };
				return new ExcelCell
				{
					Value = type == "Overview" && index >= 3 && int.TryParse(value, CultureInfo.InvariantCulture, out var count)
						? count : ReportPlainText.Convert(value)
				};
			}).ToList()
		}));
		if (report.GrandTotal is long total)
		{
			var totals = StudentSummaryReportDisplay.TotalsRow(report.Columns, total, report.Summary);
			rows.Add(new ExcelRow
			{
				Cells = report.Columns.Select((column, index) => new ExcelCell
				{
					Value = long.TryParse(totals.GetValueOrDefault(column), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : totals.GetValueOrDefault(column) ?? string.Empty,
					BackgroundColor = "#EEF2F7"
				}).ToList()
			});
		}
		var sheetName = type == StudentBirthdayReportQueryService.ReportType && report.AgeAsOf is DateOnly birthdayReference
			? "Birthdays as of " + birthdayReference.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)
			: type == "LeftStudentList" && report.Summary != null ? "Student Exits"
			: report.AgeAsOf is DateOnly enhancedDate && report.Summary != null
			? StudentRecordReportAppService.ReportTitle(type) + " " + enhancedDate.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)
			: report.AgeAsOf is DateOnly date
			? (type == StudentActiveListReportQueryService.AgeReport ? "Age List " : "Age Summary ") + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
			: report.Summary != null && (type is "DivisionStrength" or "GenderStrength" or "GenderSummary" or "AdmissionCategoryList" or "StudentDataVerification" || StudentDemographicReportQueryService.IsDemographicDistribution(type) || StudentComplianceReportQueryService.IsComplianceReport(type))
			? StudentRecordReportAppService.ReportTitle(type)
			: overviewLayout ? "Admissions Overview" : type;
		var workbook = new ExcelDocument { Sheets = [new() { SheetName = sheetName, Rows = rows }] };
		if (report.Summary is not { Count: > 0 } summary) return workbook;

		if (type == "Overview")
		{
			workbook.Sheets.Add(CountSheet("Activity totals", summary.Where(item => !AdmissionReportCriteria.IsQueueMetric(item.Key))));
			workbook.Sheets.Add(CountSheet(overviewLayout ? "Current Pending Work" : "Current queue", summary.Where(item => AdmissionReportCriteria.IsQueueMetric(item.Key))));
		}
		else
		{
			workbook.Sheets.Add(CountSheet("Summary", summary));
		}
		return workbook;
	}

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
		Dictionary<string, int>? Summary = null, AdmissionReportExportScope? ExportScope = null,
		long? GrandTotal = null, DateOnly? AgeAsOf = null, NamedReportScope? NamedScope = null, AcademicReportPreviewDto? PrintBranding = null);

	private sealed record NamedReportScope(StudentRecordReportInput Request, List<StudentRecordReportSubject> Subjects);
}
