using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public interface ITransportLegacyRouteMigrationAppService
{
	Task<TransportLegacyRouteMigrationReportDto> PreviewAsync(Guid academicYearId, Guid routeId);
	Task<TransportLegacyRouteMigrationReportDto> ApplyAsync(Guid academicYearId, Guid routeId);
	Task ResolveAsync(Guid academicYearId, Guid routeId, Guid assignmentId, ResolveTransportLegacyTripLinkDto input);
}
