using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json.Nodes;
using Volo.Abp;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public partial class StudentOnboardingAppService
{
	private async Task PrepareForLockedGroupAsync(StudentOnboardingCase item)
	{
		var grLocked = await IsDivisionIdentifierGroupLockedAsync(item.DivisionId, item.AcademicYearId, "gr");
		var rollLocked = await IsDivisionIdentifierGroupLockedAsync(item.DivisionId, item.AcademicYearId, "roll");
		if (!grLocked && !rollLocked) return;
		var student = await studentRepository.GetAsync(item.StudentId);
		if (grLocked && item.IdentifierAllocationId == null && string.IsNullOrWhiteSpace(student.GrNumber) && !student.GrNo.HasValue)
		{
			await GrNumbers.LockAsync();
			var config = await configurationManager.GetAsync(item.AcademicYearId);
			var series = config == null ? null : await GetConfiguredSeriesAsync(config, item, true);
			if (series == null) throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesUnavailable);
			var collisionRead = await GrNumbers.CreateReadAsync(student);
			var (sequence, value) = await GrNumbers.NextAvailableAsync(series, student.Id, null, collisionRead, Clock.Now);
			await seriesRepository.UpdateAsync(series, false);
			var allocation = new StudentIdentifierAllocation(GuidGenerator.Create(), CurrentTenant.Id, item.Id, student.Id,
				series.Id, StudentIdentifierType.GrNumber, sequence, value, Clock.Now);
			await allocationRepository.InsertAsync(allocation, false); item.RecordGrIdentifier(allocation.Id, Clock.Now);
			item.SetIdentifierLocked("gr", true); student.SetIdentifierLocked("gr", true);
			await AddEventAsync(item.Id, "GrNumberPrepared", $"New student received next GR sequence {value} in the locked identifier group.");
		}
		if (rollLocked && !item.RollNumber.HasValue)
		{
			var reader = LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>();
			var original = await reader.CaptureForCaseAsync(item);
			var rule = JsonNode.Parse(original) as JsonObject ?? new JsonObject();
			rule["assignmentMode"] = "automatic"; rule["startingNumber"] = 1; rule["numberingScope"] = "class-division";
			rule["preserveExisting"] = true; rule["midYearHandling"] = "next-available"; rule["assignmentTiming"] = "after-division";
			var proposal = await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollNumberAllocator>().ProposeAsync(
				item.StudentId, item.AcademicYearId, item.IntendedStandardId, item.DivisionId!.Value, null, "automatic", rule.ToJsonString(), "");
			item.RecordIdentifier(item.IdentifierAllocationId, proposal.RollNumber, Clock.Now);
			await reader.RecordIssuedAsync(item.AcademicYearId, item.IntendedStandardId, item.DivisionId.Value, proposal.RollNumber);
			item.SetIdentifierLocked("roll", true); student.SetRollNumberLocked(item.AcademicYearId, item.DivisionId, true);
			await AddEventAsync(item.Id, "RollNumberPrepared", $"New student received next division roll {proposal.RollNumber} in the locked identifier group.");
		}
        if (grLocked) { item.SetIdentifierLocked("gr", true); student.SetIdentifierLocked("gr", true); }
        if (rollLocked) { item.SetIdentifierLocked("roll", true); student.SetRollNumberLocked(item.AcademicYearId, item.DivisionId, true); }
		await studentRepository.UpdateAsync(student, false);
	}

	private async Task RefreshIdentifierStepAsync(StudentOnboardingCase item, Student? student = null, IReadOnlyCollection<StudentOnboardingStep>? steps = null)
	{
		student ??= await studentRepository.GetAsync(item.StudentId);
		var step = (steps == null
			? await stepRepository.FindAsync(value => value.OnboardingCaseId == item.Id && value.Key == StudentOnboardingStepKeys.IdentifiersAndRoll)
			: steps.SingleOrDefault(value => value.Key == StudentOnboardingStepKeys.IdentifiersAndRoll))
			?? throw new BusinessException(StudentOnboardingErrorCodes.InvalidStep);
		if (item.RollNumber.HasValue && (item.IdentifierAllocationId.HasValue || !string.IsNullOrWhiteSpace(student.GrNumber) || student.GrNo.HasValue))
			step.Complete(CurrentUser.Id, Clock.Now, "GR and Roll numbers prepared for activation.");
		else step.Reset("Prepare the pending GR or Roll number.");
		await stepRepository.UpdateAsync(step, false);
	}
}
