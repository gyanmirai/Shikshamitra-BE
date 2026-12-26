using System;
using System.Linq;
using System.Text.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Security.Claims;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordMidnightSchedule_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Hold_all_promotion_renewal_activation_rolls_back_all_placements_when_a_sibling_fails()
	{
		factory.UtcNow = new DateTime(2026, 10, 2, 7, 0, 0, DateTimeKind.Utc);
		var first = await SeedAsync(); var second = await SeedAsync();
		var fixture = await InTenantAsync(async services =>
		{
			var sourceYear = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(first.Year);
			var target = await SeedQueuePlacementAsync(services, sourceYear.StartDate.AddYears(1), sourceYear.EndDate.AddYears(1));
			var policy = StudentRecordsPolicy.Starter(); policy.Changes["Placement"].Mode = "Direct";
			policy.Transitions.BatchExceptionMode = "HoldAll"; policy.Transitions.AnnualRenewalMode = "ShortChecklist";
			var batch = new StudentRecordTransitionBatch(Guid.NewGuid(), TenantId, first.Year, Guid.NewGuid().ToString("N"), "{}", "[]");
			await services.GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().InsertAsync(batch, true);
			var requirements = JsonSerializer.Serialize(new StudentRecordRenewalRequirements { Identity = false, Family = false, Communication = false, Documents = false });
			var people = new[] { first, second }; var renewals = new Guid[2];
			for (var index = 0; index < people.Length; index++)
			{
				var person = people[index];
				var legacy = new StudentRecordLegacyOverride(Guid.NewGuid(), TenantId, person.Student, person.Actor, "Verified school register", null);
				legacy.Decide(person.Reviewer, true, "Reviewed original register", factory.UtcNow);
				await services.GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>().InsertAsync(legacy, true);
				var student = (await services.GetRequiredService<IStudentRepository>().GetRegistrationAggregateAsync(person.Student))!;
				var source = await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().GetAsync(x => x.StudentId == person.Student && x.AcademicYearId == person.Year);
				var command = PromotionCommand(person.Student, target, factory.UtcNow.Date, index + 4);
				var snapshot = StudentRecordTransitionReadinessService.Capture(student, source);
				var transition = new StudentRecordTransition(Guid.NewGuid(), TenantId, batch.Id, person.Student, person.Year, source.Id,
					command.Outcome, command.Reason, command.EffectiveDate, JsonSerializer.Serialize(command), snapshot,
					null, policy.ToJson(), JsonSerializer.Serialize(policy.Changes["Placement"]), person.Actor, 0);
				var renewal = new StudentRecordRenewalCase(Guid.NewGuid(), TenantId, person.Student, target.Year, target.Standard, target.Division,
					command.RollNumber, transition.Id, policy.ToJson(), requirements, snapshot, Guid.NewGuid().ToString("N"));
				transition.WaitForRenewal(renewal.Id);
				await services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>().InsertAsync(transition, true);
				await services.GetRequiredService<IRepository<StudentRecordRenewalCase, Guid>>().InsertAsync(renewal, true);
				renewals[index] = renewal.Id;
			}
			return (target.Year, target.Division, Renewals: renewals);
		});
		async Task ActivateAsync() => await InTenantAsync(async services =>
		{
			using var actor = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(new[]
			{
				new Claim(AbpClaimTypes.UserId, first.Actor.ToString()), new Claim(AbpClaimTypes.TenantId, TenantId.ToString())
			}, "Renewal batch test")));
			var item = await services.GetRequiredService<IRepository<StudentRecordRenewalCase, Guid>>().GetAsync(fixture.Renewals[0]);
			await services.GetRequiredService<IStudentRecordTransitionAppService>().ActivateRenewalAsync(item.Id,
				new StudentRecordRenewalDecisionDto { ConcurrencyStamp = item.ConcurrencyStamp, Remarks = "Approved annual placement" });
			return true;
		});
		await SetHoldAllCapacityAsync(fixture.Division, 1);
		var failure = await Should.ThrowAsync<BusinessException>(ActivateAsync);
		failure.Code.ShouldNotBeNull().ShouldContain("DivisionFull");
		await InTenantAsync(async services =>
		{
			var cases = services.GetRequiredService<IRepository<StudentRecordRenewalCase, Guid>>();
			foreach (var id in fixture.Renewals) (await cases.GetAsync(id)).Status.ShouldBe("PendingChecklist");
			var ids = new[] { first.Student, second.Student };
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			(await enrollments.CountAsync(x => ids.Contains(x.StudentId) && x.AcademicYearId == fixture.Year)).ShouldBe(0);
			(await enrollments.CountAsync(x => ids.Contains(x.StudentId) && x.AcademicYearId == first.Year && x.IsActive)).ShouldBe(2);
			return true;
		});
		await SetHoldAllCapacityAsync(fixture.Division, 2);
		await ActivateAsync();
		await InTenantAsync(async services =>
		{
			var cases = services.GetRequiredService<IRepository<StudentRecordRenewalCase, Guid>>();
			foreach (var id in fixture.Renewals) (await cases.GetAsync(id)).Status.ShouldBe("Provisioning");
			var ids = new[] { first.Student, second.Student };
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			(await enrollments.CountAsync(x => ids.Contains(x.StudentId) && x.AcademicYearId == fixture.Year && x.IsActive)).ShouldBe(2);
			return true;
		});
	}

	private async Task SetHoldAllCapacityAsync(Guid divisionId, int capacity) => await InTenantAsync(async services =>
	{
		var divisions = services.GetRequiredService<IRepository<Division, Guid>>();
		var division = await divisions.GetAsync(divisionId);
		await services.GetRequiredService<DivisionManager>().UpdateAsync(division, division.Name, capacity);
		await divisions.UpdateAsync(division, true);
		return true;
	});

	[StudentRecordsApplicationPostgresFact]
	public async Task Hold_all_promotion_waits_for_latest_due_date_rolls_back_on_capacity_conflict_and_retries_as_one_batch()
	{
		factory.UtcNow = new DateTime(2026, 10, 2, 7, 0, 0, DateTimeKind.Utc);
		var today = factory.UtcNow.Date;
		var first = await SeedAsync(); var second = await SeedAsync();
		var fixture = await InTenantAsync(async services =>
		{
			var sourceYear = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(first.Year);
			var target = await SeedQueuePlacementAsync(services, sourceYear.StartDate.AddYears(1), sourceYear.EndDate.AddYears(1));
			var policy = StudentRecordsPolicy.Starter(); policy.Changes["Placement"].Mode = "Direct";
			policy.Transitions.BatchExceptionMode = "HoldAll"; policy.Transitions.AnnualRenewalMode = "DirectEnrollment";
			var batch = new StudentRecordTransitionBatch(Guid.NewGuid(), TenantId, first.Year, Guid.NewGuid().ToString("N"), "{}", "[]");
			await services.GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().InsertAsync(batch, true);
			var rows = new StudentRecordTransition[2];
			var people = new[] { first, second };
			for (var index = 0; index < people.Length; index++)
			{
				var person = people[index];
				var legacy = new StudentRecordLegacyOverride(Guid.NewGuid(), TenantId, person.Student, person.Actor, "Verified school register", null);
				legacy.Decide(person.Reviewer, true, "Reviewed original register", factory.UtcNow);
				await services.GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>().InsertAsync(legacy, true);
				var student = (await services.GetRequiredService<IStudentRepository>().GetRegistrationAggregateAsync(person.Student))!;
				var source = await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().GetAsync(x => x.StudentId == person.Student && x.AcademicYearId == person.Year);
				var date = today.AddDays(index);
				var command = PromotionCommand(student.Id, target, date, index + 4);
				var item = new StudentRecordTransition(Guid.NewGuid(), TenantId, batch.Id, person.Student, person.Year, source.Id,
					command.Outcome, command.Reason, date, JsonSerializer.Serialize(command), StudentRecordTransitionReadinessService.Capture(student, source),
					null, policy.ToJson(), JsonSerializer.Serialize(policy.Changes["Placement"]), person.Actor, 0);
				item.Schedule();
				await services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>().InsertAsync(item, true);
				rows[index] = item;
			}
			return (target.Year, target.Division, First: rows[0].Id, Second: rows[1].Id);
		});

		await InTenantAsync(async services =>
		{
			await services.GetRequiredService<StudentRecordTransitionApplication>().ApplyAsRecordedActorAsync(fixture.First, retryException: false);
			return true;
		});
		(await ReadDuePromotionsAsync(today)).ShouldNotContain(x => x.Id == fixture.First || x.Id == fixture.Second);
		factory.UtcNow = factory.UtcNow.AddDays(1);

		await SetHoldAllCapacityAsync(fixture.Division, 1);
		await InTenantAsync(async services =>
		{
			await services.GetRequiredService<StudentRecordTransitionApplication>().ApplyAsRecordedActorAsync(fixture.Second, retryException: false);
			return true;
		});
		await InTenantAsync(async services =>
		{
			var transitions = services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>();
			(await transitions.GetAsync(fixture.First)).Status.ShouldBe("Held");
			var failed = await transitions.GetAsync(fixture.Second);
			failed.Status.ShouldBe("Exception"); failed.LastError.ShouldNotBeNull().ShouldContain("DivisionFull");
			var students = new[] { first.Student, second.Student };
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			(await enrollments.CountAsync(x => students.Contains(x.StudentId) && x.AcademicYearId == fixture.Year)).ShouldBe(0);
			(await enrollments.CountAsync(x => students.Contains(x.StudentId) && x.AcademicYearId == first.Year && x.IsActive)).ShouldBe(2);
			var events = services.GetRequiredService<IRepository<StudentRecordTransitionEvent, Guid>>();
			(await events.CountAsync(x => (x.TransitionId == fixture.First || x.TransitionId == fixture.Second) && x.Action == "Applied")).ShouldBe(0);
			return true;
		});
		await SetHoldAllCapacityAsync(fixture.Division, 2);
		await InTenantAsync(async services =>
		{
			var application = services.GetRequiredService<StudentRecordTransitionApplication>();
			await application.ApplyAsRecordedActorAsync(fixture.Second);
			await application.ApplyAsRecordedActorAsync(fixture.First, retryException: false);
			return true;
		});
		await InTenantAsync(async services =>
		{
			var transitions = services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>();
			(await transitions.GetAsync(fixture.First)).Status.ShouldBe("Applied");
			(await transitions.GetAsync(fixture.Second)).Status.ShouldBe("Applied");
			var students = new[] { first.Student, second.Student };
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			(await enrollments.CountAsync(x => students.Contains(x.StudentId) && x.AcademicYearId == fixture.Year && x.IsActive)).ShouldBe(2);
			(await enrollments.CountAsync(x => students.Contains(x.StudentId) && x.AcademicYearId == first.Year && x.IsActive)).ShouldBe(0);
			(await services.GetRequiredService<IRepository<StudentRecordTransitionEvent, Guid>>().CountAsync(x =>
				(x.TransitionId == fixture.First || x.TransitionId == fixture.Second) && x.Action == "Applied")).ShouldBe(2);
			return true;
		});
	}
}
