using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common.Files;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using T = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
[Authorize(T.Reports.View)]
public class TransportReportWorkspaceAppService(IRepository<StudentRecordReportJob, Guid> jobs,
	TransportReportAuthority authority, TransportReportOptionsReader options, TransportReportData data,
	IBlobContainer blobs, IAdmissionReportExportLock exportLock, TransportAcademicScope academicScope)
	: ApplicationService, ITransportReportWorkspaceAppService
{
	private const string Prefix = TransportReportCriteria.JobPrefix;

	public Task<TransportReportOptionsDto> GetOptionsAsync(Guid academicYearId, Guid academicMediumId) =>
		options.GetAsync(academicYearId, academicMediumId);

	public Task<TransportReportPreviewDto> PreviewAsync(TransportReportRequestDto input) => data.ReadAsync(input);

	[Authorize(T.Reports.Add)]
	public async Task<TransportReportJobDto> CreateAsync(TransportReportRequestDto input)
	{
		if (!Guid.TryParse(input.ClientKey, out var clientId) || clientId == Guid.Empty)
			throw TransportReportCriteria.Invalid("clientKey");
		using var transaction = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		await data.NormalizeAsync(input);
		if (!await authority.CanGenerateAsync()) throw new AbpAuthorizationException();
		var tenantId = CurrentTenant.Id!.Value;
		var requesterId = CurrentUser.GetId();
		input.ClientKey = null;
		input.SkipCount = 0;
		input.MaxResultCount = 100;
		var json = StudentRecordPayloadService.Canonical(JsonSerializer.Serialize(input, StudentRecordPayloadService.JsonOptions));
		var key = ContextKey(input.AcademicYearId) + clientId.ToString("N");
		var type = Prefix + input.ReportType;
		await exportLock.AcquireAsync(tenantId, requesterId, clientId);
		var job = await jobs.FindAsync(row => row.TenantId == tenantId && row.RequestedBy == requesterId && row.ClientKey == key);
		if (job == null)
		{
			job = new StudentRecordReportJob(GuidGenerator.Create(), tenantId, requesterId, key, type, json,
				await authority.CaptureAsync(input), DateTimeOffset.UtcNow.AddDays(7));
			await jobs.InsertAsync(job, autoSave: true);
		}
		else if (job.ReportType != type || StudentRecordPayloadService.Canonical(job.RequestJson) != json)
			throw TransportReportCriteria.Invalid("clientKey");
		var result = await MapAsync(job, canExport: true);
		await transaction.CompleteAsync();
		return result;
	}

	public async Task<PagedResultDto<TransportReportJobDto>> GetListAsync(TransportReportHistoryInput input)
	{
		var context = await authority.EnsureContextAsync(input.AcademicYearId, input.AcademicMediumId);
		var allowed = await authority.AllowedAsync(context.FullMedium, context.Year.Id);
		var types = allowed.Select(item => Prefix + item.Display.Id).ToArray();
		var scopeIds = (await academicScope.GetMediumIdsAsync(context.Year.Id)).Append(context.Year.Id).Distinct();
		var keyPrefixes = scopeIds.Select(ContextKey).ToArray();
		var prefixLength = keyPrefixes[0].Length;
		var query = (await jobs.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.RequestedBy == CurrentUser.Id && row.ClientKey.Length >= prefixLength &&
			Enumerable.Contains(keyPrefixes, row.ClientKey.Substring(0, prefixLength)) && Enumerable.Contains(types, row.ReportType));
		if (!string.IsNullOrWhiteSpace(input.ReportType))
		{
			TransportReportCriteria.Resolve(input.ReportType);
			query = query.Where(row => row.ReportType == Prefix + input.ReportType);
		}
		var now = DateTimeOffset.UtcNow;
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var term = input.Search.Trim().ToLowerInvariant();
			var matching = allowed.Where(item => item.Display.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
				FileSlug(item.Display.Name).Contains(term, StringComparison.OrdinalIgnoreCase)).Select(item => Prefix + item.Display.Id).ToArray();
			query = query.Where(row => Enumerable.Contains(matching, row.ReportType) ||
				(row.ExpiresAt <= now ? "expired" : row.Status.ToLower()).Contains(term));
		}
		var count = await AsyncExecuter.CountAsync(query);
		var page = await AsyncExecuter.ToListAsync(SortHistory(query, input.Sorting, now).ThenBy(row => row.Id)
			.Skip(Math.Max(0, input.SkipCount)).Take(Math.Clamp(input.MaxResultCount, 1, 100)));
		var result = new List<TransportReportJobDto>();
		var hashes = new Dictionary<string, string?>();
		var canExport = await authority.CanGenerateAsync();
		foreach (var job in page) result.Add(await MapAsync(job, canExport, hashes));
		return new(count, result);
	}

	[Authorize(T.Reports.Add)]
	public async Task<FileDownloadResult> DownloadAsync(Guid id)
	{
		if (!await authority.CanGenerateAsync()) throw new AbpAuthorizationException();
		var job = await jobs.GetAsync(row => row.Id == id && row.TenantId == CurrentTenant.Id &&
			row.RequestedBy == CurrentUser.Id && row.ReportType.StartsWith(Prefix));
		if (job.Status != "Completed" || job.BlobName == null || job.ExpiresAt <= DateTimeOffset.UtcNow)
			throw TransportReportCriteria.Invalid("download");
		var request = Read(job);
		if (job.AuthorityHash != await authority.CaptureAsync(request)) throw new AbpAuthorizationException();
		var scopeBytes = await blobs.GetAllBytesOrNullAsync(job.BlobName + ".scope.json") ?? throw new AbpAuthorizationException();
		var manifest = JsonSerializer.Deserialize<TransportReportSubjects>(scopeBytes) ?? throw new AbpAuthorizationException();
		await data.EnsureSubjectsAsync(request, manifest);
		var content = await blobs.GetAllBytesOrNullAsync(job.BlobName) ?? throw TransportReportCriteria.Invalid("download");
		if (job.ExpiresAt <= DateTimeOffset.UtcNow) throw TransportReportCriteria.Invalid("download");
		await LazyServiceProvider.LazyGetRequiredService<StudentReportExportAudit>().ReleasedAsync(job, request.Format == "pdf");
		return new(content, request.Format == "pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
			FileName(job, request));
	}

	private async Task<TransportReportJobDto> MapAsync(StudentRecordReportJob job, bool canExport, Dictionary<string, string?>? hashes = null)
	{
		var request = Read(job);
		var expired = job.ExpiresAt <= DateTimeOffset.UtcNow;
		var canDownload = false;
		if (canExport && !expired && job.Status == "Completed" && job.BlobName != null)
		{
			if (hashes == null || !hashes.TryGetValue(request.ReportType, out var hash))
			{
				hash = null;
				try { hash = await authority.CaptureAsync(request); }
				catch (AbpAuthorizationException) { }
				catch (BusinessException) { }
				if (hashes != null) hashes[request.ReportType] = hash;
			}
			canDownload = job.AuthorityHash == hash;
		}
		return new()
		{
			Id = job.Id, ReportType = request.ReportType, Request = request, Format = request.Format,
			Status = expired ? "Expired" : job.Status, CreationTime = job.CreationTime,
			CompletedAt = job.Status is "Completed" or "Failed" or "Cancelled" ? job.LastModificationTime : null,
			ExpiresAt = job.ExpiresAt, RowCount = job.RowCount, CanDownload = canDownload,
			FileName = job.Status == "Completed" ? FileName(job, request) : null, ErrorCode = job.ErrorCode
		};
	}

	internal static TransportReportRequestDto Read(StudentRecordReportJob job) =>
		JsonSerializer.Deserialize<TransportReportRequestDto>(job.RequestJson, StudentRecordPayloadService.JsonOptions)
		?? throw TransportReportCriteria.Invalid("reportType");

	private static string ContextKey(Guid scopeId) => $"tr:{scopeId:N}:";
	private static string FileSlug(string name) => name.Replace(" & ", " and ").Replace(' ', '-').ToLowerInvariant();
	private static string FileName(StudentRecordReportJob job, TransportReportRequestDto request) =>
		$"{FileSlug(TransportReportCriteria.Resolve(request.ReportType).Display.Name)}-{job.CreationTime:yyyyMMddHHmmss}.{(request.Format == "pdf" ? "pdf" : "xlsx")}";

	private static IOrderedQueryable<StudentRecordReportJob> SortHistory(IQueryable<StudentRecordReportJob> query, string? sorting, DateTimeOffset now) =>
		sorting?.Trim().ToLowerInvariant() switch
		{
			"reporttype asc" => query.OrderBy(ReportNameOrder),
			"reporttype desc" => query.OrderByDescending(ReportNameOrder),
			"filename asc" => query.OrderBy(ReportNameOrder).ThenBy(row => row.CreationTime),
			"filename desc" => query.OrderByDescending(ReportNameOrder).ThenByDescending(row => row.CreationTime),
			"status asc" => query.OrderBy(row => row.ExpiresAt <= now ? "Expired" : row.Status),
			"status desc" => query.OrderByDescending(row => row.ExpiresAt <= now ? "Expired" : row.Status),
			"rowcount asc" => query.OrderBy(row => row.RowCount),
			"rowcount desc" => query.OrderByDescending(row => row.RowCount),
			"expiresat asc" => query.OrderBy(row => row.ExpiresAt),
			"expiresat desc" => query.OrderByDescending(row => row.ExpiresAt),
			"completedat asc" => query.OrderBy(row => row.LastModificationTime),
			"completedat desc" => query.OrderByDescending(row => row.LastModificationTime),
			"creationtime asc" => query.OrderBy(row => row.CreationTime),
			_ => query.OrderByDescending(row => row.CreationTime)
		};

	private static readonly Expression<Func<StudentRecordReportJob, int>> ReportNameOrder = BuildReportNameOrder();

	private static Expression<Func<StudentRecordReportJob, int>> BuildReportNameOrder()
	{
		var ordered = TransportReportCriteria.Definitions.OrderBy(item => item.Display.Name, StringComparer.OrdinalIgnoreCase).ToArray();
		var job = Expression.Parameter(typeof(StudentRecordReportJob), "job");
		var reportType = Expression.Property(job, nameof(StudentRecordReportJob.ReportType));
		Expression body = Expression.Constant(ordered.Length);
		for (var index = ordered.Length - 1; index >= 0; index--)
			body = Expression.Condition(Expression.Equal(reportType, Expression.Constant(Prefix + ordered[index].Display.Id)), Expression.Constant(index), body);
		return Expression.Lambda<Func<StudentRecordReportJob, int>>(body, job);
	}
}
