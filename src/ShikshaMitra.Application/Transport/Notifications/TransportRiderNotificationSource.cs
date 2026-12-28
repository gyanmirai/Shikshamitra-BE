using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), ExposeServices(typeof(TransportRiderNotificationSource))]
public sealed class TransportRiderNotificationSource(ICurrentTenant tenant,
	IRepository<TransportMember, Guid> members, IRepository<TransportAttendanceRun, Guid> runs,
	IRepository<FinanceAuditEvent, Guid> audits, IRepository<TransportMemberRouteAssignment, Guid> assignments,
	TransportNotificationEvidence evidence, IAsyncQueryableExecuter queries) : INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { MembershipActivated, MembershipEnded, Boarded, DroppedOff, DidNotRide, AttendanceCorrected, FeeApplied });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (context.TenantId != tenant.Id || !EventKeys.Contains(context.EventKey) || SourceFor(context.EventKey) != context.SourceType)
			return TransportNotificationEvidence.Unavailable(context);

		var rider = context.SourceType switch
		{
			MemberSource => await ReadMembershipAsync(context, token),
			AttendanceSource => await ReadAttendanceAsync(context, token),
			FeeSource => await ReadFeeAsync(context, token),
			_ => null
		};
		if (rider == null) return TransportNotificationEvidence.Unavailable(context);
		var recipient = new NotificationRecipientRefDto("Student", rider.StudentId);
		if (context.AffectedRecipients.Count > 0 && (context.AffectedRecipients.Count != 1 || context.AffectedRecipients[0] != recipient))
			return TransportNotificationEvidence.Unavailable(context);
		var scope = await evidence.StudentScopeAsync(context.TenantId, rider.StudentId, rider.MediumId, rider.YearId, token);
		var relativeLink = context.SourceType == FeeSource || scope?.AcademicYearId is not Guid yearId ? null :
			$"/transport?studentId={rider.StudentId:D}&academicYearId={yearId:D}" +
			(rider.Date.HasValue ? $"&journeyDate={rider.Date.Value:yyyy-MM-dd}" : "");
		return await evidence.SnapshotAsync(context, scope, [recipient], relativeLink: relativeLink);
	}

	private async Task<Rider?> ReadMembershipAsync(NotificationIntentContext context, CancellationToken token)
	{
		var member = await queries.FirstOrDefaultAsync((await members.GetQueryableAsync()).Where(x => x.Id == context.SourceId &&
			x.TenantId == context.TenantId && !x.IsDeleted && x.MemberType == TransportMemberType.Student), token);
		var status = context.EventKey == MembershipActivated ? TransportMemberStatus.Active : TransportMemberStatus.Inactive;
		return member?.StudentId is Guid student && member.Status == status &&
			context.SourceRevision == TransportWorkflowNotificationCapture.MembershipRevision(member)
			? new(student, member.AcademicMediumId, member.AcademicYearId, null) : null;
	}

	private async Task<Rider?> ReadAttendanceAsync(NotificationIntentContext context, CancellationToken token)
	{
		var parts = context.SourceRevision.Split(':');
		if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out var memberId) || !long.TryParse(parts[1], out var ticks))
			return null;
		var run = await queries.FirstOrDefaultAsync((await runs.GetQueryableAsync()).Where(x => x.Id == context.SourceId &&
			x.TenantId == context.TenantId), token);
		var rider = run?.GetRiders().SingleOrDefault(x => x.MemberId == memberId);
		if (run == null || rider == null) return null;
		var lastMark = context.EventKey == AttendanceCorrected ? run.GetEvents().LastOrDefault(x => x.MemberId == memberId) : null;
		var markedAt = context.EventKey switch
		{
			Boarded => rider.BoardedAt,
			DroppedOff => rider.DroppedAt,
			DidNotRide when rider.DidNotRideReason != null => run.GetEvents().LastOrDefault(x => x.MemberId == memberId &&
				x.Action == TransportAttendanceActions.DidNotRide)?.RecordedAt,
			AttendanceCorrected when lastMark?.Action is TransportAttendanceActions.UndoBoarding or
				TransportAttendanceActions.UndoDropOff or TransportAttendanceActions.UndoDidNotRide => lastMark.RecordedAt,
			_ => null
		};
		if (markedAt?.UtcTicks != ticks) return null;
		return await queries.FirstOrDefaultAsync((await members.GetQueryableAsync()).Where(x => x.Id == memberId &&
			x.TenantId == context.TenantId && !x.IsDeleted &&
			(x.AcademicYearId.HasValue ? x.AcademicYearId == run.AcademicYearId :
			 run.AcademicMediumId != Guid.Empty && x.AcademicMediumId == run.AcademicMediumId) &&
			x.MemberType == TransportMemberType.Student && x.StudentId.HasValue)
			.Select(x => new Rider(x.StudentId!.Value, x.AcademicMediumId, run.AcademicYearId, run.ServiceDate)), token);
	}

	private async Task<Rider?> ReadFeeAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (context.SourceRevision != FeeApplied) return null;
		var query = from audit in await audits.GetQueryableAsync()
			join assignment in await assignments.GetQueryableAsync() on audit.Id equals assignment.Id
			join member in await members.GetQueryableAsync() on assignment.MemberId equals member.Id
			where audit.Id == context.SourceId && audit.TenantId == context.TenantId &&
				audit.Action == TransportStudentFeeSyncJob.Applied && audit.AcademicYearId.HasValue &&
				assignment.TenantId == context.TenantId && !assignment.IsDeleted && member.TenantId == context.TenantId &&
				!member.IsDeleted && member.MemberType == TransportMemberType.Student && member.StudentId.HasValue &&
				member.StudentId == audit.StudentId && member.AcademicMediumId == assignment.AcademicMediumId
			select new Rider(member.StudentId!.Value, member.AcademicMediumId, audit.AcademicYearId, null);
		return await queries.FirstOrDefaultAsync(query, token);
	}

	private sealed record Rider(Guid StudentId, Guid MediumId, Guid? YearId, DateOnly? Date);
}
