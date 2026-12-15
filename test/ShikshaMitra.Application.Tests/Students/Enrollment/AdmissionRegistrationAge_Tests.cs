using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData("2022-01-02T00:00:00+05:30", 13, false)]
	[InlineData("2013-06-02T00:00:00+05:30", 13, false)]
	[InlineData("2013-06-01T00:00:00+05:30", 13, true)]
	[InlineData("2022-01-02T00:00:00+05:30", 0, true)]
	public Task Registration_submission_uses_the_offering_class_minimum_and_academic_year_start(
		string birthDate, int minimumAge, bool canSubmit) => RunCertificationScenarioAsync(async () =>
	{
		var route = await CreatePublishedCorePolicyRouteAsync(direct: true);
		var start = new DateTime(2026, 6, 1);
		await WithUnitOfWorkAsync(async () =>
		{
			var standard = await _standardRepository.GetAsync(route.Offering.StandardId);
			standard.AgeLowerLimit = minimumAge;
			await _standardRepository.UpdateAsync(standard, true);
			var cycle = await _cycleRepository.GetAsync(route.Offering.AdmissionCycleId);
			var years = GetRequiredService<IRepository<AcademicYear, Guid>>();
			var year = await years.GetAsync(cycle.AcademicYearId);
			year.SetDates(start, start.AddYears(1).AddDays(-1));
			await years.UpdateAsync(year, true);
		});

		var application = await _applicationAppService.StartDirectRegistrationAsync(SpecialRegistrationInput(route.Offering.Id));
		var form = await _applicationAppService.GetFormAsync(application.Id);
		form.AcademicYearStartDate.ShouldBe(DateOnly.FromDateTime(start));
		form.MinimumAgeYears.ShouldBe(minimumAge > 0 ? minimumAge : null);
		var fields = form.Definition.Sections.SelectMany(section => section.Fields).ToList();
		var dob = fields.Single(field => field.BindingKey == "Applicant.DateOfBirth");
		var gender = fields.Single(field => field.BindingKey == "Applicant.Gender");
		await _applicationAppService.UpdateFormValuesAsync(application.Id, new()
		{
			ConcurrencyStamp = form.ConcurrencyStamp,
			Values =
			[
				new() { FieldCode = dob.Code, ValueJson = JsonSerializer.Serialize(birthDate) },
				new() { FieldCode = gender.Code, ValueJson = JsonSerializer.Serialize("Male") }
			]
		});
		var result = await _applicationAppService.SubmitAsync(application.Id);

		if (canSubmit)
		{
			result.ValidationErrors.ShouldBeEmpty();
			result.Application.Status.ShouldBe(AdmissionApplicationStatus.Submitted);
		}
		else
		{
			result.FieldErrors[dob.Code].ShouldBe("The student must be at least 13 years old on 01/06/2026.");
			result.Application.Status.ShouldBe(AdmissionApplicationStatus.Draft);
		}
	});
}
