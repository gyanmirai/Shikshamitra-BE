using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public interface ITransportLegacyRouteMigrationAppService
{
	Task<TransportLegacyRouteMigrationReportDto> PreviewAsync(Guid academicMediumId, Guid routeId);
	Task<TransportLegacyRouteMigrationReportDto> ApplyAsync(Guid academicMediumId, Guid routeId);
	Task ResolveAsync(Guid academicMediumId, Guid routeId, Guid assignmentId, ResolveTransportLegacyTripLinkDto input);
}
