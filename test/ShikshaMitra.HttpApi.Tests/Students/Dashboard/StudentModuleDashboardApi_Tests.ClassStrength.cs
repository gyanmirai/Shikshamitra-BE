using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Class_strength_pages_authorized_active_enrollments_and_matches_the_filtered_directory()
	{
		var admin = await SeedAdminAsync();
		DashboardAcademicPath path = null!;
		Guid targetDivisionId = default, secondDivisionId = default, emptyDivisionId = default, promotedStudentId = default;
		await WithTenantAsync(async services =>
		{
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			path = await CreateDashboardAcademicPathAsync(services);
			var firstDivision = await CreateDashboardDivisionAsync(services, path.StandardId, "A");
			var secondDivision = await CreateDashboardDivisionAsync(services, path.StandardId, "B");
			targetDivisionId = firstDivision.Id;
			secondDivisionId = secondDivision.Id;
			emptyDivisionId = (await CreateDashboardDivisionAsync(services, path.StandardId, "C")).Id;
			foreach (var gender in new GenderEnum?[] { GenderEnum.Male, GenderEnum.Female, GenderEnum.Other, null })
			{
				var item = await SeedCaseAsync(services, admin, gender == GenderEnum.Female ? secondDivision.Id : firstDivision.Id, path);
				if (gender == GenderEnum.Male) promotedStudentId = item.StudentId;
				if (gender.HasValue) await services.GetRequiredService<IRepository<StudentAdditionalDetail, Guid>>().InsertAsync(
					new StudentAdditionalDetail(item.StudentId, tenant, null, gender, null, "", null, null), true);
			}
			var inactive = await SeedCaseAsync(services, admin, emptyDivisionId, path);
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			var enrollment = await enrollments.GetAsync(inactive.StudentEnrollmentId!.Value);
			enrollment.Deactivate();
			await enrollments.UpdateAsync(enrollment, true);

			var stage = await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(
				await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(path.MediumId, "Second stage"), true);
			var first = await services.GetRequiredService<IRepository<Standard, Guid>>().GetAsync(path.StandardId);
			foreach (var (stageId, name) in new[] { (path.StageId, "Class 2"), (path.StageId, "Class 3"), (path.StageId, "Class 4"), (stage.Id, first.Name) })
			{
				var standard = await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(
					await services.GetRequiredService<StandardManager>().CreateAsync(stageId, name, 5, null), true);
				var division = await CreateDashboardDivisionAsync(services, standard.Id, "A");
				await SeedCaseAsync(services, admin, division.Id, path with { StandardId = standard.Id, StageId = stageId });
			}

			var unassigned = new Student(Guid.NewGuid(), tenant, "Unassigned", null, "Fixture",
				path.YearId, path.BoardId, path.MediumId, path.StageId, status: StudentLifeCycleStatusEnum.Enrolled);
			await services.GetRequiredService<IStudentRepository>().InsertAsync(unassigned, true);
			await enrollments.InsertAsync(StudentEnrollment.Create(Guid.NewGuid(), tenant, unassigned.Id, path.YearId, null, null), true);
			var historicalRecord = new StudentRecordLegacyOverride(Guid.NewGuid(), tenant, unassigned.Id,
				Guid.Parse(TestAuthHandler.TestUserId), "Verify historical enrollment", null);
			historicalRecord.Decide(admin, true, null, DateTime.UtcNow);
			await services.GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>().InsertAsync(historicalRecord, true);
		});
		using var client = AdminClient(admin, P.Records_StudentList.View, ShikshaMitraSubModulePermissions.Records);
		var academicScope = $"academicYearId={path.YearId}&boardId={path.BoardId}&mediumId={path.MediumId}";
		var url = $"{Root}/class-strength?{academicScope}";
		using var firstResponse = await client.GetAsync(url);
		firstResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await firstResponse.Content.ReadAsStringAsync());
		var firstPage = await firstResponse.Content.ReadFromJsonAsync<JsonElement>();
		var lastPage = await client.GetFromJsonAsync<JsonElement>(url + "&skipCount=4");
		firstPage.GetProperty("totalCount").GetInt64().ShouldBe(5);
		firstPage.GetProperty("items").GetArrayLength().ShouldBe(4);
		lastPage.GetProperty("items").GetArrayLength().ShouldBe(1);
		var rows = firstPage.GetProperty("items").EnumerateArray().Concat(lastPage.GetProperty("items").EnumerateArray()).ToArray();
		rows.Select(item => item.GetProperty("standardId").GetGuid()).Distinct().Count().ShouldBe(5);
		rows[0].GetProperty("standardId").GetGuid().ShouldBe(path.StandardId);
		rows[0].GetProperty("className").GetString().ShouldNotBe(rows[^1].GetProperty("className").GetString());
		foreach (var field in new[] { "boys", "girls", "notRecorded", "otherRecorded" }) rows[0].GetProperty(field).GetInt32().ShouldBe(1);
		rows[0].GetProperty("totalStudents").GetInt32().ShouldBe(4);
		var directory = $"/api/students/records/directory?{academicScope}&population=Active";
		var all = await client.GetFromJsonAsync<JsonElement>(directory);
		var active = await client.GetFromJsonAsync<JsonElement>(directory + "&activeEnrollmentOnly=true");
		all.GetProperty("data").GetProperty("totalCount").GetInt64().ShouldBe(9);
		active.GetProperty("data").GetProperty("totalCount").GetInt64().ShouldBe(rows.Sum(item => item.GetProperty("totalStudents").GetInt32()));
		var divisionScope = $"&standardId={path.StandardId}&divisionId={targetDivisionId}";
		var divisionPage = await client.GetFromJsonAsync<JsonElement>(url + divisionScope);
		var divisionDirectory = await client.GetFromJsonAsync<JsonElement>(directory + divisionScope + "&activeEnrollmentOnly=true");
		divisionPage.GetProperty("items")[0].GetProperty("totalStudents").GetInt32().ShouldBe(3);
		divisionDirectory.GetProperty("data").GetProperty("totalCount").GetInt64().ShouldBe(3);
		var empty = await client.GetFromJsonAsync<JsonElement>(url + $"&divisionId={emptyDivisionId}");
		empty.GetProperty("totalCount").GetInt64().ShouldBe(0);
		var broad = await client.GetFromJsonAsync<JsonElement>($"{Root}/class-strength?academicYearId={path.YearId}&skipCount=4");
		broad.GetProperty("totalCount").GetInt64().ShouldBe(6);
		var unassignedRow = broad.GetProperty("items")[1];
		unassignedRow.GetProperty("standardId").ValueKind.ShouldBe(JsonValueKind.Null);
		unassignedRow.GetProperty("className").GetString().ShouldBe("Unassigned class");
		unassignedRow.GetProperty("totalStudents").GetInt32().ShouldBe(1);
		var broadDirectory = await client.GetFromJsonAsync<JsonElement>(
			$"/api/students/records/directory?academicYearId={path.YearId}&population=Active&activeEnrollmentOnly=true");
		broadDirectory.GetProperty("data").GetProperty("totalCount").GetInt64().ShouldBe(9);

		await WithTenantAsync(async services =>
		{
			var current = await CreateDashboardAcademicPathAsync(services);
			var students = services.GetRequiredService<IStudentRepository>();
			var student = (await students.GetQueryableWithoutAutoIncludesAsync()).Single(row => row.Id == promotedStudentId);
			student.UpdateAcademicPlacement(current.YearId, current.BoardId, current.MediumId, current.StageId, current.StandardId, null);
			await students.UpdateAsync(student, true);
			await PublishStrengthIdentityMaskAsync(services, current.YearId);
		});
		var masked = (await client.GetFromJsonAsync<JsonElement>(url + divisionScope)).GetProperty("items")[0];
		masked.GetProperty("totalStudents").GetInt32().ShouldBe(3);
		foreach (var field in new[] { "boys", "girls", "notRecorded", "otherRecorded" }) masked.GetProperty(field).ValueKind.ShouldBe(JsonValueKind.Null);
		var secondScope = url + $"&standardId={path.StandardId}&divisionId={secondDivisionId}";
		var permitted = (await client.GetFromJsonAsync<JsonElement>(secondScope)).GetProperty("items")[0];
		permitted.GetProperty("girls").GetInt32().ShouldBe(1);
		await WithTenantAsync(services => PublishStrengthIdentityMaskAsync(services, path.YearId));
		var selectedYearMasked = (await client.GetFromJsonAsync<JsonElement>(secondScope)).GetProperty("items")[0];
		selectedYearMasked.GetProperty("totalStudents").GetInt32().ShouldBe(1);
		selectedYearMasked.GetProperty("girls").ValueKind.ShouldBe(JsonValueKind.Null);
	}

	[Fact]
	public async Task Class_strength_requires_admin_mode_record_visibility_and_an_authorized_year()
	{
		var admin = await SeedAdminAsync();
		var url = $"{Root}/class-strength?academicYearId={Factory.SeededAcademicYearId}";
		using var denied = AdminClient(admin, P.Records_StudentList.View);
		(await denied.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var commonId = await SeedUserAsync();
		await WithTenantAsync(services => services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>()
			.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId), userId: commonId), true));
		using var common = AdminClient(commonId, P.Records_StudentList.View, ShikshaMitraSubModulePermissions.Records);
		(await ReadContextAsync(common)).Mode.ShouldBe("common");
		(await common.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var client = AdminClient(admin, P.Records_StudentList.View, ShikshaMitraSubModulePermissions.Records);
		(await client.GetAsync($"{Root}/class-strength?academicYearId={Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.GetAsync(url + "&maxResultCount=101")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	private static async Task PublishStrengthIdentityMaskAsync(IServiceProvider services, Guid yearId)
	{
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		var policy = StudentRecordsPolicy.Starter();
		policy.Access.Masks.Add(new() { FieldGroup = "Identity", AllowedRoleNames = [] });
		var configuration = new StudentRecordsConfiguration(Guid.NewGuid(), tenant, yearId, policy.ToJson());
		var version = new StudentRecordsPolicyVersion(Guid.NewGuid(), tenant, configuration.Id, yearId, 1, configuration.DraftPolicyJson);
		configuration.Publish(version.Id);
		await services.GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>().InsertAsync(configuration, true);
		await services.GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>().InsertAsync(version, true);
	}
}
