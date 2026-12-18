using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Users;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), DisableAuditing]
public sealed class TransportWorkflowNotificationCapture(ICurrentTenant tenant, ICurrentUser current, IClock clock,
	IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries, INotificationIntentWriter writer) : ITransientDependency
{
	public Task CaptureMembershipAsync(TransportMember member)
	{
		if (member.TenantId != tenant.Id || member.MemberType != TransportMemberType.Student) return Task.CompletedTask;
		var key = member.Status == TransportMemberStatus.Active ? MembershipActivated : MembershipEnded;
		return CaptureAsync(key, member.Id, MembershipRevision(member));
	}

	public Task CaptureAttendanceAsync(TransportAttendanceRun run, Guid memberId, string action, DateTimeOffset markedAt)
	{
		var key = action switch
		{
			TransportAttendanceActions.Board => Boarded,
			TransportAttendanceActions.DropOff => DroppedOff,
			TransportAttendanceActions.DidNotRide => DidNotRide,
			TransportAttendanceActions.UndoBoarding or TransportAttendanceActions.UndoDropOff or TransportAttendanceActions.UndoDidNotRide => AttendanceCorrected,
			_ => null
		};
		return key == null ? Task.CompletedTask : CaptureAsync(key, run.Id, AttendanceRevision(memberId, markedAt));
	}

	public async Task CaptureRouteStopsAsync(Guid routeId, IReadOnlyCollection<Guid> sourceIds, CancellationToken token = default)
	{
		if (sourceIds.Count == 0 || !await IsEnabledAsync(RouteStopAdded, token)) return;
		foreach (var sourceId in sourceIds)
			await WriteAsync(RouteStopAdded, RouteStopSource, routeId, $"{RouteStopAdded}:{sourceId:N}", token);
	}

	public async Task CaptureAsync(string eventKey, Guid sourceId, string? revision = null, CancellationToken token = default)
	{
		if (SourceFor(eventKey) is not { } source || !await IsEnabledAsync(eventKey, token)) return;
		await WriteAsync(eventKey, source, sourceId, revision ?? eventKey, token);
	}

	private async Task<bool> IsEnabledAsync(string eventKey, CancellationToken token) =>
		tenant.Id is Guid tenantId && await queries.AnyAsync((await rules.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
			!x.IsDeleted && x.EventKey == eventKey && x.IsEnabled), token);

	private async Task WriteAsync(string key, string source, Guid sourceId, string revision, CancellationToken token)
	{
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		await writer.WriteAsync(new(key, source, sourceId, revision, now, [], current.Id, ExpiresAt: now.AddDays(3)), token);
	}

	internal static string MembershipRevision(TransportMember member) =>
		$"{member.Status}:{(member.Status == TransportMemberStatus.Active ? member.EffectiveFrom : member.EffectiveTo)?.Ticks / 10}";
	internal static string AttendanceRevision(Guid memberId, DateTimeOffset markedAt) => $"{memberId:N}:{markedAt.UtcTicks}";
}
