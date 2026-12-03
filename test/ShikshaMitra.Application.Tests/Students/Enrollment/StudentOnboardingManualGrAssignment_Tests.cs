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
							"startingNumber": 10, "maximumNumber": 20, "prefix": "REG-", "suffix": "-A", "padding": 4, "formatPattern": "{PREFIX}{SEQUENCE}{SUFFIX}",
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
			const string manualValue = "REG-0013-A";
			Task<StudentOnboardingCaseDto> AssignAsync(string value, long? sequence = null) => withRoll
				? service.AllocateIdentifierAsync(caseId, new()
				{
					NumberSeriesId = series.Id, ManualValue = value, ManualSequence = sequence,
					RollNumber = item.RollNumber!.Value, RollAssignmentMode = "manual",
					OverrideReason = "Confirmed in school register", ConcurrencyStamp = item.ConcurrencyStamp
				})
				: service.AssignGrNumberAsync(caseId, new()
				{
					NumberSeriesId = series.Id, ManualValue = value, ManualSequence = sequence, ConcurrencyStamp = item.ConcurrencyStamp
				});

			item.GrManualEntryAllowed.ShouldBe(assignmentMode == "both");
			if (assignmentMode == "both")
			{
				foreach (var (invalidValue, sequence, error) in new (string, long?, string)[]
				{
					("REGISTER-42", null, "Students.Onboarding.GrNumberFormatInvalid"),
					("REG-13-A", null, "Students.Onboarding.GrNumberFormatInvalid"),
					("REG-0013-B", null, "Students.Onboarding.GrNumberFormatInvalid"),
					("REG-0013-A", 14, "Students.Onboarding.GrNumberFormatInvalid"),
					("REG-0009-A", null, "Students.Onboarding.GrSequenceOutOfRange"),
					("REG-0021-A", null, "Students.Onboarding.GrSequenceOutOfRange")
				})
				{
					(await Should.ThrowAsync<BusinessException>(() => AssignAsync(invalidValue, sequence))).Code.ShouldBe(error);
					(await service.GetAsync(caseId)).GrNumber.ShouldBeNullOrEmpty();
				}
				(await service.GetAvailableIdentifierSeriesAsync(caseId)).Single().NextSequence.ShouldBe(10);
				(await AssignAsync(manualValue)).GrNumber.ShouldBe(manualValue);
				(await service.GetAsync(caseId)).GrNumber.ShouldBe(manualValue);
				(await service.GetAvailableIdentifierSeriesAsync(caseId)).Single().NextSequence.ShouldBe(14);
			}
			else
			{
				(await Should.ThrowAsync<BusinessException>(() => AssignAsync(manualValue))).Code.ShouldBe(StudentOnboardingErrorCodes.PolicyScopeInvalid);
				(await service.GetAsync(caseId)).GrNumber.ShouldBeNullOrEmpty();
			}
		});
}
