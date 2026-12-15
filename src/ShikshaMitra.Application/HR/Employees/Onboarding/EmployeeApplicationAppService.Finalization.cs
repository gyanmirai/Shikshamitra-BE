using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll.Compensation;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.Validation;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplicationAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Finalize)]
	public async Task<EmployeeApplicationFinalizeResultDto> FinalizeAsync(Guid id, FinalizeEmployeeApplicationDto input)
	{
		using var finalizationUnitOfWork = unitOfWorkManager.Begin(
			new AbpUnitOfWorkOptions { IsTransactional = true },
			requiresNew: true);
		// Serialize with salary saves before reading application state. A lost response may be retried safely.
		await payrollFence.LockAsync();
		var application = await GetApplicationAsync(id);
		var salaryRequestKey = $"onboarding:{id:D}";
		if (application.Status == EmployeeApplicationStatus.Finalized && application.FinalizedEmployeeId is { } finalizedEmployeeId)
		{
			if (!await compensationRepository.AnyAsync(x => x.EmployeeId == finalizedEmployeeId && x.IdempotencyKey == salaryRequestKey))
				throw new BusinessException(HRErrorCodes.EmployeeApplicationAlreadyFinalized);
			var completed = new EmployeeApplicationFinalizeResultDto
			{
				Application = ToApplicationDto(application, includePublicPath: true),
				Employee = await personalInfoProjection.ToPersonalInfoDtoAsync(await employeeRepository.GetAsync(finalizedEmployeeId)),
				ActivationReadiness = await activationReadiness.GetAsync(finalizedEmployeeId)
			};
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
			ApplyWorkAssignment(application, await workAssignmentValidator.ValidateAsync(assignment));
		}

		await EnsureFinalizationPolicyOverrideAsync(input.PersonalInfo);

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

		var (photoFileName, photoContent) = await ReadProfilePhotoForFinalizationAsync(application, input.UseSubmittedPhoto);
		var employee = await personalInfoCreationWorkflow.CreateInCurrentUnitOfWorkAsync(
			input.PersonalInfo,
			photoFileName,
			photoContent);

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

		var workExperiences = (input.WorkExperiences.Count > 0
				? input.WorkExperiences
				: application.WorkExperiences
					.Select(EmployeeApplicationFormMapper.ToWorkExperienceDto)
					.ToList())
			.Select(EmployeeApplicationFormMapper.ToWorkExperience)
			.ToList();

		if (workExperiences.Count > 0)
		{
			var updatedEmployee = await employeeManager.UpdateExperienceInfoByEmployeeIdAsync(employee.Id, workExperiences);
			await employeeRepository.UpdateAsync(updatedEmployee, autoSave: true);
		}

		await ApplyFamilyInfoAsync(
			employee.Id,
			input.FamilyInfo ?? EmployeeApplicationFormMapper.ToFamilyInfoDto(application.FamilyInfo));
		await ApplyAdditionalInfoAsync(
			employee.Id,
			input.AdditionalInfo ?? EmployeeApplicationFormMapper.ToAdditionalInfoDto(application.AdditionalInfo));

		if (input.AttachResumeAsDocument)
		{
			await AttachResumeAsync(employee.Id, application);
		}

		application.MarkFinalized(employee.Id, Clock.Now);
		application = await applicationRepository.UpdateAsync(application, autoSave: true);

		var result = new EmployeeApplicationFinalizeResultDto
		{
			Application = ToApplicationDto(application, includePublicPath: true),
			Employee = employee,
			ActivationReadiness = salary.ActivationReadiness
		};
		await finalizationUnitOfWork.CompleteAsync();
		return result;
	}
}
