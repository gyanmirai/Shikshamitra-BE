using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using ShikshaMitra.HR.Employees;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public async Task SettingsCode_Workflow_Versions_Return_Existing_Draft_And_Allow_Other_Families()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var published = await CreateAndPublishCurrentWorkflowAsync();
		var draft = await _workflowAppService.CreateNewVersionAsync(published.Id);

		var conflict = await Should.ThrowAsync<BusinessException>(() =>
			_workflowAppService.CreateNewVersionAsync(published.Id));

		conflict.Code.ShouldBe(AdmissionWorkflowErrorCodes.DraftRequired);
		conflict.Data["DraftId"].ShouldBe(draft.Id);
		var versions = await _workflowAppService.GetVersionHistoryAsync(published.Id);
		versions.Count.ShouldBe(2);
		versions.Count(item => item.Status == AdmissionWorkflowStatus.Draft).ShouldBe(1);

		var otherPublished = await CreateAndPublishCurrentWorkflowAsync("Second admission workflow");
		var otherDraft = await _workflowAppService.CreateNewVersionAsync(otherPublished.Id);
		otherDraft.Version.ShouldBe(2);
		(await _workflowAppService.GetVersionHistoryAsync(otherPublished.Id)).Count.ShouldBe(2);
	}

	[Fact]
	public async Task SettingsCode_Workflow_Clone_Default_Name_Gets_A_Unique_Copy_Suffix()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var source = await _workflowAppService.CreateAsync(new CreateUpdateAdmissionWorkflowDto { Name = "Copy naming workflow" });
		var first = await _workflowAppService.CloneAsync(source.Id, new CloneAdmissionWorkflowDto
		{
			Name = $"{source.Name} Copy"
		});
		var second = await _workflowAppService.CloneAsync(source.Id, new CloneAdmissionWorkflowDto
		{
			Name = $"{source.Name} Copy"
		});

		first.Name.ShouldBe("Copy naming workflow Copy");
		second.Name.ShouldBe("Copy naming workflow Copy 2");
		second.Code.ShouldNotBe(first.Code);
	}


	[Fact]
	public async Task SettingsCode_Workflows_Should_Create_And_Clone_With_Independent_References()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var first = await CreateDirectPublicationDraftAsync("Fresh admission");
		var second = await _workflowAppService.CreateAsync(new CreateUpdateAdmissionWorkflowDto { Name = "Other fresh admission" });
		var cloneOne = await _workflowAppService.CloneAsync(first.Id, new CloneAdmissionWorkflowDto { Name = "Fresh copy" });
		var cloneTwo = await _workflowAppService.CloneAsync(first.Id, new CloneAdmissionWorkflowDto { Name = "Other fresh copy" });
		new[] { first.Code, second.Code, cloneOne.Code, cloneTwo.Code }.Distinct().Count().ShouldBe(4);
		first.Code.ShouldStartWith("WF_");
		(await _workflowAppService.GetAsync(first.Id)).Code.ShouldBe(first.Code);

		var input = ToUpdateInput(first);
		input.Code = " ";
		input.Name = "Fresh admission renamed";
		(await _workflowAppService.UpdateAsync(first.Id, input)).Code.ShouldBe(first.Code);
	}

	[Fact]
	public async Task SettingsCode_Workflow_Version_Edit_Should_Keep_The_Legacy_Version_Family()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var published = await CreateAndPublishCurrentWorkflowAsync();
		var draft = await _workflowAppService.CreateNewVersionAsync(published.Id);
		var input = ToUpdateInput(draft);
		input.Code = string.Empty;
		input.Name = "Updated admission journey";
		var edited = await _workflowAppService.UpdateAsync(draft.Id, input);
		edited.Code.ShouldBe(published.Code);
		edited.Version.ShouldBe(2);
		edited.ParentVersionId.ShouldBe(published.Id);
		(await _workflowAppService.GetVersionHistoryAsync(edited.Id)).Select(item => item.Id)
			.ShouldContain(published.Id);
	}

	[Fact]
	public async Task SettingsCode_Forms_Should_Create_And_Clone_With_Independent_References()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var first = await _formAppService.CreateAsync(new CreateUpdateAdmissionFormDto { Name = "Registration" });
		var second = await _formAppService.CreateAsync(new CreateUpdateAdmissionFormDto { Name = "Registration 2" });
		var cloneOne = await _formAppService.CloneAsync(first.Id, new CloneAdmissionFormDto { Name = "Registration copy" });
		var cloneTwo = await _formAppService.CloneAsync(first.Id, new CloneAdmissionFormDto { Name = "Registration copy 2" });
		new[] { first.Code, second.Code, cloneOne.Code, cloneTwo.Code }.Distinct().Count().ShouldBe(4);
		first.Code.ShouldStartWith("FORM_");
		(await _formAppService.GetAsync(first.Id)).Code.ShouldBe(first.Code);
		var update = System.Text.Json.JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(
			System.Text.Json.JsonSerializer.Serialize(first))!;
		update.Name = "Registration renamed";
		var edited = await _formAppService.UpdateAsync(first.Id, update);
		edited.Code.ShouldBe(first.Code);
	}

	[Fact]
	public async Task AdmissionFormNames_Should_Be_Unique_Case_Insensitively_Across_Purposes()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		await _formAppService.CreateAsync(new CreateUpdateAdmissionFormDto
		{
			Name = "MAIN REG form Stage 8th",
			Purpose = AdmissionFormPurpose.Registration
		});

		var error = await Should.ThrowAsync<BusinessException>(() => _formAppService.CreateAsync(
			new CreateUpdateAdmissionFormDto
			{
				Name = "  main reg FORM stage 8th  ",
				Purpose = AdmissionFormPurpose.Inquiry
			}));

		error.Code.ShouldBe("Admissions.FormNameAlreadyExists");
		error.Message.ShouldContain("Current");
	}

	[Fact]
	public async Task AdmissionFormNames_Should_Report_Archived_And_Allow_Same_Name_Within_A_Version_Family()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var archived = new AdmissionFormDefinition(Guid.NewGuid(), TestTenantId, "Archived form name",
			"ARCHIVED_FORM_NAME", AdmissionFormLayoutType.SinglePage);
		archived.Publish(TestUserId);
		archived.Archive();
		await WithUnitOfWorkAsync(() => _formRepository.InsertAsync(archived, autoSave: true));

		var archivedAvailability = await _formAppService.CheckNameAvailabilityAsync(" archived form name ");
		archivedAvailability.IsAvailable.ShouldBeFalse();
		archivedAvailability.ExistingStatus.ShouldBe(AdmissionFormStatus.Archived);
		archivedAvailability.Message.ShouldContain("Archived forms");

		var published = new AdmissionFormDefinition(Guid.NewGuid(), TestTenantId, "Version family name",
			"VERSION_FAMILY_NAME", AdmissionFormLayoutType.SinglePage);
		published.Publish(TestUserId);
		await WithUnitOfWorkAsync(() => _formRepository.InsertAsync(published, autoSave: true));
		var version = await _formAppService.CreateNewVersionAsync(published.Id);

		version.Name.ShouldBe(published.Name);
		version.Version.ShouldBe(2);
		var versionAvailability = await _formAppService.CheckNameAvailabilityAsync(version.Name, version.Id);
		versionAvailability.IsAvailable.ShouldBeTrue();
	}

	[Fact]
	public async Task AdmissionFormNames_Should_Reject_Update_And_Clone_Duplicates()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var first = await _formAppService.CreateAsync(new CreateUpdateAdmissionFormDto { Name = "First form" });
		await _formAppService.CreateAsync(new CreateUpdateAdmissionFormDto { Name = "Second form" });

		var updateError = await Should.ThrowAsync<BusinessException>(() => _formAppService.UpdateAsync(
			first.Id,
			new CreateUpdateAdmissionFormDto { Name = " second FORM ", ConcurrencyStamp = first.ConcurrencyStamp }));
		updateError.Code.ShouldBe(AdmissionFormErrorCodes.NameAlreadyExists);

		var cloneError = await Should.ThrowAsync<BusinessException>(() => _formAppService.CloneAsync(
			first.Id, new CloneAdmissionFormDto { Name = "SECOND FORM" }));
		cloneError.Code.ShouldBe(AdmissionFormErrorCodes.NameAlreadyExists);
	}

	[Fact]
	public async Task SettingsCode_Form_Version_Edit_Should_Keep_The_Legacy_Version_Family()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var legacyForm = new AdmissionFormDefinition(Guid.NewGuid(), TestTenantId, "Legacy registration",
			"LEGACY_REGISTRATION", AdmissionFormLayoutType.SinglePage);
		legacyForm.Publish(TestUserId);
		await WithUnitOfWorkAsync(() => _formRepository.InsertAsync(legacyForm, autoSave: true));
		var published = await _formAppService.GetAsync(legacyForm.Id);
		var draft = await _formAppService.CreateNewVersionAsync(published.Id);
		var input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
		input.Name = "Updated registration";
		input.Code = " ";
		var edited = await _formAppService.UpdateAsync(draft.Id, input);
		edited.Code.ShouldBe(published.Code);
		edited.Version.ShouldBe(2);
		edited.ParentVersionId.ShouldBe(published.Id);
		(await _formAppService.GetVersionsAsync(edited.Id)).Select(item => item.Id)
			.ShouldContain(published.Id);
	}

	[Fact]
	public async Task SettingsCode_Cycles_Should_Create_And_Clone_Unique_References_And_Preserve_Legacy_On_Edit()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var stageId = await EmployeeOrganizationTestHelper.EnsureOrganizationExistsAsync(ServiceProvider);
		var stage = await _stageRepository.GetAsync(stageId);
		var medium = await _mediumRepository.GetAsync(stage.EducationMediumId);
		var board = await _boardRepository.GetAsync(medium.EducationBoardId);
		var service = GetRequiredService<IAdmissionCycleAppService>();
		await EnsureTestIdentityUserAsync(TestUserId, "cycle-fixture-admin");
		await _scopeRepository.InsertAsync(new ShikshaMitra.Security.UserScope.UserScopeAssignment(
			Guid.NewGuid(), TestTenantId, userId: TestUserId, academicYearId: board.AcademicYearId), true);
		await GetRequiredService<ShikshaMitra.Security.UserScope.IUserScopeService>().InvalidateUserScopeCacheAsync(TestUserId);
		var input = new CreateUpdateAdmissionCycleDto
		{
			Name = "Admission 2026-27", AcademicYearId = board.AcademicYearId,
			StartDate = DateTime.UtcNow.Date.AddDays(7), EndDate = DateTime.UtcNow.Date.AddDays(60)
		};
		var first = await service.CreateAsync(input);
		input.Name = "  admission 2026-27  ";
		(await Should.ThrowAsync<Volo.Abp.BusinessException>(() => service.CreateAsync(input)))
			.Code.ShouldBe(AdmissionErrorCodes.CycleNameAlreadyExists);
		(await Should.ThrowAsync<Volo.Abp.BusinessException>(() => service.UpdateAsync(first.Id,
			new CreateUpdateAdmissionCycleDto
			{
				Name = "Past application window", AcademicYearId = input.AcademicYearId,
				StartDate = DateTime.UtcNow.Date.AddDays(-2), EndDate = input.EndDate, ConcurrencyStamp = first.ConcurrencyStamp
			}))).Code.ShouldBe(AdmissionErrorCodes.CycleWindowDateTooEarly);
		input.Name = "Second admission period";
		var second = await service.CreateAsync(input);
		var cloneInput = new CloneAdmissionCycleDto
		{
			SourceCycleId = first.Id, Name = "Admission copy", AcademicYearId = input.AcademicYearId,
			StartDate = input.StartDate, EndDate = input.EndDate
		};
		var cloneOne = await service.CloneAsync(cloneInput);
		(await Should.ThrowAsync<Volo.Abp.BusinessException>(() => service.CloneAsync(cloneInput)))
			.Code.ShouldBe(AdmissionErrorCodes.CycleNameAlreadyExists);
		cloneInput.Name = "Second admission copy";
		var cloneTwo = await service.CloneAsync(cloneInput);
		new[] { first.Code, second.Code, cloneOne.Code, cloneTwo.Code }.Distinct().Count().ShouldBe(4);
		first.Code.ShouldStartWith("CYCLE_");
		(await service.GetAsync(first.Id)).Code.ShouldBe(first.Code);

		var archived = new AdmissionCycle(Guid.NewGuid(), TestTenantId, "Archived intake É", "ARCHIVED-INTAKE",
			input.AcademicYearId, input.StartDate, input.EndDate);
		archived.Publish(TestUserId, DateTime.UtcNow);
		archived.Close();
		archived.Archive();
		await WithUnitOfWorkAsync(() => _cycleRepository.InsertAsync(archived, autoSave: true));
		input.Name = "  ARCHIVED Intake é ";
		(await Should.ThrowAsync<Volo.Abp.BusinessException>(() => service.CreateAsync(input)))
			.Code.ShouldBe(AdmissionErrorCodes.ArchivedCycleNameAlreadyExists);
		input.ConcurrencyStamp = second.ConcurrencyStamp;
		(await Should.ThrowAsync<Volo.Abp.BusinessException>(() => service.UpdateAsync(second.Id, input)))
			.Code.ShouldBe(AdmissionErrorCodes.ArchivedCycleNameAlreadyExists);
		input.Name = "Legacy admission";
		input.Code = "ADMISSION_2026";
		var legacy = await service.CreateAsync(input);
		input.Code = string.Empty;
		input.Name = "Admission period renamed";
		input.ConcurrencyStamp = legacy.ConcurrencyStamp;
		var renamed = await service.UpdateAsync(legacy.Id, input);
		renamed.Code.ShouldBe("ADMISSION_2026");
		input.Name = "  ADMISSION Period RENAMED ";
		input.ConcurrencyStamp = renamed.ConcurrencyStamp;
		(await service.UpdateAsync(legacy.Id, input)).Name.ShouldBe("ADMISSION Period RENAMED");
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData(" ")]
	public void SettingsCode_Validators_Should_Accept_Omitted_References_And_Reject_Invalid_Supplied_Codes(string? code)
	{
		var workflowValidator = new CreateUpdateAdmissionWorkflowDtoValidator();
		var workflow = new CreateUpdateAdmissionWorkflowDto { Name = "Fresh", Code = code! };
		workflowValidator.Validate(workflow).IsValid.ShouldBeTrue();
		workflow.Code = "invalid code";
		workflowValidator.Validate(workflow).Errors.ShouldContain(error => error.PropertyName == nameof(workflow.Code));
		workflow.Code = new string('A', AdmissionWorkflowConsts.MaxCodeLength + 1);
		workflowValidator.Validate(workflow).IsValid.ShouldBeFalse();

		var profileValidator = new SaveAdmissionIntakeProfileDtoValidator();
		var profile = new SaveAdmissionIntakeProfileDto { Name = "General", Code = code!, ConfigurationJson = "{}" };
		profileValidator.Validate(profile).IsValid.ShouldBeTrue();
		profile.Code = "invalid code";
		profileValidator.Validate(profile).IsValid.ShouldBeFalse();
		profile.Code = new string('A', 65);
		profileValidator.Validate(profile).IsValid.ShouldBeFalse();

		var cycleValidator = new CreateUpdateAdmissionCycleDtoValidator();
		var cycle = new CreateUpdateAdmissionCycleDto
		{
			Name = "Admission", Code = code!, AcademicYearId = Guid.NewGuid(),
			StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31)
		};
		cycleValidator.Validate(cycle).IsValid.ShouldBeTrue();
		cycle.EndDate = cycle.StartDate.AddDays(-1);
		cycleValidator.Validate(cycle).Errors.ShouldContain(error => error.PropertyName == nameof(cycle.EndDate));
		cycle.EndDate = cycle.StartDate;
		cycleValidator.Validate(cycle).IsValid.ShouldBeTrue();
		cycle.Code = new string('A', AdmissionCycleConsts.MaxCodeLength + 1);
		cycleValidator.Validate(cycle).IsValid.ShouldBeFalse();
	}
}
