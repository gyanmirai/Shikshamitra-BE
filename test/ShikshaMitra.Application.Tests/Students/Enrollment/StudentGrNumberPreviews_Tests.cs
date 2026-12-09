using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Gr_preview_resolves_the_selected_division_without_saving_it() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateOnboardingWorklistFixtureAsync();
			var item = fixture.Cases[0];
			var service = GetRequiredService<IStudentOnboardingAppService>();
			await ConfigureOfferingReadinessAsync(fixture.Offering, item.AcademicYearId);
			var settings = (await service.GetSettingsAsync(item.AcademicYearId)).Single(s => s.AcademicYearId == item.AcademicYearId);
			var configuration = JsonNode.Parse(settings.ConfigurationJson)!;
			var rules = configuration["grNumber"]!["configurations"]!.AsArray();
			var divisionRule = rules[0]!.DeepClone();
			divisionRule["id"] = "gr-preview-division";
			divisionRule["divisionMode"] = "selected";
			divisionRule["divisionIds"] = new JsonArray(fixture.DivisionB.ToString());
			divisionRule["prefix"] = "B-";
			divisionRule["status"] = "draft";
			divisionRule["isActive"] = false;
			rules.Add(divisionRule);
			settings = await service.SaveSettingsAsync(new()
			{
				AcademicYearId = item.AcademicYearId, ConcurrencyStamp = settings.ConcurrencyStamp, ConfigurationJson = configuration.ToJsonString()
			});
			divisionRule["status"] = "published";
			divisionRule["isActive"] = true;
			await service.SaveSettingsAsync(new()
			{
				AcademicYearId = item.AcademicYearId, ConcurrencyStamp = settings.ConcurrencyStamp, ConfigurationJson = configuration.ToJsonString()
			});

			var savedDivision = (await service.GetAvailableIdentifierSeriesAsync(item.Id)).Single();
			var selectedDivision = (await service.GetAvailableIdentifierSeriesAsync(item.Id, fixture.DivisionB)).Single();
			selectedDivision.NextPreview.ShouldStartWith("B-");
			selectedDivision.Id.ShouldNotBe(savedDivision.Id);
			(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentIdentifierSeries, Guid>>()
				.FindAsync(selectedDivision.Id))).ShouldBeNull();
			var current = await service.GetAsync(item.Id);
			current.DivisionId.ShouldBe(fixture.DivisionA);
			current.GrNumber.ShouldBeNull();
			(await Should.ThrowAsync<BusinessException>(() => service.GetAvailableIdentifierSeriesAsync(item.Id, Guid.NewGuid())))
				.Code.ShouldBe(StudentOnboardingErrorCodes.PlacementInvalid);
		});

	[Theory]
	[InlineData(1001, false)]
	[InlineData(1002, false)]
	[InlineData(1003, true)]
	public Task Gr_preview_uses_the_shared_saved_counter_and_reports_the_limit_without_allocating(long next, bool exhausted) =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateOnboardingWorklistFixtureAsync();
			var year = fixture.Cases[0].AcademicYearId;
			await ConfigureOfferingReadinessAsync(fixture.Offering, year);
			var service = GetRequiredService<IStudentOnboardingAppService>();
			var caseId = fixture.Cases[0].Id;
			var initialSeries = (await service.GetAvailableIdentifierSeriesAsync(caseId)).Single();
			var settings = (await service.GetSettingsAsync(year)).Single(s => s.AcademicYearId == year);
			var config = JsonNode.Parse(settings.ConfigurationJson)!;
			var rules = config["grNumber"]!["configurations"]!.AsArray();
			var original = rules[0]!;
			var revision = original.DeepClone();
			revision["id"] = "gr-preview-v2";
			revision["previousVersionId"] = original["id"]!.GetValue<string>();
			revision["version"] = 2;
			revision["maximumNumber"] = 1002;
			revision["prefix"] = " GR-";
			revision["suffix"] = "AD ";
			revision["status"] = "draft";
			revision["isActive"] = false;
			rules.Add(revision);
			settings = await service.SaveSettingsAsync(new() { AcademicYearId = year, ConcurrencyStamp = settings.ConcurrencyStamp, ConfigurationJson = config.ToJsonString() });
			original["status"] = "superseded";
			original["isActive"] = false;
			revision["status"] = "published";
			revision["isActive"] = true;
			await service.SaveSettingsAsync(new() { AcademicYearId = year, ConcurrencyStamp = settings.ConcurrencyStamp, ConfigurationJson = config.ToJsonString() });
			await WithUnitOfWorkAsync(async () =>
			{
				var oldYear = await GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(
					new AcademicYear(Guid.NewGuid(), TestTenantId, "Previous GR year", new DateTime(2020, 4, 1), new DateTime(2021, 3, 31)), true);
				await GetRequiredService<IRepository<StudentIdentifierSeries, Guid>>().InsertAsync(
					new StudentIdentifierSeries(initialSeries.Id, TestTenantId, oldYear.Id, null, StudentIdentifierType.GrNumber,
						initialSeries.Code, initialSeries.Name, initialSeries.Prefix, initialSeries.Suffix, initialSeries.Padding,
						next, null, DateTime.UnixEpoch, null), true);
			});
			var preview = (await service.GetGrNumberPreviewsAsync(year)).Single();
			preview.RuleId.ShouldBe("gr-preview-v2");
			preview.NextSequence.ShouldBe(next);
			preview.MaximumNumber.ShouldBe(1002);
			preview.LimitReached.ShouldBe(exhausted);
			preview.IsEffective.ShouldBeTrue();
			if (exhausted)
			{
				preview.NextPreview.ShouldBeNull();
				var error = await Should.ThrowAsync<BusinessException>(() => service.GetAvailableIdentifierSeriesAsync(caseId));
				error.Code.ShouldBe(StudentOnboardingErrorCodes.IdentifierSeriesUnavailable);
				error.Data["ReasonCode"].ShouldBe("SeriesLimitReached");
				error.Data["MaximumNumber"].ShouldBe(1002L);
				error.Data["NextSequence"].ShouldBe(next);
			}
			else
			{
				var available = (await service.GetAvailableIdentifierSeriesAsync(caseId)).Single();
				available.Id.ShouldBe(initialSeries.Id);
				preview.NextPreview.ShouldBe(available.NextPreview);
			}
			(await service.GetGrNumberPreviewsAsync(year)).Single().NextSequence.ShouldBe(next);
			(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentIdentifierSeries, Guid>>().GetAsync(initialSeries.Id)))
				.NextSequence.ShouldBe(next);
		});
}
