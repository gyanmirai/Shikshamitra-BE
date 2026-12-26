using System;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData(17)]
	[InlineData(null)]
	public Task Record_division_change_applies_idempotently_with_only_the_division_changed(int? rollNumber) => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await DivisionChangeFixtureAsync(rollNumber, lockedSourceRoll: true);
		var policy = StudentRecordsPolicy.Starter();
		policy.Changes["Placement"].Mode = "Direct";
		await PublishDirectoryPolicyAsync(policy);
		var change = await fixture.Service.CreateDivisionChangeAsync(fixture.Student.Id, fixture.Input);
		change.Status.ShouldBe("Applied");
		change.IsDivisionChange.ShouldBeTrue();
		change.Action.ShouldBe("Placement");
		change.Before!.Value.GetProperty("divisionId").GetGuid().ShouldBe(fixture.Student.DivisionId!.Value);
		change.Proposed!.Value.GetProperty("divisionId").GetGuid().ShouldBe(fixture.Input.DivisionId!.Value);
		(await fixture.Service.CreateDivisionChangeAsync(fixture.Student.Id, fixture.Input)).Id.ShouldBe(change.Id);
		var fresh = await fixture.Service.GetDivisionChangeOptionsAsync(fixture.Student.Id);
		fresh.RollNumber.ShouldBe(rollNumber);
		fresh.AcademicYearId.ShouldBe(fixture.Student.AcademicYearId!.Value);
		var priorSnapshot = fixture.Input.ExpectedSnapshot;
		fixture.Input.ExpectedSnapshot = fresh.Snapshot;
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.CreateDivisionChangeAsync(fixture.Student.Id, fixture.Input)))
			.Code.ShouldBe("Students:Records:IdempotencyConflict");
		fixture.Input.ExpectedSnapshot = priorSnapshot;
		fixture.Input.ClientKey = Guid.NewGuid().ToString("N");
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.CreateDivisionChangeAsync(fixture.Student.Id, fixture.Input)))
			.Code.ShouldBe("Students:Records:StaleSnapshot");
		await WithUnitOfWorkAsync(async () =>
		{
			var saved = await _studentRepository.GetAsync(fixture.Student.Id);
			var enrollment = await _studentEnrollmentRepository.GetAsync(e => e.StudentId == saved.Id && e.AcademicYearId == saved.AcademicYearId);
			saved.DivisionId.ShouldBe(fixture.Input.DivisionId);
			enrollment.DivisionId.ShouldBe(fixture.Input.DivisionId);
			saved.StandardId.ShouldBe(fixture.Student.StandardId);
			enrollment.StandardId.ShouldBe(fixture.Student.StandardId);
			saved.RollNo.ShouldBe(rollNumber);
			enrollment.RollNumber.ShouldBe(rollNumber);
			saved.IsIdentifierLocked("roll").ShouldBeFalse();
			saved.IsRollNumberLocked(fixture.Student.AcademicYearId, fixture.Student.DivisionId).ShouldBeTrue();
		});
	});

	[Fact]
	public Task Record_division_change_retains_approval_and_rechecks_the_roll_reservation_at_apply() => RunCertificationScenarioAsync(async () =>
	{
		const string reviewerRole = "DivisionChangeReviewer";
		var fixture = await DivisionChangeFixtureAsync(17);
		var policy = StudentRecordsPolicy.Starter();
		policy.Changes["Placement"].Stages = [new() { RoleNames = [reviewerRole] }];
		await PublishDirectoryPolicyAsync(policy);
		var pending = await fixture.Service.CreateDivisionChangeAsync(fixture.Student.Id, fixture.Input);
		pending.Status.ShouldBe("Pending");
		pending.RequiredApprovals.ShouldBe(1);
		var decision = new StudentRecordDecisionDto { ConcurrencyStamp = pending.ConcurrencyStamp, Reason = "Placement change reviewed" };
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.ApproveAsync(pending.Id, decision)))
			.Code.ShouldBe("Students:Records:ApproverRequired");
		var reviewerId = Guid.NewGuid();
		await EnsureTestIdentityUserAsync(reviewerId, $"division-review-{reviewerId:N}");
		var other = await CreateExistingStudentAsync(fixture.Offering, "ReservedRoll", "Student");
		await WithUnitOfWorkAsync(async () =>
		{
			await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: reviewerId), true);
			var roles = GetRequiredService<IdentityRoleManager>();
			(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), reviewerRole, TestTenantId))).Succeeded.ShouldBeTrue();
			var users = GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync((await users.FindByIdAsync(reviewerId.ToString()))!, reviewerRole)).Succeeded.ShouldBeTrue();
			await GetRequiredService<IRepository<StudentRecordRenewalCase, Guid>>().InsertAsync(new StudentRecordRenewalCase(
				Guid.NewGuid(), TestTenantId, other.Id, pending.AcademicYearId, fixture.Student.StandardId!.Value,
				fixture.Input.DivisionId!.Value, 17, null, "{}", "{}", "{}", Guid.NewGuid().ToString("N")), true);
		});
		using (_principalAccessor.Change(ProfilePrincipal(reviewerId)))
		{
			var reviewed = await fixture.Service.ApproveAsync(pending.Id, decision);
			reviewed.Status.ShouldBe("Conflict");
			reviewed.ExceptionCode.ShouldBe(StudentRecordsErrorCodes.DivisionChangeRollConflict);
			reviewed.Decisions.ShouldHaveSingleItem().ActorId.ShouldBe(reviewerId);
		}
		(await fixture.Service.GetDivisionChangeOptionsAsync(fixture.Student.Id)).DivisionId.ShouldBe(fixture.Student.DivisionId!.Value);
	});

	[Fact]
	public Task Record_legacy_scheduled_placement_can_still_apply_after_the_edit_endpoint_is_retired() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await DivisionChangeFixtureAsync(17);
		var id = Guid.NewGuid();
		await WithUnitOfWorkAsync(async () =>
		{
			var before = await GetRequiredService<StudentRecordPayloadService>().CaptureAsync(fixture.Student.Id, "placement");
			var proposed = JsonSerializer.Deserialize<StudentRecordPlacementPayload>(before, StudentRecordPayloadService.JsonOptions)!;
			proposed.DivisionId = fixture.Input.DivisionId!.Value;
			proposed.RollNumber = 21;
			var change = new StudentRecordChange(id, TestTenantId, fixture.Student.Id, proposed.AcademicYearId, TestUserId,
				"placement", "Placement", Guid.NewGuid().ToString("N"), "Historical scheduled placement", before,
				JsonSerializer.Serialize(proposed, StudentRecordPayloadService.JsonOptions), StudentRecordsPolicy.Starter().ToJson(), null, "[]", 0,
				DateTimeOffset.UtcNow.AddMinutes(-1));
			change.Schedule();
			await GetRequiredService<IRepository<StudentRecordChange, Guid>>().InsertAsync(change, true);
		});
		await GetRequiredService<StudentRecordChangeApplication>().ApplyScheduledAsync(id);
		var applied = await fixture.Service.GetAsync(id);
		applied.Status.ShouldBe("Applied");
		applied.IsDivisionChange.ShouldBeFalse();
		(await fixture.Service.GetDivisionChangeOptionsAsync(fixture.Student.Id)).RollNumber.ShouldBe(21);
	});

	private async Task<(Student Student, AdmissionOffering Offering, IStudentRecordChangeAppService Service, CreateStudentDivisionChangeDto Input)>
		DivisionChangeFixtureAsync(int? rollNumber, bool lockedSourceRoll = false)
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var student = await CreateExistingStudentAsync(offering, "DivisionMove", "Student");
		var placement = await WithUnitOfWorkAsync(async () =>
		{
			var manager = GetRequiredService<DivisionManager>();
			var repository = GetRequiredService<IRepository<Division, Guid>>();
			var source = await manager.CreateAsync(offering.StandardId, "Division move A", 30);
			await repository.InsertAsync(source, true);
			var target = await manager.CreateAsync(offering.StandardId, "Division move B", 30);
			await repository.InsertAsync(target, true);
			var current = await _studentRepository.GetAsync(student.Id);
			current.UpdateAcademicPlacement(student.AcademicYearId!.Value, offering.BoardId, offering.MediumId, offering.StageId, offering.StandardId, source.Id);
			current.AssignRollNo(rollNumber);
			if (lockedSourceRoll) current.SetIdentifierLocked("roll", true);
			await _studentRepository.UpdateAsync(current, true);
			return (Current: current, Target: target.Id);
		});
		await GrantCompletedRecordAsync(placement.Current, rollNumber);
		var service = GetRequiredService<IStudentRecordChangeAppService>();
		var options = await service.GetDivisionChangeOptionsAsync(student.Id);
		return (placement.Current, offering, service, new CreateStudentDivisionChangeDto
		{
			DivisionId = placement.Target, Reason = "Balance the divisions", ClientKey = Guid.NewGuid().ToString("N"), ExpectedSnapshot = options.Snapshot
		});
	}
}
