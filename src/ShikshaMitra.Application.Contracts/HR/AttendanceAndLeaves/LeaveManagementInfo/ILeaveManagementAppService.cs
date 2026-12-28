using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;

public interface ILeaveManagementAppService
{
	Task<PagedLeaveManagementResultDto> GetListAsync(LeaveManagementGetListInput input);
	Task<PagedLeaveManagementResultDto> GetMyListAsync(LeaveManagementGetListInput input);

	Task<LeaveRequestDetailsDto> GetAsync(Guid leaveRequestId);
	Task<LeaveRequestDetailsDto> GetMyAsync(Guid leaveRequestId);
	Task<LeaveHalfDayPreviewDto> GetHalfDayPreviewAsync(Guid academicYearId, DateOnly date, string shiftHalf, Guid? employeeId, bool selfService);
	Task<LeaveHalfDayPreviewDto> GetApprovalHalfDayPreviewAsync(Guid leaveRequestId);

	Task<LeaveRequestCreatedDto> CreateAsync(Guid academicYearId, LeaveRequestCreateDto input);
	Task<LeaveRequestCreatedDto> CreateMyAsync(Guid academicYearId, LeaveRequestCreateDto input);
	Task<LeaveRequestCreatedDto> CreateMyAsync(Guid academicYearId, LeaveRequestCreateDto input, object? attachment);

	Task<LeaveRequestCreatedDto> CreateAsync(Guid academicYearId, LeaveRequestCreateDto input, object? attachment);

	Task<LeaveActionResultDto> ApproveAsync(Guid leaveRequestId, LeaveApprovalRequestDto? input);

	Task<LeaveActionResultDto> RejectAsync(Guid leaveRequestId, LeaveRejectionRequestDto input);

	Task<LeaveEarlyReturnDto> EndEarlyAsync(Guid leaveRequestId, LeaveEndEarlyRequestDto input);
	Task<LeaveEarlyReturnDto> DecideCreditAsync(Guid leaveRequestId, bool approve, LeaveCreditDecisionRequestDto? input);

	Task<LeaveRequestDeleteDto> DeleteAsync(Guid leaveRequestId);
	Task<LeaveRequestDeleteDto> DeleteMyAsync(Guid leaveRequestId);

	Task<LeaveAttachmentDto> GetAttachmentAsync(Guid leaveRequestId);
	Task<LeaveAttachmentDto> GetMyAttachmentAsync(Guid leaveRequestId);

	Task<LeaveBalanceListDto> GetBalancesAsync(Guid academicYearId, Guid? forEmployeeId);
	Task<LeaveBalanceListDto> GetMyBalancesAsync(Guid academicYearId);
	Task<EffectiveLeavePolicyDto?> GetMyEffectiveLeavePolicyAsync(Guid academicYearId, DateTime date);

	Task<LeaveManagementCalendarResultDto> GetCalendarAsync(LeaveManagementCalendarInput input);

	Task<byte[]> ExportToExcelAsync(LeaveManagementGetListInput input);
}
