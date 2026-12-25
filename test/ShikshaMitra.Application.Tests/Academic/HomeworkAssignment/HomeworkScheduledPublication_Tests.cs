using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.EducationBoards;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public class HomeworkScheduledPublication_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public async Task Scheduled_Publication_Respects_Due_Date_And_Tenant_And_Is_Idempotent()
	{
		var now = new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc);
		var tenants = new[] { Guid.NewGuid(), Guid.NewGuid() };
		var tenant = GetRequiredService<ICurrentTenant>();
		var repository = GetRequiredService<IRepository<HomeworkAssignmentEntity, Guid>>();
		foreach (var tenantId in tenants)
		{
			using var change = tenant.Change(tenantId);
			await WithUnitOfWorkAsync(async () =>
			{
				var stageId = await EmployeeOrganizationTestHelper.EnsureOrganizationExistsAsync(ServiceProvider);
				var stage = await GetRequiredService<IRepository<EducationMediumStage, Guid>>().GetAsync(stageId);
				var type = await GetRequiredService<HomeworkTypeManager>().CreateAsync(stage.EducationMediumId, "Scheduled homework");
				foreach (var status in new[] { HomeworkStatus.Published, HomeworkStatus.Draft, HomeworkStatus.Closed })
				{
					var homework = new HomeworkAssignmentEntity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Homework", "Read a chapter",
						type.Id, SubmissionType.OnlineText, tenantId);
					homework.AddDivisionSchedule(new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id, Guid.NewGuid(), now, now.AddDays(1), tenantId));
					homework.AddDivisionSchedule(new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id, Guid.NewGuid(), now.AddHours(1), now.AddDays(1), tenantId));
					if (status != HomeworkStatus.Draft) homework.ChangeStatus(HomeworkStatus.Published);
					if (status == HomeworkStatus.Closed) homework.ChangeStatus(HomeworkStatus.Closed);
					await repository.InsertAsync(homework);
				}
			});
		}
		var scheduler = GetRequiredService<HomeworkScheduledPublicationService>();
		(await scheduler.PublishDueSchedulesAsync(now)).ShouldBe(2);
		(await scheduler.PublishDueSchedulesAsync(now)).ShouldBe(0);
		(await scheduler.PublishDueSchedulesAsync(now.AddHours(1))).ShouldBe(2);
		foreach (var tenantId in tenants)
		{
			using var change = tenant.Change(tenantId);
			await WithUnitOfWorkAsync(async () =>
			{
				var schedules = await GetRequiredService<IRepository<HomeworkDivisionSchedule, Guid>>().GetListAsync();
				var published = schedules.Where(schedule => schedule.IsPublished).ToList();
				published.Count.ShouldBe(2);
				published.ShouldAllBe(schedule => schedule.PublishedAt == schedule.PublishDate);
			});
		}
	}
}
