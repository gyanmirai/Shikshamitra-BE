using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Academic.Mobile;

/// <summary>
/// Family-safe names only. Callers must first resolve the portal placement and
/// supply its authorized published subject assignments from GetSubjectsAsync.
/// </summary>
public class MobileSyllabusSubjectTeacherReader(
    IRepository<AssignedSubject, Guid> subjects,
    IRepository<Employee, Guid> employees,
    ICurrentTenant tenant,
    IAsyncQueryableExecuter executer) : ITransientDependency
{
    public async Task<Dictionary<Guid, List<string>>> ReadAsync(IReadOnlyCollection<AssignedSubject> allowed)
    {
        var ids = allowed.Select(subject => subject.Id).Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, List<string>>();
        var query = from subject in await subjects.GetQueryableAsync()
            from assignment in subject.Teachers
            join employee in await employees.GetQueryableAsync() on assignment.TeacherId equals employee.Id
            where subject.TenantId == tenant.Id && assignment.TenantId == tenant.Id &&
                employee.TenantId == tenant.Id && Enumerable.Contains(ids, subject.Id) &&
                employee.EmployeeStatusType == EmployeeStatusType.Active &&
                employee.EmployeeGroup == EmployeeGroupType.Teaching
            select new { assignment.AssignedSubjectId, employee.Id, employee.FirstName,
                employee.LastName, assignment.TeacherType };
        // One batch projection; no HR profiles, contact details, or per-subject queries.
        var rows = await executer.ToListAsync(query);
        return rows.GroupBy(row => row.AssignedSubjectId).ToDictionary(group => group.Key,
            group => group.OrderBy(row => row.TeacherType).ThenBy(row => row.LastName)
                .ThenBy(row => row.FirstName).ThenBy(row => row.Id).DistinctBy(row => row.Id)
                .Select(row => string.Join(" ", new[] { row.FirstName, row.LastName }
                    .Where(part => !string.IsNullOrWhiteSpace(part))))
                .Where(name => !string.IsNullOrWhiteSpace(name)).ToList());
    }
}
