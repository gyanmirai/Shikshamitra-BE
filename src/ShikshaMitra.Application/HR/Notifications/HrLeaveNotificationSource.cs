using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.Permissions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;
using static ShikshaMitra.HR.Notifications.HrNotificationSnapshots;

namespace ShikshaMitra.HR.Notifications;

/// <summary>Leave requests, their decisions and credits after an early return.</summary>
[RemoteService(false), ExposeServices(typeof(HrLeaveNotificationSource))]
public sealed class HrLeaveNotificationSource(ICurrentTenant tenant, IRepository<EmployeeLeave, Guid> leaves,
	IRepository<EmployeeLeaveEarlyReturn, Guid> earlyReturns, IRepository<Employee, Guid> employees, HrNotificationAudience audience,
	HrNotificationSnapshots snapshots, EmploymentPersonReader people, AdminPermissionAccess admins,
	IAsyncQueryableExecuter queries) : INotificationSourceDefinition, ITransientDependency
{
	internal sealed record LeaveFacts(Guid Id, Guid EmployeeId, Guid? EmployeeUserId, EmployeeLeaveStatusType Status,
		DateOnly Start, DateOnly End, bool IsMarked, DateTime CreatedAt, string? FirstName, string? LastName)
	{
		internal bool IsWaiting => Status is EmployeeLeaveStatusType.Pending or EmployeeLeaveStatusType.Reviewed;
	}

	private sealed record CreditFacts(Guid LeaveId, LeaveCreditStatus Status, Guid RecordedBy);

	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { LeaveSubmitted, LeaveApproved, LeaveRejected, LeaveCancelled,
		LeaveCreditReviewRequested, LeaveCreditApproved, LeaveCreditDeclined });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (tenant.Id != context.TenantId || !EventKeys.Contains(context.EventKey) || context.SourceType != SourceFor(context.EventKey))
			return Unavailable(context);
		CreditFacts? credit = null;
		var leaveId = context.SourceId;
		if (context.SourceType == LeaveCreditSource)
		{
			credit = await queries.FirstOrDefaultAsync((await earlyReturns.GetQueryableAsync()).Where(x => x.Id == context.SourceId &&
				x.TenantId == context.TenantId).Select(x => new CreditFacts(x.EmployeeLeaveId, x.CreditStatus, x.RecordedBy)), cancellationToken);
			if (credit == null) return Unavailable(context);
			leaveId = credit.LeaveId;
		}
		var leave = await FindLeaveAsync(context.TenantId, leaveId, cancellationToken);
		if (leave == null || !IsCurrent(context.EventKey, leave, credit)) return Unavailable(context);
		return SelectorFor(context.EventKey) == LeaveApprover
			? await ForApproversAsync(context, leave, credit?.RecordedBy, null, cancellationToken)
			: await ForEmployeeAsync(context, leave, cancellationToken);
	}

	internal async Task<LeaveFacts?> FindLeaveAsync(Guid tenantId, Guid id, CancellationToken token) =>
		await queries.FirstOrDefaultAsync(Facts((await leaves.GetQueryableAsync()).Where(x => x.Id == id && x.TenantId == tenantId),
			await employees.GetQueryableAsync()), token);

	// Reads only the needed columns so an attachment is never loaded.
	internal static IQueryable<LeaveFacts> Facts(IQueryable<EmployeeLeave> source, IQueryable<Employee> staff) =>
		from leave in source
		join employee in staff on leave.EmployeeId equals employee.Id
		orderby leave.Id
		select new LeaveFacts(leave.Id, leave.EmployeeId, employee.UserId, leave.Status, leave.StartDateOnly, leave.EndDateOnly,
			leave.ShiftHalf.HasValue || leave.ApprovedLeaveStart.HasValue || leave.ApprovedLeaveEnd.HasValue ||
				leave.ApprovedExpectedWorkStart.HasValue || leave.ApprovedExpectedWorkEnd.HasValue ||
				leave.ApprovedSchoolTimeZoneId != null || leave.ApprovedShiftAssignmentId.HasValue,
			leave.CreationTime, employee.FirstName, employee.LastName);

	internal async Task<NotificationSourceSnapshot> ForApproversAsync(NotificationIntentContext context, LeaveFacts leave,
		Guid? creditRecordedBy, DateTimeOffset? expiresAt, CancellationToken token)
	{
		var chain = await audience.FindReportingChainAsync(leave.EmployeeId, token);
		var managers = chain.Select(x => x.EmployeeId).ToArray();
		var recipients = await audience.ResolveAsync(context,
			async () => chain.Select(x => x.UserId).OfType<Guid>().Concat(await audience.FindAdministratorsAsync(token))
				.Where(id => id != leave.EmployeeUserId && id != creditRecordedBy).ToArray(),
			async id => await audience.CanDecideLeaveAsync(id, leave.EmployeeId, leave.IsMarked, managers, token) &&
				(creditRecordedBy is not Guid recorder || !await people.IsSamePersonAsync(recorder, id)), token);
		return await snapshots.CreateAsync(context, recipients, $"/hr/leave-center?tab=approvals&leave={leave.Id:D}", new Dictionary<string, string>
		{
			[HrNotificationCatalogue.StaffName] = PersonName(leave.FirstName, leave.LastName),
			[HrNotificationCatalogue.LeaveDates] = Dates(leave.Start, leave.End),
			[HrNotificationCatalogue.LeaveStart] = Date(leave.Start)
		}, expiresAt);
	}

	private async Task<NotificationSourceSnapshot> ForEmployeeAsync(NotificationIntentContext context, LeaveFacts leave, CancellationToken token)
	{
		var recipients = await audience.ResolveAsync(context,
			() => Task.FromResult<IReadOnlyCollection<Guid>>(leave.EmployeeUserId is Guid id ? [id] : []),
			id => Task.FromResult(id == leave.EmployeeUserId), token);
		// The self-service page sends school administrators away, so they use the Leave Center.
		var links = new Dictionary<Guid, string>();
		foreach (var id in recipients)
			if (await admins.IsAdminAsync(id)) links[id] = $"/hr/leave-center?tab=my-requests&leave={leave.Id:D}";
		return await snapshots.CreateAsync(context, recipients, $"/dashboard/my-leave?tab=my-requests&leave={leave.Id:D}",
			new Dictionary<string, string>
			{
				[HrNotificationCatalogue.LeaveDates] = Dates(leave.Start, leave.End),
				[HrNotificationCatalogue.LeaveStart] = Date(leave.Start)
			}, personalLinks: links);
	}

	private static bool IsCurrent(string eventKey, LeaveFacts leave, CreditFacts? credit) => eventKey switch
	{
		LeaveSubmitted => leave.IsWaiting,
		LeaveApproved => leave.Status == EmployeeLeaveStatusType.Approved,
		LeaveRejected => leave.Status == EmployeeLeaveStatusType.Rejected,
		LeaveCancelled => leave.Status == EmployeeLeaveStatusType.Cancelled,
		LeaveCreditReviewRequested => credit?.Status == LeaveCreditStatus.Pending,
		LeaveCreditApproved => credit?.Status == LeaveCreditStatus.Approved,
		LeaveCreditDeclined => credit?.Status == LeaveCreditStatus.Declined,
		_ => false
	};
}
