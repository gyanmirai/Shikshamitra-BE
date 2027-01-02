using System;
using System.Data;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.TenantManagement;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Reports;

public class HrTableExportJobArgs
{
	public Guid RunId { get; set; }
	public Guid? TenantId { get; set; }
	public Guid AttemptId { get; set; }
}

public class HrTableExportJob(IRepository<HrReportRun, Guid> runs, IRepository<HrReportRunPage, Guid> pages,
	HrTableExportSources sources, HrTableExportAccess access, HrReportingAccess principals, ICurrentPrincipalAccessor principal,
	IHrReportingRunLock runLock, HrReportingRunCancellation cancellation, IBlobContainer blobs, HrWorkbookFiles files, ICurrentTenant tenant,
	IUnitOfWorkManager uows, IClock clock, ITenantRepository tenants, IRepository<PayslipSettings, Guid> settings,
	IAsyncQueryableExecuter executor, ILogger<HrTableExportJob> logger, PayrollDocumentSchoolService school,
	IHrReportPageWriter pageWriter, IServiceScopeFactory scopes)
	: AsyncBackgroundJob<HrTableExportJobArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(HrTableExportJobArgs args)
	{
		using var changeTenant = tenant.Change(args.TenantId);
		// A failure before the claim commits leaves the request queued. The next queue scan can claim it.
		var claimed = false;
		try
		{
			await HrReportingRetry.RunAsync(async () =>
			{
				using var claim = uows.Begin(requiresNew: true, isTransactional: true);
				await runLock.LockAsync(args.RunId, args.TenantId);
				var run = await runs.FindAsync(args.RunId);
				if (run == null || !run.DataSource.StartsWith("table:", StringComparison.Ordinal) || !run.Start(args.AttemptId, clock.Now)) return;
				await runs.UpdateAsync(run, true); await claim.CompleteAsync();
				claimed = true;
			}, logger);
			if (!claimed) return;
			// The source readers cache authorized pages within a capture. Never carry them across a rollback.
			await HrReportingRetry.RunAsync(async () =>
			{
				using var scope = scopes.CreateScope();
				await scope.ServiceProvider.GetRequiredService<HrTableExportJob>().ProcessAsync(args);
			}, logger);
		}
		catch (Exception exception) when (claimed)
		{
			logger.LogError(exception, "HR table export {RunId} failed", args.RunId);
			using var failed = uows.Begin(requiresNew: true, isTransactional: true);
			var run = await runs.FindAsync(args.RunId);
			if (run != null)
			{
				var message = exception is BusinessException business && business.Code == HRErrorCodes.ReportDesignInvalid ? business.Data["errors"]?.ToString()
					: exception is BusinessException tooLarge && tooLarge.Code == HRErrorCodes.ReportPopulationTooLarge ? "The table exceeds 500,000 rows. Narrow the filters and export again."
					: "The table could not be exported. Retry the export.";
				run.Fail(args.AttemptId, message); await runs.UpdateAsync(run, true);
			}
			await failed.CompleteAsync();
		}
	}

	private async Task ProcessAsync(HrTableExportJobArgs args)
	{
		using var capture = uows.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
		var current = await runs.GetAsync(args.RunId);
		if (current.Status != "Running" || current.AttemptId != args.AttemptId) return;
		using var actor = principal.Change(await principals.PrincipalAsync(current.OwnerUserId));
		await access.EnsureAsync(current);
		var request = HrTableExportAppService.Request(current);
		var started = Stopwatch.GetTimestamp();
		var result = new HrReportingResult { Columns = await sources.ColumnsAsync(request) };
		var pageSize = HrTableExportSources.CapturePageSize(request.Table);
		var dateFields = result.Columns.Where(x => x.Type == "date").Select(x => x.Id).ToHashSet();
		var staff = new HashSet<Guid>();
		var parameters = JsonSerializer.Deserialize<HrReportParametersDto>(current.ParametersJson, HrReportingEngine.Json)!;
		var schoolToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(current.CapturedAt, TimeZoneInfo.FindSystemTimeZoneById(parameters.TimeZone)).DateTime);
		var codes = new HashSet<string>();
		var projectedCount = 0;
		Dictionary<string, object?> Project(JsonElement item)
		{
			if (request.Format == "pdf") HrReportingDocumentWriter.EnsurePdfSize(++projectedCount, result.Columns.Count);
			var id = item.TryGetProperty("employeeId", out var employee) ? employee : request.Table == "employee-table" && item.TryGetProperty("id", out employee) ? employee : default;
			if (id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var employeeId)) staff.Add(employeeId);
			if (request.Table == "hr-salary-documents" && item.TryGetProperty("employeeCode", out var code) && !string.IsNullOrWhiteSpace(code.GetString())) codes.Add(code.GetString()!);
			var cells = new Dictionary<string, object?>(request.Columns.Count);
			foreach (var x in request.Columns)
			{
				var value = HrTableExportProjection.Value(request.Table, x.Id, item, schoolToday);
				cells.Add(x.Id, dateFields.Contains(x.Id) && value is string text && text.Length >= 10 && DateOnly.TryParse(text.AsSpan(0, 10), out var date) ? date : value);
			}
			return cells;
		}

		await cancellation.EnsureActiveAsync(current);
		var captured = await sources.AuthorizeCaptureAsync(request);
		int? stagedCount = null;
		if (captured is { } source)
		{
			// Read the authorized snapshot in this transaction and retain only the projected output.
			var report = await runs.GetAsync(source.Id);
			var projected = source.Query.ProjectExportAsync(
				HrReportingPages.JsonPagesAsync(report, pages, executor), Project,
				() => cancellation.EnsureActiveAsync(current), request.Format == "pdf" ? result.Columns.Count : null);
			if (request.Format == "excel")
				stagedCount = await HrReportingPages.StageAsync(current, projected, pageWriter,
					() => cancellation.EnsureActiveAsync(current));
			else
				await foreach (var row in projected) result.Rows.Add(row);
			if (report.ExpiresAt <= clock.Now) throw new BusinessException(HRErrorCodes.ReportResultExpired);
		}
		var offset = 0;
		while (captured == null)
		{
			if (offset > 0) await cancellation.EnsureActiveAsync(current);
			var page = await sources.ReadAsync(request, offset, pageSize);
			if (page.Total > HrReportingEngine.MaximumPopulation) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
			if (offset == 0 && request.Table == "hr-salary-documents" &&
				page.Envelope.TryGetProperty("queryWarnings", out var notices))
				result.Warnings.AddRange(notices.Deserialize<List<string>>()?.Take(1) ?? []);
			foreach (var item in page.Rows) result.Rows.Add(Project(item));
			offset = page.NextOffset ?? offset + page.Rows.Count;
			if (offset >= page.Total) break;
			if ((page.Rows.Count == 0 && !page.NextOffset.HasValue) || offset > HrReportingEngine.MaximumPopulation) throw HrReportingEngine.Invalid("The table source returned an incomplete population. Retry the export.");
		}
		result.EmployeeIds = staff.ToList();
		if (request.Table == "hr-salary-documents")
			result.Warnings.Add($"{result.Rows.Count} issued rows included in this report.");
		result.Totals = await sources.TotalsAsync(request, result);
		result.EmployeeCodes = codes.ToList();
		var identity = await executor.FirstOrDefaultAsync(await settings.GetQueryableAsync());
		result.SchoolName = identity?.SchoolName ?? (await tenants.GetAsync(args.TenantId!.Value)).Name;
		result.SchoolAddress = identity?.SchoolAddress ?? "";
		if (request.Table == "hr-salary-documents")
		{
			var details = await school.ReadAsync();
			result.SchoolName = details.Name;
			result.SchoolAddress = details.Address;
		}
		await cancellation.EnsureActiveAsync(current);
		current.Complete(args.AttemptId, stagedCount ?? result.Rows.Count, JsonSerializer.Serialize(new HrReportingResult {
			Columns = result.Columns, Totals = result.Totals, EmployeeIds = result.EmployeeIds, EmployeeCodes = result.EmployeeCodes,
			SchoolName = result.SchoolName, SchoolAddress = result.SchoolAddress, Warnings = result.Warnings
		}, HrReportingEngine.Json));
		var renderStarted = Stopwatch.GetTimestamp();
		long length;
		if (request.Format == "pdf")
		{
			var bytes = HrReportingDocumentWriter.Pdf(current, result);
			await blobs.SaveAsync(HrReportingWorkspaceAppService.BlobName(current, request.Format), bytes, overrideExisting: false);
			length = bytes.Length;
		}
		else
			length = await files.SaveAsync(current, result,
				stagedCount.HasValue ? HrReportingPages.WorkbookPagesAsync(current, pages, executor) : null,
				() => cancellation.EnsureActiveAsync(current));
		var rendered = Stopwatch.GetTimestamp();
		if (!stagedCount.HasValue)
			foreach (var page in HrReportingEngine.CreatePages(current, result))
				await pages.InsertAsync(page);
		result.Rows = [];
		await cancellation.EnsureActiveAsync(current);
		await principals.EnsureExportAsync(current.OwnerUserId);
		current.AttachExport(request.Format);
		await runs.UpdateAsync(current, true); await capture.CompleteAsync();
		logger.LogInformation(
			"HR table export completed for {Table} in {Format} with {RowCount} rows, {Bytes} bytes, capture {CaptureMs} ms, render and store {RenderMs} ms, finalize {PersistMs} ms.",
			request.Table, request.Format, current.RowCount, length,
			(long)Stopwatch.GetElapsedTime(started, renderStarted).TotalMilliseconds,
			(long)Stopwatch.GetElapsedTime(renderStarted, rendered).TotalMilliseconds,
			(long)Stopwatch.GetElapsedTime(rendered).TotalMilliseconds);
	}
}
