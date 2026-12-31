using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationRuntimeRecipientResolver))]
public sealed class StudentNotificationGuardianResolver(ICurrentTenant tenant,
	IAcademicNotificationRecipientProjection projection, StudentAppAccessEnforcement appAccess,
	IStudentLeaveRepository leaves, IRepository<NotificationInboxItem, Guid> inbox,
	IRepository<NotificationDispatch, Guid> dispatches, IRepository<CommunicationTemplateRevision, Guid> revisions,
	IAsyncQueryableExecuter queries) : INotificationRuntimeRecipientResolver, ITransientDependency
{
	private const CommunicationChannelType Channel = CommunicationChannelType.InApp;
	private static readonly AcademicNotificationRecipientPolicy Primary = new(NotificationGuardianMode.PrimaryOnly, [], false);

	public bool Supports(string eventKey) => eventKey is AbsenceRecorded or AbsenceUpdated or LeaveApproved or LeaveRejected;

	public async Task<IReadOnlyList<NotificationRuntimeRecipient>> ResolveAsync(NotificationCurrentSource source, CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid tenantId || tenantId != source.TenantId || source.SourceId is not Guid sourceId ||
			!Supports(source.Definition.EventKey)) throw new AbpAuthorizationException();
		var current = source.CurrentRecipients.ToHashSet();
		var selected = source.CapturedRecipients.Where(current.Contains).ToArray();
		var data = await projection.LoadAsync(tenantId, selected, cancellationToken);
		var children = data.Students.ToDictionary(x => x.Student.Id);
		var studentIds = children.Keys.ToArray();
		var restricted = await queries.ToListAsync((await appAccess.GetOffRestrictionsAsync(tenantId))
			.Where(x => Enumerable.Contains(studentIds, x.StudentId) && x.UserId.HasValue)
			.Select(x => new { x.StudentId, x.UserId }), cancellationToken);
		var blocked = restricted.Select(x => (x.StudentId, x.UserId!.Value)).ToHashSet();

		var leaveEvent = source.Definition.EventKey is LeaveApproved or LeaveRejected;
		var leave = !leaveEvent ? null : await queries.FirstOrDefaultAsync((await leaves.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && x.Id == sourceId)
			.Select(x => new { x.StudentId, x.ExtraProperties }), cancellationToken);
		var leaveOrigin = leave == null ? default : StudentLeave.ReadRequestOrigin(leave.ExtraProperties);
		var isCorrection = source.Definition.EventKey == AbsenceUpdated;
		var previouslyNotified = isCorrection ? await ReadNotifiedAsync(tenantId, sourceId, studentIds, source.CompanionInboxItemId, cancellationToken) :
			new Dictionary<Guid, Guid[]>();
		var result = new List<NotificationRuntimeRecipient>();
		foreach (var reference in source.CapturedRecipients)
		{
			if (!current.Contains(reference) || reference.StudentId is not Guid studentId ||
				!children.TryGetValue(studentId, out var row) || row.Student.Status != StudentLifeCycleStatusEnum.Enrolled)
			{
				result.Add(Exclude(reference, NotificationErrorCodes.RecipientIneligible));
				continue;
			}

			var eligible = isCorrection
				? ResolveForUsers(row, tenantId, previouslyNotified.GetValueOrDefault(studentId) ?? [], "OriginalAbsenceNotDelivered")
				: leaveEvent && (leave == null || leave.StudentId != studentId)
					? [Exclude(reference, NotificationErrorCodes.SourceUnavailable)]
					: leave != null && !leaveOrigin.IsStaffEntered
						? ResolveForUsers(row, tenantId, leaveOrigin.GuardianId is Guid requester ? [requester] : [], "LeaveRequesterUnverified")
						: AcademicNotificationFamilyRecipients.ResolveRuntime(row, tenantId, Primary, [Channel], ["PrimaryGuardian"]);
			foreach (var recipient in eligible)
			{
				if (!recipient.IsEligible || recipient.Recipient.UserId is not Guid userId)
				{
					result.Add(recipient);
					continue;
				}

				var excluded = !row.Accounts.Any(x => x.User.Id == userId && StudentPortalAccessService.IsVerifiedAccount(x.User))
					? "VerifiedAccountRequired" : blocked.Contains((studentId, userId)) ? "GuardianAppAccessOff" : null;
				result.Add(excluded == null ? recipient : Exclude(reference, excluded, recipient.Recipient));
			}
		}
		return result;
	}

	private static IEnumerable<NotificationRuntimeRecipient> ResolveForUsers(AcademicNotificationStudent row, Guid tenantId,
		Guid[] userIds, string missingCode)
	{
		var reference = new NotificationRecipientRefDto("Student", row.Student.Id);
		if (userIds.Length == 0)
		{
			yield return Exclude(reference, missingCode);
			yield break;
		}
		foreach (var userId in userIds)
		{
			var active = row.Accounts.Where(x => x.Link.AccountType == "guardian" && x.Link.UserId == userId).ToArray();
			if (active.Length != 1)
			{
				yield return Exclude(reference, "GuardianRelationshipUnavailable");
				continue;
			}
			var association = active[0];
			var requested = new AcademicNotificationRecipientPolicy(NotificationGuardianMode.PrimaryAndSelected, [association.Link.Relationship], false);
			var eligible = AcademicNotificationFamilyRecipients.ResolveRuntime(row, tenantId, requested, [Channel], ["PrimaryGuardian"])
				.FirstOrDefault(x => x.Recipient.UserId == userId && x.Recipient.FamilyRelationship == association.Link.Relationship);
			if (eligible is not { IsEligible: true })
			{
				yield return eligible ?? Exclude(reference, "GuardianRelationshipUnavailable");
				continue;
			}

			var associationRevision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
			{
				studentId = row.Student.Id, association.Link.Id, association.Link.UserId, association.Link.Relationship,
				association.Link.ConcurrencyStamp
			})));
			yield return new(reference, eligible.Recipient, Channel, null, associationRevision,
				recipientName: eligible.RecipientName, studentName: eligible.StudentName);
		}
	}

	private async Task<Dictionary<Guid, Guid[]>> ReadNotifiedAsync(Guid tenantId, Guid dayId, Guid[] studentIds,
		Guid? companionInboxItemId, CancellationToken cancellationToken)
	{
		// The mobile companion follows the inbox write. Evaluate the earlier notice,
		// excluding only its own inbox item so a later correction can still supersede it.
		var notices = from item in await inbox.GetQueryableAsync()
			join dispatch in await dispatches.GetQueryableAsync() on item.DispatchId equals dispatch.Id
			join revision in await revisions.GetQueryableAsync() on dispatch.TemplateRevisionId equals revision.Id
			where item.TenantId == tenantId && dispatch.TenantId == tenantId && revision.TenantId == tenantId &&
				item.SourceType == AttendanceSource && item.SourceId == dayId && item.StudentId.HasValue &&
				(!companionInboxItemId.HasValue || item.Id != companionInboxItemId.Value) &&
				Enumerable.Contains(studentIds, item.StudentId.Value) && (revision.EventKey == AbsenceRecorded || revision.EventKey == AbsenceUpdated)
			select new { item.Id, StudentId = item.StudentId ?? Guid.Empty, item.UserId, item.CreationTime, revision.EventKey };
		return (await queries.ToListAsync(notices, cancellationToken)).GroupBy(x => (x.StudentId, x.UserId))
			.Select(group => group.OrderByDescending(x => x.CreationTime).ThenByDescending(x => x.Id).First())
			.Where(x => x.EventKey == AbsenceRecorded).GroupBy(x => x.StudentId)
			.ToDictionary(group => group.Key, group => group.Select(x => x.UserId).ToArray());
	}

	private static NotificationRuntimeRecipient Exclude(NotificationRecipientRefDto reference, string code, NotificationRecipientRefDto? recipient = null) =>
		new(reference, recipient ?? new("Guardian", reference.StudentId), Channel, code);
}
