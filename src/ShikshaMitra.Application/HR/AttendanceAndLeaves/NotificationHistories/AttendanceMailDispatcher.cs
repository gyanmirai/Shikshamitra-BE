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
	IRepository<NotificationInfo, Guid> queue, IAttendanceMailClaimStore claims, IAutomatedNotificationsRepository rules,
	IRepository<EmployeeAttendance, Guid> marks, IRepository<Employee, Guid> employees,
	IRepository<IdentityUser, Guid> users, IAsyncQueryableExecuter queries,
	IEnumerable<INotificationChannelSender> senders) : ITransientDependency
{
	public async Task DispatchNextAsync(DateTime cutoff, int capacity, CancellationToken token)
	{
		if (tenant.Id is not Guid school) return;
		var sender = senders.Single(x => x.Channel == CommunicationChannelType.Email);
		while (capacity > 0)
		{
			(int Consumed, NotificationChannelSendRequest? Request) result;
			try
			{
				result = await ClaimAsync(school, cutoff, capacity, token);
			}
			catch (AbpDbConcurrencyException)
			{
				// Another worker committed the claim first. Never send before commit.
				return;
			}
			if (result.Consumed == 0) return;
			capacity -= result.Consumed;
			if (result.Request != null) await SendAsync(sender, school, result.Request, token);
		}
	}

	private async Task SendAsync(INotificationChannelSender sender, Guid school, NotificationChannelSendRequest request,
		CancellationToken token)
	{
		var result = await sender.SendAsync(request, token);
		using var outcome = units.Begin(requiresNew: true, isTransactional: true);
		var row = await queue.GetAsync(request.DispatchId, cancellationToken: token);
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

	private async Task<(int Consumed, NotificationChannelSendRequest? Request)> ClaimAsync(
		Guid school, DateTime cutoff, int capacity, CancellationToken token)
	{
		using var claim = units.Begin(requiresNew: true, isTransactional: true);
		var rows = await claims.LockNextAsync(cutoff, capacity, token);
		if (rows.Count == 0) return (0, null);
		var active = await schools.FindAsync(school) is { IsActive: true };
		var enabled = active ? (await rules.GetListAsync(x => x.TenantId == school, cancellationToken: token))
			.Where(x => x.NotificationMethods.Contains(NotificationMethodType.Email))
			.Select(x => (x.Id, x.EmployeeAttendanceStatusType)).ToHashSet() : [];
		// Settle expired claims and withdrawn rules together. Only ever reserve one live send.
		NotificationChannelSendRequest? request = null;
		var consumed = 0;
		foreach (var row in rows)
		{
			if (row.TenantId != school || row.DueAt is null || row.DueAt > cutoff) break;
			var address = row.DeliveryStatus == "PENDING" && row.RuleId is Guid rule && enabled.Contains((rule, row.NotificationType))
				? await ResolveAddressAsync(school, row, token) : null;
			consumed++;
			if (!row.TryClaim(clock.Now.ToUniversalTime(), address != null)) continue;
			request = CreateRequest(row, address!);
			break;
		}
		await queue.UpdateManyAsync(rows.Take(consumed), cancellationToken: token);
		await claim.CompleteAsync(token);
		return (consumed, request);
	}

	private static NotificationChannelSendRequest CreateRequest(NotificationInfo row, string address)
	{
		var status = row.NotificationType switch
		{
			EmployeeAttendanceStatusType.Present => "Present",
			EmployeeAttendanceStatusType.HalfDayLeave => "Half day",
			EmployeeAttendanceStatusType.FullDayLeave => "Absent",
			_ => throw new InvalidOperationException("Unsupported attendance status.")
		};
		return new(row.Id, row.Id.ToString("N"), row.RuleId!.Value, CommunicationChannelType.Email, address,
			"Staff attendance update", $"<p>Your attendance for {row.AttendanceDate:yyyy-MM-dd} was marked {status}.</p>",
			null, "en", row.Attempts);
	}

	private async Task<string?> ResolveAddressAsync(Guid school, NotificationInfo row, CancellationToken token)
	{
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
