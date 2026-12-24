using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees;

public partial class StaffServiceBookAppService
{
	private static bool IsClearanceReview(StaffServiceEventType type) =>
		type is StaffServiceEventType.EquipmentReviewed or StaffServiceEventType.SettlementReviewed;

	private async Task ValidateEmploymentAsync(Guid school, Guid employeeId, RecordStaffServiceEventRequest input)
	{
		var review = IsClearanceReview(input.Type);
		if (input.Historical)
		{
			if (review) throw new BusinessException(HRErrorCodes.ServiceBookClearanceRequiresExit);
			return;
		}
		if (input.Type is StaffServiceEventType.Handover or StaffServiceEventType.DocumentIssued) return;

		// Recheck the operational decision under the staff lock, independent of the timeline page.
		var lastDay = await AsyncExecuter.FirstOrDefaultAsync((await employees.GetQueryableAsync())
			.Where(e => e.TenantId == school && e.Id == employeeId &&
				(e.EmployeeStatusType == EmployeeStatusType.Left || e.EmployeeStatusType == EmployeeStatusType.Retired))
			.Select(e => e.StatusEffectiveDate));
		if (review)
		{
			if (lastDay == null)
				throw new BusinessException(HRErrorCodes.ServiceBookClearanceRequiresExit);
			if (input.EffectiveDate < lastDay || input.EffectiveDate > Today)
				throw new BusinessException(HRErrorCodes.ServiceBookClearanceDateInvalid);
		}
		else if (input.Type == StaffServiceEventType.Exit)
		{
			if (lastDay == null || input.EffectiveDate != lastDay)
				throw new BusinessException(HRErrorCodes.ServiceBookExitUsesStaffStatus);
		}
		else if (lastDay.HasValue && (!input.CorrectsEntryId.HasValue || input.EffectiveDate > lastDay))
		{
			throw new BusinessException(HRErrorCodes.ServiceBookEmploymentClosed);
		}
	}
}
