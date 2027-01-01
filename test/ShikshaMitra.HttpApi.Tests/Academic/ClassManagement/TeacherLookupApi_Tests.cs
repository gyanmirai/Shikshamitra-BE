using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.ClassManagement.TeacherAssignment;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Academic.ClassManagement;

[Collection(InitialSetupTestCollection.Name), Trait("Module", "Academic"), Trait("Tier", "Critical")]
public class TeacherLookupApi_Tests(InitialSetupTestFactory factory)
{
	private const string Route = "/api/class-management/teachers";

	[Fact]
	public async Task Teacher_lookup_reads_the_real_identity_store_and_excludes_non_teaching_and_other_tenant_staff()
	{
		var school = await CreateSchoolAsync();
		var otherSchool = await CreateSchoolAsync();
		var teacher = await CreateStaffAsync(school, "Teacher", EmployeeGroupType.Teaching, 1);
		await CreateStaffAsync(school, "Office", EmployeeGroupType.NonTeaching, 2);
		var foreign = await CreateStaffAsync(otherSchool, "Foreign", EmployeeGroupType.Teaching, 3);

		using var localClient = As(school, teacher.UserId);
		var search = await ReadAsync(localClient, Route + "?search=LOOKUP");
		search.ShouldHaveSingleItem().TeacherId.ShouldBe(teacher.EmployeeId);
		search[0].TeacherName.ShouldBe("Lookup Teacher");
		(await ReadAsync(localClient, Route + "?search=missing-name")).ShouldBeEmpty();
		(await ReadAsync(localClient, Route)).ShouldHaveSingleItem().TeacherId.ShouldBe(teacher.EmployeeId);
		(await ReadAsync(localClient, Route)).ShouldHaveSingleItem().TeacherId.ShouldBe(teacher.EmployeeId);

		using var foreignClient = As(otherSchool, foreign.UserId);
		(await ReadAsync(foreignClient, Route + "?search=lookup")).ShouldHaveSingleItem().TeacherId.ShouldBe(foreign.EmployeeId);
		using var anonymous = factory.CreateClient();
		anonymous.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		(await anonymous.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	private async Task<Guid> CreateSchoolAsync()
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(null);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var school = await scope.ServiceProvider.GetRequiredService<TenantManager>().CreateAsync($"TeacherLookup-{Guid.NewGuid():N}");
		await scope.ServiceProvider.GetRequiredService<ITenantRepository>().InsertAsync(school, true);
		await unit.CompleteAsync();
		return school.Id;
	}

	private async Task<(Guid UserId, Guid EmployeeId)> CreateStaffAsync(Guid school, string surname, EmployeeGroupType group, int sequence)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var userId = Guid.NewGuid();
		var user = new IdentityUser(userId, $"lookup-{userId:N}", $"{userId:N}@example.test", school)
		{
			Name = "Lookup", Surname = surname
		};
		await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(user, true);
		var role = new IdentityRole(Guid.NewGuid(), surname, school);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		await services.GetRequiredService<IIdentityRoleRepository>().InsertAsync(role, true);
		var employee = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(userId, role.Id,
			"Lookup", surname, null, "Lookup", EmployeeStatusType.Active, null,
			panNo: $"ABCDE{sequence:D4}F", adharNo: $"10000000{sequence:D4}", employeeGroup: group);
		await services.GetRequiredService<IEmployeeRepository>().InsertAsync(employee, true);
		await unit.CompleteAsync();
		return (user.Id, employee.Id);
	}

	private HttpClient As(Guid school, Guid user)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, user.ToString());
		return client;
	}

	private static async Task<List<TeacherInfoDto>> ReadAsync(HttpClient client, string url)
	{
		using var response = await client.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<List<TeacherInfoDto>>()).ShouldNotBeNull();
	}
}
