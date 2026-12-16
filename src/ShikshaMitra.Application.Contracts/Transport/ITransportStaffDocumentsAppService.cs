using System;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace ShikshaMitra.Transport;

public interface ITransportStaffDocumentsAppService : IApplicationService
{
	const long MaxFileSizeBytes = 10 * 1024L * 1024;

	Task<TransportStaffDocumentChecklistDto> GetChecklistAsync(TransportStaffDocumentRequestDto input);
	Task<TransportStaffDocumentChecklistDto> UploadAsync(TransportStaffDocumentRequestDto input, Guid documentTypeId,
		IRemoteStreamContent file, CancellationToken cancellationToken = default);
	Task<DocumentDto> DownloadAsync(TransportStaffDocumentRequestDto input, Guid documentTypeId);
}
