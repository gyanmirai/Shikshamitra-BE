using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Application.Services;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentRecordTransitionOptionsService(IUserScopeAccessService scopes, IRepository<AcademicYear, Guid> years,
	IRepository<Standard, Guid> standards, IRepository<Division, Guid> divisions) : ApplicationService, ITransientDependency
{
	internal async Task<(Guid[] Standards, Guid[] Divisions)> GetVisiblePlacementIdsAsync()
	{
		var scope = await scopes.GetCurrentUserScopeAsync();
		var fullScope = scope.IsAdmin || scope.HasTenantWideScope();
		if (!CurrentTenant.Id.HasValue || (!fullScope && !scope.HasAnyAccess)) return ([], []);

		var yearQuery = await GetAcademicYearsQueryAsync(scope, fullScope);
		var academicYearIds = await AsyncExecuter.ToListAsync(yearQuery.Select(x => x.Id));
		if (academicYearIds.Count == 0) return ([], []);

		var (standardQuery, divisionQuery) = await GetPlacementQueriesAsync(scope, fullScope, academicYearIds.ToArray());
		var standardIds = await AsyncExecuter.ToListAsync(standardQuery.Select(x => x.Id));
		var divisionIds = await AsyncExecuter.ToListAsync(divisionQuery.Select(x => x.Id));
		return (standardIds.ToArray(), divisionIds.ToArray());
	}

	private async Task<IQueryable<AcademicYear>> GetAcademicYearsQueryAsync(UserScopeContext scope, bool fullScope)
	{
		var query = (await years.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id);
		return fullScope ? query : query.Where(x => scope.AcademicYearIds.Contains(x.Id));
	}

	private async Task<(IQueryable<Standard> Standards, IQueryable<Division> Divisions)> GetPlacementQueriesAsync(
		UserScopeContext scope, bool fullScope, Guid[] academicYearIds)
	{
		var standardQuery = (await standards.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id &&
			Enumerable.Contains(academicYearIds, x.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId));
		var divisionQuery = (await divisions.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id);
		if (fullScope)
			return (standardQuery, divisionQuery.Where(x => standardQuery.Any(s => s.Id == x.StandardId)));

		var allDivisions = divisionQuery;
		standardQuery = standardQuery.Where(x => scope.AcademicYearIds.Contains(x.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId) &&
			(scope.WildcardBoardAcademicYearIds.Contains(x.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId) ||
				scope.WildcardMediumBoardIds.Contains(x.EducationMediumStage.EducationMedium.EducationBoardId) ||
				scope.WildcardMediumStageMediumIds.Contains(x.EducationMediumStage.EducationMediumId) ||
				scope.WildcardStandardMediumStageIds.Contains(x.EducationMediumStageId) ||
				scope.WildcardDivisionStandardIds.Contains(x.Id) ||
				allDivisions.Any(d => d.StandardId == x.Id && scope.DivisionIds.Contains(d.Id))));
		return (standardQuery, divisionQuery.Where(x => standardQuery.Any(s => s.Id == x.StandardId &&
			(scope.WildcardBoardAcademicYearIds.Contains(s.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId) ||
				scope.WildcardMediumBoardIds.Contains(s.EducationMediumStage.EducationMedium.EducationBoardId) ||
				scope.WildcardMediumStageMediumIds.Contains(s.EducationMediumStage.EducationMediumId) ||
				scope.WildcardStandardMediumStageIds.Contains(s.EducationMediumStageId) ||
				scope.WildcardDivisionStandardIds.Contains(x.StandardId) || scope.DivisionIds.Contains(x.Id)))));
	}
}
