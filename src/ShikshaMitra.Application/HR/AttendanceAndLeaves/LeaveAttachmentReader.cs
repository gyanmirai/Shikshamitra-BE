using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[RemoteService(false)]
public class LeaveAttachmentReader(
	IEmployeeLeaveRepository employeeLeaveRepository,
	LeaveActorAccessService leaveActorAccessService)
	: ApplicationService
{
	public Task<LeaveAttachmentDto> GetAttachmentAsync(Guid leaveRequestId) =>
		GetAttachmentAsync(leaveRequestId, selfService: false);

	public Task<LeaveAttachmentDto> GetMyAttachmentAsync(Guid leaveRequestId) =>
		GetAttachmentAsync(leaveRequestId, selfService: true);

	private async Task<LeaveAttachmentDto> GetAttachmentAsync(Guid leaveRequestId, bool selfService)
	{
		var target = await employeeLeaveRepository.FindReadTargetAsync(leaveRequestId)
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
		await leaveActorAccessService.EnsureCanReadLeaveAsync(target, selfService);

		var query = await employeeLeaveRepository.GetQueryableAsync();
		var bytes = await AsyncExecuter.FirstOrDefaultAsync(
			query.Where(leave => leave.Id == leaveRequestId).Select(leave => leave.Attachment));
		if (bytes is not { Length: > 0 })
		{
			throw new BusinessException(HRErrorCodes.LeaveAttachmentNotFound);
		}

		var (contentType, extension) = LeaveAttachmentProcessor.DetectContentType(bytes);
		return new LeaveAttachmentDto
		{
			FileContent = bytes,
			ContentType = contentType,
			FileName = $"leave-attachment-{leaveRequestId:N}{extension}"
		};
	}
}
