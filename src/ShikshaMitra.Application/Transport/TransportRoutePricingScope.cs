using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportRoutePricingScope(
	IRepository<AcademicYear, Guid> years,
	IRepository<EducationMedium, Guid> mediums,
	IRepository<EducationBoard, Guid> boards,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportStop, Guid> stops,
	IRepository<TransportRouteStop, Guid> routeStops,
	StudentScopeAccessService studentScope,
	ICurrentTenant currentTenant,
	IAsyncQueryableExecuter executor) : ITransientDependency
{
	public async Task<AcademicYear> EnsureScopeAsync(Guid academicYearId, Guid academicMediumId, string operation, bool writing = false)
	{
		var tenantId = currentTenant.Id;
		if (!tenantId.HasValue || academicYearId == Guid.Empty || academicMediumId == Guid.Empty)
			throw Invalid("academicYearId");

		var year = await years.GetAsync(academicYearId);
		var medium = await mediums.GetAsync(academicMediumId);
		var board = await boards.GetAsync(medium.EducationBoardId);
		if (year.TenantId != tenantId || medium.TenantId != tenantId || board.TenantId != tenantId ||
			board.AcademicYearId != year.Id)
			throw Invalid("academicMediumId");

		if (writing)
			await studentScope.EnsureCanManageMediumAsync(medium.Id, operation);
		else
			await studentScope.EnsureCanAccessMediumAsync(medium.Id, operation);
		return year;
	}

	public async Task<Guid?> FindAcademicYearIdAsync(Guid mediumId)
	{
		var mediumQuery = await mediums.GetQueryableAsync();
		var boardQuery = await boards.GetQueryableAsync();
		return await executor.FirstOrDefaultAsync(
			from medium in mediumQuery
			join board in boardQuery on medium.EducationBoardId equals board.Id
			where medium.Id == mediumId
			select (Guid?)board.AcademicYearId);
	}

	public async Task EnsureAssignedStopAsync(Guid mediumId, Guid routeId, Guid stopId)
	{
		if (!await routes.AnyAsync(route => route.AcademicMediumId == mediumId && route.Id == routeId))
			throw Invalid("routeId");

		var scopedStops = (await stops.GetQueryableAsync()).Where(stop => stop.AcademicMediumId == mediumId);
		var assigned = await routeStops.GetQueryableAsync();
		if (!await executor.AnyAsync(from stop in scopedStops
			join link in assigned on stop.Id equals link.StopId
			where link.RouteId == routeId && stop.Id == stopId
			select stop.Id))
			throw Invalid("stopId");
	}

	private static BusinessException Invalid(string field) =>
		new BusinessException(TransportFareRuleErrorCodes.Invalid).WithData("Field", field);
}
