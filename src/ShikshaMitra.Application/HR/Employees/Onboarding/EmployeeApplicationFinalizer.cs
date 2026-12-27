using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using System;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll.Compensation;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Volo.Abp.Validation;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees.Onboarding;

/// <summary>One transactional hire, including academic assignments and the first salary revision.</summary>
public class EmployeeApplicationFinalizer(
	IRepository<EmployeeApplication, Guid> applicationRepository,
	EmployeeApplicationAccess access,
	EmployeeFinalizationReceipt receipt,
	EmployeeWorkAssignmentValidator workAssignmentValidator,
	EmployeeOnboardingAcademicScopeAssigner academicScopeAssigner,
	EmployeeApplicationFiles files,
	EmployeePersonalInfoCreationWorkflow personalInfoCreationWorkflow,
	EmployeeOnboardingPolicyAssignment policy,
	ICompensationRevisionAppService compensationRevisions,
	EmployeeOnboardingProfileWriter profile,
	IUnitOfWorkManager unitOfWorkManager,
	IClock clock) : ITransientDependency
{
	internal async Task<EmployeeApplicationFinalizeResultDto> FinalizeAsync(Guid id, FinalizeEmployeeApplicationDto input)
	{
		using var finalizationUnitOfWork = unitOfWorkManager.Begin(
			new AbpUnitOfWorkOptions { IsTransactional = true },
			requiresNew: true);
		var application = await access.GetApplicationAsync(id, forFinalization: true);
		var salaryRequestKey = $"onboarding:{id:D}";
		if (application.Status == EmployeeApplicationStatus.Finalized && application.FinalizedEmployeeId is { } finalizedEmployeeId)
		{
			var completed = await receipt.ReadAsync(application, finalizedEmployeeId, salaryRequestKey);
			await finalizationUnitOfWork.CompleteAsync();
			return completed;
		}
		if (input.Salary == null)
			throw new AbpValidationException("Preview and assign salary before finalizing onboarding.");
		if (!application.SubmittedAt.HasValue)
		{
			throw new BusinessException(
				HRErrorCodes.EmployeeApplicationSubmissionRequired,
				"The candidate must submit the onboarding application before HR can finalize it.");
		}

		if (application.Status is EmployeeApplicationStatus.Rejected or EmployeeApplicationStatus.Withdrawn)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationInvalidStatusTransition);
		}

		var assignment = input.WorkAssignment ?? EmployeeApplicationProjection.ToWorkAssignmentDto(application);
		if (assignment != null)
		{
			if (!input.WorkAssignmentConfirmed)
				throw new AbpValidationException("Confirm the organization / work assignment before finalizing.");
			EmployeeApplicationFormMapper.ApplyWorkAssignment(application, await workAssignmentValidator.ValidateAsync(assignment));
		}


		var isTeachingEmployee = input.PersonalInfo.EmployeeGroup == EmployeeGroupType.Teaching;
		if (isTeachingEmployee)
		{
			if (!input.AcademicYearId.HasValue ||
			    input.AcademicYearId.Value == Guid.Empty ||
			    input.AcademicScopes is not { Count: > 0 })
			{
				throw new AbpValidationException(
					"Teaching staff academic permission validation failed.");
			}

			await academicScopeAssigner.ValidateAsync(
				input.AcademicYearId.Value,
				input.AcademicScopes);
		}

		var family = input.FamilyInfo ?? EmployeeApplicationFormMapper.ToFamilyInfoDto(application.FamilyInfo);
		var additional = input.AdditionalInfo ?? EmployeeApplicationFormMapper.ToAdditionalInfoDto(application.AdditionalInfo);
		var profileErrors = new List<ValidationResult>();
		PublicEmployeeApplicationSubmitValidation.ValidateProfileDetails(family, additional, profileErrors);
		if (profileErrors.Count != 0)
			throw new AbpValidationException("Staff profile validation failed.", profileErrors);

		var rows = input.WorkExperiences is { Count: 0 }
			? application.WorkExperiences.Select(EmployeeApplicationFormMapper.ToWorkExperienceDto).ToList()
			: input.WorkExperiences;
		EmployeeApplicationFormMapper.ValidateWorkExperiences(rows, clock.Now);
		var workExperiences = rows.Select(EmployeeApplicationFormMapper.ToWorkExperience).ToList();

		var (photoFileName, photoContent) = await files.ReadProfilePhotoForFinalizationAsync(application, input.UseSubmittedPhoto);
		var employee = await personalInfoCreationWorkflow.CreateInCurrentUnitOfWorkAsync(
			input.PersonalInfo,
			photoFileName,
			photoContent);
		await policy.EnsureFinalizationPolicyOverrideAsync(input.PersonalInfo, employee.Id);

		if (isTeachingEmployee)
		{
			if (!employee.UserId.HasValue ||
			    !input.AcademicYearId.HasValue ||
			    input.AcademicScopes is not { Count: > 0 })
			{
				throw new AbpValidationException(
					"Teaching staff academic permission validation failed.");
			}

			await academicScopeAssigner.AssignAsync(
				employee.UserId.Value,
				input.AcademicYearId.Value,
				input.AcademicScopes);
		}

		// Reuse the canonical compensation validation, permissions, statutory snapshot and calculation.
		// All writes enlist in this finalization transaction; no employee survives a failed salary save.
		input.Salary.IdempotencyKey = salaryRequestKey;
		if (input.StatutoryProfile != null)
			input.Salary.StatutoryProfileOverride = input.StatutoryProfile;
		var salary = await compensationRevisions.SaveAsync(employee.Id, input.Salary);
		if (salary.ActivationReadiness.BlockerCodes.Contains("PAYROLL_SETUP_REQUIRED"))
			throw new AbpValidationException("Salary must cover the employee's required activation month.");

		await profile.ApplyAsync(employee.Id, workExperiences, family, additional);

		if (input.AttachResumeAsDocument)
		{
			await files.AttachResumeAsync(employee.Id, application);
		}

		application.MarkFinalized(employee.Id, clock.Now);
		application = await applicationRepository.UpdateAsync(application, autoSave: true);

		var result = new EmployeeApplicationFinalizeResultDto
		{
			Application = EmployeeApplicationProjection.ToDto(application),
			Employee = employee,
			ActivationReadiness = salary.ActivationReadiness
		};
		await finalizationUnitOfWork.CompleteAsync();
		return result;
	}
}
