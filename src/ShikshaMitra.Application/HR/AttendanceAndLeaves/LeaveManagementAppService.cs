using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Authorize]
[RemoteService(false)]
public class LeaveManagementAppService(
	LeaveActorAccessService leaveActorAccessService,
	LeaveManagementReader leaveManagementReader,
	Lazy<LeaveBalanceReader> leaveBalanceReader,
	Lazy<LeaveRequestCreationWorkflow> creationWorkflow,
	Lazy<LeaveRequestActionWorkflow> actionWorkflow,
	Lazy<LeaveAttachmentReader> attachmentReader,
	Lazy<LeaveManagementExportService> exportService,
	Lazy<LeaveShiftCoverageService> shiftCoverage,
	Lazy<HrPolicyResolver> policyResolver)
	: ApplicationService, ILeaveManagementAppService
{
	public Task<PagedLeaveManagementResultDto> GetListAsync(LeaveManagementGetListInput input) =>
		leaveManagementReader.GetListAsync(input);

	public Task<PagedLeaveManagementResultDto> GetMyListAsync(LeaveManagementGetListInput input) =>
		leaveManagementReader.GetMyListAsync(input);

	public Task<LeaveRequestDetailsDto> GetAsync(Guid leaveRequestId) =>
		leaveManagementReader.GetAsync(leaveRequestId);

	public Task<LeaveRequestDetailsDto> GetMyAsync(Guid leaveRequestId) =>
		leaveManagementReader.GetAsync(leaveRequestId, selfService: true);

	public Task<LeaveHalfDayPreviewDto> GetHalfDayPreviewAsync(
		Guid academicYearId, DateOnly date, string shiftHalf, Guid? employeeId, bool selfService) =>
		shiftCoverage.Value.GetCreatePreviewAsync(academicYearId, date, shiftHalf, employeeId, selfService);

	public Task<LeaveHalfDayPreviewDto> GetApprovalHalfDayPreviewAsync(Guid leaveRequestId) =>
		shiftCoverage.Value.GetApprovalPreviewAsync(leaveRequestId);

	public Task<LeaveRequestCreatedDto> CreateAsync(Guid academicYearId, LeaveRequestCreateDto input) =>
		CreateAsync(academicYearId, input, attachment: null);

	public Task<LeaveRequestCreatedDto> CreateMyAsync(Guid academicYearId, LeaveRequestCreateDto input) =>
		CreateMyAsync(academicYearId, input, attachment: null);

	public Task<LeaveRequestCreatedDto> CreateMyAsync(
		Guid academicYearId,
		LeaveRequestCreateDto input,
		object? attachment) =>
		creationWorkflow.Value.CreateAsync(academicYearId, input, attachment, selfService: true);

	public Task<LeaveRequestCreatedDto> CreateAsync(
		Guid academicYearId,
		LeaveRequestCreateDto input,
		object? attachment) =>
		creationWorkflow.Value.CreateAsync(academicYearId, input, attachment);

	public Task<LeaveActionResultDto> ApproveAsync(Guid leaveRequestId, LeaveApprovalRequestDto? input) =>
		actionWorkflow.Value.ApproveAsync(leaveRequestId, input);

	public Task<LeaveActionResultDto> RejectAsync(Guid leaveRequestId, LeaveRejectionRequestDto input) =>
		actionWorkflow.Value.RejectAsync(leaveRequestId, input);

	public Task<LeaveEarlyReturnDto> EndEarlyAsync(Guid leaveRequestId, LeaveEndEarlyRequestDto input) =>
		actionWorkflow.Value.EndEarlyAsync(leaveRequestId, input);

	public Task<LeaveEarlyReturnDto> DecideCreditAsync(Guid leaveRequestId, bool approve, LeaveCreditDecisionRequestDto? input) =>
		actionWorkflow.Value.DecideCreditAsync(leaveRequestId, approve, input);

	public Task<LeaveRequestDeleteDto> DeleteAsync(Guid leaveRequestId) =>
		actionWorkflow.Value.DeleteAsync(leaveRequestId);

	public Task<LeaveRequestDeleteDto> DeleteMyAsync(Guid leaveRequestId) =>
		actionWorkflow.Value.DeleteMyAsync(leaveRequestId);

	public Task<LeaveAttachmentDto> GetAttachmentAsync(Guid leaveRequestId) =>
		attachmentReader.Value.GetAttachmentAsync(leaveRequestId);

	public Task<LeaveAttachmentDto> GetMyAttachmentAsync(Guid leaveRequestId) =>
		attachmentReader.Value.GetMyAttachmentAsync(leaveRequestId);

	public Task<LeaveBalanceListDto> GetBalancesAsync(Guid academicYearId, Guid? forEmployeeId) =>
		leaveBalanceReader.Value.GetBalancesAsync(academicYearId, forEmployeeId);

	public async Task<LeaveBalanceListDto> GetMyBalancesAsync(Guid academicYearId)
	{
		var actorEmployeeId = await leaveActorAccessService.ResolveCurrentActorEmployeeIdStrictAsync();
		return await leaveBalanceReader.Value.GetBalancesAsync(academicYearId, actorEmployeeId);
	}

	public async Task<EffectiveLeavePolicyDto?> GetMyEffectiveLeavePolicyAsync(Guid academicYearId, DateTime date)
	{
		var employeeId = await leaveActorAccessService.ResolveCurrentActorEmployeeIdStrictAsync();
		var resolved = await policyResolver.Value.ResolveAsync(employeeId, date.Date, academicYearId);
		return HrPolicyAssignmentProjection.ToEffectivePoliciesDto(resolved).LeavePolicy;
	}

	public Task<LeaveManagementCalendarResultDto> GetCalendarAsync(LeaveManagementCalendarInput input) =>
		leaveManagementReader.GetCalendarAsync(input);

	public Task<byte[]> ExportToExcelAsync(LeaveManagementGetListInput input) =>
		exportService.Value.ExportToExcelAsync(input);
}
