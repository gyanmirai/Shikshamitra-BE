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
	SmtpNotificationChannelSender sender) : ITransientDependency
{
	internal async Task DispatchNextAsync(DateTime cutoff, int capacity, CancellationToken token)
	{
		if (tenant.Id is not Guid school) return;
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
			if (result.Request != null) await SendAsync(school, result.Request, token);
		}
	}

	private async Task SendAsync(Guid school, NotificationChannelSendRequest request,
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
		var addresses = await ResolveAddressesAsync(school, rows, token);
		// Settle expired claims and withdrawn rules together. Only ever reserve one live send.
		NotificationChannelSendRequest? request = null;
		var consumed = 0;
		foreach (var row in rows)
		{
			if (row.TenantId != school || row.DueAt is null || row.DueAt > cutoff) break;
			var email = addresses.GetValueOrDefault(row.Id);
			var eligible = MailAddress.TryCreate(email, out var address) && address.Address == email;
			consumed++;
			if (!row.TryClaim(clock.Now.ToUniversalTime(), eligible)) continue;
			request = CreateRequest(row, email!);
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

	private async Task<Dictionary<Guid, string?>> ResolveAddressesAsync(
		Guid school, List<NotificationInfo> rows, CancellationToken token)
	{
		if (!rows.Any(x => x.DeliveryStatus == "PENDING") || await schools.FindAsync(school) is not { IsActive: true })
			return [];
		var enabled = (await rules.GetListAsync(x => x.TenantId == school, cancellationToken: token))
			.Where(x => x.NotificationMethods.Contains(NotificationMethodType.Email))
			.Select(x => (x.Id, x.EmployeeAttendanceStatusType)).ToHashSet();
		var ids = rows.Where(row => row.DeliveryStatus == "PENDING" && row.RuleId is Guid rule &&
			enabled.Contains((rule, row.NotificationType))).Select(row => row.Id).ToArray();
		if (ids.Length == 0) return [];

		// Only this claim may use the results. The next claim must recheck every live address.
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		var recipients = from row in await queue.GetQueryableAsync()
			join employee in await employees.GetQueryableAsync() on row.EmployeeId equals employee.Id
			join user in await users.GetQueryableAsync() on employee.UserId equals user.Id
			join mark in await marks.GetQueryableAsync() on employee.Id equals mark.EmployeeId
			where row.TenantId == school && Enumerable.Contains(ids, row.Id) && employee.TenantId == school &&
				employee.EmployeeStatusType == EmployeeStatusType.Active &&
				user.TenantId == school && user.IsActive && user.EmailConfirmed &&
				(user.LockoutEnd == null || user.LockoutEnd <= now) &&
				mark.TenantId == school && mark.AttendanceDate == row.AttendanceDate
			select new { row.Id, row.NotificationType, mark.StatusType, user.Email };
		// The mark stores the status as text and the queue as an integer. Compare the decoded enums.
		return (await queries.ToListAsync(recipients, token)).Where(x => x.StatusType == x.NotificationType)
			.ToDictionary(x => x.Id, x => (string?)x.Email);
	}
}
