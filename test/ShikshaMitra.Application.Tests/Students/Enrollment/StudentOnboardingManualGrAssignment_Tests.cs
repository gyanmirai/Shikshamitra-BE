using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData("both", false)]
	[InlineData("both", true)]
	[InlineData("automatic", false)]
	[InlineData("automatic", true)]
	public Task Onboarding_manual_GR_uses_school_mode_with_a_legacy_series(string assignmentMode, bool withRoll) =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateOnboardingWorklistFixtureAsync();
			var service = GetRequiredService<IStudentOnboardingAppService>();
			var caseId = fixture.Cases[0].Id;
			var yearId = fixture.Cases[0].AcademicYearId;
			string Configuration(string status, bool active) => $$"""
				{
					"readinessAccess": {},
					"onboardingProfiles": [],
					"grNumber": {
						"assignmentMode": "{{assignmentMode}}",
						"configurations": [{
							"id": "legacy-gr", "status": "{{status}}", "isActive": {{active.ToString().ToLowerInvariant()}},
							"boardMode": "all", "mediumMode": "all", "stageMode": "all", "classMode": "all", "divisionMode": "all",
							"startingNumber": 1, "padding": 4, "formatPattern": "{PREFIX}{SEQUENCE}{SUFFIX}",
							"manualEntryAllowed": false
						}]
					},
					"rollNumber": { "assignmentMode": "manual", "configurations": [] },
					"divisionChange": { "configurations": [] }
				}
				""";
			var draft = await service.SaveSettingsAsync(new()
			{
				AcademicYearId = yearId, ConfigurationJson = Configuration("draft", false)
			});
			await service.SaveSettingsAsync(new()
			{
				AcademicYearId = yearId,
				ConfigurationJson = Configuration("published", true),
				ConcurrencyStamp = draft.ConcurrencyStamp
			});

			var item = await service.GetAsync(caseId);
			var series = (await service.GetAvailableIdentifierSeriesAsync(caseId)).Single();
			const string manualValue = "REGISTER-42";
			Task<StudentOnboardingCaseDto> AssignAsync() => withRoll
				? service.AllocateIdentifierAsync(caseId, new()
				{
					NumberSeriesId = series.Id, ManualValue = manualValue,
					RollNumber = item.RollNumber!.Value, RollAssignmentMode = "manual",
					OverrideReason = "Confirmed in school register", ConcurrencyStamp = item.ConcurrencyStamp
				})
				: service.AssignGrNumberAsync(caseId, new()
				{
					NumberSeriesId = series.Id, ManualValue = manualValue, ConcurrencyStamp = item.ConcurrencyStamp
				});

			item.GrManualEntryAllowed.ShouldBe(assignmentMode == "both");
			if (assignmentMode == "both")
			{
				(await AssignAsync()).GrNumber.ShouldBe(manualValue);
				(await service.GetAsync(caseId)).GrNumber.ShouldBe(manualValue);
			}
			else
			{
				(await Should.ThrowAsync<BusinessException>(AssignAsync)).Code.ShouldBe(StudentOnboardingErrorCodes.PolicyScopeInvalid);
				(await service.GetAsync(caseId)).GrNumber.ShouldBeNullOrEmpty();
			}
		});
}
