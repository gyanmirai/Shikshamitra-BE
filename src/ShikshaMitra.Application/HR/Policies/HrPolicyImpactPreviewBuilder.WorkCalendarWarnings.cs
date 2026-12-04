using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyImpactPreviewBuilder
{
	private async Task AddProposedWorkCalendarStatusWarningAsync(HrPolicyImpactPreviewDto preview, HrPolicyImpactPreviewRequestDto input)
	{
		var workCalendarId = preview.PolicyType switch
		{
			"payroll" => input.PayrollPolicy?.WorkCalendarPolicyId,
			"attendance" => input.AttendancePolicy?.WorkCalendarPolicyId,
			_ => null
		};

		if (!workCalendarId.HasValue || workCalendarId.Value == Guid.Empty)
		{
			return;
		}

		var workCalendar = await workCalendarPolicyRepository.FindAsync(workCalendarId.Value);
		if (workCalendar == null)
		{
			HrPolicyImpactWarningBuilder.AddMissingWorkCalendarWarning(preview, workCalendarId.Value);
			return;
		}

		if (workCalendar.AcademicYearId != preview.AcademicYearId)
		{
			HrPolicyImpactWarningBuilder.AddMismatchedWorkCalendarWarning(preview, workCalendar);
			return;
		}

		var proposedPolicyStatus = preview.PolicyType switch
		{
			"payroll" when input.PayrollPolicy != null => HrPolicyMapping.ParsePolicyStatus(input.PayrollPolicy.Status),
			"attendance" when input.AttendancePolicy != null => HrPolicyMapping.ParsePolicyStatus(input.AttendancePolicy.Status),
			_ => (HrPolicyStatus?) null
		};

		HrPolicyImpactWarningBuilder.AddWorkCalendarStatusWarning(preview, workCalendar, proposedPolicyStatus);
	}

	private static void AddProposedWorkCalendarDeactivationWarning(
		HrPolicyImpactPreviewDto preview,
		WorkCalendarPolicyReferences workCalendarRefs,
		HrPolicyImpactPreviewRequestDto input)
	{
		if (input.WorkCalendarPolicy == null)
		{
			return;
		}

		var proposedStatus = HrPolicyMapping.ParsePolicyStatus(input.WorkCalendarPolicy.Status);
		HrPolicyImpactWarningBuilder.AddWorkCalendarDeactivationWarning(preview, workCalendarRefs, proposedStatus);
	}
}
