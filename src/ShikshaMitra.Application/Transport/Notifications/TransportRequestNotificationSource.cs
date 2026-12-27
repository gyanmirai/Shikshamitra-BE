using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), ExposeServices(typeof(TransportRequestNotificationSource))]
public sealed class TransportRequestNotificationSource(ICurrentTenant tenant, ITenantStore tenants,
	IRepository<TransportApplication, Guid> applications, IRepository<TransportMemberRouteAssignment, Guid> assignments, IStudentRepository students, IAsyncQueryableExecuter queries)
	: INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { Submitted, Approved, Rejected, OnHold, Cancelled, RouteAssigned, StopChanged });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (tenant.Id != context.TenantId || context.SourceType != Source || context.SourceRevision != context.EventKey ||
			!EventKeys.Contains(context.EventKey) || context.AffectedRecipients.Count != 1 ||
			context.AffectedRecipients[0] is not { Kind: "Student", StudentId: Guid studentId })
			return Unavailable(context);

		var status = context.EventKey switch
		{
			Approved or RouteAssigned or StopChanged => TransportApplicationStatus.Approved,
			Rejected => TransportApplicationStatus.Rejected,
			OnHold => TransportApplicationStatus.Hold,
			Cancelled => TransportApplicationStatus.Cancelled,
			_ => (TransportApplicationStatus?)null
		};
		var application = await queries.FirstOrDefaultAsync((await applications.GetQueryableAsync())
			.Where(x => x.TenantId == context.TenantId && !x.IsDeleted && x.Id == context.SourceId &&
				x.StudentId == studentId && x.MemberType == TransportMemberType.Student && (!status.HasValue || x.Status == status) &&
				(context.EventKey != RouteAssigned || x.ApplicationType != TransportApplicationType.StopChange && x.ApprovedAssignmentId.HasValue) &&
				(context.EventKey != StopChanged || x.ApplicationType == TransportApplicationType.StopChange && x.ApprovedAssignmentId.HasValue))
			.Select(x => new { x.AcademicMediumId, x.ApprovedAssignmentId }), cancellationToken);
		if (application == null) return Unavailable(context);
		if (context.EventKey is RouteAssigned or StopChanged &&
			!await queries.AnyAsync((await assignments.GetQueryableAsync()).Where(x => x.TenantId == context.TenantId &&
				!x.IsDeleted && x.Id == application.ApprovedAssignmentId && x.ApplicationId == context.SourceId &&
				x.AcademicMediumId == application.AcademicMediumId), cancellationToken))
			return Unavailable(context);

		var student = await queries.FirstOrDefaultAsync((await students.GetQueryableWithoutAutoIncludesAsync())
			.Where(x => x.TenantId == context.TenantId && !x.IsDeleted && x.Id == studentId &&
				x.AcademicMediumId == application.AcademicMediumId && x.Status == StudentLifeCycleStatusEnum.Enrolled)
			.Select(x => new { x.AcademicYearId, x.AcademicBoardId, x.AcademicMediumId, x.StandardId, x.DivisionId }),
			cancellationToken);
		if (student?.AcademicYearId == null || student.AcademicBoardId == null) return Unavailable(context);
		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (string.IsNullOrWhiteSpace(school)) return Unavailable(context);

		var scope = new NotificationSourceScopeDto(student.AcademicYearId, student.AcademicBoardId,
			student.AcademicMediumId, student.StandardId, student.StandardId.HasValue ? student.DivisionId : null);
		var recipient = context.AffectedRecipients[0];
		return new(true, null, context.SourceRevision, "/dashboard?openNotifications=1",
			new Dictionary<string, NotificationVariableValueDto> { ["school_name"] = new(NotificationVariableType.Text, school) },
			[recipient], AudienceSlices: [new(scope, [recipient])]);
	}

	private static NotificationSourceSnapshot Unavailable(NotificationIntentContext context) =>
		new(false, NotificationErrorCodes.SourceUnavailable, context.SourceRevision, null,
			new Dictionary<string, NotificationVariableValueDto>(), []);
}
