using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Uow;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public partial class StudentOnboardingAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.AllocateIdentifier)]
	public async Task<StudentOnboardingCaseDto> AssignGrNumberAsync(Guid id, AssignStudentOnboardingGrNumberDto input)
	{
		using var work = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		await GrNumbers.LockAsync();
		var item = await GetCaseAsync(id);
		EnsureConcurrency(item, input.ConcurrencyStamp);
		var student = await studentRepository.GetAsync(item.StudentId);
		var existing = await allocationRepository.FindAsync(a => a.OnboardingCaseId == id && a.Status == StudentIdentifierAllocationStatus.Reserved);
		var current = student.GrNumber ?? student.GrNo?.ToString() ?? existing?.Value;
		var automaticByLock = current == null && (item.IsIdentifierLocked("gr") || await IsDivisionIdentifierGroupLockedAsync(item.DivisionId, item.AcademicYearId, "gr"));
		var manual = !automaticByLock && !string.IsNullOrWhiteSpace(input.ManualValue);
		if (current != null && (!manual || current == input.ManualValue!.Trim())) return await MapCaseAsync(item, true);
		if (current != null && (item.IsIdentifierLocked("gr") || student.IsIdentifierLocked("gr")))
			throw new BusinessException("Students:Onboarding:IdentifierLocked");
		if (current != null && string.IsNullOrWhiteSpace(input.Reason))
			throw new BusinessException(StudentOnboardingErrorCodes.WaiverReasonRequired);
		if (!string.IsNullOrWhiteSpace(student.GrNumber) || student.GrNo.HasValue)
			throw new BusinessException(StudentOnboardingErrorCodes.CaseNotEditable).WithData("Reason", "Correct committed identifiers through Student Records.");
		var config = await configurationManager.GetAsync(item.AcademicYearId);
		var rule = config?.ResolveRule("grNumber", item, Clock.Now);
		var series = (config == null ? await seriesRepository.FindAsync(input.NumberSeriesId) :
			await GrNumbers.GetSeriesAsync(config, rule, item.AcademicYearId, persist: true))
			?? throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesUnavailable);
		if (series.Id != input.NumberSeriesId || series.IdentifierType != StudentIdentifierType.GrNumber ||
			config == null && series.AcademicYearId != item.AcademicYearId || series.StandardId.HasValue && series.StandardId != item.IntendedStandardId)
			throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesUnavailable);
		series.EnsureAvailable(Clock.Now);
		if (manual && config?.AllowsManualGrAssignment(item, Clock.Now) == false)
			throw OnboardingRuleConfiguration.Invalid("Manual GR entry is not allowed by the published rule.");
		long sequence; string value;
		var collisionRead = await GrNumbers.CreateReadAsync(student);
		if (manual)
		{
			value = input.ManualValue!.Trim();
			sequence = series.ValidateManualGrNumber(value, input.ManualSequence,
				rule.HasValue ? OnboardingRuleConfiguration.Number(rule.Value, "startingNumber", 1) : 1);
		}
		else
		{
			if (!automaticByLock && config != null && OnboardingRuleConfiguration.Text(config.Root.GetProperty("grNumber"), "assignmentMode") == "manual")
				throw OnboardingRuleConfiguration.Invalid("Enter a GR number under the manual assignment rule.");
			(sequence, value) = await GrNumbers.NextAvailableAsync(series, student.Id, existing?.Id, collisionRead, Clock.Now);
			await seriesRepository.UpdateAsync(series, false);
		}
		if (value.Length > 100 || await GrNumbers.IsInUseAsync(value, student.Id, existing?.Id, collisionRead))
			throw new BusinessException(StudentOnboardingErrorCodes.IdentifierAlreadyAllocated);
		if (manual)
		{
			series.AdvancePastManualSequence(sequence);
			await seriesRepository.UpdateAsync(series, false);
		}
		if (existing == null)
		{
			existing = new StudentIdentifierAllocation(GuidGenerator.Create(), CurrentTenant.Id, id, student.Id,
				series.Id, StudentIdentifierType.GrNumber, sequence, value, Clock.Now, manual, input.Reason);
			await allocationRepository.InsertAsync(existing, false);
		}
		else { existing.CorrectReservation(series.Id, sequence, value, input.Reason!, Clock.Now); await allocationRepository.UpdateAsync(existing, false); }
		item.RecordGrIdentifier(existing.Id, Clock.Now);
		await InvalidateApprovalAsync(id, "GR number prepared; review readiness again.");
		await AddEventAsync(id, current == null ? "GrNumberPrepared" : "GrNumberCorrected", $"GR number {value} prepared. {input.Reason}");
		await RefreshIdentifierStepAsync(item);
		await caseRepository.UpdateAsync(item, false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		var result = await MapCaseAsync(item, true); await work.CompleteAsync(); return result;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.AllocateIdentifier)]
	public async Task<StudentOnboardingCaseDto> AssignRollNumberAsync(Guid id, AssignStudentOnboardingRollNumberDto input)
	{
		using var work = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		var item = await GetCaseAsync(id); EnsureConcurrency(item, input.ConcurrencyStamp);
		if (!item.DivisionId.HasValue) throw new BusinessException(StudentOnboardingErrorCodes.PlacementInvalid);
		if (item.RollNumber.HasValue && item.RollNumber != input.RollNumber && item.IsIdentifierLocked("roll")) throw new BusinessException("Students:Onboarding:IdentifierLocked");
		var config = await configurationManager.GetAsync(item.AcademicYearId);
		var rule = config?.ResolveRule("rollNumber", item, Clock.Now);
		if (item.RollNumber.HasValue && item.RollNumber != input.RollNumber && rule.HasValue &&
			OnboardingRuleConfiguration.Boolean(rule.Value, "requireChangeReason") && string.IsNullOrWhiteSpace(input.Reason))
			throw new BusinessException(StudentOnboardingErrorCodes.WaiverReasonRequired);
		var frozen = await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>().CaptureForCaseAsync(item);
		var proposal = await ProposeCaseRollAsync(item, input.RollNumber, input.RollAssignmentMode, input.Reason, frozen);
		if (proposal.RollNumber != input.RollNumber) throw new BusinessException("Students:Records:RollProposalChanged").WithData("ProposedRollNumber", proposal.RollNumber);
		item.RecordIdentifier(item.IdentifierAllocationId, proposal.RollNumber, Clock.Now);
		await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>().RecordIssuedAsync(item.AcademicYearId, item.IntendedStandardId, item.DivisionId.Value, proposal.RollNumber);
		await InvalidateApprovalAsync(id, "Roll number prepared; review readiness again.");
		await RefreshIdentifierStepAsync(item);
		await caseRepository.UpdateAsync(item, false);
		await AddEventAsync(id, "RollNumberPrepared", $"Roll number {proposal.RollNumber} prepared. {input.Reason}");
		await CurrentUnitOfWork!.SaveChangesAsync(); var result = await MapCaseAsync(item, true); await work.CompleteAsync(); return result;
	}
}
