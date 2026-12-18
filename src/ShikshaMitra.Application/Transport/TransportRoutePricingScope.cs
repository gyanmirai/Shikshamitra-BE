using System;
using System.Linq;
using System.Threading.Tasks;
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
	TransportAcademicScope academicScope,
	ICurrentTenant currentTenant,
	IAsyncQueryableExecuter executor) : ITransientDependency
{
	public async Task<AcademicYear> EnsureScopeAsync(Guid academicYearId, Guid academicMediumId, string operation, bool writing = false)
	{
		var yearId = await academicScope.ResolveYearIdAsync(academicYearId, academicMediumId);
		return await academicScope.EnsureAsync(yearId, operation, writing);
	}

	public Task<AcademicYear> EnsureScopeAsync(Guid academicYearId, string operation, bool writing = false) =>
		academicScope.EnsureAsync(academicYearId, operation, writing);

	public async Task<Guid?> FindAcademicYearIdAsync(Guid mediumId)
	{
		if (await years.AnyAsync(year => year.Id == mediumId && year.TenantId == currentTenant.Id))
			return mediumId;
		var mediumQuery = await mediums.GetQueryableAsync();
		var boardQuery = await boards.GetQueryableAsync();
		return await executor.FirstOrDefaultAsync(
			from medium in mediumQuery
			join board in boardQuery on medium.EducationBoardId equals board.Id
			where medium.Id == mediumId && medium.TenantId == currentTenant.Id && board.TenantId == currentTenant.Id
			select (Guid?)board.AcademicYearId);
	}

	public async Task EnsureAssignedStopAsync(Guid academicYearId, Guid routeId, Guid stopId)
	{
		if (!await routes.AnyAsync(route => route.AcademicYearId == academicYearId && route.Id == routeId))
			throw Invalid("routeId");

		var scopedStops = (await stops.GetQueryableAsync()).Where(stop => stop.AcademicYearId == academicYearId);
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
