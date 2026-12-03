using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Onboarding_filter_options_uses_scoped_scalar_academic_lookups() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreateOnboardingWorklistFixtureAsync();
		var item = fixture.Cases[0];
		var service = GetRequiredService<IStudentOnboardingAppService>();
		await WithUnitOfWorkAsync(async () =>
		{
			var context = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			context.ChangeTracker.Clear();
			var options = await service.GetFilterOptionsAsync(item.AcademicYearId);
			options.AcademicYears.Select(option => option.Id).ShouldContain(item.AcademicYearId);
			options.Boards.Select(option => option.Id).ShouldContain(fixture.Offering.BoardId);
			options.Mediums.Single(option => option.Id == fixture.Offering.MediumId).ParentId.ShouldBe(fixture.Offering.BoardId);
			options.Standards.Single(option => option.Id == fixture.Offering.StandardId).ParentId.ShouldBe(fixture.Offering.MediumId);
			options.Divisions.Single(option => option.Id == item.DivisionId).ParentId.ShouldBe(fixture.Offering.StandardId);
			context.ChangeTracker.Entries<EducationBoard>().ShouldBeEmpty();
			context.ChangeTracker.Entries<Standard>().ShouldBeEmpty();
		});
		var absent = await service.GetFilterOptionsAsync(Guid.NewGuid());
		absent.AcademicYears.ShouldBeEmpty(); absent.Boards.ShouldBeEmpty(); absent.Mediums.ShouldBeEmpty();
		absent.Standards.ShouldBeEmpty(); absent.Divisions.ShouldBeEmpty();
	});

	[Fact]
	public Task Onboarding_filter_options_include_empty_divisions_within_caller_scope() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreateOnboardingWorklistFixtureAsync();
		var yearId = fixture.Cases[0].AcademicYearId;
		var offering = fixture.Offering;
		var divisions = GetRequiredService<IRepository<Division, Guid>>();
		var manager = GetRequiredService<DivisionManager>();
		var empty = await WithUnitOfWorkAsync(async () =>
			await divisions.InsertAsync(await manager.CreateAsync(offering.StandardId, "Empty Division", 30), true));
		await WithUnitOfWorkAsync(async () =>
		{
			var division = await divisions.GetAsync(empty.Id);
			division.ExtraProperties[$"IdentifierGroupLocked:{yearId:N}:gr"] = true;
			division.ExtraProperties[$"IdentifierGroupLocked:{Guid.NewGuid():N}:roll"] = true;
			await divisions.UpdateAsync(division, true);
		});
		var classStaff = Guid.NewGuid();
		var divisionStaff = Guid.NewGuid();
		foreach (var staff in new[] { classStaff, divisionStaff })
		{
			await EnsureTestIdentityUserAsync(staff, $"placement-filter-staff-{staff:N}");
			await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: staff,
				academicYearId: yearId, educationBoardId: offering.BoardId, educationMediumId: offering.MediumId,
				educationMediumStageId: offering.StageId, standardId: offering.StandardId,
				divisionId: staff == divisionStaff ? fixture.DivisionA : null), true);
		}
		var service = GetRequiredService<IStudentOnboardingAppService>();
		using (_principalAccessor.Change(ProfilePrincipal(classStaff)))
		{
			var options = await service.GetFilterOptionsAsync(yearId);
			var emptyOption = options.Divisions.Single(item => item.Id == empty.Id);
			emptyOption.Name.ShouldBe("Empty Division");
			emptyOption.ParentId.ShouldBe(offering.StandardId);
			emptyOption.GrNumberLocked.ShouldBeTrue();
			emptyOption.RollNumberLocked.ShouldBeFalse();
			(await service.GetFilterOptionsAsync()).Divisions.Select(item => item.Id).ShouldContain(empty.Id);
		}
		using (_principalAccessor.Change(ProfilePrincipal(divisionStaff)))
		{
			var options = await service.GetFilterOptionsAsync(yearId);
			options.Divisions.Select(item => item.Id).ShouldBe(new[] { fixture.DivisionA });
		}
	});
}
