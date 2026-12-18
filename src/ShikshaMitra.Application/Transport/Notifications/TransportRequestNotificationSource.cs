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

[RemoteService(false), ExposeServices(typeof(INotificationSourceAdapter))]
public sealed class TransportRequestNotificationSource(ICurrentTenant tenant, ITenantStore tenants,
	IRepository<TransportApplication, Guid> applications, IStudentRepository students, IAsyncQueryableExecuter queries)
	: INotificationSourceAdapter, ITransientDependency
{
	public IReadOnlyCollection<string> EventKeys { get; } = [Approved, Rejected];

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (tenant.Id != context.TenantId || context.SourceType != Source || context.SourceRevision != context.EventKey ||
			!Contains(context.EventKey) || context.AffectedRecipients.Count != 1 ||
			context.AffectedRecipients[0] is not { Kind: "Student", StudentId: Guid studentId })
			return Unavailable(context);

		var status = context.EventKey == Approved ? TransportApplicationStatus.Approved : TransportApplicationStatus.Rejected;
		var application = await queries.FirstOrDefaultAsync((await applications.GetQueryableAsync())
			.Where(x => x.TenantId == context.TenantId && !x.IsDeleted && x.Id == context.SourceId &&
				x.StudentId == studentId && x.MemberType == TransportMemberType.Student && x.Status == status)
			.Select(x => new { x.AcademicMediumId }), cancellationToken);
		if (application == null) return Unavailable(context);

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
