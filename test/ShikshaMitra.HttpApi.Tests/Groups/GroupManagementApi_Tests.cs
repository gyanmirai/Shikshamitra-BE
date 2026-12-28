using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Communication;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.ConcessionRequests;
using ShikshaMitra.Finance.FeeCollectionTests;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Employees.Status;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Groups;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class GroupManagementApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/groups";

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
		(await PreviewAsync(input)).EmployeeCount.ShouldBe(1);
		using var response = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		var group = await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions);
		group.ShouldNotBeNull();
		group.EmployeeCount.ShouldBe(1);

		var second = await CreateActiveEmployeeAsync(marker);
		(await PreviewAsync(input)).EmployeeCount.ShouldBe(2);
		(await Client.GetFromJsonAsync<GroupDto>($"{BaseUrl}/{group.Id}", JsonOptions))!.EmployeeCount.ShouldBe(2);
		await SetEmployeeInactiveAsync(second.Id);
		(await PreviewAsync(input)).EmployeeCount.ShouldBe(1);
		(await Client.GetFromJsonAsync<GroupDto>($"{BaseUrl}/{group.Id}", JsonOptions))!.EmployeeCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Saved_Pending_Fee_Rule_Uses_Current_Collection_Balances()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		ConcessionRequestTestHelper.DefaultAcademicYearId = Factory.SeededAcademicYearId;
		ConcessionRequestTestHelper.DefaultMediumId = Factory.SeededMediumId;
		ConcessionRequestTestHelper.DefaultStandardId = Factory.SeededStandardId;
		ConcessionRequestTestHelper.DefaultDivisionId = Factory.SeededDivisionId;
		var grNumber = $"Group{Guid.NewGuid():N}";
		var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services, grNumber: grNumber);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		string firstName;
		string boardName;
		string mediumName;
		var studentMobileNumber = TestDataHelper.UniquePhone();
		var studentEmail = TestDataHelper.UniqueEmail("group-student");
		var rollNumber = Random.Shared.Next(100_000_000, 999_999_999);
		var feeHeadId = Guid.NewGuid();
		var houseName = TestDataHelper.UniqueName("GroupHouse");
		using (var unit = units.Begin(requiresNew: true))
		{
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			var yearId = Factory.SeededAcademicYearId;
			var fixtureName = TestDataHelper.UniqueName("GroupFees");
			var incomeCategory = new TransactionCategory(Guid.NewGuid(), tenantId, yearId,
				TransactionType.Income, fixtureName, null);
			var feeCategory = new FeeCategory(Guid.NewGuid(), tenantId, yearId, fixtureName, null);
			await services.GetRequiredService<IRepository<TransactionCategory, Guid>>().InsertAsync(incomeCategory);
			await services.GetRequiredService<IRepository<FeeCategory, Guid>>().InsertAsync(feeCategory);
			await services.GetRequiredService<IRepository<FeeHead, Guid>>().InsertAsync(
				new FeeHead(feeHeadId, tenantId, yearId, feeCategory.Id, fixtureName, null, false, null, incomeCategory.Id));
			var students = services.GetRequiredService<IStudentRepository>();
			var student = await students.GetRegistrationAggregateAsync(studentId);
			student.ShouldNotBeNull();
			student.ChangeStatus(StudentLifeCycleStatusEnum.Enrolled);
			student.AssignRollNo(rollNumber);
			student.ApplyVerifiedRegistrationContact(studentMobileNumber, null, studentEmail, null,
				null, null, null, null, null, null);
			firstName = student.FirstName!;
			boardName = (await services.GetRequiredService<IRepository<EducationBoard, Guid>>()
				.GetAsync(Factory.SeededBoardId)).Name;
			mediumName = (await services.GetRequiredService<IRepository<EducationMedium, Guid>>()
				.GetAsync(Factory.SeededMediumId)).Name;
			await students.UpdateAsync(student);
			var house = new HouseSettings(Guid.NewGuid(), houseName, "#2468ab", Factory.SeededMediumId)
				{ TenantId = tenantId };
			await services.GetRequiredService<IRepository<HouseSettings, Guid>>().InsertAsync(house);
			var enrollment = StudentEnrollment.Create(Guid.NewGuid(), tenantId, studentId, yearId,
				Factory.SeededStandardId, Factory.SeededDivisionId);
			enrollment.AssignHouse(house.Id);
			await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(enrollment);
			await unit.CompleteAsync();
		}
		var dueId = await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, feeHeadId, 350d);

		var input = new CreateUpdateGroupDto
		{
			Name = TestDataHelper.UniqueName("GroupFeeBalance"),
			RuleBased = new RuleBasedSelectionDto
			{
				DivisionIds = [Factory.SeededDivisionId],
				StudentFilters =
				[
					new() { Field = StudentRuleField.Name, Operator = RuleOperator.Equals, Value = firstName },
					new() { Field = StudentRuleField.PendingFees, Operator = RuleOperator.GreaterThan, Value = "0" },
				]
			}
		};
		var preview = await PreviewAsync(input);
		preview.MemberCount.ShouldBe(1);
		preview.StudentCount.ShouldBe(1);
		preview.DirectMemberCount.ShouldBe(0);
        var mixedFinanceRules = new GroupAudienceDto
        {
            RuleBased = new RuleBasedSelectionDto
            {
                DivisionIds = [Factory.SeededDivisionId],
                StudentFilters =
                [
                    new() { Field = StudentRuleField.Name, Operator = RuleOperator.Equals, Value = "NoMatchingStudent" },
                    new() { Field = StudentRuleField.PendingFees, Operator = RuleOperator.GreaterThan, Value = "0", Conjunction = RuleConjunction.Or },
                    new() { Field = StudentRuleField.Name, Operator = RuleOperator.Equals, Value = firstName },
                ],
            },
        };
        (await PreviewAsync(mixedFinanceRules)).StudentCount.ShouldBe(1);
		var employee = await CreateActiveEmployeeAsync("GroupFeeDirect");
		var mixed = await PreviewAsync(new GroupAudienceDto
		{
			RuleBased = input.RuleBased,
			NameBased = new NameBasedSelectionDto
			{
				SelectedMembers =
				[
					new() { MemberType = GroupMemberType.Student, MemberId = studentId },
					new() { MemberType = GroupMemberType.Employee, MemberId = employee.Id },
					new() { MemberType = GroupMemberType.Employee, MemberId = employee.Id },
				],
			},
		});
		mixed.MemberCount.ShouldBe(2);
		mixed.StudentCount.ShouldBe(1);
		mixed.EmployeeCount.ShouldBe(1);
		mixed.DirectMemberCount.ShouldBe(2);
		input.NameBased = new NameBasedSelectionDto
		{
			SelectedMembers = [new() { MemberType = GroupMemberType.Employee, MemberId = employee.Id }],
		};
		var previewRosterUrl = $"{BaseUrl}/preview-audience/members?academicYearId={Factory.SeededAcademicYearId}&maxResultCount=1";
		using var previewRosterResponse = await Client.PostAsJsonAsync(previewRosterUrl, input, JsonOptions);
		previewRosterResponse.EnsureSuccessStatusCode();
		var previewRoster = (await previewRosterResponse.Content.ReadFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(JsonOptions))!;
		previewRoster.TotalCount.ShouldBe(1);
		previewRoster.Items.Single().Id.ShouldBe(studentId);
		previewRoster.Items.Single().IsDirect.ShouldBeFalse();
		previewRoster.Items.Single().MobileNumber.ShouldBeNull();
		previewRoster.Items.Single().Email.ShouldBeNull();

		using var excludedPreview = await Client.PostAsJsonAsync(previewRosterUrl, new GroupAudienceDto
		{
			RuleBased = input.RuleBased,
			ExcludedStudentIds = [studentId],
		}, JsonOptions);
		excludedPreview.EnsureSuccessStatusCode();
		(await excludedPreview.Content.ReadFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(JsonOptions))!
			.TotalCount.ShouldBe(0);

		using var studentIdsResponse = await Client.PostAsJsonAsync(
			$"{BaseUrl}/preview-audience/student-ids?academicYearId={Factory.SeededAcademicYearId}",
			new GroupAudienceDto { RuleBased = input.RuleBased, ExcludedStudentIds = [studentId] }, JsonOptions);
		studentIdsResponse.EnsureSuccessStatusCode();
		(await studentIdsResponse.Content.ReadFromJsonAsync<List<Guid>>(JsonOptions))!.ShouldBe([studentId]);

		var memberSearchUrl = $"{BaseUrl}/member-search?academicYearId={Factory.SeededAcademicYearId}";
		foreach (var term in new[] { firstName, grNumber, rollNumber.ToString() })
		{
			var matches = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
				$"{memberSearchUrl}&memberType=Student&search={Uri.EscapeDataString(term)}", JsonOptions);
			matches!.Items.ShouldContain(member => member.Id == studentId && member.GrNumber == grNumber &&
				member.AcademicBoardName == boardName && member.AcademicMediumName == mediumName);
		}
		var employees = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			$"{memberSearchUrl}&memberType=Employee&search={Uri.EscapeDataString(employee.FirstName!)}", JsonOptions);
		employees!.Items.ShouldContain(member => member.Id == employee.Id &&
			member.AcademicBoardName == null && member.AcademicMediumName == null);

		var ruleValuesUrl =
			$"{BaseUrl}/rules/values?academicYearId={Factory.SeededAcademicYearId}&memberType=0&field={(int)StudentRuleField.Name}&search={Uri.EscapeDataString(firstName)}&maxResultCount=1";
		var valueOptions = await Client.GetFromJsonAsync<PagedResultDto<RuleFieldOptionDto>>(ruleValuesUrl, JsonOptions);
		valueOptions!.Items.Single().Value.ShouldBe(firstName);
		var nextOptionsPage = await Client.GetFromJsonAsync<PagedResultDto<RuleFieldOptionDto>>(
			$"{ruleValuesUrl}&skipCount=1", JsonOptions);
		nextOptionsPage!.TotalCount.ShouldBe(valueOptions.TotalCount);
		nextOptionsPage.Items.ShouldBeEmpty();

		var houseOptions = await Client.GetFromJsonAsync<PagedResultDto<RuleFieldOptionDto>>(
			$"{BaseUrl}/rules/values?academicYearId={Factory.SeededAcademicYearId}&memberType=0&field={(int)StudentRuleField.House}&search={Uri.EscapeDataString(houseName)}",
			JsonOptions);
		houseOptions!.Items.Single().Value.ShouldBe(houseName);
		(await PreviewAsync(new GroupAudienceDto
		{
			RuleBased = new RuleBasedSelectionDto
			{
				DivisionIds = [Factory.SeededDivisionId],
				StudentFilters = [new() { Field = StudentRuleField.House, Operator = RuleOperator.Equals, Value = houseName }],
			},
		})).StudentCount.ShouldBe(1);

		using var beyondPreview = await Client.PostAsJsonAsync($"{previewRosterUrl}&skipCount=1", input, JsonOptions);
		beyondPreview.EnsureSuccessStatusCode();
		(await beyondPreview.Content.ReadFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(JsonOptions))!.Items.ShouldBeEmpty();

		using var response = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		var group = await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions);
		group.ShouldNotBeNull();
		group.StudentCount.ShouldBe(1);

		var rosterUrl = $"{BaseUrl}/{group.Id}/audience";
		var firstPage = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			$"{rosterUrl}?maxResultCount=1", JsonOptions);
		firstPage!.TotalCount.ShouldBe(2);
		var matchedStudent = firstPage.Items.Single();
		matchedStudent.Id.ShouldBe(studentId);
		matchedStudent.IsDirect.ShouldBeFalse();
		matchedStudent.DisplayName.ShouldStartWith(firstName);
		matchedStudent.MobileNumber.ShouldBe(studentMobileNumber);
		matchedStudent.Email.ShouldBe(studentEmail);

		var secondPage = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			$"{rosterUrl}?skipCount=1&maxResultCount=1", JsonOptions);
		var directEmployee = secondPage!.Items.Single();
		directEmployee.Id.ShouldBe(employee.Id);
		directEmployee.MobileNumber.ShouldBe(employee.MobileNo);
		directEmployee.Email.ShouldBe(employee.Email);

		var filtered = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			$"{rosterUrl}?memberType=Employee&search={Uri.EscapeDataString(employee.EmployeeCode)}", JsonOptions);
		filtered!.TotalCount.ShouldBe(1);
		filtered.Items.Single().IsDirect.ShouldBeTrue();

		// Explicit column sorting runs across students and employees before the page is selected.
		var sortedFirst = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			$"{rosterUrl}?maxResultCount=1&sorting=isDirect%20asc", JsonOptions);
		sortedFirst!.TotalCount.ShouldBe(2);
		sortedFirst.Items.Single().Id.ShouldBe(employee.Id);
		var sortedSecond = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			$"{rosterUrl}?maxResultCount=1&skipCount=1&sorting=isDirect%20asc", JsonOptions);
		sortedSecond!.Items.Single().Id.ShouldBe(studentId);

		var grFilter = Uri.EscapeDataString(JsonSerializer.Serialize(new[]
		{
			new { column = "displayName", type = "equals", value = grNumber },
		}, JsonOptions));
		var filteredByGr = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			$"{rosterUrl}?maxResultCount=1&columnFilters={grFilter}&sorting=displayName%20asc", JsonOptions);
		filteredByGr!.TotalCount.ShouldBe(1);
		filteredByGr.Items.Single().Id.ShouldBe(studentId);

		var includedBy = Uri.EscapeDataString(JsonSerializer.Serialize(new[]
		{
			new { column = "isDirect", type = "equals", value = false },
		}, JsonOptions));
		var filteredByRule = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			$"{rosterUrl}?maxResultCount=1&columnFilters={includedBy}", JsonOptions);
		filteredByRule!.TotalCount.ShouldBe(1);
		filteredByRule.Items.Single().Id.ShouldBe(studentId);
		var noDirectRule = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			$"{rosterUrl}?memberType=Employee&columnFilters={includedBy}", JsonOptions);
		noDirectRule!.TotalCount.ShouldBe(0);
		noDirectRule.Items.ShouldBeEmpty();

		using (var unit = units.Begin(requiresNew: true))
		{
			var dues = services.GetRequiredService<IDueFeeRepository>();
			var due = await dues.GetAsync(dueId);
			due.ApplyPayment(350m);
			await dues.UpdateAsync(due);
			await unit.CompleteAsync();
		}
		(await PreviewAsync(input)).StudentCount.ShouldBe(0);
        (await PreviewAsync(mixedFinanceRules)).StudentCount.ShouldBe(0);
		(await Client.GetFromJsonAsync<GroupDto>($"{BaseUrl}/{group.Id}", JsonOptions))!.StudentCount.ShouldBe(0);
		(await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			rosterUrl, JsonOptions))!.Items.Single().Id.ShouldBe(employee.Id);

		input.ExcludedEmployeeIds = [employee.Id];
		using var updated = await Client.PutAsJsonAsync(
			$"{BaseUrl}/{group.Id}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
		updated.EnsureSuccessStatusCode();
		var reloaded = (await Client.GetFromJsonAsync<GroupDto>($"{BaseUrl}/{group.Id}", JsonOptions))!;
		reloaded.ExcludedEmployeeIds.ShouldBe([employee.Id]);
		reloaded.MemberCount.ShouldBe(0);
		(await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
			rosterUrl, JsonOptions))!.Items.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Wizard_Details_And_Preview_Do_Not_Save_A_Group()
	{
		var name = TestDataHelper.UniqueName("GroupSteps");
		var year = Factory.SeededAcademicYearId;
		var details = new GroupDetailsDto { Name = name };
		var detailsUrl = $"{BaseUrl}/validate-details?academicYearId={year}";
		using var validation = await Client.PostAsJsonAsync(detailsUrl, details, JsonOptions);
		validation.StatusCode.ShouldBe(HttpStatusCode.NoContent);
		var employee = await CreateActiveEmployeeAsync("GroupWizardDirect");
		var selection = new NameBasedSelectionDto
		{
			SelectedMembers = [new() { MemberType = GroupMemberType.Employee, MemberId = employee.Id }],
		};
		var preview = await PreviewAsync(new GroupAudienceDto { NameBased = selection });
		preview.MemberCount.ShouldBe(1);
		preview.DirectMemberCount.ShouldBe(1);
		var list = await Client.GetFromJsonAsync<PagedResultDto<GroupDto>>($"{BaseUrl}?academicYearId={year}&filter={name}", JsonOptions);
		list!.Items.ShouldBeEmpty();

		using var submit = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={year}",
			new CreateUpdateGroupDto { Name = name, NameBased = selection }, JsonOptions);
		submit.StatusCode.ShouldBe(HttpStatusCode.Created);
		var group = (await submit.Content.ReadFromJsonAsync<GroupDto>(JsonOptions))!;
		group.MemberCount.ShouldBe(preview.MemberCount);
		using var duplicate = await Client.PostAsJsonAsync(detailsUrl, details, JsonOptions);
		duplicate.IsSuccessStatusCode.ShouldBeFalse();
		(await duplicate.Content.ReadAsStringAsync()).ShouldContain("already exists");
		using var edit = await Client.PostAsJsonAsync($"{detailsUrl}&groupId={group.Id}", details, JsonOptions);
		edit.StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Preview_Rejects_Empty_Audience_And_Incompatible_Operators()
	{
		var url = $"{BaseUrl}/preview-audience?academicYearId={Factory.SeededAcademicYearId}";
		using var empty = await Client.PostAsJsonAsync(url, new GroupAudienceDto(), JsonOptions);
		empty.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var invalid = await Client.PostAsJsonAsync(url, new GroupAudienceDto
		{
			RuleBased = new RuleBasedSelectionDto
			{
				StudentFilters = [new() { Field = StudentRuleField.Name, Operator = RuleOperator.GreaterThan, Value = "0" }],
			},
		}, JsonOptions);
		invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await invalid.Content.ReadAsStringAsync()).ShouldContain("valid operator and value for Name");
	}

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Mixed_Clauses_Preserve_Order_And_Resolve_Both_Audiences()
    {
        await EnsureDefaultTestUserHasTenantWideScopeAsync();
        ConcessionRequestTestHelper.DefaultAcademicYearId = Factory.SeededAcademicYearId;
        ConcessionRequestTestHelper.DefaultMediumId = Factory.SeededMediumId;
        ConcessionRequestTestHelper.DefaultStandardId = Factory.SeededStandardId;
        ConcessionRequestTestHelper.DefaultDivisionId = Factory.SeededDivisionId;

        var (studentA, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        var (studentB, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        string studentNameA, studentNameB;
        using (var scope = Factory.Services.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
        using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
        {
            var students = await scope.ServiceProvider.GetRequiredService<IRepository<Student, Guid>>().GetQueryableAsync();
            var queryRunner = scope.ServiceProvider.GetRequiredService<IAsyncQueryableExecuter>();
            var names = await queryRunner.ToListAsync(students
                .Where(student => student.Id == studentA || student.Id == studentB)
                .Select(student => new { student.Id, student.FirstName }));
            studentNameA = names.Single(student => student.Id == studentA).FirstName!;
            studentNameB = names.Single(student => student.Id == studentB).FirstName!;
            await unit.CompleteAsync();
        }

        var markerA = TestDataHelper.UniqueName("ClauseA");
        var markerB = TestDataHelper.UniqueName("ClauseB");
        var employeeA = await CreateActiveEmployeeAsync(markerA);
        var employeeB = await CreateActiveEmployeeAsync(markerB);
        var input = new CreateUpdateGroupDto
        {
            Name = TestDataHelper.UniqueName("MixedAudience"),
            RuleBased = new RuleBasedSelectionDto
            {
                DivisionIds = [Factory.SeededDivisionId],
                RoleIds = [employeeA.RoleId, employeeB.RoleId],
                StudentFilters =
                [
                    new() { Field = StudentRuleField.Name, Operator = RuleOperator.Equals, Value = studentNameA },
                    new() { Field = StudentRuleField.Name, Operator = RuleOperator.Equals, Value = studentNameB, Conjunction = RuleConjunction.Or },
                    new() { Field = StudentRuleField.LastName, Operator = RuleOperator.Equals, Value = "NoMatchingLastName" },
                ],
                EmployeeFilters =
                [
                    new() { Field = EmployeeRuleField.Name, Operator = RuleOperator.Contains, Value = markerA },
                    new() { Field = EmployeeRuleField.Name, Operator = RuleOperator.Contains, Value = markerB, Conjunction = RuleConjunction.Or },
                    new() { Field = EmployeeRuleField.Name, Operator = RuleOperator.Contains, Value = "NoMatchingEmployee" },
                ],
            },
        };
        var preview = await PreviewAsync(input);
        preview.StudentCount.ShouldBe(1);
        preview.EmployeeCount.ShouldBe(1);

        using var create = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
        create.EnsureSuccessStatusCode();
        var group = (await create.Content.ReadFromJsonAsync<GroupDto>(JsonOptions))!;
        var saved = (await Client.GetFromJsonAsync<GroupDto>($"{BaseUrl}/{group.Id}", JsonOptions))!;
        saved.StudentCount.ShouldBe(1);
        saved.EmployeeCount.ShouldBe(1);
        saved.RuleBased!.StudentFilters.Select(rule => rule.Conjunction).ShouldBe(
            [RuleConjunction.And, RuleConjunction.Or, RuleConjunction.And]);
        saved.RuleBased.EmployeeFilters.Select(rule => rule.Conjunction).ShouldBe(
            [RuleConjunction.And, RuleConjunction.Or, RuleConjunction.And]);
        saved.RuleBased.StudentFilters.Select(rule => rule.Value).ShouldBe(
            [studentNameA, studentNameB, "NoMatchingLastName"]);

        input.RuleBased.StudentFilters[2].Value = "Synthetic";
        input.RuleBased.EmployeeFilters[2].Value = markerB;
        var updatedPreview = await PreviewAsync(input);
        updatedPreview.StudentCount.ShouldBe(2);
        updatedPreview.EmployeeCount.ShouldBe(2);

        using var update = await Client.PutAsJsonAsync($"{BaseUrl}/{group.Id}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
        update.EnsureSuccessStatusCode();
        var updated = (await Client.GetFromJsonAsync<GroupDto>($"{BaseUrl}/{group.Id}", JsonOptions))!;
        updated.StudentCount.ShouldBe(2);
        updated.EmployeeCount.ShouldBe(2);
        var roster = await Client.GetFromJsonAsync<PagedResultDto<GroupAudienceRosterMemberDto>>(
            $"{BaseUrl}/{group.Id}/audience?maxResultCount=10", JsonOptions);
        roster!.TotalCount.ShouldBe(4);
        roster.Items.Select(member => member.Id).ToHashSet().SetEquals(
            [studentA, studentB, employeeA.Id, employeeB.Id]).ShouldBeTrue();

        input.ExcludedStudentIds = [studentB];
        input.ExcludedEmployeeIds = [employeeB.Id];
        var withExclusions = await PreviewAsync(input);
        withExclusions.StudentCount.ShouldBe(1);
        withExclusions.EmployeeCount.ShouldBe(1);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Preview_Rejects_Unknown_Clause_Connector()
    {
        using var response = await Client.PostAsJsonAsync(
            $"{BaseUrl}/preview-audience?academicYearId={Factory.SeededAcademicYearId}",
            new GroupAudienceDto
            {
                RuleBased = new RuleBasedSelectionDto
                {
                    EmployeeFilters =
                    [
                        new() { Field = EmployeeRuleField.Name, Operator = RuleOperator.Equals, Value = "Test" },
                        new() { Field = EmployeeRuleField.Name, Operator = RuleOperator.Equals, Value = "Other", Conjunction = (RuleConjunction)99 },
                    ],
                },
            }, JsonOptions);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

	private async Task<GroupAudiencePreviewDto> PreviewAsync(GroupAudienceDto input)
	{
		using var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}/preview-audience?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
		response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<GroupAudiencePreviewDto>(JsonOptions))!;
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

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Group_Referenced_By_Communication_Cannot_Be_Deleted(bool useSchedule)
	{
		var employee = await CreateActiveEmployeeAsync("GroupDelete");
		var prefix = TestDataHelper.UniqueName("GroupDelete");
		var used = await CreateEmployeeGroupAsync($"{prefix} used", [employee.Id], useExactName: true);
		var unused = await CreateEmployeeGroupAsync($"{prefix} unused", [employee.Id], useExactName: true);
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using (services.GetRequiredService<ICurrentTenant>().Change(tenantId))
		using (var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			if (useSchedule)
			{
				var schedule = new SchoolSchedule(Guid.NewGuid(), tenantId, used.AcademicYearId, Guid.NewGuid(), DateTimeOffset.UtcNow);
				schedule.Save(JsonSerializer.Serialize(new { Form = new { GroupIds = new[] { used.Id } } }), true, [], []);
				await services.GetRequiredService<IRepository<SchoolSchedule, Guid>>().InsertAsync(schedule);
			}
			else
			{
				var campaign = new CommunicationCampaign(Guid.NewGuid(), tenantId)
				{
					AcademicYearId = used.AcademicYearId,
					CampaignType = "Announcement",
					Title = "Saved announcement",
					AudienceDefinitionJson = JsonSerializer.Serialize(new { groupIds = new[] { used.Id }, userIds = new[] { unused.Id } }),
				};
				await services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>().InsertAsync(campaign);
			}
			await uow.CompleteAsync();
		}

		var result = await Client.GetFromJsonAsync<PagedResultDto<GroupDto>>(
			$"{BaseUrl}?academicYearId={used.AcademicYearId}&filter={Uri.EscapeDataString(prefix)}&includeDetails=true", JsonOptions);
		result!.Items.Single(group => group.Id == used.Id).CanDelete.ShouldBeFalse();
		result.Items.Single(group => group.Id == unused.Id).CanDelete.ShouldBeTrue();
		var rejected = await Client.DeleteAsync($"{BaseUrl}/{used.Id}");
		rejected.IsSuccessStatusCode.ShouldBeFalse();
		(await rejected.Content.ReadAsStringAsync()).ShouldContain("Group:InUse");
		(await Client.DeleteAsync($"{BaseUrl}/{unused.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Exclude_Inactive_Employees_From_Selection_Search()
	{
		var marker = $"InactiveCalendar{Guid.NewGuid():N}"[..24];
		var inactiveEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker, factory: Factory);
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
		var inactiveEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker, factory: Factory);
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
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, fixtureName, factory: Factory);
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
				EffectiveDate = EmployeeTestHelper.SchoolToday,
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}
}
