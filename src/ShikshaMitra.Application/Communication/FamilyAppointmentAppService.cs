using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication;

[Authorize, RemoteService(false)]
public class FamilyAppointmentAppService(
	IRepository<FamilyAppointment, Guid> appointments,
	IRepository<Employee, Guid> employees,
	IRepository<IdentityUser, Guid> users,
	IRepository<NotificationInboxItem, Guid> inbox,
	StudentPortalAccessService access,
	MobileAcademicContextAppService academicContext,
	AppointmentTeacherReader teachers,
	INotificationPersonalWriteLock writeLock, IRepository<Student, Guid> students, AdminPermissionAccess admins, StudentScopeAccessService studentScope) : ApplicationService, IFamilyAppointmentAppService
{
	public virtual async Task<List<AppointmentTeacherDto>> GetTeachersAsync(Guid studentId) =>
		await teachers.ReadAsync(await RequirePlacementAsync(studentId));

	[UnitOfWork(true)]
	public virtual async Task<FamilyAppointmentDto> CreateAsync(FamilyAppointmentInput input)
	{
		var placement = await RequirePlacementAsync(input.StudentId);
		var teacher = (await teachers.ReadAsync(placement)).SingleOrDefault(x => x.Id == input.TeacherId)
			?? throw new AbpAuthorizationException();
		var hasRequestId = input.RequestId.HasValue && input.RequestId.Value != Guid.Empty;
		var id = hasRequestId ? input.RequestId!.Value : GuidGenerator.Create();
		if (hasRequestId)
			await writeLock.AcquireAsync([$"family-appointment:create:{CurrentUser.Id!.Value:N}:{id:N}"], CancellationToken.None);
		var existing = await appointments.FindAsync(x => x.TenantId == CurrentTenant.Id && x.Id == id &&
			x.RequesterId == CurrentUser.Id && x.StudentId == input.StudentId);
		if (existing != null)
		{
			if (existing.TeacherId != input.TeacherId || existing.Reason != input.Reason.Trim() ||
				existing.StartAt != input.StartAt || existing.DurationMinutes != input.DurationMinutes)
				throw new BusinessException(FamilyCommunicationErrorCodes.ConflictingRequest);
			return Map(existing);
		}
		var row = new FamilyAppointment(id, CurrentTenant.Id!.Value, input.StudentId, CurrentUser.Id!.Value,
			teacher.Id, teacher.Name, input.Reason, input.StartAt, input.DurationMinutes, DateTimeOffset.UtcNow);
		await appointments.InsertAsync(row, autoSave: true);
		return Map(row);
	}

	public virtual async Task<PagedResultDto<FamilyAppointmentDto>> GetMineAsync(int skipCount, int maxResultCount)
	{
		var studentIds = await ParentStudentIdsAsync();
		return await PageAsync((await appointments.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id &&
			x.RequesterId == CurrentUser.Id && Enumerable.Contains(studentIds, x.StudentId)), skipCount, maxResultCount);
	}

	public virtual async Task<FamilyAppointmentDto> GetMineAsync(Guid id) => Map(await RequireMineAsync(id));

	[UnitOfWork(true)]
	public virtual async Task<FamilyAppointmentDto> CancelAsync(Guid id)
	{
		var row = await RequireMineAsync(id);
		row.Cancel(DateTimeOffset.UtcNow);
		await appointments.UpdateAsync(row, autoSave: true);
		return Map(row);
	}

	public virtual async Task<PagedResultDto<FamilyAppointmentDto>> GetAssignedAsync(int skipCount, int maxResultCount)
	{
		var employee = await RequireTeacherAsync();
		return await PageAsync((await appointments.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id &&
			x.TeacherId == employee.Id), skipCount, maxResultCount);
	}

	public virtual async Task<FamilyAppointmentDto> GetAssignedAsync(Guid id) =>
		Map(await RequireAssignedAsync(id, await RequireTeacherAsync()));

	[UnitOfWork(true)]
	public virtual async Task<FamilyAppointmentDto> DecideAsync(Guid id, FamilyAppointmentDecisionInput input)
	{
		var employee = await RequireTeacherAsync();
		// Serialize approval checks per teacher. The row concurrency stamp also protects cancellation races.
		await writeLock.AcquireAsync([$"family-appointment:{employee.Id:N}"], CancellationToken.None);
		var row = await RequireAssignedAsync(id, employee);
		return await CompleteDecisionAsync(row, input.Decision, input.DeclineReason, false);
	}

	private async Task<FamilyAppointmentDto> CompleteDecisionAsync(FamilyAppointment row, string decision, string? note, bool staff)
	{
		if (string.Equals(decision, "Approved", StringComparison.OrdinalIgnoreCase))
		{
			var start = row.StartAt;
			var end = start.AddMinutes(row.DurationMinutes);
			var candidates = await AsyncExecuter.ToListAsync((await appointments.GetQueryableAsync()).Where(x =>
				x.TenantId == row.TenantId && x.TeacherId == row.TeacherId && x.Id != row.Id &&
				x.Status == "Approved" && x.StartAt < end && x.StartAt > start.AddMinutes(-120))
				.Select(x => new { x.StartAt, x.DurationMinutes }));
			if (candidates.Any(x => x.StartAt.AddMinutes(x.DurationMinutes) > start))
				throw new BusinessException(FamilyCommunicationErrorCodes.AppointmentOverlap);
		}
		if (staff) row.DecideWithNote(decision, note, DateTimeOffset.UtcNow);
		else row.Decide(decision, note, DateTimeOffset.UtcNow);
		await appointments.UpdateAsync(row, autoSave: true);
		await NotifyDecisionAsync(row);
		return Map(row);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Communication.Appointments.View)]
	public virtual async Task<AppointmentWorklist> GetWorklistAsync(AppointmentWorklistInput input)
	{
		await RequireStaffAsync();
		FamilyCommunicationPaging.Validate(input.SkipCount, input.MaxResultCount);
		var (createdFrom, createdTo) = FamilyCommunicationPaging.NormalizeRange(input.CreatedFrom, input.CreatedTo);
		var (startFrom, startTo) = FamilyCommunicationPaging.NormalizeRange(input.StartFrom, input.StartTo);
		var studentQuery = await studentScope.ApplyCurrentUserScopeAsync(await students.GetQueryableAsync());
		if (input.BoardId.HasValue) studentQuery = studentQuery.Where(x => x.AcademicBoardId == input.BoardId);
		if (input.MediumId.HasValue) studentQuery = studentQuery.Where(x => x.AcademicMediumId == input.MediumId);
		if (input.ClassId.HasValue) studentQuery = studentQuery.Where(x => x.StandardId == input.ClassId);
		if (input.DivisionId.HasValue) studentQuery = studentQuery.Where(x => x.DivisionId == input.DivisionId);
		var query = from appointment in await appointments.GetQueryableAsync()
					join student in studentQuery on appointment.StudentId equals student.Id
					where appointment.TenantId == CurrentTenant.Id
					select new { Appointment = appointment, StudentName = (student.FirstName ?? "") + " " + (student.LastName ?? "") };
		if (createdFrom.HasValue) query = query.Where(x => x.Appointment.CreatedAt >= createdFrom.Value);
		if (createdTo.HasValue) query = query.Where(x => x.Appointment.CreatedAt < createdTo.Value);
		if (startFrom.HasValue) query = query.Where(x => x.Appointment.StartAt >= startFrom.Value);
		if (startTo.HasValue) query = query.Where(x => x.Appointment.StartAt < startTo.Value);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(x => x.StudentName.ToLower().Contains(search) ||
				x.Appointment.TeacherName.ToLower().Contains(search) || x.Appointment.Reason.ToLower().Contains(search));
		}
		var counts = await AsyncExecuter.ToListAsync(query.GroupBy(x => x.Appointment.Status)
			.Select(x => new { Status = x.Key, Count = x.LongCount() }));
		var totalCount = counts.SingleOrDefault(x => x.Status == input.Status)?.Count ?? 0;
		var statusCounts = counts.ToDictionary(x => x.Status, x => x.Count);
		if (!input.IncludeItems) return new([], totalCount, statusCounts);
		var rows = await AsyncExecuter.ToListAsync(query.Where(x => x.Appointment.Status == input.Status)
			.OrderByDescending(x => x.Appointment.CreatedAt).ThenByDescending(x => x.Appointment.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		return new(rows.Select(x => new AppointmentWorklistRow(x.Appointment.Id, x.StudentName,
			x.Appointment.TeacherName, x.Appointment.Reason, x.Appointment.StartAt, x.Appointment.DurationMinutes,
			x.Appointment.Status, x.Appointment.DeclineReason, x.Appointment.CreatedAt)).ToList(),
			totalCount, statusCounts);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Communication.Appointments.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Communication.Appointments.Approve)]
	[UnitOfWork(true)]
	public virtual async Task<FamilyAppointmentDto> DecideStaffAsync(Guid id, AppointmentStaffDecisionInput input)
	{
		await RequireStaffAsync();
		var row = await RequireStaffAppointmentAsync(id);
		await writeLock.AcquireAsync([$"family-appointment:{row.TeacherId:N}"], CancellationToken.None);
		return await CompleteDecisionAsync(await RequireStaffAppointmentAsync(id), input.Decision, input.Note, true);
	}

	private async Task<FamilyAppointment> RequireStaffAppointmentAsync(Guid id)
	{
		var row = await appointments.FindAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id)
			?? throw new EntityNotFoundException(typeof(FamilyAppointment), id);
		var scopedStudents = await studentScope.ApplyCurrentUserScopeAsync(await students.GetQueryableAsync());
		if (!await AsyncExecuter.AnyAsync(scopedStudents.Where(x => x.Id == row.StudentId)))
			throw new AbpAuthorizationException();
		return row;
	}

	private async Task RequireStaffAsync()
	{
		if (CurrentTenant.Id == null || CurrentUser.Id == null) throw new AbpAuthorizationException();
		var user = await users.FindAsync(x => x.TenantId == CurrentTenant.Id && x.Id == CurrentUser.Id && x.IsActive);
		if (user == null || (!await admins.IsAdminAsync(user.Id) && !await employees.AnyAsync(x =>
			x.TenantId == CurrentTenant.Id && x.UserId == user.Id && x.EmployeeStatusType == EmployeeStatusType.Active)))
			throw new AbpAuthorizationException();
	}

	private async Task NotifyDecisionAsync(FamilyAppointment row)
	{
		var user = await users.FindAsync(x => x.Id == row.RequesterId && x.TenantId == row.TenantId && x.IsActive);
		if (!StudentPortalAccessService.IsVerifiedAccount(user)) return;
		if (!(await access.GetStudentsForUserAsync(row.RequesterId)).Any(x => x.StudentId == row.StudentId && x.AccountType == "guardian"))
			return;
		var title = row.Status == "Approved" ? "Appointment approved" : "Appointment declined";
		await inbox.InsertAsync(NotificationInboxItem.ForAppointment(GuidGenerator.Create(), row.TenantId!.Value,
			row.RequesterId, row.StudentId, row.Id, title, $"Your appointment request with {row.TeacherName} was {row.Status.ToLowerInvariant()}.",
			$"/communication/appointments?appointmentId={row.Id:D}"), autoSave: true);
	}

	private async Task<MobilePlacement> RequirePlacementAsync(Guid studentId)
	{
		if (!(await ParentStudentIdsAsync()).Contains(studentId)) throw new AbpAuthorizationException();
		var placement = await academicContext.ResolveAsync(new MobileAcademicInput { StudentId = studentId });
		if (!placement.IsGuardian) throw new AbpAuthorizationException();
		return placement;
	}

	private async Task<Guid[]> ParentStudentIdsAsync()
	{
		var ids = (await access.GetMyStudentsAsync()).Where(x => x.AccountType == "guardian").Select(x => x.StudentId).Distinct().ToArray();
		if (ids.Length == 0) throw new AbpAuthorizationException();
		return ids;
	}

	private async Task<FamilyAppointment> RequireMineAsync(Guid id)
	{
		var studentIds = await ParentStudentIdsAsync();
		return await appointments.FindAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id &&
			x.RequesterId == CurrentUser.Id && Enumerable.Contains(studentIds, x.StudentId))
			?? throw new EntityNotFoundException(typeof(FamilyAppointment), id);
	}

	private async Task<Employee> RequireTeacherAsync()
	{
		if (CurrentTenant.Id == null || CurrentUser.Id == null) throw new AbpAuthorizationException();
		var user = await users.FindAsync(x => x.TenantId == CurrentTenant.Id && x.Id == CurrentUser.Id && x.IsActive);
		if (user == null) throw new AbpAuthorizationException();
		return await employees.FindAsync(x => x.TenantId == CurrentTenant.Id && x.UserId == CurrentUser.Id &&
			x.EmployeeStatusType == EmployeeStatusType.Active && x.EmployeeGroup == EmployeeGroupType.Teaching)
			?? throw new AbpAuthorizationException();
	}

	private async Task<FamilyAppointment> RequireAssignedAsync(Guid id, Employee teacher) =>
		await appointments.FindAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id && x.TeacherId == teacher.Id)
		?? throw new EntityNotFoundException(typeof(FamilyAppointment), id);

	private async Task<PagedResultDto<FamilyAppointmentDto>> PageAsync(IQueryable<FamilyAppointment> query,
		int skipCount, int maxResultCount)
	{
		FamilyCommunicationPaging.Validate(skipCount, maxResultCount);
		var count = await AsyncExecuter.LongCountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
			.Skip(skipCount).Take(maxResultCount));
		return new(count, rows.Select(Map).ToList());
	}

	private static FamilyAppointmentDto Map(FamilyAppointment row) => new(row.Id, row.StudentId,
		row.TeacherId, row.TeacherName, row.Reason, row.StartAt, row.DurationMinutes, row.Status, row.Status == "Declined" ? row.DeclineReason : null, row.CreatedAt);
}

