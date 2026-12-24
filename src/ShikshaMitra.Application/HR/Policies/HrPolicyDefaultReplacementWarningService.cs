using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Policies;

internal sealed record HrPolicyDefaults(Guid? PayrollId, Guid? AttendanceId, Guid? ReplacedId, bool FirstDefault);

public class HrPolicyDefaultReplacementWarningService(
	IRepository<PayrollPolicy, Guid> payrollPolicyRepository,
	IRepository<AttendancePolicy, Guid> attendancePolicyRepository,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	internal async Task<HrPolicyDefaults> ReadAsync(HrPolicyImpactPreviewDto preview, HrPolicyImpactPreviewRequestDto input)
	{
		var payroll = preview.PolicyType == "attendance" ? null : await asyncExecuter.ToListAsync(
			(await payrollPolicyRepository.GetQueryableAsync())
				.Where(x => x.AcademicYearId == preview.AcademicYearId && x.Status == HrPolicyStatus.Active && x.IsDefault)
				.Select(x => new { x.Id, x.Name }));
		var attendance = preview.PolicyType == "payroll" ? null : await asyncExecuter.ToListAsync(
			(await attendancePolicyRepository.GetQueryableAsync())
				.Where(x => x.AcademicYearId == preview.AcademicYearId && x.Status == HrPolicyStatus.Active && x.IsDefault)
				.Select(x => new { x.Id, x.Name }));
		if (payroll?.Count > 1)
		{
			BlockAmbiguousDefault(preview, HRErrorCodes.DefaultPayrollPolicyRequired, "payroll");
			payroll = null;
		}
		if (attendance?.Count > 1)
		{
			BlockAmbiguousDefault(preview, HRErrorCodes.DefaultAttendancePolicyRequired, "attendance");
			attendance = null;
		}

		var existing = preview.PolicyType == "payroll" ? payroll?.SingleOrDefault() : attendance?.SingleOrDefault();
		var promotes = (existing == null || existing.Id != preview.PolicyId) && await IsChangingToActiveDefaultAsync(preview, input);
		if (promotes && existing != null)
			HrPolicyImpactWarningBuilder.AddDefaultReplacementWarning(preview, existing.Name);

		return new(payroll?.SingleOrDefault()?.Id, attendance?.SingleOrDefault()?.Id,
			promotes ? existing?.Id : null, promotes && existing == null);
	}

	private static void BlockAmbiguousDefault(HrPolicyImpactPreviewDto preview, string code, string kind)
	{
		preview.ResolutionSummary = "Staff coverage is incomplete because more than one school default is active.";
		if (preview.Warnings.Any(x => x.Code == code && x.Severity == "blocking")) return;
		preview.Warnings.Add(new()
		{
			Severity = "blocking", Code = code,
			Message = $"Multiple active defaults prevent reliable {kind} impact resolution for this academic year."
		});
	}

	private async Task<bool> IsChangingToActiveDefaultAsync(
		HrPolicyImpactPreviewDto preview,
		HrPolicyImpactPreviewRequestDto input)
	{
		if (preview.Action is not ("create-default" or "set-default" or "update")) return false;
		return preview.PolicyType switch
		{
			"payroll" when input.PayrollPolicy != null =>
				input.PayrollPolicy.IsDefault &&
				HrPolicyMapping.ParsePolicyStatus(input.PayrollPolicy.Status) == HrPolicyStatus.Active,
			"attendance" when input.AttendancePolicy != null =>
				input.AttendancePolicy.IsDefault &&
				HrPolicyMapping.ParsePolicyStatus(input.AttendancePolicy.Status) == HrPolicyStatus.Active,
			"payroll" when preview.Action == "set-default" && preview.PolicyId.HasValue =>
				(await payrollPolicyRepository.FindAsync(preview.PolicyId.Value))?.Status == HrPolicyStatus.Active,
			"attendance" when preview.Action == "set-default" && preview.PolicyId.HasValue =>
				(await attendancePolicyRepository.FindAsync(preview.PolicyId.Value))?.Status == HrPolicyStatus.Active,
			_ => false
		};
	}
}
