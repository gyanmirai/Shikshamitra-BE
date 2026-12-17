using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Finance.Reports;
using ShikshaMitra.HR.Reports;
using Volo.Abp.Authorization;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Communication;

public sealed record CommunicationReportExportArgs(Guid JobId, Guid TenantId, Guid UserId);

public class CommunicationReportExportJob(
	CommunicationReportAccess access, CommunicationReportRows rows, SchoolScheduleReportSource schedules,
	FinancePdfService pdf, FinanceExcelService excel, FinanceReportBrandingReader branding,
	IHrReportExportJobRepository jobs, IBlobContainer blobs, IClock clock, ICurrentTenant tenant,
	IdentityUserManager users, IUserClaimsPrincipalFactory<IdentityUser> principals,
	ICurrentPrincipalAccessor principalAccessor, ILogger<CommunicationReportExportJob> logger)
	: AsyncBackgroundJob<CommunicationReportExportArgs>, ITransientDependency
{
	[UnitOfWork]
	public override async Task ExecuteAsync(CommunicationReportExportArgs args)
	{
		using var school = tenant.Change(args.TenantId);
		var job = await jobs.FindAsync(args.JobId);
		if (job == null || job.TenantId != args.TenantId || job.RequestedByUserId != args.UserId ||
			job.Status != HrReportExportStatus.Queued || !job.ReportType.StartsWith("Communication.", StringComparison.Ordinal))
			return;

		try
		{
			var user = await users.FindByIdAsync(args.UserId.ToString());
			if (user is not { IsActive: true } || user.TenantId != args.TenantId || job.ExpiresAt <= clock.Now)
				throw new AbpAuthorizationException();
			using var actor = principalAccessor.Change(await principals.CreateAsync(user));
			var request = JsonSerializer.Deserialize<CommunicationReportRequest>(job.RequestJson)
				?? throw CommunicationReportCatalog.Invalid("The export request is unavailable.");
			if (CommunicationReportExportFile.JobType(request.ReportType, request.Filters.AcademicYearId) != job.ReportType ||
				request.Format != job.Format) throw new AbpAuthorizationException();
			var (validated, year) = await access.ValidateAsync(request);

			job.MarkRunning(clock.Now);
			await jobs.UpdateAsync(job, autoSave: true);
			var report = await rows.BuildAsync(validated, year, export: true);
			if (CommunicationReportCatalog.IsSchedule(validated.ReportType))
			{
				var ids = report.Rows.Select(row => Guid.Parse(row["Id"]!)).Distinct().ToArray();
				await schedules.EnsureManagedAsync(year.Id, ids);
				job.ExtraProperties[CommunicationReportExportFile.ScheduleIds] = JsonSerializer.Serialize(ids);
			}

			var label = CommunicationReportCatalog.Reports.Single(item => item.Id == validated.ReportType).Label;
			var table = new FinanceReportPreviewDto
			{
				ReportType = label,
				Columns = report.Columns.Select(column => new FinanceReportColumnDto
					{ Id = column.Id, Label = column.Label, Kind = column.Kind }).ToList(),
				Rows = report.Rows.ToList(),
				TotalCount = report.TotalCount
			};
			var bytes = job.Format == "pdf"
				? await pdf.GenerateReportPdfAsync(table, await branding.ReadAsync(args.TenantId, year.Id, null, null, null),
					new FinanceReportPdfScope([report.AcademicYear], null, report.AppliedFilters.ToList()))
				: await excel.GenerateReportExcelAsync(table, "Communication report");
			var blobName = CommunicationReportExportFile.BlobName(job);
			await blobs.SaveAsync(blobName, bytes, overrideExisting: true);
			job.MarkCompleted(blobName, clock.Now, report.TotalCount, bytes.LongLength);
			await jobs.UpdateAsync(job, autoSave: true);
		}
		catch (AbpDbConcurrencyException)
		{
			throw;
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Communication report export failed for job {JobId}", args.JobId);
			job.MarkFailed(ex is Volo.Abp.Validation.AbpValidationException
				? ex.Message : "Generate a new report to try again.", clock.Now);
			await jobs.UpdateAsync(job, autoSave: true);
		}
	}
}

internal static class CommunicationReportExportFile
{
	internal const string ScheduleIds = "CommunicationManagedScheduleIds";

	internal static string JobType(string reportType, Guid yearId) => $"{reportType}:{yearId:D}";
	internal static string Name(HrReportExportJob job, string label) =>
		$"{label} {job.CreationTime:yyyy-MM-dd}.{Extension(job)}";
	internal static string BlobName(HrReportExportJob job) =>
		$"communication-exports/{job.TenantId}/{job.RequestedByUserId}/{job.Id}.{Extension(job)}";
	private static string Extension(HrReportExportJob job) => job.Format == "pdf" ? "pdf" : "xlsx";
}
