using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.HR.Reports;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Communication;

[Authorize, RemoteService(false)]
public class CommunicationReportAppService(
	CommunicationReportAccess access, CommunicationReportRows rows, SchoolScheduleReportSource schedules,
	IHrReportExportJobRepository jobs, IBackgroundJobManager queue, IBlobContainer blobs)
	: ApplicationService, ICommunicationReportAppService
{
	public async Task<CommunicationReportOptions> GetOptionsAsync(Guid academicYearId)
	{
		var (year, reports) = await access.ResolveAsync(academicYearId);
		return new(year.Id, year.Name, DateOnly.FromDateTime(year.StartDate), DateOnly.FromDateTime(year.EndDate), reports);
	}

	public async Task<CommunicationReportPreview> PreviewAsync(CommunicationReportRequest request)
	{
		var (validated, year) = await access.ValidateAsync(request);
		var (preview, _) = await rows.BuildAsync(validated, year);
		return preview;
	}

	public async Task<CommunicationReportQueued> CreateExportAsync(CommunicationReportRequest request)
	{
		var (validated, year) = await access.ValidateAsync(request);
		var userId = CurrentUser.Id ?? throw new AbpAuthorizationException();
		var tenantId = CurrentTenant.Id ?? throw new AbpAuthorizationException();
		var job = new HrReportExportJob(GuidGenerator.Create(), tenantId, userId,
			CommunicationReportExportFile.JobType(validated.ReportType, year.Id), validated.Format,
			JsonSerializer.Serialize(validated.Filters), JsonSerializer.Serialize(validated with { Page = 1 }),
			Clock.Now.AddDays(7));
		await jobs.InsertAsync(job, autoSave: true);
		await queue.EnqueueAsync(new CommunicationReportExportArgs(job.Id, tenantId, userId), delay: TimeSpan.FromSeconds(2));
		return new(job.Id, job.Status);
	}

	public async Task<IReadOnlyList<CommunicationReportExport>> GetExportsAsync(Guid academicYearId)
	{
		var (_, reports) = await access.ResolveAsync(academicYearId);
		if (reports.Count == 0) return [];
		var owner = CurrentUser.Id;
		var tenantId = CurrentTenant.Id;
		var types = reports.ToDictionary(report => CommunicationReportExportFile.JobType(report.Id, academicYearId));
		var scopedTypes = types.Keys.ToArray();
		var history = await AsyncExecuter.ToListAsync((await jobs.GetQueryableAsync())
			.Where(job => job.TenantId == tenantId && job.RequestedByUserId == owner &&
				Enumerable.Contains(scopedTypes, job.ReportType))
			.OrderByDescending(job => job.CreationTime).ThenByDescending(job => job.Id).Take(100));
		return history.Select(job => new CommunicationReportExport(job.Id, types[job.ReportType].Label, job.Format,
			job.ExpiresAt <= Clock.Now ? "Expired" : job.Status, job.CreationTime, job.CompletedAt, job.ExpiresAt,
			CommunicationReportExportFile.Name(job, types[job.ReportType].Label))).ToList();
	}

	public async Task<CommunicationReportFile> DownloadAsync(Guid academicYearId, Guid jobId)
	{
		var (_, reports) = await access.ResolveAsync(academicYearId);
		var job = await jobs.FindAsync(jobId);
		if (job == null || job.TenantId != CurrentTenant.Id || job.RequestedByUserId != CurrentUser.Id)
			throw new AbpAuthorizationException();
		var report = reports.FirstOrDefault(item => CommunicationReportExportFile.JobType(item.Id, academicYearId) == job.ReportType)
			?? throw new AbpAuthorizationException();
		if (job.ExpiresAt <= Clock.Now)
			throw CommunicationReportCatalog.Invalid("This report has expired. Generate it again to download a new copy.");
		if (job.Status != HrReportExportStatus.Completed)
			throw CommunicationReportCatalog.Invalid("This report is not ready to download.");
		if (job.BlobName != CommunicationReportExportFile.BlobName(job)) throw new AbpAuthorizationException();

		if (CommunicationReportCatalog.IsSchedule(report.Id))
		{
			if (!job.ExtraProperties.TryGetValue(CommunicationReportExportFile.ScheduleIds, out var storedIds)
				|| storedIds?.ToString() is not { } serialized)
				throw new AbpAuthorizationException();
			await schedules.EnsureManagedAsync(academicYearId, JsonSerializer.Deserialize<Guid[]>(serialized)
				?? throw new AbpAuthorizationException());
		}
		var bytes = await blobs.GetAllBytesOrNullAsync(job.BlobName)
			?? throw CommunicationReportCatalog.Invalid("This report file is unavailable. Generate it again.");
		return new(bytes, CommunicationReportExportFile.Name(job, report.Label), job.Format == "pdf"
			? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
	}
}
