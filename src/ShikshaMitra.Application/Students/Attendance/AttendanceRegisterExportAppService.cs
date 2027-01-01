using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common.Files;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Attendance_Reports;
using Export = ShikshaMitra.Students.Attendance.AttendanceRegisterExportService;

namespace ShikshaMitra.Students.Attendance;

[RemoteService(false)]
[Authorize(P.View)]
public class AttendanceRegisterExportAppService(IRepository<StudentRecordReportJob, Guid> jobs,
	Export export, StudentRecordsActorService actors, IPermissionChecker permissions, IBlobContainer blobs, IAdmissionReportExportLock exportLock)
	: ApplicationService, IAttendanceRegisterExportAppService
{
	private DateTimeOffset Now => new(Clock.Now.ToUniversalTime());

	public async Task<AttendanceReportPreviewDto> PreviewAsync(AttendanceReportRequest input)
	{
		await actors.EnsureActiveAsync();
		var definition = Export.Definition(input.ReportType);
		if (!definition.Summary && input.Criteria == null) throw new BusinessException(Export.Invalid);
		Export.Normalize(input, definition);
		using var read = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions
		{
			IsTransactional = true,
			IsolationLevel = IsolationLevel.RepeatableRead
		}, requiresNew: true);
		var preview = await export.PreviewAsync(input, definition);
		await read.CompleteAsync();
		return preview;
	}

	[Authorize(P.Add)]
	public async Task<AttendanceRegisterExportDto> CreateAsync(AttendanceRegisterExportInput input)
	{
		await actors.EnsureActiveAsync();
		if (!Guid.TryParse(input.ClientKey, out var clientId) || clientId == Guid.Empty || input.Format is not (Export.Pdf or Export.Excel))
			throw new BusinessException(Export.Invalid);

		var definition = Export.Definition(input.ReportType);
		Export.Normalize(input, definition);
		input.ClientKey = null;
		input.SkipCount = 0;
		input.MaxResultCount = 1;
		var request = StudentRecordPayloadService.Canonical(JsonSerializer.Serialize(input, StudentRecordPayloadService.JsonOptions));
		var key = $"{Export.JobType}:{clientId:N}";
		var requester = CurrentUser.GetId();
		var tenant = CurrentTenant.Id!.Value;
		using var creation = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		await exportLock.AcquireAsync(tenant, requester, clientId);
		var job = await jobs.FindAsync(row => row.RequestedBy == requester && row.TenantId == tenant && row.ClientKey == key);
		if (job == null)
		{
			// Retain old saved requests and retries, but do not create new low-attendance exports.
			if (input.BelowTargetOnly) throw new BusinessException(Export.Invalid);
			var hash = await export.CaptureAsync(input);
			await export.EnsureHasRowsAsync(input, definition);
			if (hash != await export.CaptureAsync(input)) throw new BusinessException(Export.AuthorityChanged);
			job = new StudentRecordReportJob(GuidGenerator.Create(), tenant, requester, key, definition.JobType, request, hash, Now.AddDays(7));
			await jobs.InsertAsync(job, autoSave: true);
		}
		else if (job.ReportType != definition.JobType || StudentRecordPayloadService.Canonical(job.RequestJson) != request)
			throw new BusinessException("Students:Attendance:ReportRequestConflict");
		var result = await MapAsync(job, Now, canExport: true, []);
		await creation.CompleteAsync();
		return result;
	}

	public async Task<PagedResultDto<AttendanceRegisterExportDto>> GetListAsync(AttendanceRegisterExportHistoryInput input)
	{
		await actors.EnsureActiveAsync();
		var query = (await jobs.GetQueryableAsync()).Where(job => job.TenantId == CurrentTenant.Id &&
			job.RequestedBy == CurrentUser.Id && job.ReportType.StartsWith(Export.JobPrefix));
		if (!string.IsNullOrWhiteSpace(input.ReportType))
		{
			var jobType = Export.Definition(input.ReportType).JobType;
			query = query.Where(job => job.ReportType == jobType);
		}
		var now = Now;
		var term = input.Search?.Trim().ToLowerInvariant();
		if (TryReadFileSearch(term, out var date, out var format, out var fileReportType))
		{
			var until = date.AddDays(1);
			query = query.Where(row => row.CreationTime >= date && row.CreationTime < until && row.ReportType == fileReportType);
			// Format lives in the saved request. Inspect only this owner's jobs for the one date in the file name.
			var matches = (await AsyncExecuter.ToListAsync(SortHistory(query, input.Sorting, now).ThenBy(row => row.Id)))
				.Where(row => Export.ReadRequest(row).Format == format).ToList();
			return new(matches.Count, await MapPageAsync(matches.Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 100)), now));
		}
		if (!string.IsNullOrEmpty(term))
		{
			var matchingTypes = Export.Definitions.Where(report => report.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || report.DisplayTitle(true).Contains(term, StringComparison.OrdinalIgnoreCase) ||
				report.FileStem.Contains(term, StringComparison.Ordinal) || report.DisplayFileStem(true).Contains(term, StringComparison.Ordinal)).Select(report => report.JobType).ToArray();
			var matchesReady = "report ready".Contains(term, StringComparison.Ordinal);
			query = query.Where(row => Enumerable.Contains(matchingTypes, row.ReportType) ||
				(row.ExpiresAt <= now ? "expired" : row.Status.ToLower()).Contains(term) ||
				(matchesReady && row.ExpiresAt > now && row.Status == "Completed"));
		}
		var count = await AsyncExecuter.CountAsync(query);
		var page = await AsyncExecuter.ToListAsync(SortHistory(query, input.Sorting, now)
			.ThenBy(row => row.Id).Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 100)));
		return new(count, await MapPageAsync(page, now));
	}

	private async Task<List<AttendanceRegisterExportDto>> MapPageAsync(IEnumerable<StudentRecordReportJob> page, DateTimeOffset now)
	{
		var canExport = await permissions.IsGrantedAsync(P.Add);
		var cache = new Dictionary<ScopeKey, string>();
		var items = new List<AttendanceRegisterExportDto>();
		foreach (var job in page) items.Add(await MapAsync(job, now, canExport, cache));
		return items;
	}

	[Authorize(P.Add)]
	public async Task<AttendanceRegisterExportDto> CancelAsync(Guid id)
	{
		var job = await GetOwnedAsync(id);
		var now = Now;
		if (job.ExpiresAt <= now || job.Status is not ("Queued" or "Generating")) throw new BusinessException(Export.NotReady);
		job.Cancel();
		await jobs.UpdateAsync(job, autoSave: true);
		return await MapAsync(job, now, canExport: false, []);
	}

	[Authorize(P.Add)]
	public async Task<FileDownloadResult> DownloadAsync(Guid id)
	{
		if (!await permissions.IsGrantedAsync(P.Add)) throw new Volo.Abp.Authorization.AbpAuthorizationException();
		using var read = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions
		{
			IsTransactional = true,
			IsolationLevel = IsolationLevel.RepeatableRead
		}, requiresNew: true);
		var job = await GetOwnedAsync(id);
		if (job.Status != "Completed" || job.BlobName == null || job.ExpiresAt <= Now) throw new BusinessException(Export.NotReady);
		var request = Export.ReadRequest(job);
		var definition = Export.Definition(request.ReportType);
		if (job.AuthorityHash != await export.CaptureAsync(request)) throw new BusinessException(Export.AuthorityChanged);
		var scopeBytes = await blobs.GetAllBytesOrNullAsync(job.BlobName + ".scope.json") ?? throw new BusinessException(Export.AuthorityChanged);
		var subjects = JsonSerializer.Deserialize<Guid[]>(scopeBytes);
		if (subjects is not { Length: > 0 } || (!definition.Summary && subjects.Length != job.RowCount)) throw new BusinessException(Export.AuthorityChanged);
		await export.EnsureSubjectsAsync(request, subjects);
		var content = await blobs.GetAllBytesOrNullAsync(job.BlobName) ?? throw new BusinessException(Export.NotReady);
		await LazyServiceProvider.LazyGetRequiredService<StudentReportExportAudit>().ReleasedAsync(job, request.Format == Export.Pdf);
		await read.CompleteAsync();
		return new(content, request.Format == Export.Pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
			FileName(job, definition, request.Format, request.Criteria != null));
	}

	private async Task<StudentRecordReportJob> GetOwnedAsync(Guid id)
	{
		await actors.EnsureActiveAsync();
		return await jobs.GetAsync(row => row.Id == id && row.TenantId == CurrentTenant.Id && row.RequestedBy == CurrentUser.Id && row.ReportType.StartsWith(Export.JobPrefix));
	}

	private async Task<AttendanceRegisterExportDto> MapAsync(StudentRecordReportJob job, DateTimeOffset now, bool canExport, Dictionary<ScopeKey, string> cache)
	{
		var request = Export.ReadRequest(job);
		var definition = Export.Definition(request.ReportType);
		var expired = job.ExpiresAt <= now;
		var canDownload = false;
		if (canExport && !expired && job.Status == "Completed" && job.BlobName != null)
		{
			var key = new ScopeKey(request.AcademicYearId, request.BoardId, request.EducationMediumId, request.StandardId, request.DivisionId, request.AssignedClassesOnly,
				request.Criteria == null ? null : JsonSerializer.Serialize(new { request.Criteria.BoardIds, request.Criteria.MediumIds, request.Criteria.ClassIds, request.Criteria.DivisionIds }));
			if (!cache.TryGetValue(key, out var hash)) cache[key] = hash = await export.CaptureAsync(request);
			canDownload = hash == job.AuthorityHash;
		}
		return new()
		{
			Id = job.Id, ReportType = definition.ReportType, Request = request, Format = request.Format, FileName = FileName(job, definition, request.Format, request.Criteria != null),
			Status = expired ? "Expired" : job.Status, CreationTime = job.CreationTime, ExpiresAt = job.ExpiresAt, RowCount = job.RowCount,
			CompletedAt = job.Status == "Completed" ? job.LastModificationTime : null, ErrorCode = job.ErrorCode,
			CanDownload = canDownload, CanCancel = canExport && !expired && job.Status is "Queued" or "Generating"
		};
	}

	private static string FileName(StudentRecordReportJob job, AttendanceReportDefinition definition, string format, bool enhanced) =>
		$"{definition.DisplayFileStem(enhanced)}-{job.CreationTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.{(format == Export.Pdf ? "pdf" : "xlsx")}";

	private static bool TryReadFileSearch(string? term, out DateTime date, out string format, out string jobType)
	{
		date = default;
		format = string.Empty;
		jobType = string.Empty;
		if (term == null) return false;
		const string dateFormat = "yyyy-MM-dd";
		var extensionStart = term.LastIndexOf('.');
		var stemEnd = extensionStart - dateFormat.Length - 1;
		if (stemEnd <= 0 || term[stemEnd] != '-') return false;
		var stem = term[..stemEnd];
		var definition = Export.Definitions.FirstOrDefault(report => report.FileStem == stem || report.DisplayFileStem(true) == stem);
		if (definition == null || !DateTime.TryParseExact(term.AsSpan(stemEnd + 1, dateFormat.Length), dateFormat, CultureInfo.InvariantCulture,
			DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date) || date.Date == DateTime.MaxValue.Date) return false;
		format = term[(extensionStart + 1)..] switch { "pdf" => Export.Pdf, "xlsx" => Export.Excel, _ => string.Empty };
		jobType = definition.JobType;
		return format.Length != 0;
	}

	private static IOrderedQueryable<StudentRecordReportJob> SortHistory(IQueryable<StudentRecordReportJob> query, string? sorting, DateTimeOffset now) =>
		sorting?.Trim().ToLowerInvariant() switch
		{
			"status asc" => query.OrderBy(row => row.ExpiresAt <= now ? "Expired" : row.Status),
			"status desc" => query.OrderByDescending(row => row.ExpiresAt <= now ? "Expired" : row.Status),
			"rowcount asc" => query.OrderBy(row => row.RowCount),
			"rowcount desc" => query.OrderByDescending(row => row.RowCount),
			"expiresat asc" => query.OrderBy(row => row.ExpiresAt),
			"expiresat desc" => query.OrderByDescending(row => row.ExpiresAt),
			"completedat asc" => query.OrderBy(row => row.Status == "Completed" ? row.LastModificationTime : null),
			"completedat desc" => query.OrderByDescending(row => row.Status == "Completed" ? row.LastModificationTime : null),
			"reporttype asc" => query.OrderBy(row => row.ReportType),
			"reporttype desc" => query.OrderByDescending(row => row.ReportType),
			"filename asc" => query.OrderBy(row => row.ReportType).ThenBy(row => row.CreationTime),
			"filename desc" => query.OrderByDescending(row => row.ReportType).ThenByDescending(row => row.CreationTime),
			"creationtime asc" => query.OrderBy(row => row.CreationTime),
			_ => query.OrderByDescending(row => row.CreationTime)
		};

	private sealed record ScopeKey(Guid Year, Guid? Board, Guid? Medium, Guid? Standard, Guid? Division, bool AssignedOnly, string? Criteria);
}
