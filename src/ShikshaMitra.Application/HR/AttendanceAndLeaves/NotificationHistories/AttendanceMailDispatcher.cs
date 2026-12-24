using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

public sealed class AttendanceMailDispatcher(
	ICurrentTenant tenant, ITenantStore schools, IUnitOfWorkManager units, IClock clock,
	IRepository<NotificationInfo, Guid> queue, IAutomatedNotificationsRepository rules,
	IRepository<EmployeeAttendance, Guid> marks, IRepository<Employee, Guid> employees,
	IRepository<IdentityUser, Guid> users, IAsyncQueryableExecuter queries,
	IEnumerable<INotificationChannelSender> senders) : ITransientDependency
{
	public async Task DispatchAsync(Guid id, CancellationToken token)
	{
		if (tenant.Id is not Guid school) return;
		var sender = senders.Single(x => x.Channel == CommunicationChannelType.Email);
		NotificationChannelSendRequest? request;
		try
		{
			request = await ClaimAsync(school, id, token);
		}
		catch (AbpDbConcurrencyException)
		{
			// Another worker committed the claim first. Never send before commit.
			return;
		}

		if (request == null) return;
		var result = await sender.SendAsync(request, token);
		using var outcome = units.Begin(requiresNew: true, isTransactional: true);
		var row = await queue.GetAsync(id, cancellationToken: token);
		if (row.TenantId != school) return;
		row.RecordOutcome(request.AttemptNumber, clock.Now.ToUniversalTime(), result.Acceptance switch
		{
			NotificationProviderAcceptance.Accepted => true,
			NotificationProviderAcceptance.Rejected => false,
			_ => null
		}, result.IsTransient);
		await queue.UpdateAsync(row, cancellationToken: token);
		await outcome.CompleteAsync(token);
	}

	private async Task<NotificationChannelSendRequest?> ClaimAsync(Guid school, Guid id, CancellationToken token)
	{
		using var claim = units.Begin(requiresNew: true, isTransactional: true);
		var row = await queue.FindAsync(id, cancellationToken: token);
		if (row?.TenantId != school || row.DueAt is null || row.DueAt > clock.Now.ToUniversalTime()) return null;
		var address = row.DeliveryStatus == "PENDING" ? await ResolveAddressAsync(school, row, token) : null;
		var claimed = row.TryClaim(clock.Now.ToUniversalTime(), address != null);
		await queue.UpdateAsync(row, cancellationToken: token);
		await claim.CompleteAsync(token);
		if (!claimed) return null;

		var status = row.NotificationType switch
		{
			EmployeeAttendanceStatusType.Present => "Present",
			EmployeeAttendanceStatusType.HalfDayLeave => "Half day",
			EmployeeAttendanceStatusType.FullDayLeave => "Absent",
			_ => throw new InvalidOperationException("Unsupported attendance status.")
		};
		return new(id, id.ToString("N"), row.RuleId!.Value, CommunicationChannelType.Email, address!,
			"Staff attendance update", $"<p>Your attendance for {row.AttendanceDate:yyyy-MM-dd} was marked {status}.</p>",
			null, "en", row.Attempts);
	}

	private async Task<string?> ResolveAddressAsync(Guid school, NotificationInfo row, CancellationToken token)
	{
		if (await schools.FindAsync(school) is not { IsActive: true }) return null;
		var rule = await rules.FindAsync(x => x.TenantId == school && x.Id == row.RuleId &&
			x.EmployeeAttendanceStatusType == row.NotificationType, cancellationToken: token);
		if (rule == null || !rule.NotificationMethods.Contains(NotificationMethodType.Email)) return null;

		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		var recipient = from employee in await employees.GetQueryableAsync()
			join user in await users.GetQueryableAsync() on employee.UserId equals user.Id
			join mark in await marks.GetQueryableAsync() on employee.Id equals mark.EmployeeId
			where employee.TenantId == school && employee.Id == row.EmployeeId &&
				employee.EmployeeStatusType == EmployeeStatusType.Active &&
				user.TenantId == school && user.IsActive && user.EmailConfirmed &&
				(user.LockoutEnd == null || user.LockoutEnd <= now) &&
				mark.TenantId == school && mark.AttendanceDate == row.AttendanceDate && mark.StatusType == row.NotificationType
			select user.Email;
		var email = await queries.SingleOrDefaultAsync(recipient, token);
		return MailAddress.TryCreate(email, out var address) && address.Address == email ? email : null;
	}
}
