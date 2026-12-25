using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Users;

namespace ShikshaMitra.Academic.Notifications;

[RemoteService(false)]
public sealed class HomeworkPublicationEventCapture(INotificationIntentWriter writer, IRepository<NotificationRule, Guid> rules,
	IAsyncQueryableExecuter queries, ICurrentTenant tenant, IClock clock, ICancellationTokenProvider cancellation, ICurrentUser user)
	: ILocalEventHandler<HomeworkDivisionsPublished>, ITransientDependency
{
	public Task HandleEventAsync(HomeworkDivisionsPublished publication) =>
		CaptureAsync(publication.TenantId, publication.HomeworkId, publication.DivisionIds,
			LearningTaskNotificationRecordReader.AsUtc(publication.PublishedAt), user.Id);

	internal async Task CaptureAsync(HomeworkAssignmentEntity homework, Guid? actorId)
	{
		if (tenant.Id is not Guid tenantId || homework.TenantId != tenantId || actorId is null ||
			homework.Status != HomeworkStatus.Published) return;
		if (homework.DivisionSchedules.Count != 0 || !homework.IsPublished || !homework.DivisionId.HasValue) return;
		await CaptureAsync(tenantId, homework.Id, [homework.DivisionId.Value],
			new DateTimeOffset(clock.Now.ToUniversalTime()), actorId);
	}

	private async Task CaptureAsync(Guid? publicationTenantId, Guid homeworkId, Guid[] divisions, DateTimeOffset occurredAt, Guid? actorId)
	{
		if (tenant.Id is not Guid tenantId || publicationTenantId != tenantId || divisions.Length == 0) return;
		const string eventKey = HomeworkPublicationSourceAdapter.EventKey;
		if (!await queries.AnyAsync((await rules.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			x.IsEnabled && x.EventKey == eventKey), cancellation.Token)) return;

		await writer.WriteAsync(new(eventKey, LearningTaskReminderSourceAdapter.HomeworkSourceType, homeworkId, Revision(divisions),
			occurredAt, [], actorId), cancellation.Token);
	}

	internal static string Revision(IEnumerable<Guid> divisions) =>
		Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(divisions.Order().ToArray())));
}
