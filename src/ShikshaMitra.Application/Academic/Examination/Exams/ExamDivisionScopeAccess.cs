using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Academic.Examination.Exams;

public class ExamDivisionScopeAccess(
    IRepository<Division, Guid> divisions,
    AcademicHierarchyQueryScope hierarchyScope,
    IAsyncQueryableExecuter queries) : ITransientDependency
{
    public async Task<bool> CoversAsync(Guid standardId, IReadOnlyCollection<Guid> divisionIds, UserScopeContext scope)
    {
        if (scope.HasTenantWideScope() || scope.WildcardDivisionStandardIds.Contains(standardId))
            return true;
        if (divisionIds.Count == 0)
            return false;

        var ids = divisionIds.Distinct().ToArray();
        if (ids.All(scope.DivisionIds.Contains))
            return true;

        var allowed = await hierarchyScope.DivisionsAsync(await divisions.GetQueryableAsync());
        return await queries.CountAsync(allowed.Where(division => division.StandardId == standardId &&
            Enumerable.Contains(ids, division.Id))) == ids.Length;
    }
}
