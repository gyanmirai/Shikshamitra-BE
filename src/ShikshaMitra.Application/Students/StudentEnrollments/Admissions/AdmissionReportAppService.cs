using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common.Files;
using ShikshaMitra.Students.Records;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionReports;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
[Authorize(P.View)]
public class AdmissionReportAppService(IRepository<StudentRecordReportJob, Guid> jobs,
	AdmissionReportAuthority authority, AdmissionReportOptionsReader options, AdmissionReportReader reader, IBlobContainer blobs, IAdmissionReportExportLock exportLock)
	: ApplicationService, IAdmissionReportAppService
{
	private const string Prefix = AdmissionReportCriteria.JobPrefix;
	private const string NotReady = "Students:Admissions:ReportNotReady";
	private const string AuthorityChanged = "Students:Admissions:ReportAuthorityChanged";
	private static readonly Dictionary<string, string> ReportTitles = new()
	{
		["Overview"] = "Admissions Overview",
		["Inquiry"] = "Inquiries & Follow-ups",
		["Applications"] = "Applications & Pending Actions",
		["Documents"] = "Documents & Verification",
		["Decisions"] = "Decisions & Finalization"
	};

	internal static string ReportTitle(string reportType) => ReportTitles[reportType];

	public Task<AdmissionReportOptionsDto> GetOptionsAsync(Guid academicYearId) => options.ReadAsync(academicYearId);

	public async Task<string[]> GetDocumentTypesAsync(Guid academicYearId, string documentSection)
	{
		if (documentSection is not ("admissions" or "setup")) throw new BusinessException(AdmissionReportCriteria.InvalidCode);
		var input = new AdmissionReportInput { ReportType = "Documents", AcademicYearId = academicYearId, DocumentSection = documentSection };
		AdmissionReportCriteria.Normalize(input);
		await authority.EnsureReadAsync(input);
		return await reader.ReadDocumentTypesAsync(input);
	}

	public async Task<AdmissionReportPreviewDto> PreviewAsync(AdmissionReportInput input)
	{
		AdmissionReportCriteria.Normalize(input);
		await authority.EnsureReadAsync(input);
		var result = await reader.ReadAsync(input);
		return new()
		{
			Columns = result.Columns, Rows = result.Rows, TotalCount = result.TotalCount,
			Summary = result.Summary, DecisionQueues = result.DecisionQueues
		};
	}

	[Authorize(P.Add)]
	public async Task<AdmissionReportJobDto> CreateAsync(AdmissionReportInput input)
	{
		AdmissionReportCriteria.Normalize(input);
		if (!Guid.TryParse(input.ClientKey, out var clientId) || clientId == Guid.Empty)
			throw new BusinessException(AdmissionReportCriteria.InvalidCode);

		using var creation = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		var authorityHash = await authority.CaptureAsync(input);
		if (!await authority.CanGenerateAsync()) throw new AbpAuthorizationException();
		var key = Prefix + clientId.ToString("N");
		input.ClientKey = null;
		input.SkipCount = 0;
		input.MaxResultCount = 100;
		var request = StudentRecordPayloadService.Canonical(JsonSerializer.Serialize(input, StudentRecordPayloadService.JsonOptions));
		var reportType = Prefix + input.ReportType;
		var tenantId = CurrentTenant.Id!.Value;
		var requesterId = CurrentUser.GetId();
		await exportLock.AcquireAsync(tenantId, requesterId, clientId);
		var job = await jobs.FindAsync(item => item.TenantId == tenantId && item.RequestedBy == requesterId && item.ClientKey == key);
		if (job == null)
		{
			job = new StudentRecordReportJob(GuidGenerator.Create(), tenantId, requesterId,
				key, reportType, request, authorityHash, Now().AddDays(7));
			await jobs.InsertAsync(job, autoSave: true);
		}
		else if (job.ReportType != reportType || StudentRecordPayloadService.Canonical(job.RequestJson) != request)
		{
			throw new BusinessException("Students:Admissions:ReportRequestConflict");
		}
		var result = await MapAsync(job);
		await creation.CompleteAsync();
		return result;
	}

	public async Task<PagedResultDto<AdmissionReportJobDto>> GetListAsync(AdmissionReportHistoryInput input)
	{
		await authority.EnsureActorAsync();
		var query = (await jobs.GetQueryableAsync()).Where(job => job.TenantId == CurrentTenant.Id &&
			job.RequestedBy == CurrentUser.Id && job.ReportType.StartsWith(Prefix));
		if (!string.IsNullOrWhiteSpace(input.ReportType))
		{
			if (!ReportTitles.ContainsKey(input.ReportType)) throw new BusinessException(AdmissionReportCriteria.InvalidCode);
			var type = Prefix + input.ReportType;
			query = query.Where(job => job.ReportType == type);
		}
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var term = input.Search.Trim().ToLowerInvariant();
			var matchingTypes = ReportTitles.Where(report => report.Value.Contains(term, StringComparison.OrdinalIgnoreCase))
				.Select(report => Prefix + report.Key).ToArray();
			var now = Now();
			query = query.Where(job => Enumerable.Contains(matchingTypes, job.ReportType) ||
				(job.ExpiresAt <= now ? "expired" : job.Status.ToLower()).Contains(term));
		}

		var count = await AsyncExecuter.CountAsync(query);
		var jobsPage = await AsyncExecuter.ToListAsync(SortHistory(query, input.Sorting, Now())
			.ThenBy(job => job.Id).Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 100)));
		var results = new List<AdmissionReportJobDto>(jobsPage.Count);
		var currentHashes = new Dictionary<(string, string?, Guid), string?>();
		var canExport = await authority.CanGenerateAsync();
		foreach (var job in jobsPage) results.Add(await MapAsync(job, currentHashes, canExport));
		return new(count, results);
	}

	[Authorize(P.Add)]
	public async Task<FileDownloadResult> DownloadAsync(Guid id)
	{
		if (!await authority.CanGenerateAsync()) throw new Volo.Abp.Authorization.AbpAuthorizationException();
		await authority.EnsureActorAsync();
		var job = await jobs.GetAsync(item => item.Id == id && item.TenantId == CurrentTenant.Id &&
			item.RequestedBy == CurrentUser.Id && item.ReportType.StartsWith(Prefix));
		if (job.Status != "Completed" || job.BlobName == null || job.ExpiresAt <= Now())
			throw new BusinessException(NotReady);
		var request = ReadRequest(job);
		if (job.AuthorityHash != await authority.CaptureAsync(request)) throw new BusinessException(AuthorityChanged);

		if (request.ReportType != "Overview")
		{
			var scopeBytes = await blobs.GetAllBytesOrNullAsync(job.BlobName + ".scope.json") ?? throw new BusinessException(AuthorityChanged);
			var manifest = JsonSerializer.Deserialize<AdmissionReportExportScope>(scopeBytes) ?? throw new BusinessException(AuthorityChanged);
			await LazyServiceProvider.LazyGetRequiredService<AdmissionReportExportScopeGuard>().EnsureAsync(request, manifest);
		}

		var content = await blobs.GetAllBytesOrNullAsync(job.BlobName) ?? throw new BusinessException(NotReady);
		var isPdf = request.Format == AdmissionReportCriteria.PdfFormat;
		await LazyServiceProvider.LazyGetRequiredService<StudentReportExportAudit>().ReleasedAsync(job, isPdf);
		return new(content, isPdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
			FileName(job, request));
	}

	private async Task<AdmissionReportJobDto> MapAsync(StudentRecordReportJob job,
		Dictionary<(string, string?, Guid), string?>? currentHashes = null, bool canExport = true)
	{
		var request = ReadRequest(job);
		var expired = job.ExpiresAt <= Now();
		var canDownload = false;
		if (canExport && !expired && job.Status == "Completed")
		{
			var key = (request.ReportType, request.DocumentSection, request.AcademicYearId);
			if (currentHashes == null || !currentHashes.TryGetValue(key, out var currentHash))
			{
				try { currentHash = await authority.CaptureAsync(request); }
				catch (AbpAuthorizationException) { currentHash = null; }
				if (currentHashes != null) currentHashes[key] = currentHash;
			}
			canDownload = currentHash == job.AuthorityHash;
		}
		return new()
		{
			Id = job.Id, ReportType = request.ReportType, Request = request, Status = expired ? "Expired" : job.Status,
			CreationTime = job.CreationTime, CompletedAt = job.Status == "Completed" ? job.LastModificationTime : null,
			ExpiresAt = job.ExpiresAt, RowCount = job.RowCount, CanDownload = canDownload && job.BlobName != null,
			Format = request.Format ?? AdmissionReportCriteria.ExcelFormat,
			FileName = FileName(job, request), ErrorCode = job.ErrorCode
		};
	}

	internal static AdmissionReportInput ReadRequest(StudentRecordReportJob job) =>
		JsonSerializer.Deserialize<AdmissionReportInput>(job.RequestJson, StudentRecordPayloadService.JsonOptions)!;

	private static string FileName(StudentRecordReportJob job, AdmissionReportInput request)
	{
		var extension = request.Format == AdmissionReportCriteria.PdfFormat ? "pdf" : "xlsx";
		return $"admissions-{request.ReportType.ToLowerInvariant()}-{AdmissionReportCriteria.LocalDate(job.CreationTime):yyyy-MM-dd}.{extension}";
	}

	private DateTimeOffset Now() => new(DateTime.SpecifyKind(Clock.Now.ToUniversalTime(), DateTimeKind.Utc));

	private static IOrderedQueryable<StudentRecordReportJob> SortHistory(IQueryable<StudentRecordReportJob> query, string? sorting, DateTimeOffset now) =>
		sorting?.Trim().ToLowerInvariant() switch
		{
			"report type asc" or "reporttype asc" => query.OrderBy(job => job.ReportType),
			"report type desc" or "reporttype desc" => query.OrderByDescending(job => job.ReportType),
			"status asc" => query.OrderBy(job => job.ExpiresAt <= now ? "Expired" : job.Status),
			"status desc" => query.OrderByDescending(job => job.ExpiresAt <= now ? "Expired" : job.Status),
			"filename asc" => query.OrderBy(job => job.ReportType).ThenBy(job => job.CreationTime),
			"filename desc" => query.OrderByDescending(job => job.ReportType).ThenByDescending(job => job.CreationTime),
			"rowcount asc" => query.OrderBy(job => job.RowCount),
			"rowcount desc" => query.OrderByDescending(job => job.RowCount),
			"expires asc" or "expiresat asc" => query.OrderBy(job => job.ExpiresAt),
			"expires desc" or "expiresat desc" => query.OrderByDescending(job => job.ExpiresAt),
			"created asc" or "creationtime asc" => query.OrderBy(job => job.CreationTime),
			"completed asc" or "completedat asc" => query.OrderBy(job => job.LastModificationTime),
			"completed desc" or "completedat desc" => query.OrderByDescending(job => job.LastModificationTime),
			_ => query.OrderByDescending(job => job.CreationTime)
		};
}
