using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Policies;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Groups;

/// <summary>
/// EF Core repository implementation for Group entity
/// </summary>
public class EFCoreGroupRepository : EfCoreRepository<ShikshaMitraDbContext, Group, Guid>, IGroupRepository
{
    public async Task<List<HrPolicyGroupChange>> ReadPolicyChangesAsync(Guid year, DateOnly from, Guid[]? employees = null,
        Guid? group = null, CancellationToken cancellationToken = default)
    {
        var db = await GetDbContextAsync();
        var query = db.Set<HrPolicyGroupChange>().AsNoTracking()
            .Where(x => x.TenantId == CurrentTenant.Id && x.AcademicYearId == year && x.EffectiveFrom > from);
        if (group.HasValue) query = query.Where(x => x.GroupId == group);
        if (employees != null) query = query.Where(x => Enumerable.Contains(employees, x.EmployeeId));
        return await query.ToListAsync(cancellationToken);
    }

    public EFCoreGroupRepository(IDbContextProvider<ShikshaMitraDbContext> dbContextProvider)
        : base(dbContextProvider)
    {
    }

    public async Task<Group?> GetWithDetailsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var dbContext = await GetDbContextAsync();

        return await dbContext.Groups
            .Include(x => x.StudentRules)
            .Include(x => x.EmployeeRules)
            .Include(x => x.Members)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<List<Group>> GetListWithDetailsAsync(
        Guid academicYearId,
        string? filter = null,
        int skipCount = 0,
        int maxResultCount = int.MaxValue,
        CancellationToken cancellationToken = default,
        Guid[]? audienceGroupIds = null)
    {
        var dbContext = await GetDbContextAsync();

        var query = dbContext.Groups
            .AsNoTracking()
            .AsSplitQuery()
            .Include(x => x.StudentRules)
            .Include(x => x.EmployeeRules)
            .Include(x => x.Members)
            .Where(x => x.AcademicYearId == academicYearId);

        query = ApplyListFilters(query, filter, audienceGroupIds);

        return await query
            .OrderBy(x => x.Name)
            .Skip(skipCount)
            .Take(maxResultCount)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<Group>> GetListForStaffMatchingAsync(
        Guid academicYearId,
        Guid[] groupIds,
        CancellationToken cancellationToken = default)
    {
        var dbContext = await GetDbContextAsync();

        return await StaffGroups(dbContext, academicYearId, groupIds).ToListAsync(cancellationToken);
    }

    internal static IQueryable<Group> StaffGroups(ShikshaMitraDbContext dbContext, Guid academicYearId, Guid[] groupIds) =>
        dbContext.Groups
            .AsNoTracking()
            .AsSplitQuery()
            .Include(x => x.EmployeeRules)
            .Include(x => x.Members.Where(member => member.MemberType == GroupMemberType.Employee))
            .Where(x => x.AcademicYearId == academicYearId && Enumerable.Contains(groupIds, x.Id));

    public async Task<long> GetCountAsync(
        Guid academicYearId,
        string? filter = null,
        CancellationToken cancellationToken = default,
        Guid[]? audienceGroupIds = null)
    {
        var dbContext = await GetDbContextAsync();

        var query = dbContext.Groups
            .Where(x => x.AcademicYearId == academicYearId);

        return await ApplyListFilters(query, filter, audienceGroupIds).LongCountAsync(cancellationToken);
    }

    public async Task<List<string>> GetScheduleAudienceDocumentsAsync(
        Guid? tenantId,
        Guid academicYearId,
        string[] groupKeys,
        CancellationToken cancellationToken = default)
    {
        var dbContext = await GetDbContextAsync();
        var schedules = dbContext.SchoolSchedules
            .Where(schedule => schedule.TenantId == tenantId && schedule.AcademicYearId == academicYearId);

        // PostgreSQL stores Details as jsonb. Cast it to text before applying string functions.
        var details = dbContext.Database.IsNpgsql()
            ? schedules.Select(schedule => Convert.ToString((object)schedule.Details)!)
            : schedules.Select(schedule => schedule.Details);

        return await details.Where(json => groupKeys.Any(key => json.ToLower().Contains(key)))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    private static IQueryable<Group> ApplyListFilters(
        IQueryable<Group> query,
        string? filter,
        Guid[]? audienceGroupIds)
    {
        if (!string.IsNullOrWhiteSpace(filter))
        {
            query = query.Where(x => x.Name.Contains(filter) ||
                                     (x.Description != null && x.Description.Contains(filter)));
        }

        if (audienceGroupIds != null)
        {
            query = query.Where(x => Enumerable.Contains(audienceGroupIds, x.Id));
        }

        return query;
    }

    public async Task<bool> ExistsByNameAsync(
        Guid academicYearId,
        string name,
        Guid? excludeId = null,
        CancellationToken cancellationToken = default)
    {
        var dbContext = await GetDbContextAsync();

        var query = dbContext.Groups.Where(x => x.AcademicYearId == academicYearId && x.Name == name);

        if (excludeId.HasValue)
        {
            query = query.Where(x => x.Id != excludeId.Value);
        }

        return await query.AnyAsync(cancellationToken);
    }
}
