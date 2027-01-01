using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.SettingManagement;

namespace ShikshaMitra.HR.Reports;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Reports.View)]
public partial class HrReportingWorkspaceAppService(
	IRepository<HrReportRun, Guid> runs, IRepository<HrReportRunPage, Guid> pages,
	HrReportingTemplateService templates, HrReportingAccess access,
	IUserScopeService scopes, HrReportExportScopeAuthorizationService scopeAuthorization, HrReportingCapturedAccess capturedAccess,
	HrReportingAdmission admission, HrWorkbookFiles files, HrAuditWriter audit,
	HrReportingTimeZone reportingTimeZone, IRepository<AcademicYear, Guid> years,
	IRepository<ProfessionalReviewCycle, Guid> cycles, IRepository<EducationMediumStage, Guid> sections, HrUserScopeAccessService hrScope,
	IRepository<PerformanceReviewAssignment, Guid> assignments)
	: ApplicationService, IHrReportingWorkspaceAppService
{
	private HrReportingDataReader Reader => LazyServiceProvider.LazyGetRequiredService<HrReportingDataReader>();

	public async Task<List<HrReportDatasetDto>> GetCatalogueAsync()
	{
		var datasets = HrReportingCatalogue.Datasets();
		var (allowed, confidential) = await access.ReadCatalogueAccessAsync(UserId(), datasets);
		var result = datasets.Where(dataset => allowed.Contains(dataset.Id)).ToList();
		if (!confidential)
			result.Find(dataset => dataset.Id == "performance")?.Fields.RemoveAll(field => field.Id is "finalScore" or "finalRating");
		return result;
	}
	public async Task<HrReportWorkspaceOptionsDto> GetOptionsAsync(string dataset, string search = "")
	{
		await access.EnsureAsync(dataset, UserId());
		var scope = await scopes.GetUserScopeAsync(UserId());
		var staff = await Reader.EmployeesAsync(dataset, new HrReportParametersDto(), scope);
		var departments = await AsyncExecuter.ToListAsync(staff.Where(x => x.Department != null && x.Department != "").Select(x => x.Department!).Distinct().OrderBy(x => x));
		var yearQuery = await years.GetQueryableAsync();
		if (!scope.IsAdmin && !scope.HasWildcardAcademicYear) { var ids = scope.AcademicYearIds.ToArray(); yearQuery = yearQuery.Where(x => Enumerable.Contains(ids, x.Id)); }
		var academicYears = await AsyncExecuter.ToListAsync(yearQuery.OrderByDescending(x => x.StartDate).Select(x => new { x.Id, x.Name }));
		var result = new HrReportWorkspaceOptionsDto
		{
			Departments = departments.Select(x => new HrReportOptionDto { Id = x, Label = x }).ToList(),
			AcademicYears = academicYears.Select(x => new HrReportOptionDto { Id = x.Id.ToString(), Label = x.Name }).ToList()
		};
		if (search.Length > 128) throw HrReportingEngine.Invalid("Search is too long.");
		if (!string.IsNullOrWhiteSpace(search)) staff = staff.Where(x => x.EmployeeCode.Contains(search) || (x.FirstName != null && x.FirstName.Contains(search)) || (x.LastName != null && x.LastName.Contains(search)));
		result.Staff = (await AsyncExecuter.ToListAsync(staff.OrderBy(x => x.EmployeeCode).Take(50).Select(x => new { x.Id, x.EmployeeCode, x.FirstName, x.LastName })))
			.Select(x => new HrReportOptionDto { Id = x.Id.ToString(), Label = $"{x.FirstName} {x.LastName} ({x.EmployeeCode})" }).ToList();
		result.StaffGroups = Enum.GetValues<EmployeeGroupType>().Select(x => new HrReportOptionDto { Id = ((int) x).ToString(), Label = x.ToString() }).ToList();
		var sectionQuery = await sections.GetQueryableAsync();
		if (!HrUserScopeAccess.HasHrWideAccess(scope)) { var ids = (await hrScope.ResolveAccessibleStageIdsAsync(scope)).ToArray(); sectionQuery = sectionQuery.Where(x => Enumerable.Contains(ids, x.Id)); }
		result.Sections = (await AsyncExecuter.ToListAsync(sectionQuery.Select(x => new { x.Id, x.Name }))).Select(x => new HrReportOptionDto { Id = x.Id.ToString(), Label = x.Name }).ToList();
		if (dataset == "performance")
		{
			var reviewScope = LazyServiceProvider.LazyGetRequiredService<ProfessionalManagementReadScopeService>();
			var reviews = await reviewScope.ApplyAsync(await assignments.GetQueryableAsync());
			var scopedStaff = await Reader.EmployeesAsync(dataset, new HrReportParametersDto(), scope);
			var cycleIds = reviews.Where(x => scopedStaff.Select(e => e.Id).Contains(x.EmployeeId)).Select(x => x.CycleId);
			result.Cycles = (await AsyncExecuter.ToListAsync((await cycles.GetQueryableAsync()).Where(x => cycleIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }))).Select(x => new HrReportOptionDto { Id = x.Id.ToString(), Label = x.Name }).ToList();
		}
		return result;
	}
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Reports.Build)]
	public async Task<HrReportingPreviewDto> PreviewAsync(HrReportDesignerPreviewDto input)
	{
		HrReportingEngine.Validate(input.Definition);
		await access.EnsureDesignAsync(input.Definition, UserId());
		await ResolveAcademicYearPeriodAsync(input.Definition, input.Parameters);
		var timezone = await reportingTimeZone.GetAsync();
		var p = HrReportingEngine.ResolveParameters(input.Definition, input.Parameters, Clock.Now, timezone);
		var scope = await scopes.GetUserScopeAsync(UserId());
		var warnings = new List<string>();
		var rows = Reader.ReadAsync(input.Definition, p, scope, Clock.Now, timezone, warnings);
		var (result, count) = await HrReportingEngine.PreviewAsync(input.Definition, p, rows, LazyServiceProvider.LazyGetRequiredService<Volo.Abp.Threading.ICancellationTokenProvider>().Token);
		result.Warnings.AddRange(warnings.Distinct());
		return new() { TimeZone = timezone, Columns = result.Columns, Rows = result.Rows, TotalCount = count, Totals = result.Totals, Chart = result.Chart, Warnings = ["Preview uses current data. Generate a report to capture a fixed result.", .. result.Warnings] };
	}
	public async Task<HrReportRunDto> CreateAsync(HrReportCreateRunDto input)
	{
		var template = await templates.ResolveAsync(input.TemplateId, input.Revision);
		return await QueueAsync(template.Name, template.Id, template.Revision, template.Definition, input.Parameters);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Reports.Build)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Reports.Export)]
	public async Task<HrReportRunDto> CapturePreviewAsync(HrReportDesignerPreviewDto input)
	{
		await access.EnsureExportAsync(UserId());
		return await QueueAsync("Report preview", "preview-export", 0, input.Definition, input.Parameters);
	}
	private async Task<HrReportRunDto> QueueAsync(string name, string templateId, int revision, HrReportDesignDto definition, HrReportParametersDto parameters)
	{
		await access.EnsureDesignAsync(definition, UserId());
		await ResolveAcademicYearPeriodAsync(definition, parameters);
		var p = HrReportingEngine.ResolveParameters(definition, parameters, Clock.Now, await reportingTimeZone.GetAsync());
		var scope = await scopeAuthorization.CaptureAsync(UserId(), CurrentTenant.Id);
		if (definition.DataSource == "policies")
			scope.AuditEntityTypes = await access.ReportAuditTypesAsync(UserId(), scope.HasTenantWideAccess);
		var run = new HrReportRun(GuidGenerator.Create(), CurrentTenant.Id, UserId(), name, templateId, revision, definition.DataSource,
			JsonSerializer.Serialize(definition, HrReportingEngine.Json), JsonSerializer.Serialize(p, HrReportingEngine.Json), JsonSerializer.Serialize(scope), Clock.Now);
		if (PayrollIssuedReportBoundary.IsSalaryDocument(definition.DataSource)) run.ExtraProperties["issuedSalaryDocumentsOnly"] = true;
		await admission.EnqueueAsync(run.TenantId);
		await runs.InsertAsync(run, true);
		await audit.WriteAsync(null, "hr_report_run", run.Id, "HR report", "report_queued", name);
		return Map(run);
	}
	private async Task ResolveAcademicYearPeriodAsync(HrReportDesignDto design, HrReportParametersDto p)
	{
		if (p != null && string.IsNullOrWhiteSpace(p.Period)) p.Period = design.DefaultPeriod;
		if (p?.Period != "academicYear") return;
		if (!design.Parameters.Contains("academicYearId") || !p.AcademicYearId.HasValue) throw HrReportingEngine.Invalid("Choose an academic year supported by this template.");
		var scope = await scopes.GetUserScopeAsync(UserId());
		if (!scope.IsAdmin && !scope.HasWildcardAcademicYear && !scope.AcademicYearIds.Contains(p.AcademicYearId.Value)) throw new AbpAuthorizationException();
		var year = await years.GetAsync(p.AcademicYearId.Value);
		p.FromDate = DateOnly.FromDateTime(year.StartDate); p.ToDate = DateOnly.FromDateTime(year.EndDate);
	}

	public async Task CancelAsync(Guid id)
	{
		var run = await AuthorizedAsync(id); run.Cancel(); await runs.UpdateAsync(run, true);
		await audit.WriteAsync(null, "hr_report_run", id, "HR report", "report_cancelled", run.Name);
	}
	public async Task<HrReportRunDto> RetryAsync(Guid id)
	{
		var run = await AuthorizedAsync(id);
		if (run.Status is not ("Failed" or "Cancelled")) throw new BusinessException(HRErrorCodes.ReportRunTransitionInvalid);
		var template = await templates.ResolveAsync(run.TemplateId, run.Revision);
		var p = JsonSerializer.Deserialize<HrReportParametersDto>(run.ParametersJson, HrReportingEngine.Json)!;
		if (p.FromDate.HasValue) p.Period = "custom";
		return await QueueAsync(template.Name, template.Id, template.Revision, template.Definition, p);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Reports.Export)]
	public async Task CreateExportAsync(Guid id, string format)
	{
		await access.EnsureExportAsync(UserId());
		var run = await AuthorizedAsync(id); EnsureReady(run); EnsureFormat(format);
		if ((format == "excel" && run.ExcelReady) || (format == "pdf" && run.PdfReady)) return;
		if (!run.QueueExport(format, Clock.Now)) return;
		await admission.EnqueueAsync(run.TenantId);
		await runs.UpdateAsync(run, true);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Reports.Export)]
	public async Task<HrReportFile> DownloadAsync(Guid id, string format)
	{
		await access.EnsureExportAsync(UserId());
		var run = await AuthorizedAsync(id); EnsureReady(run); EnsureFormat(format);
		if (!(format == "excel" ? run.ExcelReady : run.PdfReady)) throw new BusinessException(HRErrorCodes.ReportExportNotReady);
		return await files.OpenAsync(run, format,
			$"HR-report-{run.CapturedAt:yyyyMMdd}-{run.Id.ToString()[..8]}.{(format == "pdf" ? "pdf" : "xlsx")}");
	}
	internal async Task<HrReportRun> AuthorizedAsync(Guid id)
	{
		var run = await runs.GetAsync(id);
		await EnsureAuthorizedAsync(run);
		return run;
	}
	private async Task EnsureAuthorizedAsync(HrReportRun run)
	{
		if (run.TenantId != CurrentTenant.Id || run.OwnerUserId != UserId()) throw new AbpAuthorizationException();
		await capturedAccess.EnsureAsync(run);
		run.RecoverInterruptedWork(Clock.Now);
	}
	internal static string BlobName(HrReportRun run, string format) => $"hr-report-runs/{run.TenantId:N}/{run.Id:N}.{format}";
	private Guid UserId() => CurrentUser.Id ?? throw new AbpAuthorizationException();
	private void EnsureReady(HrReportRun run)
	{
		if (run.ExpiresAt <= Clock.Now) throw new BusinessException(HRErrorCodes.ReportResultExpired);
		if (run.Status != "Completed") throw new BusinessException(HRErrorCodes.ReportExportNotReady);
	}
	private static void EnsureFormat(string format) { if (format is not ("pdf" or "excel")) throw HrReportingEngine.Invalid("Choose Excel or PDF."); }
}
