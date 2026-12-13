using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Finance.ConcessionRequests;
using ShikshaMitra.Finance.FeeCollectionTests;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Employees.Status;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Groups;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class GroupManagementApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/groups";
	private static readonly DateOnly TestEffectiveDate = new(2026, 5, 31);

	public GroupManagementApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Audience_Builder_Exposes_Student_Finance_And_Employee_Profile_Fields()
	{
		var employeeFields = await Client.GetFromJsonAsync<List<RuleFieldDto>>($"{BaseUrl}/rules/employee-fields", JsonOptions);
		var studentFields = await Client.GetFromJsonAsync<List<RuleFieldDto>>($"{BaseUrl}/rules/student-fields", JsonOptions);

		employeeFields.ShouldNotBeNull();
		employeeFields.ShouldContain(field => field.Name == "Designation");
		studentFields.ShouldNotBeNull();
		studentFields.ShouldContain(field => field.Name == "Pending Fees" && field.Type == "Number");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Saved_Employee_Rules_Pick_Up_New_Matches_And_Remove_Inactive_Matches()
	{
		var marker = $"LiveRule{Guid.NewGuid():N}"[..20];
		var first = await CreateActiveEmployeeAsync(marker);
		var input = new CreateUpdateGroupDto
		{
			Name = TestDataHelper.UniqueName("LiveRuleGroup"),
			RuleBased = new RuleBasedSelectionDto
			{
				RoleIds = [first.RoleId],
				EmployeeFilters =
				[
					new() { Field = EmployeeRuleField.Name, Operator = RuleOperator.Contains, Value = marker },
					new() { Field = EmployeeRuleField.EmploymentType, Operator = RuleOperator.Equals, Value = "Teaching" },
				]
			}
		};
		using var response = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		var group = await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions);
		group.ShouldNotBeNull();
		group.EmployeeCount.ShouldBe(1);

		var second = await CreateActiveEmployeeAsync(marker);
		(await Client.GetFromJsonAsync<GroupDto>($"{BaseUrl}/{group.Id}", JsonOptions))!.EmployeeCount.ShouldBe(2);
		await SetEmployeeInactiveAsync(second.Id);
		(await Client.GetFromJsonAsync<GroupDto>($"{BaseUrl}/{group.Id}", JsonOptions))!.EmployeeCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Saved_Pending_Fee_Rule_Uses_Current_Collection_Balances()
	{
		ConcessionRequestTestHelper.DefaultAcademicYearId = Factory.SeededAcademicYearId;
		ConcessionRequestTestHelper.DefaultMediumId = Factory.SeededMediumId;
		ConcessionRequestTestHelper.DefaultStandardId = Factory.SeededStandardId;
		ConcessionRequestTestHelper.DefaultDivisionId = Factory.SeededDivisionId;
		var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
		var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
		var dueId = await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, feeHeadId, 350d);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		string firstName;
		using (var unit = units.Begin(requiresNew: true))
		{
			var students = services.GetRequiredService<IStudentRepository>();
			var student = await students.GetForFeeAssignmentAsync(studentId);
			student.ShouldNotBeNull();
			student.ChangeStatus(StudentLifeCycleStatusEnum.Enrolled);
			firstName = student.FirstName!;
			await students.UpdateAsync(student);
			await unit.CompleteAsync();
		}

		var input = new CreateUpdateGroupDto
		{
			Name = TestDataHelper.UniqueName("GroupFeeBalance"),
			RuleBased = new RuleBasedSelectionDto
			{
				StudentFilters =
				[
					new() { Field = StudentRuleField.Name, Operator = RuleOperator.Equals, Value = firstName },
					new() { Field = StudentRuleField.PendingFees, Operator = RuleOperator.GreaterThan, Value = "0" },
				]
			}
		};
		using var response = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		var group = await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions);
		group.ShouldNotBeNull();
		group.StudentCount.ShouldBe(1);

		using (var unit = units.Begin(requiresNew: true))
		{
			var dues = services.GetRequiredService<IDueFeeRepository>();
			var due = await dues.GetAsync(dueId);
			due.ApplyPayment(350m);
			await dues.UpdateAsync(due);
			await unit.CompleteAsync();
		}
		(await Client.GetFromJsonAsync<GroupDto>($"{BaseUrl}/{group.Id}", JsonOptions))!.StudentCount.ShouldBe(0);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Create_Group_With_Multiple_Active_Employees()
	{
		var employeeA = await CreateActiveEmployeeAsync("CalendarGroupA");
		var employeeB = await CreateActiveEmployeeAsync("CalendarGroupB");

		var created = await CreateEmployeeGroupAsync("CalendarMulti", new[]
		{
			employeeA.Id,
			employeeB.Id
		});

		created.EmployeeCount.ShouldBe(2);
		created.MemberCount.ShouldBe(2);
		created.NameBased.ShouldNotBeNull();
		created.NameBased.Employees.Select(employee => employee.Id).ShouldContain(employeeA.Id);
		created.NameBased.Employees.Select(employee => employee.Id).ShouldContain(employeeB.Id);
		created.NameBased.SelectedMembers.Count.ShouldBe(2);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Deduplicate_Duplicate_Employee_Members()
	{
		var employee = await CreateActiveEmployeeAsync("CalendarDedupe");

		var created = await CreateEmployeeGroupAsync("CalendarDedupe", new[]
		{
			employee.Id,
			employee.Id
		});

		created.EmployeeCount.ShouldBe(1);
		created.MemberCount.ShouldBe(1);
		created.NameBased.ShouldNotBeNull();
		created.NameBased.SelectedMembers.Count.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Lightweight_List_Should_Return_Member_Counts()
	{
		var employeeA = await CreateActiveEmployeeAsync("CalendarLightListA");
		var employeeB = await CreateActiveEmployeeAsync("CalendarLightListB");
		var manualGroup = await CreateEmployeeGroupAsync("CalendarLightList", new[]
		{
			employeeA.Id,
			employeeB.Id
		});
		var ruleMarker = $"RuleLight{Guid.NewGuid():N}"[..20];
		var ruleEmployee = await CreateActiveEmployeeAsync(ruleMarker);
		var ruleGroupInput = new CreateUpdateGroupDto
		{
			Name = TestDataHelper.UniqueName("CalendarLightRule"),
			RuleBased = new RuleBasedSelectionDto
			{
				RoleIds = new List<Guid> { ruleEmployee.RoleId },
				EmployeeFilters = new List<CreateEmployeeRuleDto>
				{
					new()
					{
						Field = EmployeeRuleField.Name,
						Operator = RuleOperator.Contains,
						Value = ruleMarker,
					}
				}
			}
		};
		var createRuleResponse = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}",
			ruleGroupInput,
			JsonOptions);
		createRuleResponse.EnsureSuccessStatusCode();
		var ruleGroup = await createRuleResponse.Content.ReadFromJsonAsync<GroupDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create rule-based group.");

		var response = await Client.GetAsync(
			$"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}&includeDetails=false&maxResultCount=50");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<GroupDto>>(JsonOptions);
		body.ShouldNotBeNull();
		var listedManualGroup = body.Items.Single(item => item.Id == manualGroup.Id);
		listedManualGroup.NameBased.ShouldBeNull();
		listedManualGroup.RuleBased.ShouldBeNull();
		listedManualGroup.EmployeeCount.ShouldBe(2);
		listedManualGroup.MemberCount.ShouldBe(2);
		var listedRuleGroup = body.Items.Single(item => item.Id == ruleGroup.Id);
		listedRuleGroup.NameBased.ShouldBeNull();
		listedRuleGroup.RuleBased.ShouldBeNull();
		listedRuleGroup.EmployeeCount.ShouldBe(1);
		listedRuleGroup.MemberCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Allow_Same_Group_Name_In_Different_Academic_Years()
	{
		var employee = await CreateActiveEmployeeAsync("CalendarSameName");
		var otherAcademicYearId = await CreateAcademicYearAsync();
		var groupName = TestDataHelper.UniqueName("CalendarSameName");

		var currentYearGroup = await CreateEmployeeGroupAsync(
			groupName,
			new[] { employee.Id },
			Factory.SeededAcademicYearId,
			useExactName: true);
		var otherYearGroup = await CreateEmployeeGroupAsync(
			groupName,
			new[] { employee.Id },
			otherAcademicYearId,
			useExactName: true);

		currentYearGroup.Name.ShouldBe(groupName);
		otherYearGroup.Name.ShouldBe(groupName);
		currentYearGroup.AcademicYearId.ShouldBe(Factory.SeededAcademicYearId);
		otherYearGroup.AcademicYearId.ShouldBe(otherAcademicYearId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Exclude_Inactive_Employees_From_Selection_Search()
	{
		var marker = $"InactiveCalendar{Guid.NewGuid():N}"[..24];
		var inactiveEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker);
		await SetEmployeeInactiveAsync(inactiveEmployee.Id);

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}/users-for-selection",
			new GetUsersForSelectionDto
			{
				AcademicYearId = Factory.SeededAcademicYearId,
				SearchTerm = marker,
				MaxResultCount = 20,
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<UserSelectionDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Items.Any(item => item.MemberType == GroupMemberType.Employee && item.MemberId == inactiveEmployee.Id)
			.ShouldBeFalse();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Resolve_Rule_Based_Employees_As_Active_Only()
	{
		var marker = $"RuleCalendar{Guid.NewGuid():N}"[..20];
		var activeEmployee = await CreateActiveEmployeeAsync(marker);
		var inactiveEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker);
		await SetEmployeeInactiveAsync(inactiveEmployee.Id);

		var input = new CreateUpdateGroupDto
		{
			Name = TestDataHelper.UniqueName("CalendarRule"),
			RuleBased = new RuleBasedSelectionDto
			{
				RoleIds = new List<Guid> { activeEmployee.RoleId },
				EmployeeFilters = new List<CreateEmployeeRuleDto>
				{
					new()
					{
						Field = EmployeeRuleField.Name,
						Operator = RuleOperator.Contains,
						Value = marker,
					}
				}
			}
		};

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}",
			input,
			JsonOptions);

		response.EnsureSuccessStatusCode();
		var created = await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions);
		created.ShouldNotBeNull();
		created.EmployeeCount.ShouldBe(1);
		created.MemberCount.ShouldBe(1);
	}

	private async Task<PersonalInfoResponse> CreateActiveEmployeeAsync(string fixtureName)
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, fixtureName);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		return employee;
	}

	private async Task<GroupDto> CreateEmployeeGroupAsync(
		string suffix,
		IEnumerable<Guid> employeeIds,
		Guid? academicYearId = null,
		bool useExactName = false)
	{
		var input = new CreateUpdateGroupDto
		{
			Name = useExactName ? suffix : TestDataHelper.UniqueName(suffix),
			NameBased = new NameBasedSelectionDto
			{
				SelectedMembers = employeeIds
					.Select(employeeId => new CreateGroupMemberDto
					{
						MemberType = GroupMemberType.Employee,
						MemberId = employeeId,
						UserId = null,
					})
					.ToList()
			}
		};

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={academicYearId ?? Factory.SeededAcademicYearId}",
			input,
			JsonOptions);

		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create group.");
	}

	private async Task<Guid> CreateAcademicYearAsync()
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var academicYearRepository = scope.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>();
		var academicYearManager = scope.ServiceProvider.GetRequiredService<AcademicYearManager>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var suffix = Guid.NewGuid().ToString("N")[..8];

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var academicYear = await academicYearManager.CreateAsync(
				$"CalendarGroup-{suffix}",
				new DateTime(2035, 4, 1),
				new DateTime(2036, 3, 31));
			await academicYearRepository.InsertAsync(academicYear, autoSave: false);
			await uow.CompleteAsync();
			return academicYear.Id;
		}
	}

	private async Task SetEmployeeInactiveAsync(Guid employeeId)
	{
		var response = await Client.PutAsJsonAsync(
			$"/api/employees/{employeeId}/status",
			new EmployeeStatusUpdateRequest
			{
				EmployeeStatusType = 1,
				Remarks = "Calendar group test inactive",
				EffectiveDate = TestEffectiveDate,
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}
}
