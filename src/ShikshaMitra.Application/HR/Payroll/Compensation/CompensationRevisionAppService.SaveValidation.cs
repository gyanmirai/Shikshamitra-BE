using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Timing;
using Volo.Abp.Users;
using Volo.Abp.Authorization;

namespace ShikshaMitra.HR.Payroll.Compensation;

public partial class CompensationRevisionAppService
{
	private static PayrollStatutoryProfile? NormalizeProfile(PayrollStatutoryProfile? profile) => profile == null ? null : profile with
	{
		VersionId = null, EffectiveMonth = default,
		PfNumber = EmployeeStatutoryProfileVersion.NormalizeNumber(profile.PfNumber), UanNumber = EmployeeStatutoryProfileVersion.NormalizeNumber(profile.UanNumber),
		EsicInsuranceNumber = EmployeeStatutoryProfileVersion.NormalizeNumber(profile.EsicInsuranceNumber),
		PfDisabledReason = profile.ApplyPf ? null : profile.PfDisabledReason?.Trim(), EsicDisabledReason = profile.ApplyEsic ? null : profile.EsicDisabledReason?.Trim()
	};
	private static void EnsureCalculationCanBeSaved(SalaryTemplateCalculationDto calculation)
	{
		if (calculation.PfEligibility is { CanSave: false } decision)
			throw new BusinessException("HR:Payroll:PfEnrollmentBlocked").WithData("issueCode", decision.IssueCode!);
		if (!calculation.TargetResult.IsExact && !calculation.TargetResult.IsExplainedByEnrollment)
		{
			throw new BusinessException("HR:Payroll:CompensationTargetNotExact")
				.WithData("difference", calculation.TargetResult.Difference);
		}
		if (!calculation.EmployeeStateInsurance.CanCalculate)
		{
			throw new BusinessException("HR:Payroll:CompensationStatutoryCalculationBlocked")
				.WithData("issueCodes", calculation.EmployeeStateInsurance.IssueCodes.Concat(calculation.Warnings).Distinct().ToArray());
		}
		var blockingIssues = calculation.EmployeeStateInsurance.IssueCodes.Where(code =>
			code is EsiStatutoryCalculator.EnrollmentReviewIssue or EsiStatutoryCalculator.InsuranceNumberIssue or
				EsiStatutoryCalculator.BasicComponentIssue or EsiStatutoryCalculator.WageClassificationIssue or EsiStatutoryCalculator.EstablishmentInactiveIssue or
				EsiStatutoryCalculator.DisabilityReliefEvidenceIssue).ToList();
		if (calculation.EmployeeStateInsurance.RegistrationPending)
		{
			blockingIssues.Remove(EsiStatutoryCalculator.InsuranceNumberIssue);
		}
		if (blockingIssues.Count > 0)
		{
			throw new BusinessException("HR:Payroll:CompensationStatutoryCalculationBlocked")
				.WithData("issueCodes", blockingIssues);
		}
	}

	private async Task EnsureNoLockedPayrollAsync(Guid employeeId, DateTime effectiveMonth)
	{
		var locked = await payrollSnapshotRepository.Value.GetListAsync(x => x.EmployeeId == employeeId && x.IsLocked);
		if (locked.Any(x => string.CompareOrdinal(x.MonthYear, effectiveMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture)) >= 0))
		{
			throw new BusinessException("HR:Payroll:CompensationRevisionLockedPayroll")
				.WithData("effectiveMonth", effectiveMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture));
		}
	}
}
