using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using ShikshaMitra.Finance.Fees.Charges.Dtos;
using ShikshaMitra.Finance.Fees.Settings.Dtos;
using System.Text.Json;
using System.Linq;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Finance.Charges;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Finance)]
public class ChargeCoreApi_Tests : ChargeApiTestsBase
{
	public ChargeCoreApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory)
	{
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Charge_Category_Search_Matches_Income_And_Approval_Default_And_False_Persist()
	{
		var incomeName = $"10th Income {Guid.NewGuid():N}"[..39];
		var incomeResponse = await Client.PostAsJsonAsync($"/api/income-categories?academicYearId={Factory.SeededAcademicYearId}",
			new { name = incomeName, tags = Array.Empty<string>() }, JsonOptions);
		incomeResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await incomeResponse.Content.ReadAsStringAsync());
		var income = await incomeResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		var incomeId = income.GetProperty("id").GetGuid();
		var name = $"Test Charge {Guid.NewGuid():N}";
		// Omit the approval field on the wire to exercise the server's backwards-compatible true default.
		var createdResponse = await Client.PostAsJsonAsync($"{ChargeCategoriesUrl}?academicYearId={Factory.SeededAcademicYearId}",
			new { name, incomeCategoryId = incomeId, description = "Approval configuration regression" }, JsonOptions);
		createdResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await createdResponse.Content.ReadAsStringAsync());
		var category = await createdResponse.Content.ReadFromJsonAsync<ChargeCategoryResponse>(JsonOptions);
		category.ShouldNotBeNull();
		category.IsApprovalRequired.ShouldBeTrue();
		var search = await Client.GetFromJsonAsync<PaginatedChargeCategoryResponse>(
			$"{ChargeCategoriesUrl}?academicYearId={Factory.SeededAcademicYearId}&search={Uri.EscapeDataString(incomeName.ToUpperInvariant())}", JsonOptions);
		search.ShouldNotBeNull();
		search.TotalCount.ShouldBe(1);
		search.Items.Single().Id.ShouldBe(category.Id);
		var updated = await Client.PutAsJsonAsync($"{ChargeCategoriesUrl}/{category.Id}",
			new UpdateChargeCategoryRequest { Name = name, IncomeCategoryId = incomeId, IsApprovalRequired = false }, JsonOptions);
		updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
		var saved = await Client.GetFromJsonAsync<ChargeCategoryResponse>($"{ChargeCategoriesUrl}/{category.Id}", JsonOptions);
		saved.ShouldNotBeNull();
		saved.IsApprovalRequired.ShouldBeFalse();
	}

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Administrator_creation_returns_approved_charge()
	{
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
		var administratorId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
		using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>()
			.Begin(requiresNew: true, isTransactional: true))
		{
			var db = scope.ServiceProvider.GetRequiredService<ShikshaMitraDbContext>();
			var role = await db.Set<IdentityRole>().FirstOrDefaultAsync(x => x.Name == "admin")
				?? new IdentityRole(Guid.NewGuid(), "admin", tenantId);
			if (db.Entry(role).State == EntityState.Detached)
				db.Set<IdentityRole>().Add(role);
			var user = new IdentityUser(administratorId, $"charge-admin-{administratorId:N}",
				$"charge-admin-{administratorId:N}@example.test", tenantId);
			user.AddRole(role.Id);
			db.Set<IdentityUser>().Add(user);
			db.Set<UserScopeAssignment>().Add(new UserScopeAssignment(Guid.NewGuid(), tenantId,
				userId: administratorId, academicYearId: Factory.SeededAcademicYearId,
				educationBoardId: Factory.SeededBoardId, description: "Charge administrator regression scope"));
			await db.SaveChangesAsync();
			await uow.CompleteAsync();
		}
		using var adminClient = CreateClientAs(administratorId);
		var response = await adminClient.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={ChargeTestHelper.DefaultAcademicYearId}",
			ChargeTestHelper.BuildCreateDto(studentId, categoryId), JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var body = await response.Content.ReadFromJsonAsync<ChargeResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.Data.Status.ShouldBe(1);
		body.Data.ResolvedStudentCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Class_teacher_charge_is_reviewable_by_both_reporting_managers()
	{
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: false);
		var userId = Guid.NewGuid();
		var hodId = Guid.NewGuid();
		var principalId = Guid.NewGuid();
		var unrelatedId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
		using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>()
			.Begin(requiresNew: true, isTransactional: true))
		{
			var services = scope.ServiceProvider;
			async Task<Employee> AddStaffAsync(Guid id, string designation, string pan, string aadhaar,
				Guid? reportingManagerId = null)
			{
				var user = new IdentityUser(id, $"charge-staff-{id:N}", $"charge-staff-{id:N}@example.test", tenantId);
				user.AddRole(Factory.SeededRoleId);
				await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(user, autoSave: true);
				var employee = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(
					id, Factory.SeededRoleId, "Charge", designation, null, designation,
					EmployeeStatusType.Active, null, panNo: pan, adharNo: aadhaar,
					employeeGroup: EmployeeGroupType.Teaching);
				if (reportingManagerId.HasValue)
					employee.AssignReportingManager(reportingManagerId.Value);
				await services.GetRequiredService<IRepository<Employee, Guid>>().InsertAsync(employee, autoSave: true);
				await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
					new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: id,
						description: "Charge reporting review test"), autoSave: true);
				return employee;
			}
			var principal = await AddStaffAsync(principalId, "Principal", "ABCBF1234F", "900000000003");
			var hod = await AddStaffAsync(hodId, "HOD", "ABCBG1234F", "900000000004", principal.Id);
			var employee = await AddStaffAsync(userId, "Teacher", "ABCBH1234F", "900000000005", hod.Id);
			await AddStaffAsync(unrelatedId, "Unrelated", "ABCBJ1234F", "900000000006");
			await services.GetRequiredService<IRepository<ClassTeacher, Guid>>().InsertAsync(
				new ClassTeacher(Guid.NewGuid(), tenantId, Factory.SeededStandardId,
					Factory.SeededDivisionId, employee.Id, Factory.SeededMediumId,
					Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId,
					Factory.SeededMediumStageId), autoSave: true);
			await uow.CompleteAsync();
		}
		using var teacherClient = CreateClientAs(userId);
		var input = ChargeTestHelper.BuildCreateDto(studentId, categoryId);
		var response = await teacherClient.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}",
			input, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var body = await response.Content.ReadFromJsonAsync<ChargeResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.Data.Status.ShouldBe((int)ShikshaMitra.Finance.Fees.Charges.ChargeStatus.Pending);
		using var hodClient = CreateClientAs(hodId);
		using var principalClient = CreateClientAs(principalId);
		using var unrelatedClient = CreateClientAs(unrelatedId);
		var query = $"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}&search={Uri.EscapeDataString(input.ChargeName)}";
		var reviewQuery = query + "&awaitingMyReview=true&pageSize=1";
		foreach (var reviewer in new[] { hodClient, principalClient })
		{
			var result = await reviewer.GetFromJsonAsync<ChargeListResponse>(reviewQuery, JsonOptions);
			result!.TotalCount.ShouldBe(1);
			result.Items.Single().AvailableActions.ShouldContain("Approve");
		}
		hodClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.View);
		var hodWithoutApprove = await hodClient.GetFromJsonAsync<ChargeListResponse>(reviewQuery, JsonOptions);
		hodWithoutApprove!.TotalCount.ShouldBe(0);
		var unrelated = await unrelatedClient.GetFromJsonAsync<ChargeListResponse>(reviewQuery, JsonOptions);
		unrelated!.TotalCount.ShouldBe(0);
		var ordinaryList = await unrelatedClient.GetFromJsonAsync<ChargeListResponse>(query, JsonOptions);
		ordinaryList!.Items.Single().AvailableActions.ShouldNotContain("Approve");
		var approval = new ApproveChargeRequest
		{
			ConcurrencyStamp = body.Data.ConcurrencyStamp,
			ApprovalNotes = "Reviewed by the principal."
		};
		var approvalUrl = $"{BaseUrl}/{body.Data.ChargeId}/approve";
		var unrelatedDecision = await unrelatedClient.PostAsJsonAsync(approvalUrl, approval, JsonOptions);
		unrelatedDecision.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var approved = await principalClient.PostAsJsonAsync(approvalUrl, approval, JsonOptions);
		approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
		var afterApproval = await principalClient.GetFromJsonAsync<ChargeListResponse>(reviewQuery, JsonOptions);
		afterApproval!.TotalCount.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Create_Charge_With_Approval_Required_Category_Returns_Pending_Status()
	{
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
		var request = ChargeTestHelper.BuildCreateDto(studentId, categoryId);

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={ChargeTestHelper.DefaultAcademicYearId}", request, JsonOptions);

		var rawBody = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, $"Charge creation failed. AcademicYearId={ChargeTestHelper.DefaultAcademicYearId}, StudentId={studentId}, CategoryId={categoryId}. Response: {rawBody}");
		var body = await response.Content.ReadFromJsonAsync<ChargeResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.Success.ShouldBeTrue();
		body.Data.ShouldNotBeNull();
		body.Data.ChargeId.ShouldNotBe(Guid.Empty);
		body.Data.Status.ShouldBe(0); // Pending
		body.Data.ResolvedStudentCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Create_Charge_With_No_Approval_Category_Returns_Approved_Status()
	{
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: false);
		var request = ChargeTestHelper.BuildCreateDto(studentId, categoryId);

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={ChargeTestHelper.DefaultAcademicYearId}", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<ChargeResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.Data.ShouldNotBeNull();
		body.Data.Status.ShouldBe(1); // Category explicitly permits charges without approval
		var detail = await Client.GetFromJsonAsync<ChargeDetailResponse>($"{BaseUrl}/{body.Data.ChargeId}", JsonOptions);
		detail.ShouldNotBeNull();
		detail.Data.IsApprovalRequired.ShouldBeFalse();
		detail.Data.Students.ShouldAllBe(x => x.Status == 1 && x.OutstandingAmount == request.Amount);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Create_Charge_Response_Has_All_Scope_Fields_Populated()
	{
		var (studentId, boardId) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
		var request = ChargeTestHelper.BuildCreateDto(studentId, categoryId);

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={ChargeTestHelper.DefaultAcademicYearId}", request, JsonOptions);

		response.EnsureSuccessStatusCode();
		var body = await response.Content.ReadFromJsonAsync<ChargeResponse>(JsonOptions);
		body.ShouldNotBeNull();
		var data = body.Data;
		data.ShouldNotBeNull();
		data.BoardId.ShouldBe(boardId);
		data.EducationMediumId.ShouldNotBe(Guid.Empty);
		data.ChargeName.ShouldNotBeNullOrWhiteSpace();
		data.ResolvedStudentCount.ShouldBe(1);
		data.CategoryName.ShouldNotBeNullOrWhiteSpace();
		data.RequestorId.ShouldNotBe(Guid.Empty);
		data.AcademicYearId.ShouldBe(ChargeTestHelper.DefaultAcademicYearId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_GetById_Return_Full_Detail_Shape()
	{
		var (chargeId, _, _) = await CreatePendingChargeAsync();

		var response = await Client.GetAsync($"{BaseUrl}/{chargeId}");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<ChargeDetailResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.Success.ShouldBeTrue();
		var data = body.Data;
		data.ShouldNotBeNull();
		data.ChargeId.ShouldBe(chargeId);
		data.Students.ShouldNotBeNull();
		data.Students.Count.ShouldBeGreaterThanOrEqualTo(1);
		data.Students[0].StudentId.ShouldNotBe(Guid.Empty);
		data.Audience.ShouldNotBeNull();
		data.Audience.Scope.BoardId.ShouldNotBe(Guid.Empty);
		data.Requestor.ShouldNotBeNull();
		data.Requestor.RequestorId.ShouldNotBe(Guid.Empty);
		data.ApprovalDetails.ShouldNotBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_GetById_Nonexistent_Charge_Returns_Error()
	{
		var response = await Client.GetAsync($"{BaseUrl}/{Guid.NewGuid()}");

		response.IsSuccessStatusCode.ShouldBeFalse();
	}

	//[Fact]
	//[TestTier(TestTraits.Tiers.Critical)]
	//public async Task Should_GetAll_Return_Paginated_List_With_Status_Counts()
	//{
	//	var (chargeId, _, _) = await CreatePendingChargeAsync();

	//	var response = await Client.GetAsync(
	//		$"{BaseUrl}?academicYearId={ChargeTestHelper.DefaultAcademicYearId}&page=1&pageSize=20");

	//	response.StatusCode.ShouldBe(HttpStatusCode.OK);
	//	var body = await response.Content.ReadFromJsonAsync<ChargeListResponse>(JsonOptions);
	//	body.ShouldNotBeNull();
	//	body.Success.ShouldBeTrue();
	//	body.Items.ShouldNotBeNull();
	//	body.TotalCount.ShouldBeGreaterThanOrEqualTo(1);
	//	body.CurrentPage.ShouldBe(1);
	//	body.PageSize.ShouldBe(20);
	//	body.Items.ShouldContain(i => i.ChargeId == chargeId);

	//	// Status counts must all be present (values may be zero for other statuses)
	//	(body.PendingCount + body.ApprovedCount + body.RejectedCount).ShouldBeGreaterThanOrEqualTo(1);
	//}

	#endregion
}
