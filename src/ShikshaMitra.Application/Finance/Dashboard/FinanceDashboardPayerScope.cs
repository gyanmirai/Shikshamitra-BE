using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Dashboard;

[Volo.Abp.RemoteService(false)]
public class FinanceDashboardPayerScope(FinanceScopeAccessService scope, IReadOnlyRepository<Student, Guid> students,
    IReadOnlyRepository<FinanceFeeAccount, Guid> accounts, IReadOnlyRepository<Standard, Guid> standards, IReadOnlyRepository<Division, Guid> divisions) : ApplicationService
{
    internal sealed class Placement
    {
        public Guid StudentId { get; init; }
        public Guid? ClassId { get; init; }
        public Guid? DivisionId { get; init; }
    }
    internal record Payers(IQueryable<Placement> Placements, IQueryable<FinanceFeeAccount> Accounts);

    internal async Task<Payers> ReadAsync(Guid yearId, CancellationToken cancellationToken)
    {
        var tenantStudents = (await students.GetQueryableAsync()).Where(student => student.TenantId == CurrentTenant.Id);
        var visibleStudents = await scope.GetScopedStudentIdsQueryAsync();
        var enrollments = await scope.GetScopedFeeCollectionEnrollmentsQueryAsync(yearId, cancellationToken);
        var current = tenantStudents.Where(student => student.AcademicYearId == yearId);
        var currentPlacements = current.Where(student => visibleStudents.Contains(student.Id))
            .Select(student => new { StudentId = student.Id, ClassId = student.StandardId, student.DivisionId });
        var historicalPlacements = enrollments.Where(enrollment => tenantStudents.Any(student =>
            student.Id == enrollment.StudentId && student.AcademicYearId != yearId))
            .Select(enrollment => new { enrollment.StudentId, ClassId = enrollment.StandardId, enrollment.DivisionId });

        // A year has one enrollment per student. Current placement wins for students still in that year.
        var placements = currentPlacements.Concat(historicalPlacements)
            .Select(row => new Placement { StudentId = row.StudentId, ClassId = row.ClassId, DivisionId = row.DivisionId });
        var visibleAccounts = await scope.GetScopedFeeCollectionAccountIdsQueryAsync(yearId, cancellationToken);
        var visibleStudentIds = placements.Select(row => row.StudentId);
        var scopedAccounts = (await accounts.GetQueryableAsync()).Where(account =>
            account.TenantId == CurrentTenant.Id && account.AcademicYearId == yearId &&
            visibleAccounts.Contains(account.Id) &&
            (!account.StudentId.HasValue || visibleStudentIds.Contains(account.StudentId.Value)));
        return new(placements, scopedAccounts);
    }

    internal async Task<(IReadOnlyList<FinanceDashboardAcademicClassDto> Classes,
        IReadOnlyList<FinanceDashboardAcademicDivisionDto> Divisions)> ReadAcademicOptionsAsync(
        Guid yearId, CancellationToken cancellationToken)
    {
        var payers = await ReadAsync(yearId, cancellationToken);
        var classIds = payers.Placements.Where(row => row.ClassId.HasValue).Select(row => row.ClassId!.Value)
            .Union(payers.Accounts.Select(account => account.StandardId));
        var classes = await ClassesForYearAsync(yearId);
        var visibleClasses = await AsyncExecuter.ToListAsync(classes.Where(row => classIds.Contains(row.Id))
            .OrderBy(row => row.Name).ThenBy(row => row.Id)
            .Select(row => new FinanceDashboardAcademicClassDto(row.Id, row.Name,
                row.EducationMediumStage.EducationMedium.EducationBoardId,
                row.EducationMediumStage.EducationMediumId,
                row.EducationMediumStage.EducationMedium.EducationBoard.Name + " / " +
                    row.EducationMediumStage.EducationMedium.Name,
                row.EducationMediumStage.EducationMedium.EducationBoard.Name,
                row.EducationMediumStage.EducationMedium.Name)), cancellationToken);
        var divisionIds = payers.Placements.Where(row => row.DivisionId.HasValue).Select(row => row.DivisionId!.Value)
            .Union(payers.Accounts.Where(account => account.DivisionId.HasValue).Select(account => account.DivisionId!.Value));
        var visibleDivisions = await AsyncExecuter.ToListAsync((await divisions.GetQueryableAsync())
            .Where(row => row.TenantId == CurrentTenant.Id && classIds.Contains(row.StandardId) && divisionIds.Contains(row.Id))
            .OrderBy(row => row.Name).ThenBy(row => row.Id)
            .Select(row => new FinanceDashboardAcademicDivisionDto(row.Id, row.StandardId, row.Name)), cancellationToken);
        return (visibleClasses, visibleDivisions);
    }

    internal async Task<Payers> FilterAsync(Payers payers, Guid yearId, FinanceDashboardFilter? filter)
    {
        if (filter is not { HasSelection: true }) return payers;

        var classes = await ClassesForYearAsync(yearId);
        if (filter.ClassId is { } classId) classes = classes.Where(row => row.Id == classId);
        if (filter.BoardId is { } boardId)
            classes = classes.Where(row => row.EducationMediumStage.EducationMedium.EducationBoardId == boardId);
        if (filter.MediumId is { } mediumId)
            classes = classes.Where(row => row.EducationMediumStage.EducationMediumId == mediumId);

        var classIds = classes.Select(row => row.Id);
        var placements = payers.Placements.Where(row => row.ClassId.HasValue && classIds.Contains(row.ClassId.Value));
        var feeAccounts = payers.Accounts.Where(account => classIds.Contains(account.StandardId));
        if (filter.DivisionId is { } divisionId)
        {
            placements = placements.Where(row => row.DivisionId == divisionId);
            feeAccounts = feeAccounts.Where(account => account.DivisionId == divisionId);
        }
        return new(placements, feeAccounts);
    }

    private async Task<IQueryable<Standard>> ClassesForYearAsync(Guid yearId) =>
        (await standards.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
            row.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == yearId);
}
