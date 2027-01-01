using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Transport;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Reports.View)]
public class StudentRecordReportAppService(IRepository<StudentRecordReportJob, Guid> jobs,
	Lazy<StudentRecordReportGenerator> generator, StudentRecordReportAuthority authority, IBlobContainer blobs)
	: ApplicationService, IStudentRecordReportAppService
{
	private static readonly Dictionary<string, string> ReportTitles = new()
	{
		["Directory"] = "Student directory",
		["Changes"] = "Record changes",
		["Documents"] = "Document issuance",
		["Transitions"] = "Year-end and transitions",
		[StudentDivisionStrengthReportQueryService.ReportType] = "Class & Division Strength",
		["GenderStrength"] = "Gender by Class & Division",
		["GenderSummary"] = "Gender Distribution",
		["MotherTongueSummary"] = "Mother Tongue Distribution",
		["AgeSummary"] = "Age Distribution",
		[StudentDemographicReportQueryService.ReligionReport] = "Religion Distribution",
		[StudentDemographicReportQueryService.CasteCategoryReport] = "Caste Category Distribution",
		[StudentDemographicReportQueryService.BloodGroupReport] = "Blood Group Distribution",
		[StudentActiveListReportQueryService.DivisionReport] = "Students by Division",
		[StudentActiveListReportQueryService.GrNumberReport] = "Students by GR Number",
		[StudentActiveListReportQueryService.AgeReport] = "Student Age List",
		[StudentActiveListReportQueryService.ContactReport] = "Student Contact List",
		[StudentBirthdayReportQueryService.ReportType] = "Student Birthdays",
		["LeftStudentList"] = "Student Exits",
		[StudentOperationalReportTypes.AddressLabels] = "Address Labels",
		[StudentOperationalReportTypes.DetailForm] = "Student Information",
		[StudentOperationalReportTypes.Register] = "Student Register",
		[StudentOperationalReportTypes.RegisterWithAddress] = "Student Register with Address",
		[StudentOperationalReportTypes.NewAdmissions] = "New Student Admissions",
		[StudentOperationalReportTypes.AdmissionCategory] = "Students by Admission Type",
		[StudentOperationalReportTypes.Verification] = "Student Data Quality",
		["UdiseBaseline"] = "UDISE+ Student Status",
		["GujaratCompliance"] = "GSEB Compliance",
		["IdentityExceptions"] = "Aadhaar & APAAR Issues",
		["EligibilityTracking"] = "Benefits & Certificates"
	};

	public async Task<StudentRecordReportPreviewDto> PreviewAsync(StudentRecordReportInput input)
	{
		StudentRecordReportFormats.Validate(input.Format);
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		return await generator.Value.GeneratePageAsync(input);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Reports.Add)]
	public async Task<StudentRecordReportJobDto> CreateAsync(StudentRecordReportInput input)
	{
		await LazyServiceProvider.LazyGetRequiredService<StudentRecordsActorService>().EnsureActiveAsync();
		if (!CurrentTenant.Id.HasValue || string.IsNullOrWhiteSpace(input.ClientKey)) throw new BusinessException("Students:Records:InvalidReport");
		StudentRecordReportFormats.Validate(input.Format);
		StudentListReportCriteria.Normalize(input);
		var firstPage = await generator.Value.GeneratePageAsync(new() { ReportType = input.ReportType, AcademicYearId = input.AcademicYearId, StudentId = input.StudentId,
			BoardId = input.BoardId, MediumId = input.MediumId, StandardId = input.StandardId, DivisionId = input.DivisionId,
			Status = input.Status, AgeAsOf = input.AgeAsOf, ExitFrom = input.ExitFrom, ExitTo = input.ExitTo,
			BirthdayFrom = input.BirthdayFrom, BirthdayTo = input.BirthdayTo, AdmissionFrom = input.AdmissionFrom,
			AdmissionTo = input.AdmissionTo, AdmissionTrack = input.AdmissionTrack, ListFilters = input.ListFilters, MaxResultCount = 1 });
		if (StudentRecordReportFormats.UsesPrintLayout(input.ReportType) && firstPage.TotalCount == 0)
			throw new BusinessException("Students:Records:ReportNoRows");
		input.SkipCount = 0; input.MaxResultCount = 100;
		var json = StudentRecordPayloadService.Canonical(JsonSerializer.Serialize(input, StudentRecordPayloadService.JsonOptions));
		var existing = await jobs.FindAsync(x => x.TenantId == CurrentTenant.Id && x.RequestedBy == CurrentUser.Id &&
			!x.ReportType.StartsWith(AdmissionReportCriteria.JobPrefix) && !x.ReportType.StartsWith(AttendanceRegisterExportService.JobPrefix) &&
			!x.ReportType.StartsWith(TransportReportWorkspaceConstants.JobPrefix) && x.ClientKey == input.ClientKey);
		if (existing != null)
		{
			if (!MatchesRequest(existing, input.ReportType, json)) throw new BusinessException("Students:Records:IdempotencyConflict");
			return await MapAsync(existing);
		}
		var job = new StudentRecordReportJob(GuidGenerator.Create(), CurrentTenant.Id.Value, CurrentUser.GetId(), input.ClientKey,
			input.ReportType, json, await authority.CaptureAsync(input.ReportType), new DateTimeOffset(Clock.Now.ToUniversalTime()).AddDays(7));
		await jobs.InsertAsync(job, autoSave: true);
		return await MapAsync(job);
	}
	public async Task<PagedResultDto<StudentRecordReportJobDto>> GetListAsync(PagedResultRequestDto input)
	{
		await LazyServiceProvider.LazyGetRequiredService<StudentRecordsActorService>().EnsureActiveAsync();
		var query = (await jobs.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && x.RequestedBy == CurrentUser.Id &&
			!x.ReportType.StartsWith(AdmissionReportCriteria.JobPrefix) && !x.ReportType.StartsWith(AttendanceRegisterExportService.JobPrefix) &&
			!x.ReportType.StartsWith(TransportReportWorkspaceConstants.JobPrefix));
		var now = DateTimeOffset.UtcNow;
		var history = input as StudentRecordReportHistoryInput;
		var reportType = history?.ReportType?.Trim();
		if (!string.IsNullOrEmpty(reportType))
		{
			if (!ReportTitles.ContainsKey(reportType)) throw new BusinessException("Students:Records:InvalidReport");
			query = query.Where(job => job.ReportType == reportType);
		}
		var search = history?.Search?.Trim();
		if (!string.IsNullOrEmpty(search))
		{
			var matchingTypes = ReportTitles
				.Where(report => report.Value.Contains(search, StringComparison.OrdinalIgnoreCase) ||
					FileSlug(report.Key).Contains(search, StringComparison.OrdinalIgnoreCase))
				.Select(report => report.Key).ToArray();
			var statusTerm = search.ToLowerInvariant();
			query = query.Where(job => Enumerable.Contains(matchingTypes, job.ReportType) ||
				(job.ExpiresAt <= now ? "expired" : job.Status.ToLower()).Contains(statusTerm));
		}

		var count = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(SortHistory(query, history?.Sorting, now)
			.ThenBy(job => job.Id).Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 100)));
		var result = new List<StudentRecordReportJobDto>(rows.Count);
		var authorityHashes = new Dictionary<string, string?>();
		var canExport = await authority.CanExportAsync();
		foreach (var row in rows) result.Add(await MapAsync(row, authorityHashes, now, canExport));
		return new(count, result);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Reports.Add)]
	public async Task<StudentRecordReportJobDto> CancelAsync(Guid id)
	{
		var job = await GetOwnedAsync(id); job.Cancel(); await jobs.UpdateAsync(job, autoSave: true); return await MapAsync(job);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Reports.Add)]
	public async Task<StudentPhotoDownloadDto> DownloadAsync(Guid id)
	{
		if (!await authority.CanExportAsync()) throw new Volo.Abp.Authorization.AbpAuthorizationException();
		var job = await GetOwnedAsync(id);
		if (job.Status != "Completed" || job.ExpiresAt <= DateTimeOffset.UtcNow || job.BlobName == null) throw new BusinessException("Students:Records:ReportNotReady");
		if (job.AuthorityHash != await authority.CaptureAsync(job.ReportType)) throw new BusinessException("Students:Records:ReportAuthorityChanged");
		var request = ReadRequest(job);
		if (StudentListReportExportScopeGuard.IsNamedList(request))
			await LazyServiceProvider.LazyGetRequiredService<StudentListReportExportScopeGuard>().EnsureDownloadAsync(request, job.BlobName);
		var format = StudentRecordReportFormats.Resolve(job.ReportType, request.Format);
		var content = await blobs.GetAllBytesAsync(job.BlobName);
		await LazyServiceProvider.LazyGetRequiredService<StudentReportExportAudit>().ReleasedAsync(job, format == StudentRecordReportFormats.Pdf);
		return new() { Content = content, ContentType = StudentRecordReportFormats.ContentType(format),
			FileName = FileName(job, format) };
	}
	private async Task<StudentRecordReportJob> GetOwnedAsync(Guid id)
	{
		await LazyServiceProvider.LazyGetRequiredService<StudentRecordsActorService>().EnsureActiveAsync();
		return await jobs.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id && x.RequestedBy == CurrentUser.Id &&
			!x.ReportType.StartsWith(AdmissionReportCriteria.JobPrefix) && !x.ReportType.StartsWith(AttendanceRegisterExportService.JobPrefix) &&
			!x.ReportType.StartsWith(TransportReportWorkspaceConstants.JobPrefix));
	}
	private async Task<StudentRecordReportJobDto> MapAsync(StudentRecordReportJob job,
		Dictionary<string, string?>? authorityHashes = null, DateTimeOffset? asOf = null, bool canExport = true)
	{
		var expired = job.ExpiresAt <= (asOf ?? DateTimeOffset.UtcNow);
		var canDownload = false;
		if (canExport && job.Status == "Completed" && !expired)
		{
			if (authorityHashes == null || !authorityHashes.TryGetValue(job.ReportType, out var currentHash))
			{
				try { currentHash = await authority.CaptureAsync(job.ReportType); }
				catch (Volo.Abp.Authorization.AbpAuthorizationException) { currentHash = null; }
				if (authorityHashes != null) authorityHashes[job.ReportType] = currentHash;
			}
			canDownload = job.AuthorityHash == currentHash;
		}
		var request = ReadRequest(job);
		var format = StudentRecordReportFormats.Resolve(job.ReportType, request.Format);
		return new() { Id = job.Id, ReportType = job.ReportType, Status = expired ? "Expired" : job.Status,
			ErrorCode = job.ErrorCode, RowCount = job.RowCount, CreationTime = job.CreationTime, ExpiresAt = job.ExpiresAt,
			CompletedAt = job.Status == "Completed" ? job.LastModificationTime : null,
			CanDownload = canDownload, Format = format, FileName = FileName(job, format), Request = request };
	}

	private static StudentRecordReportInput ReadRequest(StudentRecordReportJob job) =>
		JsonSerializer.Deserialize<StudentRecordReportInput>(job.RequestJson, StudentRecordPayloadService.JsonOptions)!;

	private static bool MatchesRequest(StudentRecordReportJob job, string reportType, string json) =>
		job.RequestJson == json || (job.ReportType == reportType && JsonNode.DeepEquals(
			WithoutExplicitDefaultFormat(job.RequestJson, reportType), WithoutExplicitDefaultFormat(json, reportType)));

	private static JsonObject WithoutExplicitDefaultFormat(string json, string reportType)
	{
		var request = JsonNode.Parse(json)!.AsObject();
		if (request["format"]?.GetValue<string>() == StudentRecordReportFormats.Default(reportType)) request.Remove("format");
		return request;
	}

	private static IOrderedQueryable<StudentRecordReportJob> SortHistory(IQueryable<StudentRecordReportJob> query, string? sorting, DateTimeOffset now) =>
		sorting?.Trim().ToLowerInvariant() switch
		{
			"report type asc" or "reporttype asc" => query.OrderBy(job => job.ReportType),
			"report type desc" or "reporttype desc" => query.OrderByDescending(job => job.ReportType),
			"filename asc" => query.OrderBy(job => job.ReportType).ThenBy(job => job.CreationTime),
			"filename desc" => query.OrderByDescending(job => job.ReportType).ThenByDescending(job => job.CreationTime),
			"created asc" or "creationtime asc" => query.OrderBy(job => job.CreationTime),
			"completed asc" or "completedat asc" => query.OrderBy(job => job.Status == "Completed" ? job.LastModificationTime : null),
			"completed desc" or "completedat desc" => query.OrderByDescending(job => job.Status == "Completed" ? job.LastModificationTime : null),
			"expires asc" or "expiresat asc" => query.OrderBy(job => job.ExpiresAt),
			"expires desc" or "expiresat desc" => query.OrderByDescending(job => job.ExpiresAt),
			"rowcount asc" => query.OrderBy(job => job.RowCount),
			"rowcount desc" => query.OrderByDescending(job => job.RowCount),
			"status asc" => query.OrderBy(job => job.ExpiresAt <= now ? "Expired" : job.Status),
			"status desc" => query.OrderByDescending(job => job.ExpiresAt <= now ? "Expired" : job.Status),
			_ => query.OrderByDescending(job => job.CreationTime)
		};

	private static string FileName(StudentRecordReportJob job, string format) =>
		$"{FileSlug(job.ReportType)}-{job.CreationTime:yyyy-MM-dd}.{StudentRecordReportFormats.Extension(format)}";

	private static string FileSlug(string reportType) => $"student-{reportType.ToLowerInvariant()}";

	internal static string ReportTitle(string reportType) => ReportTitles.GetValueOrDefault(reportType, reportType);
}
