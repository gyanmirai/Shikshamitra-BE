using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Mobile;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

[Authorize]
[RemoteService(false)]
public class MobileTransportLocationAppService(MobileAcademicContextAppService context, TransportPlacesClient places)
	: ApplicationService, IMobileTransportLocationAppService
{
	public async Task<MobileTransportPlaceSearchDto> SearchAsync(Guid studentId, Guid? academicYearId, string query, Guid sessionToken,
		CancellationToken cancellationToken = default)
	{
		await ResolveAsync(studentId, academicYearId);
		var input = query?.Trim();
		if (sessionToken == Guid.Empty || input is not { Length: >= 3 and <= 160 }) throw InvalidLocation();
		return await places.SearchAsync(input, sessionToken, cancellationToken);
	}

	public async Task<MobileTransportPlaceDetailDto> GetDetailsAsync(Guid studentId, Guid? academicYearId, string placeId,
		Guid sessionToken, CancellationToken cancellationToken = default)
	{
		await ResolveAsync(studentId, academicYearId);
		var id = placeId?.Trim();
		if (sessionToken == Guid.Empty || id is not { Length: > 0 and <= 512 } || id.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
			throw InvalidLocation();
		return await places.GetDetailsAsync(id, sessionToken, cancellationToken) ?? throw InvalidLocation();
	}

	private Task<MobilePlacement> ResolveAsync(Guid studentId, Guid? academicYearId) =>
		context.ResolveAsync(new MobileAcademicInput { StudentId = studentId, AcademicYearId = academicYearId });

	private static BusinessException InvalidLocation() => new(TransportErrorCodes.ApplicationLocationInvalid);
}
