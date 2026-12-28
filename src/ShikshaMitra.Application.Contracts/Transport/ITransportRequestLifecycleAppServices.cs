using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

public interface ITransportCancellationAppService : IApplicationService
{
	Task<TransportCancellationPreviewDto> PreviewFamilyAsync(Guid studentId, TransportCancellationPreviewInput input);
	Task<TransportCancellationDto> CreateFamilyAsync(Guid studentId, TransportCancellationCreateInput input);
	Task<PagedResultDto<TransportCancellationDto>> GetFamilyListAsync(Guid studentId, TransportCancellationListInput input);
	Task<TransportCancellationDto> GetFamilyAsync(Guid studentId, Guid id);
	Task<TransportCancellationDto> WithdrawFamilyAsync(Guid studentId, Guid id);
	Task<PagedResultDto<TransportCancellationDto>> GetStaffListAsync(TransportCancellationListInput input);
	Task<TransportCancellationDto> GetStaffAsync(Guid yearId, Guid id);
	Task<TransportCancellationPreviewDto> PreviewStaffAsync(Guid id, TransportCancellationPreviewInput input);
	Task<TransportCancellationDto> DecideStaffAsync(Guid yearId, Guid id, TransportCancellationDecisionInput input);
}

public interface ITransportRequestDiscussionAppService : IApplicationService
{
	Task<TransportRequestMessagePageDto> GetListAsync(Guid requestId, Guid? studentId, bool staff, PagedResultRequestDto input);
	Task<TransportRequestMessageDto> SendAsync(Guid requestId, Guid? studentId, bool staff, TransportRequestMessageInput input);
	Task<bool> MarkReadAsync(Guid requestId, Guid? studentId, bool staff);
}
