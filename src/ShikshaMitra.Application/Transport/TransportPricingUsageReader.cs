using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

public class TransportPricingUsageReader(
	IRepository<EducationBoard, Guid> boards,
	IRepository<EducationMedium, Guid> media,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportRouteStopPrice, Guid> prices,
	IRepository<TransportFareStopDistance, Guid> distances,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task<bool> IsInUseAsync(Guid academicYearId)
	{
		var boardQuery = await boards.GetQueryableAsync();
		var mediumQuery = await media.GetQueryableAsync();
		var scopedMedia = from medium in mediumQuery
			join board in boardQuery on medium.EducationBoardId equals board.Id
			where board.AcademicYearId == academicYearId
			select medium.Id;
		var routeQuery = await routes.GetQueryableAsync();
		var priceQuery = await prices.GetQueryableAsync();
		var distanceQuery = await distances.GetQueryableAsync();
		if (await queries.AnyAsync(routeQuery.Where(route => scopedMedia.Contains(route.AcademicMediumId) &&
			(!route.IsPlanningDraft || route.PublishedAt != null ||
			 priceQuery.Any(price => price.AcademicYearId == academicYearId && price.RouteId == route.Id) ||
			 distanceQuery.Any(distance => distance.AcademicYearId == academicYearId && distance.RouteId == route.Id)))))
			return true;

		var memberQuery = await members.GetQueryableAsync();
		var assignmentQuery = await assignments.GetQueryableAsync();
		return await queries.AnyAsync(from assignment in assignmentQuery
			join member in memberQuery on assignment.MemberId equals member.Id
			where member.MemberType == TransportMemberType.Student && scopedMedia.Contains(assignment.AcademicMediumId)
			select assignment.Id);
	}
}
