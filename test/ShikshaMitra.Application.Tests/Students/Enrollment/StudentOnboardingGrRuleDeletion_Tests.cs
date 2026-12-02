using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Gr_rule_delete_enforces_scope_stamp_and_version_dependencies() => RunCertificationScenarioAsync(async () =>
	{
		var service = GetRequiredService<IStudentOnboardingAppService>();
		var configuration = NewNumberingConfiguration();
		var rules = configuration["grNumber"]!["configurations"]!.AsArray();
		var current = rules[0]!;
		var draft = current.DeepClone();
		draft["id"] = "replacement";
		draft["previousVersionId"] = "school-gr";
		rules.Add(draft);
		var settings = await service.SaveSettingsAsync(new() { ConfigurationJson = configuration.ToJsonString() });
		current["status"] = "published";
		current["isActive"] = true;
		settings = await service.SaveSettingsAsync(new() { ConfigurationJson = configuration.ToJsonString(), ConcurrencyStamp = settings.ConcurrencyStamp });

		settings.DeletableGrNumberRuleIds.ShouldBe(["replacement"]);
		settings.GrNumberRuleDeleteBlockReasons!["school-gr"].ShouldBe("DependentVersion");
		var dependency = await Should.ThrowAsync<BusinessException>(() => service.DeleteGrNumberRuleAsync("school-gr", null, settings.ConcurrencyStamp));
		dependency.Data["ReasonCode"].ShouldBe("GrNumberRuleHasDependentVersion");
		(await Should.ThrowAsync<BusinessException>(() => service.DeleteGrNumberRuleAsync("replacement", null, "stale")))
			.Code.ShouldBe(StudentOnboardingErrorCodes.ConcurrencyConflict);
		await Should.ThrowAsync<EntityNotFoundException>(() => service.DeleteGrNumberRuleAsync("replacement", Guid.NewGuid(), settings.ConcurrencyStamp));

		settings = await service.DeleteGrNumberRuleAsync("replacement", null, settings.ConcurrencyStamp);
		settings.DeletableGrNumberRuleIds.ShouldBe(["school-gr"]);
		settings = await service.DeleteGrNumberRuleAsync("school-gr", null, settings.ConcurrencyStamp);
		settings.DeletableGrNumberRuleIds.ShouldBeEmpty();
		var persisted = (await service.GetSettingsAsync(null)).Single();
		persisted.ConcurrencyStamp.ShouldBe(settings.ConcurrencyStamp);
		new OnboardingRuleConfiguration(persisted.ConfigurationJson).Rules("grNumber").ShouldBeEmpty();
	});

	[Fact]
	public Task Gr_rule_delete_protects_a_historical_number_allocation() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreateOnboardingWorklistFixtureAsync();
		var caseId = fixture.Cases[3].Id;
		var service = GetRequiredService<IStudentOnboardingAppService>();
		var configuration = NewNumberingConfiguration();
		var rule = configuration["grNumber"]!["configurations"]![0]!;
		rule["sequenceScope"] = "academic-year";
		var settings = await service.SaveSettingsAsync(new() { ConfigurationJson = configuration.ToJsonString() });
		rule["status"] = "published";
		rule["isActive"] = true;
		settings = await service.SaveSettingsAsync(new() { ConfigurationJson = configuration.ToJsonString(), ConcurrencyStamp = settings.ConcurrencyStamp });
		settings.DeletableGrNumberRuleIds.ShouldBe(["school-gr"]);

		var series = (await service.GetAvailableIdentifierSeriesAsync(caseId)).Single();
		var studentCase = await service.GetAsync(caseId);
		var assigned = await service.AssignGrNumberAsync(caseId, new()
		{
			NumberSeriesId = series.Id, ConcurrencyStamp = studentCase.ConcurrencyStamp
		});
		assigned.GrNumber.ShouldBe("0001");
		await WithUnitOfWorkAsync(async () =>
		{
			var repository = GetRequiredService<IRepository<StudentIdentifierAllocation, Guid>>();
			var historical = await repository.GetAsync(allocation => allocation.OnboardingCaseId == caseId);
			historical.Release();
			await repository.UpdateAsync(historical, autoSave: true);
			await repository.DeleteAsync(historical, autoSave: true);
		});
		var persisted = (await service.GetSettingsAsync(null)).Single();
		persisted.DeletableGrNumberRuleIds.ShouldBeEmpty();
		persisted.GrNumberRuleDeleteBlockReasons!["school-gr"].ShouldBe("InUse");
		var failure = await Should.ThrowAsync<BusinessException>(() => service.DeleteGrNumberRuleAsync("school-gr", null, settings.ConcurrencyStamp));
		failure.Code.ShouldBe(StudentOnboardingErrorCodes.IdentifierSeriesInUse);
		failure.Data["ReasonCode"].ShouldBe("GrNumberRuleInUse");
		(await service.GetSettingsAsync(null)).Single().ConfigurationJson.ShouldBe(settings.ConfigurationJson);
	});
}
