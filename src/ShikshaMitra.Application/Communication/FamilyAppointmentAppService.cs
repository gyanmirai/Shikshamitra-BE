using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Common;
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
	INotificationPersonalWriteLock writeLock) : ApplicationService, IFamilyAppointmentAppService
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
		if (string.Equals(input.Decision, "Approved", StringComparison.OrdinalIgnoreCase))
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
		row.Decide(input.Decision, input.DeclineReason, DateTimeOffset.UtcNow);
		await appointments.UpdateAsync(row, autoSave: true);
		await NotifyDecisionAsync(row);
		return Map(row);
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
		row.TeacherId, row.TeacherName, row.Reason, row.StartAt, row.DurationMinutes, row.Status, row.DeclineReason, row.CreatedAt);
}

