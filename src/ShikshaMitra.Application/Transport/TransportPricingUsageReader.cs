using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

public class TransportPricingUsageReader(
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportRouteStopPrice, Guid> prices,
	IRepository<TransportFareStopDistance, Guid> distances,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task<bool> IsInUseAsync(Guid academicYearId)
	{
		var routeQuery = await routes.GetQueryableAsync();
		var priceQuery = await prices.GetQueryableAsync();
		var distanceQuery = await distances.GetQueryableAsync();
		if (await queries.AnyAsync(routeQuery.Where(route => route.AcademicYearId == academicYearId &&
			(!route.IsPlanningDraft || route.PublishedAt != null ||
			 priceQuery.Any(price => price.AcademicYearId == academicYearId && price.RouteId == route.Id) ||
			 distanceQuery.Any(distance => distance.AcademicYearId == academicYearId && distance.RouteId == route.Id)))))
			return true;

		var memberQuery = await members.GetQueryableAsync();
		var assignmentQuery = await assignments.GetQueryableAsync();
		return await queries.AnyAsync(from assignment in assignmentQuery
			join member in memberQuery on assignment.MemberId equals member.Id
			where member.MemberType == TransportMemberType.Student && assignment.AcademicYearId == academicYearId
			select assignment.Id);
	}
}
