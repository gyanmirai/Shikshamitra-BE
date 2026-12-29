using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using EsiPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsStatutorySchemes;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Statutory;

public partial class EsiStatutoryAppService
{
	[Authorize(EsiPermissions.View)]
	public async Task<EmployeeStatutoryEnrollmentDto> GetEnrollmentAsync(Guid employeeId)
	{
		await AuthorizationService.CheckAsync(EsiPermissions.View);
		await employeeAuthorizationService.Value.CheckEmployeeScopedPermissionAsync(employeeId, EsiPermissions.View);
		await employeeRepository.Value.GetAsync(employeeId);
		return await ReadEnrollmentAsync(employeeId);
	}

	[Authorize(EsiPermissions.ManageEnrollment)]
	public async Task<EmployeeStatutoryEnrollmentDto> UpdateEnrollmentAsync(
		Guid employeeId,
		UpdateEmployeeStatutoryEnrollmentDto input)
	{
		await AuthorizationService.CheckAsync(EsiPermissions.ManageEnrollment);
		await employeeAuthorizationService.Value.CheckEmployeeScopedPermissionAsync(employeeId, EsiPermissions.ManageEnrollment);
		ArgumentNullException.ThrowIfNull(input);
		await selfActions.Value.EnsureIndependentAsync(employeeId);
		await employeeRepository.Value.GetAsync(employeeId);
		if (!Enum.TryParse<EmployeeStatutoryEnrollmentStatus>(input.Status, true, out var status) ||
			!Enum.TryParse<StatutoryWageCeilingCategory>(input.WageCeilingCategory, true, out var ceilingCategory))
		{
			throw new BusinessException(HRErrorCodes.StatutoryActivationBlocked);
		}

		var enrollment = await FindEnrollmentAsync(employeeId);
		if (enrollment is null)
		{
			enrollment = new EmployeeStatutoryEnrollment(
				GuidGenerator.Create(), CurrentTenant.Id, employeeId, StatutorySchemeCodes.EmployeeStateInsurance);
			await enrollmentRepository.Value.InsertAsync(enrollment);
		}
		// Coverage and contribution-period facts are resolved from payroll history, never manual form dates.
		enrollment.Update(status == EmployeeStatutoryEnrollmentStatus.RegistrationPending
			? status : EmployeeStatutoryEnrollmentStatus.PendingReview, ceilingCategory, enrollment.InsuranceNumber, enrollment.CoveredFrom,
			enrollment.CoveredTo, enrollment.ContributionPeriodEnd, input.StatusReason,
			input.EmployerShareReliefEligible, input.EmployerShareReliefFrom,
			input.EmployerShareReliefTo, input.DisabilityEvidenceReference);
		await enrollmentRepository.Value.UpdateAsync(enrollment, autoSave: true);
		return await ReadEnrollmentAsync(employeeId);
	}

	private async Task<EmployeeStatutoryEnrollmentDto> ReadEnrollmentAsync(Guid employeeId)
	{
		var enrollment = await FindEnrollmentAsync(employeeId);
		var dto = enrollment is null ? new EmployeeStatutoryEnrollmentDto { EmployeeId = employeeId } : MapEnrollment(enrollment);
		var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(Clock.Now, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"));
		dto.InsuranceNumber = (await profileResolver.Value.ResolveAsync(employeeId, new DateTime(local.Year, local.Month, 1))).EsicInsuranceNumber;
		return dto;
	}

	[Authorize(EsiPermissions.ApproveOverride)]
	public async Task CreateOverrideAsync(Guid employeeId, CreateStatutoryOverrideDto input)
	{
		await AuthorizationService.CheckAsync(EsiPermissions.ApproveOverride);
		await employeeAuthorizationService.Value.CheckEmployeeScopedPermissionAsync(employeeId, EsiPermissions.ApproveOverride);
		ArgumentNullException.ThrowIfNull(input);
		await selfActions.Value.EnsureIndependentAsync(employeeId);
		await employeeRepository.Value.GetAsync(employeeId);
		if (!Enum.TryParse<StatutoryOverrideType>(input.OverrideType, true, out var overrideType) ||
			(overrideType is StatutoryOverrideType.EmployeeAmount or StatutoryOverrideType.EmployerAmount && !input.Amount.HasValue))
		{
			throw new BusinessException(HRErrorCodes.StatutoryOverrideInvalid);
		}

		var statutoryOverride = new StatutoryOverride(
			GuidGenerator.Create(), CurrentTenant.Id, employeeId, StatutorySchemeCodes.EmployeeStateInsurance,
			overrideType, input.Amount, input.Reason, input.EvidenceReference,
			input.EffectiveFrom, input.EffectiveTo, CurrentUser.Id);
		await overrideRepository.Value.InsertAsync(statutoryOverride, autoSave: true);
	}

	[Authorize(EsiPermissions.View)]
	public async Task<List<StatutoryOverrideDto>> GetOverridesAsync(Guid employeeId)
	{
		await AuthorizationService.CheckAsync(EsiPermissions.View);
		await employeeAuthorizationService.Value.CheckEmployeeScopedPermissionAsync(employeeId, EsiPermissions.View);
		await employeeRepository.Value.GetAsync(employeeId);
		return (await overrideRepository.Value.GetListAsync(x =>
				x.EmployeeId == employeeId && x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance))
			.OrderByDescending(x => x.EffectiveFrom)
			.ThenByDescending(x => x.CreationTime)
			.Select(x => new StatutoryOverrideDto
			{
				Id = x.Id,
				EmployeeId = x.EmployeeId,
				SchemeCode = x.SchemeCode,
				OverrideType = x.OverrideType.ToString(),
				Amount = x.Amount,
				Reason = x.Reason,
				EvidenceReference = x.EvidenceReference,
				EffectiveFrom = x.EffectiveFrom,
				EffectiveTo = x.EffectiveTo,
				ApprovedByUserId = x.ApprovedByUserId,
				ApprovedAt = x.CreationTime
			})
			.ToList();
	}

	private async Task<EmployeeStatutoryEnrollment?> FindEnrollmentAsync(Guid employeeId) =>
		await enrollmentRepository.Value.FindAsync(x =>
			x.EmployeeId == employeeId && x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance);

	private static EmployeeStatutoryEnrollmentDto MapEnrollment(EmployeeStatutoryEnrollment value) => new()
	{
		Id = value.Id,
		EmployeeId = value.EmployeeId,
		SchemeCode = value.SchemeCode,
		Status = value.Status.ToString(),
		WageCeilingCategory = value.WageCeilingCategory.ToString(),
		InsuranceNumber = value.InsuranceNumber,
		CoveredFrom = value.CoveredFrom,
		CoveredTo = value.CoveredTo,
		ContributionPeriodEnd = value.ContributionPeriodEnd,
		StatusReason = value.StatusReason
		,EmployerShareReliefEligible = value.EmployerShareReliefEligible
		,EmployerShareReliefFrom = value.EmployerShareReliefFrom
		,EmployerShareReliefTo = value.EmployerShareReliefTo
		,DisabilityEvidenceReference = value.DisabilityEvidenceReference
	};
}
