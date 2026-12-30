using System;
using System.Data;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.Notifications;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Attendance;

/// <summary>
/// Application service for managing student leave requests
/// </summary>
[RemoteService(false)]
public class StudentLeaveAppService(
	IStudentLeaveRepository studentLeaveRepository,
	IStudentRepository studentRepository,
	StudentScopeAccessService studentScopeAccessService,
	IRepository<AcademicYear, Guid> years,
	IRepository<StudentEnrollment, Guid> enrollments,
	AttendancePolicyResolver attendancePolicies
) : ApplicationService, IStudentLeaveAppService
{
	private StudentLeaveManager LeaveManager => LazyServiceProvider.LazyGetRequiredService<StudentLeaveManager>();
	private StudentNotificationCapture Notifications => LazyServiceProvider.LazyGetRequiredService<StudentNotificationCapture>();

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.View)]
	public async Task<PagedResultDto<StudentLeaveDto>> GetListAsync(GetStudentLeaveListInput input)
	{
		var scopedStudentIds = await GetScopedStudentQueryAsync(input);
		var tableFilters = ParseTableFilters(input.TableFilters);

		var totalCount = await studentLeaveRepository.GetCountAsync(
			input.FilterText,
			input.StudentId,
			input.EducationMediumId,
			input.StandardId,
			input.DivisionId,
			input.StudentLeaveTypeId,
			input.Status,
			input.StartDate,
			input.EndDate,
			tenantId: CurrentTenant.Id,
			scopedStudentIds: scopedStudentIds,
			tableFilters: tableFilters);

		var leaves = await studentLeaveRepository.GetListProjectionAsync(
			input.FilterText,
			input.StudentId,
			input.EducationMediumId,
			input.StandardId,
			input.DivisionId,
			input.StudentLeaveTypeId,
			input.Status,
			input.StartDate,
			input.EndDate,
			input.Sorting,
			input.MaxResultCount,
			input.SkipCount,
			tenantId: CurrentTenant.Id,
			scopedStudentIds: scopedStudentIds,
			tableFilters: tableFilters);

		var leaveDtos = leaves.Select(leave => MapToDto(leave)).ToList();

		return new PagedResultDto<StudentLeaveDto>(totalCount, leaveDtos);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.View)]
	public Task<StudentLeaveStatusCountsDto> GetStatusCountsAsync(GetStudentLeaveListInput input) => ReadStatusCountsAsync(input);

	internal async Task<long> CountAssignedPendingAsync(Guid academicYearId, Guid[] divisionIds)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.View);
		if (divisionIds.Length == 0) return 0;
		return (await ReadStatusCountsAsync(new() { AcademicYearId = academicYearId }, divisionIds)).PendingCount;
	}

	private async Task<StudentLeaveStatusCountsDto> ReadStatusCountsAsync(GetStudentLeaveListInput input, Guid[]? divisionIds = null)
	{
		var scopedStudentIds = await GetScopedStudentQueryAsync(input);
		var tableFilters = ParseTableFilters(input.TableFilters)
			.Where(filter => !filter.Column.Equals("status", StringComparison.OrdinalIgnoreCase)).ToList();
		var counts = (await studentLeaveRepository.GetStatusCountsAsync(
			input.FilterText,
			input.StudentId,
			input.EducationMediumId,
			input.StandardId,
			input.DivisionId,
			input.StudentLeaveTypeId,
			input.StartDate,
			input.EndDate,
			tenantId: CurrentTenant.Id,
			scopedStudentIds: scopedStudentIds,
			tableFilters: tableFilters, divisionIds: divisionIds)).ToDictionary(row => row.Status, row => row.Count);

		return new StudentLeaveStatusCountsDto
		{
			PendingCount = counts.GetValueOrDefault(StudentLeaveStatusEnum.Pending),
			ApprovedCount = counts.GetValueOrDefault(StudentLeaveStatusEnum.Approved),
			RejectedCount = counts.GetValueOrDefault(StudentLeaveStatusEnum.Rejected)
		};
	}

	private static IReadOnlyList<StudentLeaveTableFilter> ParseTableFilters(string? json)
	{
		if (string.IsNullOrWhiteSpace(json)) return [];
		if (json.Length > 4096) throw new BusinessException("StudentLeave:InvalidTableFilters");
		try
		{
			var filters = JsonSerializer.Deserialize<List<StudentLeaveTableFilter>>(json,
				new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
			if (filters.Count > 20 || filters.Any(filter => filter == null ||
				string.IsNullOrWhiteSpace(filter.Column) || string.IsNullOrWhiteSpace(filter.Type) ||
				filter.Value?.Length > 200 || filter.Min?.Length > 64 || filter.Max?.Length > 64))
				throw new BusinessException("StudentLeave:InvalidTableFilters");
			return filters;
		}
		catch (JsonException)
		{
			throw new BusinessException("StudentLeave:InvalidTableFilters");
		}
	}

	private async Task<IQueryable<Guid>> GetScopedStudentQueryAsync(GetStudentLeaveListInput input)
	{
		var scopedStudents = await studentScopeAccessService.ApplyCurrentUserScopeAsync(
			await studentRepository.GetQueryableWithoutAutoIncludesAsync());
		if (input.BoardId.HasValue) scopedStudents = scopedStudents.Where(s => s.AcademicBoardId == input.BoardId.Value);
		if (input.OrganizationId.HasValue)
		{
			scopedStudents = scopedStudents.Where(s => s.AcademicMediumStageId == input.OrganizationId.Value);
		}
		if (input.AcademicYearId.HasValue)
		{
			await studentScopeAccessService.EnsureCanAccessAcademicYearAsync(input.AcademicYearId.Value, "read attendance leave requests");
			var year = await years.GetAsync(y => y.Id == input.AcademicYearId.Value && y.TenantId == CurrentTenant.Id);
			var membership = (await enrollments.GetQueryableAsync()).Where(e => e.TenantId == CurrentTenant.Id && e.AcademicYearId == year.Id);
			scopedStudents = scopedStudents.Where(student => membership.Any(enrollment => enrollment.StudentId == student.Id));
			var policy = await attendancePolicies.ResolveAsync(year.Id, Clock.Now.Date);
			var zone = TimeZoneInfo.FindSystemTimeZoneById(policy.Options.SchoolTimeZone);
			var yearStart = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(year.StartDate.Date, DateTimeKind.Unspecified), zone));
			var yearEnd = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(year.EndDate.Date.AddDays(1), DateTimeKind.Unspecified), zone)).AddTicks(-1);
			input.StartDate = input.StartDate.HasValue && input.StartDate > yearStart ? input.StartDate : yearStart;
			input.EndDate = input.EndDate.HasValue && input.EndDate < yearEnd ? input.EndDate : yearEnd;
		}

		return scopedStudents.Select(s => s.Id);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.View)]
	public async Task<StudentLeaveDto> GetAsync(Guid id)
	{
		var leave = await studentLeaveRepository.GetWithDetailsAsync(id);

		if (leave == null)
		{
			throw new BusinessException("StudentLeave:NotFound")
				.WithData("Id", id);
		}
		await studentScopeAccessService.EnsureCanAccessLeaveAsync(leave, nameof(GetAsync));

		return MapToDto(leave);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.Add)]
	public async Task<StudentLeaveDto> CreateAsync(CreateStudentLeaveDto input)
	{
		var student = await studentScopeAccessService.GetStudentAsync(input.StudentId, nameof(CreateAsync));
		var leave = await LeaveManager.CreateAsync(
			student,
			input.StudentLeaveTypeId,
			input.IsHalfDay,
			input.LeaveDate,
			input.EndDate,
			input.Description,
			input.Attachment,
			input.AttachmentFileName,
			input.AttachmentContentType);

		await EnsureNoApprovedOverlapAsync(student, leave);
		leave.RecordRequestOrigin(null);
		await studentLeaveRepository.InsertAsync(leave, autoSave: true);

		// Reload with details for complete DTO
		var leaveWithDetails = await studentLeaveRepository.GetWithDetailsAsync(leave.Id);

		return MapToDto(leaveWithDetails!);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.Add)]
	public async Task<StudentLeaveDto> UpdateAsync(Guid id, UpdateStudentLeaveDto input)
	{
		var leave = await studentLeaveRepository.GetAsync(id);

		if (leave == null)
		{
			throw new BusinessException("StudentLeave:NotFound")
				.WithData("Id", id);
		}
		await studentScopeAccessService.EnsureCanAccessLeaveAsync(leave, nameof(UpdateAsync));
		var student = await studentScopeAccessService.GetStudentAsync(leave.StudentId, nameof(UpdateAsync));
		var retainAttachment = input.Attachment == null && !input.RemoveAttachment;

		await LeaveManager.UpdateAsync(
			leave,
			input.StudentLeaveTypeId,
			input.IsHalfDay,
			input.LeaveDate,
			input.EndDate,
			input.Description,
			retainAttachment ? leave.Attachment : input.Attachment,
			retainAttachment ? leave.AttachmentFileName : input.Attachment == null ? null : input.AttachmentFileName,
			retainAttachment ? leave.AttachmentContentType : input.Attachment == null ? null : input.AttachmentContentType);

		await EnsureNoApprovedOverlapAsync(student, leave);
		await studentLeaveRepository.UpdateAsync(leave, autoSave: true);

		// Reload with details for complete DTO
		var leaveWithDetails = await studentLeaveRepository.GetWithDetailsAsync(leave.Id);

		return MapToDto(leaveWithDetails!);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.Delete)]
	public async Task DeleteAsync(Guid id)
	{
		var leave = await studentLeaveRepository.GetAsync(id);

		if (leave == null)
		{
			throw new BusinessException("StudentLeave:NotFound")
				.WithData("Id", id);
		}
		await studentScopeAccessService.EnsureCanAccessLeaveAsync(leave, nameof(DeleteAsync));

		// Optional: Only allow deletion of pending leaves
		if (leave.Status != StudentLeaveStatusEnum.Pending)
		{
			throw new BusinessException("StudentLeave:CannotDeleteNonPending")
				.WithData("Status", leave.Status);
		}

		await studentLeaveRepository.DeleteAsync(leave, autoSave: true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.Add)]
	public Task<StudentLeaveDto> ApproveAsync(Guid id, ApproveRejectStudentLeaveDto input) => AttendanceCommandConflictMapper.ExecuteAsync(() => ApproveCoreAsync(id, input));
	private async Task<StudentLeaveDto> ApproveCoreAsync(Guid id, ApproveRejectStudentLeaveDto input)
	{
		using var work = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
		if (input.Status != StudentLeaveStatusEnum.Approved)
		{
			throw new BusinessException("StudentLeave:InvalidApproveStatus")
				.WithData("ExpectedStatus", StudentLeaveStatusEnum.Approved)
				.WithData("ActualStatus", input.Status);
		}

		var leave = await studentLeaveRepository.GetAsync(id);

		if (leave == null)
		{
			throw new BusinessException("StudentLeave:NotFound")
				.WithData("Id", id);
		}
		await studentScopeAccessService.EnsureCanAccessLeaveAsync(leave, nameof(ApproveAsync));
		var reviewerId = CurrentUser.Id ?? throw new AbpAuthorizationException();
		if (reviewerId == Guid.Empty) throw new AbpAuthorizationException();
		if (leave.CreatorId == reviewerId || StudentLeave.ReadRequestOrigin(leave.ExtraProperties).GuardianId == reviewerId)
			throw new BusinessException(AttendanceOperationErrorCodes.LeaveSelfApproval);
		var student = await studentScopeAccessService.GetStudentAsync(leave.StudentId, nameof(ApproveAsync));
		await EnsureNoApprovedOverlapAsync(student, leave);

		await Notifications.LockChangesAsync([leave.StudentId]);
		await LeaveManager.ApproveAsync(leave, input.Remarks);
		await studentLeaveRepository.UpdateAsync(leave, autoSave: true);
		await Notifications.LeaveAsync(leave, CurrentUser.Id);

		// Reload with details for complete DTO
		var leaveWithDetails = await studentLeaveRepository.GetWithDetailsAsync(leave.Id);

		var result = MapToDto(leaveWithDetails!); await work.CompleteAsync(); return result;
	}

	private async Task EnsureNoApprovedOverlapAsync(Student student, StudentLeave leave)
	{
		var policy = await attendancePolicies.ResolveAsync(student.AcademicYearId, leave.LeaveDate.UtcDateTime.Date);
		var zone = TimeZoneInfo.FindSystemTimeZoneById(policy.Options.SchoolTimeZone);
		var localStart = TimeZoneInfo.ConvertTime(leave.LeaveDate, zone).Date;
		var localEnd = TimeZoneInfo.ConvertTime(leave.EndDate ?? leave.LeaveDate, zone).Date;
		var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localStart, zone));
		var endExclusive = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localEnd.AddDays(1), zone));
		var approved = await studentLeaveRepository.GetApprovedForAttendanceAsync(
			[student.Id], start, endExclusive, CurrentTenant.Id);
		var conflict = approved.Where(candidate => candidate.Id != leave.Id)
			.OrderBy(candidate => candidate.LeaveDate).ThenBy(candidate => candidate.Id).FirstOrDefault();
		if (conflict is null) return;

		var name = $"{student.FirstName} {student.LastName}".Trim();
		var from = TimeZoneInfo.ConvertTime(conflict.LeaveDate, zone).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
		var to = TimeZoneInfo.ConvertTime(conflict.EndDate ?? conflict.LeaveDate, zone).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
		throw new BusinessException(AttendanceOperationErrorCodes.OverlappingApprovedLeave)
			.WithData("StudentName", name)
			.WithData("StartDate", from)
			.WithData("EndDate", to);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.Add)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<StudentLeaveDto> RejectAsync(Guid id, ApproveRejectStudentLeaveDto input)
	{
		if (input.Status != StudentLeaveStatusEnum.Rejected)
		{
			throw new BusinessException("StudentLeave:InvalidRejectStatus")
				.WithData("ExpectedStatus", StudentLeaveStatusEnum.Rejected)
				.WithData("ActualStatus", input.Status);
		}

		if (string.IsNullOrWhiteSpace(input.RejectionReason))
		{
			throw new BusinessException("StudentLeave:RejectionReasonRequired");
		}

		var leave = await studentLeaveRepository.GetAsync(id);

		if (leave == null)
		{
			throw new BusinessException("StudentLeave:NotFound")
				.WithData("Id", id);
		}
		await studentScopeAccessService.EnsureCanAccessLeaveAsync(leave, nameof(RejectAsync));

		await LeaveManager.RejectAsync(leave, input.RejectionReason, input.Remarks);
		await studentLeaveRepository.UpdateAsync(leave, autoSave: true);
		await Notifications.LeaveAsync(leave, CurrentUser.Id);

		// Reload with details for complete DTO
		var leaveWithDetails = await studentLeaveRepository.GetWithDetailsAsync(leave.Id);

		return MapToDto(leaveWithDetails!);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.View)]
	public async Task<StudentLeaveAttachmentDto> GetAttachmentAsync(Guid id)
	{
		var leave = await studentLeaveRepository.GetAsync(id);

		if (leave == null)
		{
			throw new BusinessException("StudentLeave:NotFound")
				.WithData("Id", id);
		}
		await studentScopeAccessService.EnsureCanAccessLeaveAsync(leave, nameof(GetAttachmentAsync));

		if (leave.Attachment == null || leave.Attachment.Length == 0)
		{
			throw new BusinessException("StudentLeave:NoAttachment")
				.WithData("Id", id);
		}

		return new StudentLeaveAttachmentDto
		{
			FileContent = leave.Attachment,
			FileName = leave.AttachmentFileName ?? "attachment",
			ContentType = leave.AttachmentContentType ?? "application/octet-stream"
		};
	}

	private static StudentLeaveDto MapToDto(StudentLeaveListItem leave) => new() {
		Id = leave.Id, StudentId = leave.StudentId, StudentName = $"{leave.FirstName} {leave.LastName}".Trim(),
		OrganizationName = leave.OrganizationName, ClassName = leave.ClassName, DivisionName = leave.DivisionName,
		StudentLeaveTypeId = leave.StudentLeaveTypeId, LeaveTypeName = leave.LeaveTypeName ?? string.Empty, LeaveTypeColor = leave.LeaveTypeColor ?? "#000000",
		IsHalfDay = leave.IsHalfDay, LeaveDate = leave.LeaveDate, EndDate = leave.EndDate, TotalDays = leave.TotalDays,
		Description = leave.Description, Remarks = leave.Remarks, Status = leave.Status, RejectionReason = leave.RejectionReason,
		HasAttachment = leave.HasAttachment, AttachmentFileName = leave.AttachmentFileName,
		AttachmentSize = leave.AttachmentSize, CreationTime = leave.CreationTime,
		CreatorId = leave.CreatorId, LastModificationTime = leave.LastModificationTime, LastModifierId = leave.LastModifierId };

	/// <summary>Maps a detail or mutation result, whose aggregate/attachment read is required by that operation.</summary>
	private StudentLeaveDto MapToDto(StudentLeave leave) => new StudentLeaveDto
	{
		Id = leave.Id,
		StudentId = leave.StudentId,
		StudentName = leave.Student != null
				? $"{leave.Student.FirstName} {leave.Student.LastName}".Trim()
				: string.Empty,
		OrganizationName = leave.Student?.AcademicMedium?.Name,
		ClassName = leave.Student?.Standard?.Name,
		DivisionName = leave.Student?.Division?.Name,
		StudentLeaveTypeId = leave.StudentLeaveTypeId,
		LeaveTypeName = leave.StudentLeaveType?.LeaveTypeName ?? string.Empty,
		LeaveTypeColor = leave.StudentLeaveType?.Color ?? "#000000",
		IsHalfDay = leave.IsHalfDay,
		LeaveDate = leave.LeaveDate,
		EndDate = leave.EndDate,
		TotalDays = leave.TotalDays,
		Description = leave.Description,
		Remarks = leave.Remarks,
		Status = leave.Status,
		RejectionReason = leave.RejectionReason,
		HasAttachment = leave.Attachment != null && leave.Attachment.Length > 0,
		AttachmentFileName = leave.AttachmentFileName,
		AttachmentSize = leave.Attachment?.Length,
		CreationTime = leave.CreationTime,
		CreatorId = leave.CreatorId,
		LastModificationTime = leave.LastModificationTime,
		LastModifierId = leave.LastModifierId
	};

}
