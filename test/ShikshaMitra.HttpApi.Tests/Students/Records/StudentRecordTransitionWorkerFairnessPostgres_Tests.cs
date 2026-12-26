using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordMidnightSchedule_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Record_postgres_held_promotion_backlog_does_not_starve_another_school()
	{
		factory.UtcNow = new DateTime(2026, 10, 2, 7, 0, 0, DateTimeKind.Utc);
		var today = factory.UtcNow.Date;
		var healthy = await SeedAsync();
		var healthyPromotion = await InTenantAsync(async services =>
		{
			var years = services.GetRequiredService<IRepository<AcademicYear, Guid>>();
			var sourceYear = await years.GetAsync(healthy.Year);
			var target = await SeedQueuePlacementAsync(services, sourceYear.StartDate.AddYears(1), sourceYear.EndDate.AddYears(1));
			var legacy = new StudentRecordLegacyOverride(Guid.NewGuid(), TenantId, healthy.Student, healthy.Actor, "Verified school register for promotion worker", null);
			legacy.Decide(healthy.Reviewer, true, "Reviewed original register", factory.UtcNow);
			await services.GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>().InsertAsync(legacy, true);
			var student = (await services.GetRequiredService<IStudentRepository>().GetRegistrationAggregateAsync(healthy.Student))!;
			var enrollment = await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().GetAsync(x => x.StudentId == healthy.Student && x.AcademicYearId == healthy.Year);
			var batch = new StudentRecordTransitionBatch(Guid.NewGuid(), TenantId, healthy.Year, Guid.NewGuid().ToString("N"), "{}", "[]");
			await services.GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().InsertAsync(batch, true);
			var policy = StudentRecordsPolicy.Starter(); policy.Changes["Placement"].Mode = "Direct"; policy.Transitions.AnnualRenewalMode = "DirectEnrollment";
			var command = PromotionCommand(student.Id, target, today, 4);
			var transition = new StudentRecordTransition(Guid.NewGuid(), TenantId, batch.Id, student.Id, healthy.Year, enrollment.Id,
				command.Outcome, command.Reason, today, JsonSerializer.Serialize(command), StudentRecordTransitionReadinessService.Capture(student, enrollment),
				null, policy.ToJson(), JsonSerializer.Serialize(policy.Changes["Placement"]), healthy.Actor, 0);
			transition.Schedule();
			await services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>().InsertAsync(transition, true);
			return (transition.Id, target.Year);
		});

		var busyTenant = await InQueueTenantAsync(null, async services =>
		{
			var tenant = await services.GetRequiredService<ITenantManager>().CreateAsync("Promotion queue " + Guid.NewGuid().ToString("N"));
			await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant, true);
			return tenant.Id;
		});
		var busy = await InQueueTenantAsync(busyTenant, async services =>
		{
			var source = await SeedQueuePlacementAsync(services, today.AddMonths(-6), today.AddMonths(6).AddDays(-1));
			var target = await SeedQueuePlacementAsync(services, today.AddMonths(6), today.AddMonths(18).AddDays(-1));
			var actorId = Guid.NewGuid(); var reviewerId = Guid.NewGuid();
			var users = services.GetRequiredService<IRepository<IdentityUser, Guid>>();
			await users.InsertManyAsync(new[] { new IdentityUser(actorId, $"queue-{actorId:N}", $"{actorId:N}@example.test", busyTenant),
				new IdentityUser(reviewerId, $"queue-{reviewerId:N}", $"{reviewerId:N}@example.test", busyTenant) }, true);
			var students = Enumerable.Range(1, 104).Select(i => new Student(Guid.NewGuid(), busyTenant, $"Promotion {i}", null, "Queue",
				source.Year, source.Board, source.Medium, source.Stage, source.Standard, source.Division, status: StudentLifeCycleStatusEnum.Enrolled)).ToArray();
			await services.GetRequiredService<IStudentRepository>().InsertManyAsync(students, true);
			var enrollments = students.Select((student, i) => StudentEnrollment.Create(Guid.NewGuid(), busyTenant, student.Id,
				source.Year, source.Standard, source.Division, i + 1)).ToArray();
			await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertManyAsync(enrollments, true);
			var policy = StudentRecordsPolicy.Starter(); policy.Transitions.BatchExceptionMode = "HoldAll";
			var batches = new[] { new StudentRecordTransitionBatch(Guid.NewGuid(), busyTenant, source.Year, Guid.NewGuid().ToString("N"), "{}", "[]"),
				new StudentRecordTransitionBatch(Guid.NewGuid(), busyTenant, source.Year, Guid.NewGuid().ToString("N"), "{}", "[]") };
			await services.GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().InsertManyAsync(batches, true);
			var rows = students.Select((student, i) =>
			{
				var isBlocker = i == 51 || i == 103;
				var command = PromotionCommand(student.Id, target, today.AddDays(-2), i + 1);
				var transition = new StudentRecordTransition(Guid.NewGuid(), busyTenant, batches[i / 52].Id, student.Id, source.Year, enrollments[i].Id,
					command.Outcome, command.Reason, command.EffectiveDate, JsonSerializer.Serialize(command),
					StudentRecordTransitionReadinessService.Capture(student, enrollments[i]), null, policy.ToJson(), JsonSerializer.Serialize(policy.Changes["Placement"]), actorId, isBlocker ? 1 : 0);
				if (!isBlocker) transition.Schedule();
				return transition;
			}).ToArray();
			await services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>().InsertManyAsync(rows, true);
			return (Rows: rows, Reviewer: reviewerId);
		});

		var due = await ReadDuePromotionsAsync(today);
		due.Count.ShouldBe(100);
		due.ShouldContain(row => row.Id == healthyPromotion.Id && row.TenantId == TenantId);
		due.Take(2).Select(row => row.TenantId).Distinct().Count().ShouldBe(2);
		// Persist the Held state that the application records when its sibling check blocks a row.
		await InQueueTenantAsync(busyTenant, async services =>
		{
			var repo = services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>();
			var queued = await repo.GetListAsync(x => x.Status == "Scheduled");
			queued.Count.ShouldBe(102);
			foreach (var row in queued) row.Hold();
			await repo.UpdateManyAsync(queued, true);
			return true;
		});
		(await ReadDuePromotionsAsync(today)).Select(row => row.Id).ShouldBe(new[] { healthyPromotion.Id });
		await TickTransitionOnlyAsync();
		await InTenantAsync(async services =>
		{
			var applied = await services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>().GetAsync(healthyPromotion.Id);
			applied.Status.ShouldBe("Applied", applied.LastError); applied.TargetEnrollmentId.ShouldNotBeNull();
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			(await enrollments.GetAsync(x => x.StudentId == healthy.Student && x.AcademicYearId == healthyPromotion.Year)).IsActive.ShouldBeTrue();
			(await enrollments.GetAsync(x => x.StudentId == healthy.Student && x.AcademicYearId == healthy.Year)).IsActive.ShouldBeFalse();
			return true;
		});
		await InQueueTenantAsync(busyTenant, async services =>
		{
			var repo = services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>();
			(await repo.CountAsync(x => x.Status == "Held")).ShouldBe(102);
			var blocker = await repo.GetAsync(busy.Rows[51].Id); blocker.Approve(busy.Reviewer);
			await repo.UpdateAsync(blocker, true);
			return true;
		});
		var resumed = await ReadDuePromotionsAsync(today);
		resumed.Count.ShouldBe(52);
		resumed.Select(row => row.Id).Order().ShouldBe(busy.Rows.Take(52).Select(row => row.Id).Order());
	}

	private async Task<List<StudentRecordTransitionDueItem>> ReadDuePromotionsAsync(DateTime today) => await InQueueTenantAsync(null, async services =>
	{
		using var filter = services.GetRequiredService<IDataFilter>().Disable<IMultiTenant>();
		return await services.GetRequiredService<IStudentRecordTransitionDueReader>().GetDueAsync(today, 100);
	});

	private async Task<T> InQueueTenantAsync<T>(Guid? tenantId, Func<IServiceProvider, Task<T>> action)
	{
		using var scope = factory.Services.CreateScope(); using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var work = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var result = await action(scope.ServiceProvider); await work.CompleteAsync(); return result;
	}

	private static async Task<QueuePlacement> SeedQueuePlacementAsync(IServiceProvider services, DateTime start, DateTime end)
	{
		var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync("Queue " + Guid.NewGuid().ToString("N"), start, end);
		await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
		var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE);
		await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
		var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "Queue Medium");
		await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
		var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Queue Stage");
		await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
		var standard = await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Queue Class", 6, null);
		await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(standard, true);
		var division = await services.GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "Queue A", 150);
		await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
		return new(year.Id, board.Id, medium.Id, stage.Id, standard.Id, division.Id);
	}

	private static StudentRecordTransitionInput PromotionCommand(Guid studentId, QueuePlacement target, DateTime date, int roll) => new()
	{
		StudentId = studentId, Outcome = "Promote", Reason = "Reviewed annual promotion", EffectiveDate = date,
		TargetAcademicYearId = target.Year, TargetStandardId = target.Standard, TargetDivisionId = target.Division, RollNumber = roll
	};
	private sealed record QueuePlacement(Guid Year, Guid Board, Guid Medium, Guid Stage, Guid Standard, Guid Division);
}
