using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class SchoolShiftHistoryApi_Tests(AcademicSetupValidationFactory factory)
	: IClassFixture<AcademicSetupValidationFactory>
{
	[Fact]
	public async Task Shift_delete_reports_the_same_class_dependency_after_a_class_is_archived()
	{
		const string shiftRoute = "/api/app/shift-management";
		const string classRoute = "/api/app/standard";
		using var client = factory.CreateClient();
		var stageId = await factory.SeedStageAsync();
		using var createShift = await client.PostAsJsonAsync(shiftRoute, new
		{
			shiftName = "Archived class morning",
			startTime = "08:00:00",
			endTime = "12:00:00"
		});
		createShift.EnsureSuccessStatusCode();
		var shift = (await createShift.Content.ReadFromJsonAsync<ShiftManagementDto>())!;

		using var createClass = await client.PostAsJsonAsync(classRoute, new
		{
			name = "Historical class",
			ageLowerLimit = 6,
			educationMediumStageId = stageId,
			shiftId = shift.Id
		});
		createClass.EnsureSuccessStatusCode();
		var standard = (await createClass.Content.ReadFromJsonAsync<StandardDto>())!;

		using var activeDependency = await client.DeleteAsync($"{shiftRoute}/{shift.Id}");
		activeDependency.IsSuccessStatusCode.ShouldBeFalse();
		(await activeDependency.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.AttendancePolicyEvaluationInvalidShift);

		using var archiveClass = await client.DeleteAsync($"{classRoute}/{standard.Id}");
		archiveClass.EnsureSuccessStatusCode();
		using var absentClass = await client.GetAsync($"{classRoute}/{standard.Id}");
		absentClass.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		await AssertArchivedClassReferenceAsync(standard.Id, shift.Id);

		using var retainedDependency = await client.DeleteAsync($"{shiftRoute}/{shift.Id}");
		retainedDependency.StatusCode.ShouldBe(activeDependency.StatusCode, await retainedDependency.Content.ReadAsStringAsync());
		(await retainedDependency.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.AttendancePolicyEvaluationInvalidShift);
		(await client.GetFromJsonAsync<ShiftManagementDto>($"{shiftRoute}/{shift.Id}"))!.ShiftName.ShouldBe(shift.ShiftName);
		await AssertArchivedClassReferenceAsync(standard.Id, shift.Id);
	}

	private async Task AssertArchivedClassReferenceAsync(Guid standardId, Guid shiftId)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		using var includeArchived = services.GetRequiredService<IDataFilter>().Disable<ISoftDelete>();
		var standard = await services.GetRequiredService<IRepository<Standard, Guid>>().GetAsync(standardId, includeDetails: false);
		standard.IsDeleted.ShouldBeTrue();
		standard.ShiftId.ShouldBe(shiftId);
		await unit.CompleteAsync();
	}
}
