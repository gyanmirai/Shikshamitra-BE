using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.BackgroundWork;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public class HomeworkScheduledPublicationService(
	IRepository<HomeworkAssignmentEntity, Guid> homeworks,
	AcademicBackgroundBatchRunner batchRunner) : DomainService, ITransientDependency
{
	public Task<int> PublishDueSchedulesAsync(DateTime now, CancellationToken cancellationToken = default) =>
		batchRunner.RunAsync(homeworks,
			homework => homework.Status == HomeworkStatus.Published && homework.DivisionSchedules.Any(schedule =>
				!schedule.IsPublished && (!schedule.PublishDate.HasValue || schedule.PublishDate.Value <= now)),
			homework =>
			{
				var before = homework.DivisionSchedules.Count(schedule => schedule.IsPublished);
				homework.PublishDueSchedules(now);
				return homework.DivisionSchedules.Count(schedule => schedule.IsPublished) - before;
			}, cancellationToken, homework => homework.DivisionSchedules);
}
