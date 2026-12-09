using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.EducationBoards;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData("section", "academicMediumStageIds", "Choose one school section")]
	[InlineData("board", "boardIds", "Choose one board")]
	public Task Gr_scope_draft_requires_the_selected_academic_coverage(string scope, string missingField, string message) =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateOnboardingWorklistFixtureAsync();
			var service = GetRequiredService<IStudentOnboardingAppService>();
			var rule = GrScopeRule(fixture.Offering, scope);
			rule[missingField] = new JsonArray();
			var configuration = GrScopeConfiguration(rule);

			var error = await Should.ThrowAsync<BusinessException>(() => service.SaveSettingsAsync(new()
			{
				AcademicYearId = fixture.Cases[0].AcademicYearId,
				ConfigurationJson = configuration.ToJsonString()
			}));

			error.Code.ShouldBe(StudentOnboardingErrorCodes.PolicyScopeInvalid);
			(error.Data["Reason"] as string).ShouldNotBeNull().ShouldContain(message);
		});

	[Fact]
	public Task Section_GR_scope_allows_another_section_and_blocks_widening_when_duplicates_exist() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateOnboardingWorklistFixtureAsync();
			var service = GetRequiredService<IStudentOnboardingAppService>();
			var year = fixture.Cases[0].AcademicYearId;
			var rule = GrScopeRule(fixture.Offering, "section");
			var configuration = GrScopeConfiguration(rule);
			var settings = await PublishGrScopeAsync(service, year, rule, configuration);
			var otherSectionStudent = await SeedStudentGrAsync(fixture, "GR-0010", anotherSection: true);
			await SeedStudentGrAsync(fixture, "GR-0011", anotherSection: false);

			var first = await service.GetAsync(fixture.Cases[0].Id);
			var second = await service.GetAsync(fixture.Cases[1].Id);
			var series = (await service.GetAvailableIdentifierSeriesAsync(first.Id)).Single();
			series.NextPreview.ShouldBe("GR-0010");
			(await service.GetGrNumberPreviewsAsync(year)).Single().NextPreview.ShouldBe(series.NextPreview);
			(await AssignScopeTestGrAsync(service, first, series.Id, "GR-0010")).GrNumber.ShouldBe("GR-0010");
			(await Should.ThrowAsync<BusinessException>(() => AssignScopeTestGrAsync(service, second, series.Id, "GR-0010")))
				.Code.ShouldBe(StudentOnboardingErrorCodes.IdentifierAlreadyAllocated);
			(await service.GetAvailableIdentifierSeriesAsync(second.Id)).Single().NextPreview.ShouldBe("GR-0012");
			(await AssignScopeTestGrAsync(service, second, series.Id)).GrNumber.ShouldBe("GR-0012");

			var widening = GrScopeRule(fixture.Offering, "board");
			widening["id"] = "scope-v2";
			widening["previousVersionId"] = "scope-v1";
			widening["version"] = 2;
			configuration["grNumber"]!["configurations"]!.AsArray().Add(widening);
			settings = await service.SaveSettingsAsync(new()
			{
				AcademicYearId = year, ConcurrencyStamp = settings.ConcurrencyStamp, ConfigurationJson = configuration.ToJsonString()
			});
			rule["status"] = "superseded";
			rule["isActive"] = false;
			widening["status"] = "published";
			widening["isActive"] = true;

			var error = await Should.ThrowAsync<BusinessException>(() => service.SaveSettingsAsync(new()
			{
				AcademicYearId = year, ConcurrencyStamp = settings.ConcurrencyStamp, ConfigurationJson = configuration.ToJsonString()
			}));
			error.Code.ShouldBe(StudentOnboardingErrorCodes.GrScopeConflict);
			var reason = (error.Data["Reason"] as string).ShouldNotBeNull();
			reason.ShouldContain("GR-0010");
			reason.ShouldContain("secondary");
			(await service.GetAsync(first.Id)).GrNumber.ShouldBe("GR-0010");
			(await WithUnitOfWorkAsync(() => _studentRepository.GetAsync(otherSectionStudent))).GrNumber.ShouldBe("GR-0010");
			var persisted = (await service.GetSettingsAsync(year)).Single(s => s.AcademicYearId == year);
			var persistedRules = new OnboardingRuleConfiguration(persisted.ConfigurationJson).Rules("grNumber").ToArray();
			OnboardingRuleConfiguration.Text(persistedRules.Single(r => OnboardingRuleConfiguration.Text(r, "id") == "scope-v1"), "status").ShouldBe("published");
			OnboardingRuleConfiguration.Text(persistedRules.Single(r => OnboardingRuleConfiguration.Text(r, "id") == "scope-v2"), "status").ShouldBe("draft");
		});

	[Fact]
	public Task Board_GR_scope_rejects_manual_and_skips_automatic_duplicates_from_another_section() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateOnboardingWorklistFixtureAsync();
			var service = GetRequiredService<IStudentOnboardingAppService>();
			var year = fixture.Cases[0].AcademicYearId;
			var rule = GrScopeRule(fixture.Offering, "board");
			var existingStudent = await SeedStudentGrAsync(fixture, "GR-0010", anotherSection: true);
			await PublishGrScopeAsync(service, year, rule, GrScopeConfiguration(rule));
			var item = await service.GetAsync(fixture.Cases[0].Id);
			var series = (await service.GetAvailableIdentifierSeriesAsync(item.Id)).Single();

			series.NextPreview.ShouldBe("GR-0011");
			(await service.GetGrNumberPreviewsAsync(year)).Single().NextPreview.ShouldBe(series.NextPreview);
			(await Should.ThrowAsync<BusinessException>(() => AssignScopeTestGrAsync(service, item, series.Id, "GR-0010")))
				.Code.ShouldBe(StudentOnboardingErrorCodes.IdentifierAlreadyAllocated);
			(await AssignScopeTestGrAsync(service, item, series.Id)).GrNumber.ShouldBe("GR-0011");
			(await WithUnitOfWorkAsync(() => _studentRepository.GetAsync(existingStudent))).GrNumber.ShouldBe("GR-0010");
		});

	private static JsonObject GrScopeRule(AdmissionOffering offering, string scope)
	{
		var section = scope == "section";
		return new JsonObject
		{
			["id"] = "scope-v1", ["status"] = "draft", ["isActive"] = false,
			["grUniquenessScope"] = scope, ["boardMode"] = "selected",
			["boardIds"] = new JsonArray(offering.BoardId.ToString()),
			["mediumMode"] = "all", ["stageMode"] = section ? "selected" : "all",
			["academicMediumStageIds"] = section ? new JsonArray(offering.StageId.ToString()) : new JsonArray(),
			["classMode"] = "all", ["divisionMode"] = "all", ["campusMode"] = "all",
			["prefix"] = "GR-", ["padding"] = 4, ["startingNumber"] = 10, ["maximumNumber"] = 50
		};
	}

	private static JsonObject GrScopeConfiguration(JsonObject rule) => new()
	{
		["readinessAccess"] = new JsonObject(),
		["onboardingProfiles"] = new JsonArray(),
		["grNumber"] = new JsonObject { ["assignmentMode"] = "both", ["configurations"] = new JsonArray(rule) },
		["rollNumber"] = new JsonObject { ["configurations"] = new JsonArray() },
		["divisionChange"] = new JsonObject { ["configurations"] = new JsonArray() }
	};

	private static async Task<StudentOnboardingSettingsDto> PublishGrScopeAsync(IStudentOnboardingAppService service,
		Guid year, JsonObject rule, JsonObject configuration)
	{
		var draft = await service.SaveSettingsAsync(new() { AcademicYearId = year, ConfigurationJson = configuration.ToJsonString() });
		rule["status"] = "published";
		rule["isActive"] = true;
		return await service.SaveSettingsAsync(new()
		{
			AcademicYearId = year, ConfigurationJson = configuration.ToJsonString(), ConcurrencyStamp = draft.ConcurrencyStamp
		});
	}

	private static Task<StudentOnboardingCaseDto> AssignScopeTestGrAsync(IStudentOnboardingAppService service,
		StudentOnboardingCaseDto item, Guid seriesId, string? number = null) =>
		service.AssignGrNumberAsync(item.Id, new()
		{
			NumberSeriesId = seriesId, ManualValue = number, ConcurrencyStamp = item.ConcurrencyStamp
		});

	private async Task<Guid> SeedStudentGrAsync(OnboardingWorklistFixture fixture, string number, bool anotherSection)
	{
		var student = await CreateExistingStudentAsync(fixture.Offering, "Existing", "Registration");
		await WithUnitOfWorkAsync(async () =>
		{
			var record = await _studentRepository.GetAsync(student.Id);
			if (anotherSection)
			{
				var section = await GetRequiredService<EducationMediumStageManager>()
					.CreateAsync(fixture.Offering.MediumId, "Secondary GR Scope");
				await GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(section, true);
				var standard = await _standardManager.CreateAsync(section.Id, "Class 9 GR Scope", 12, null);
				await _standardRepository.InsertAsync(standard, true);
				record.UpdateAcademicPlacement(fixture.Cases[0].AcademicYearId, fixture.Offering.BoardId,
					fixture.Offering.MediumId, section.Id, standard.Id, null);
			}
			record.AssignGrNumber(number);
			await _studentRepository.UpdateAsync(record, true);
		});
		return student.Id;
	}
}
