using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Linq;

namespace ShikshaMitra.Finance.Reports;

public class FinanceReportScopeService(
    FinanceReportRequestGuard requestGuard,
    IFinanceAcademicScopeAccessService userScopeAccessService,
    IRepository<AcademicYear, Guid> academicYearRepository,
    IRepository<EducationBoard, Guid> boardRepository,
    IRepository<EducationMedium, Guid> mediumRepository,
    IRepository<EducationMediumStage, Guid> stageRepository,
    IRepository<Standard, Guid> standardRepository,
    IRepository<Division, Guid> divisionRepository,
    ICurrentTenant currentTenant,
    IPermissionChecker permissionChecker,
    IAsyncQueryableExecuter queries)
    : ITransientDependency
{
    public async Task<FinanceReportExecutionScope> AuthorizeAndNormalizeAsync(
        FinanceReportRequestDto request)
    {
        requestGuard.ValidateAndNormalize(request);
        var permission = RequiredPermission(request.ReportType);
        if (permission != null && !await permissionChecker.IsGrantedAsync(permission))
            throw new AbpAuthorizationException("Access to the source Finance workspace is required.");

        var userScope = await userScopeAccessService.GetCurrentUserScopeAsync();
        userScopeAccessService.EnsureHasAnyAccess(userScope, FinanceReportRequestGuard.AccessDenied);

        var academicYears = await academicYearRepository.GetListAsync();
        var allowedRows = FilterHierarchy(await GetHierarchyProjectionAsync(academicYears), userScope);

        var years = request.Filters.AcademicYearIds ?? [];
        var matchingRows = FinanceReportTypes.PhaseOne.Contains(request.ReportType)
            ? allowedRows.Where(row => years.Contains(row.AcademicYearId)).ToList() : allowedRows;
        EnsureSelectionsAreAccessible(request.Filters, matchingRows);

        var existingAcademicYearIds = academicYears.Select(year => year.Id).ToHashSet();
        EnsureIdentifiersExist(request.Filters.AcademicYearIds, existingAcademicYearIds, "AcademicYearIds");
        if (request.Filters.BatchId.HasValue && !existingAcademicYearIds.Contains(request.Filters.BatchId.Value))
        {
            throw AccessDenied("BatchId", request.Filters.BatchId.Value);
        }

        if (FinanceReportRequestGuard.RequiresAcademicYearWideScope(request.ReportType) ||
            (request.ReportType == FinanceReportTypes.FeeDemandSummary && await SummaryRequiresYearWideScopeAsync()))
        {
            NormalizeAggregateAcademicYears(request, academicYears, userScope);
        }
        else
        {
            EnsureRequestedYearsAreAccessible(request.Filters, allowedRows, userScope);
        }

        return new FinanceReportExecutionScope
        {
            TenantId = currentTenant.Id,
            UserScope = userScope,
            AllowedStandardIds = allowedRows
                .Select(row => row.StandardId)
                .Distinct()
                .ToList(),
            AllowedWholeStandardIds = allowedRows.Where(row => HasWholeStandardAccess(row, userScope))
                .Select(row => row.StandardId).ToList(),
            AllowedDivisionIds = userScope.DivisionIds.ToList(),
            OrganizationNames = request.ReportType != FinanceReportTypes.OutstandingFees &&
                request.Filters.GroupBy is "organization" or "organizationClassDivision"
                ? matchingRows.DistinctBy(row => row.StageId).ToDictionary(row => row.StageId, row => row.StageName)
                : null,
            OutstandingReport = request.ReportType == FinanceReportTypes.OutstandingFees
                ? OutstandingScope(academicYears, matchingRows, request.Filters)
                : null,
            Pdf = request.Format == "pdf" ? PdfScope(request, academicYears, allowedRows) : null
        };
    }

    private static FinanceOutstandingReportScope OutstandingScope(
        List<AcademicYear> years, List<FinanceReportHierarchyOption> hierarchy, FinanceReportFilterDto filters)
    {
        var identity = SingleIdentity(MatchPlacement(hierarchy, filters));
        return new(years.Single(year => year.Id == filters.AcademicYearIds!.Single()).Name, hierarchy,
            identity?.BoardId, identity?.MediumId, identity?.OrganizationId);
    }

    internal static FinanceReportPdfScope PdfScope(FinanceReportRequestDto request, IReadOnlyList<AcademicYear> years,
        IReadOnlyList<FinanceReportHierarchyOption> hierarchy)
    {
        var filters = request.Filters;
        var isFeeSetup = request.ReportType == FinanceReportTypes.ClasswiseFeeSetup;
        var requestedYears = filters.AcademicYearIds ?? [];
        var hasYearFilter = filters.BatchId.HasValue || requestedYears.Count > 0;
        var eligibleYears = years.Where(year =>
            (!filters.BatchId.HasValue || filters.BatchId == year.Id) &&
            (requestedYears.Count == 0 || requestedYears.Contains(year.Id))).ToList();
        var eligibleYearIds = eligibleYears.Select(year => year.Id).ToHashSet();
        var eligible = hierarchy.Where(row => eligibleYearIds.Contains(row.AcademicYearId)).ToList();
        var covered = MatchPlacement(eligible, filters, includeDivision: !isFeeSetup).ToList();
        var single = SingleIdentity(covered);
        var yearNames = hasYearFilter ? eligibleYears.OrderBy(year => year.StartDate).Select(year => year.Name).ToList()
            : single is null ? [] : [eligibleYears.Single(year => year.Id == single.AcademicYearId).Name];
        var labels = new List<string>();
        FinanceReportPdfMetadata.Add(labels, "Board", eligible.Where(row => row.BoardId == filters.BoardId).Select(row => row.BoardName));
        FinanceReportPdfMetadata.Add(labels, "Medium", eligible.Where(row => row.MediumId == filters.MediumId).Select(row => row.MediumName));
        FinanceReportPdfMetadata.Add(labels, "Organization",
            eligible.Where(row => filters.OrganizationIds?.Contains(row.StageId) == true).Select(row => row.StageName));
        FinanceReportPdfMetadata.Add(labels, "Class",
            eligible.Where(row => filters.ClassIds?.Contains(row.StandardId) == true).Select(row => row.StandardName));
        if (!isFeeSetup)
            FinanceReportPdfMetadata.Add(labels, "Division", eligible.SelectMany(row => row.Divisions)
                .Where(division => filters.DivisionIds?.Contains(division.Id) == true).Select(division => division.Name));
        return new(yearNames, single, labels)
        {
            FilterAcademicYearIds = hasYearFilter ? eligibleYearIds.ToArray()
                : eligible.Select(row => row.AcademicYearId).Distinct().ToArray(),
            FilterOrganizationIds = eligible.Select(row => row.StageId).Distinct().ToArray()
        };
    }

    private static IEnumerable<FinanceReportHierarchyOption> MatchPlacement(IEnumerable<FinanceReportHierarchyOption> hierarchy,
        FinanceReportFilterDto filters, bool includeDivision = true) =>
        hierarchy.Where(row =>
            (!filters.BoardId.HasValue || filters.BoardId == row.BoardId) &&
            (!filters.MediumId.HasValue || filters.MediumId == row.MediumId) &&
            (filters.OrganizationIds is not { Count: > 0 } || filters.OrganizationIds.Contains(row.StageId)) &&
            (filters.ClassIds is not { Count: > 0 } || filters.ClassIds.Contains(row.StandardId)) &&
            (!includeDivision || filters.DivisionIds is not { Count: > 0 } ||
                row.Divisions.Any(division => filters.DivisionIds.Contains(division.Id))));

    private static FinanceReportIdentityScope? SingleIdentity(IEnumerable<FinanceReportHierarchyOption> hierarchy)
    {
        var organizations = hierarchy.DistinctBy(row => (row.AcademicYearId, row.StageId)).Take(2).ToList();
        if (organizations.Count != 1)
            return null;
        var row = organizations[0];
        return new(row.AcademicYearId, row.BoardId, row.MediumId, row.StageId);
    }

    public async Task<HashSet<string>> GetAllowedReportTypesAsync()
    {
        var aggregateYears = await GetAggregateAcademicYearIdsAsync();
        var (reportTypes, _) = await ReadAllowedReportTypesAsync(aggregateYears.Count > 0);
        return reportTypes;
    }

    internal async Task<FinanceReportOptionsScope> GetOptionsScopeAsync()
    {
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        var academicYears = await academicYearRepository.GetListAsync();
        var aggregateYears = academicYears.Where(year => scope.HasAcademicYearWideScope(year.Id))
            .Select(year => year.Id).ToHashSet();
        var (reportTypes, summaryYearWide) = await ReadAllowedReportTypesAsync(aggregateYears.Count > 0);
        if (reportTypes.Count == 0)
            return new([], [], reportTypes, summaryYearWide);

        var hierarchy = FilterHierarchy(await GetHierarchyAsync(academicYears), scope);
        var accessibleYears = scope.HasTenantWideScope() ? null : GetAccessibleYearIds(scope, hierarchy).ToHashSet();
        var yearOptions = academicYears.Where(year => accessibleYears == null || accessibleYears.Contains(year.Id))
            .Select(year => new FinanceReportOptionDto
            {
                Id = year.Id.ToString(),
                Label = year.Name,
                YearWideOnly = aggregateYears.Contains(year.Id)
            }).ToList();
        return new(yearOptions, hierarchy, reportTypes, summaryYearWide);
    }

    private async Task<(HashSet<string> ReportTypes, bool SummaryYearWide)> ReadAllowedReportTypesAsync(
        bool hasAggregateYears)
    {
        var permissions = FinanceReportRequestGuard.SupportedReportTypes.Select(RequiredPermission)
            .OfType<string>().Distinct().ToArray();
        var grants = (await permissionChecker.IsGrantedAsync(permissions)).Result;
        var summaryYearWide = grants.GetValueOrDefault(
            ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View) != PermissionGrantResult.Granted;
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in FinanceReportRequestGuard.SupportedReportTypes.GroupBy(RequiredPermission))
        {
            if (group.Key != null && grants.GetValueOrDefault(group.Key) != PermissionGrantResult.Granted)
                continue;
            foreach (var report in group.Where(report =>
                !(FinanceReportRequestGuard.RequiresAcademicYearWideScope(report) ||
                  (report == FinanceReportTypes.FeeDemandSummary && summaryYearWide)) || hasAggregateYears))
                result.Add(report);
        }
        return (result, summaryYearWide);
    }

    public async Task<bool> SummaryRequiresYearWideScopeAsync() =>
        !await permissionChecker.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View);

    internal static string? RequiredPermission(string report) => report switch
    {
        FinanceReportTypes.FeeDemandSummary => null,
        FinanceReportTypes.ReceiptRegister or FinanceReportTypes.FeeMonthlyRegister or FinanceReportTypes.CustomGroupReceiptList
            => ShikshaMitraSubmodulePermissions.Finance.Fees_InvoiceReceipt.View,
        FinanceReportTypes.PaymentVerification or FinanceReportTypes.FeeListChequeClearDateWise or FinanceReportTypes.BankDepositReport
            => ShikshaMitraSubmodulePermissions.Finance.Accounts_Reconciliation.View,
        FinanceReportTypes.ClasswiseFeeSetup => ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View,
        _ => ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View
    };

    public async Task<IReadOnlyCollection<Guid>?> GetAccessibleAcademicYearIdsAsync()
    {
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        if (scope.HasTenantWideScope())
        {
            return null;
        }

        var hierarchy = (await GetHierarchyAsync()).Where(row => HasAccess(row, scope));
        return GetAccessibleYearIds(scope, hierarchy).Distinct().ToList();
    }

    private static IEnumerable<Guid> GetAccessibleYearIds(UserScopeContext scope,
        IEnumerable<FinanceReportHierarchyOption> hierarchy) =>
        hierarchy
            .Select(row => row.AcademicYearId)
            .Concat(scope.AcademicYearIds)
            .Concat(scope.WildcardBoardAcademicYearIds);

    public async Task<IReadOnlyCollection<Guid>> GetAggregateAcademicYearIdsAsync()
    {
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        var academicYears = await academicYearRepository.GetListAsync();
        return academicYears
            .Where(year => scope.HasAcademicYearWideScope(year.Id))
            .Select(year => year.Id)
            .ToList();
    }

    public async Task<IReadOnlyList<FinanceReportHierarchyOption>> GetAccessibleHierarchyAsync()
    {
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        return FilterHierarchy(await GetHierarchyAsync(), scope);
    }

    private static List<FinanceReportHierarchyOption> FilterHierarchy(
        List<FinanceReportHierarchyOption> hierarchy, UserScopeContext scope) =>
        hierarchy
            .Where(row => HasAccess(row, scope))
            .Select(row => HasWholeStandardAccess(row, scope) ? row : row with
                { Divisions = row.Divisions.Where(division => scope.DivisionIds.Contains(division.Id)).ToList() })
            .ToList();

    private async Task<List<FinanceReportHierarchyOption>> GetHierarchyAsync(IReadOnlyList<AcademicYear>? academicYears = null)
    {
        academicYears ??= await academicYearRepository.GetListAsync();
        var boards = await queries.ToListAsync((await boardRepository.GetQueryableAsync())
            .Select(board => new { board.Id, board.AcademicYearId, board.Type }));
        var mediums = await queries.ToListAsync((await mediumRepository.GetQueryableAsync())
            .Select(medium => new { medium.Id, medium.EducationBoardId, medium.Name }));
        var stages = await queries.ToListAsync((await stageRepository.GetQueryableAsync())
            .Select(stage => new { stage.Id, stage.EducationMediumId, stage.Name }));
        var standards = await queries.ToListAsync((await standardRepository.GetQueryableAsync())
            .OrderBy(standard => standard.Id)
            .Select(standard => new { standard.Id, standard.EducationMediumStageId, standard.Name }));
        var divisions = await queries.ToListAsync((await divisionRepository.GetQueryableAsync())
            .Select(division => new { division.Id, division.StandardId, division.Name }));

        var academicYearById = academicYears.ToDictionary(year => year.Id);
        var boardById = boards.ToDictionary(board => board.Id);
        var mediumById = mediums.ToDictionary(medium => medium.Id);
        var stageById = stages.ToDictionary(stage => stage.Id);
        var divisionsByStandard = divisions
            .GroupBy(division => division.StandardId)
            .ToDictionary(group => group.Key, group => group
                .Select(division => new FinanceReportNamedOption(division.Id, division.Name))
                .ToList());

        var rows = new List<FinanceReportHierarchyOption>();
        foreach (var standard in standards)
        {
            if (!stageById.TryGetValue(standard.EducationMediumStageId, out var stage) ||
                !mediumById.TryGetValue(stage.EducationMediumId, out var medium) ||
                !boardById.TryGetValue(medium.EducationBoardId, out var board))
            {
                continue;
            }

            rows.Add(new FinanceReportHierarchyOption(
                board.AcademicYearId,
                academicYearById.GetValueOrDefault(board.AcademicYearId)?.Name ?? "Academic year",
                board.Id,
                board.Type.ToString(),
                medium.Id,
                medium.Name,
                stage.Id,
                stage.Name,
                standard.Id,
                standard.Name,
                divisionsByStandard.GetValueOrDefault(standard.Id) ?? []));
        }

        return rows;
    }

    private async Task<List<FinanceReportHierarchyOption>> GetHierarchyProjectionAsync(IReadOnlyList<AcademicYear> academicYears)
    {
        var rows = await queries.ToListAsync(
            from standard in await standardRepository.GetQueryableAsync()
            join stage in await stageRepository.GetQueryableAsync() on standard.EducationMediumStageId equals stage.Id
            join medium in await mediumRepository.GetQueryableAsync() on stage.EducationMediumId equals medium.Id
            join board in await boardRepository.GetQueryableAsync() on medium.EducationBoardId equals board.Id
            join division in await divisionRepository.GetQueryableAsync() on standard.Id equals division.StandardId into divisions
            from division in divisions.DefaultIfEmpty()
            select new
            {
                board.AcademicYearId, BoardId = board.Id, BoardType = board.Type,
                MediumId = medium.Id, MediumName = medium.Name,
                StageId = stage.Id, StageName = stage.Name,
                StandardId = standard.Id, StandardName = standard.Name,
                DivisionId = division == null ? (Guid?)null : division.Id,
                DivisionName = division == null ? string.Empty : division.Name
            });
        var yearNames = academicYears.ToDictionary(year => year.Id, year => year.Name);
        return rows.GroupBy(row => row.StandardId).Select(group =>
        {
            var row = group.First();
            return new FinanceReportHierarchyOption(row.AcademicYearId,
                yearNames.GetValueOrDefault(row.AcademicYearId) ?? "Academic year",
                row.BoardId, row.BoardType.ToString(), row.MediumId, row.MediumName,
                row.StageId, row.StageName, row.StandardId, row.StandardName,
                group.Where(item => item.DivisionId.HasValue)
                    .Select(item => new FinanceReportNamedOption(item.DivisionId!.Value, item.DivisionName)).ToList());
        }).ToList();
    }

    private static bool HasAccess(FinanceReportHierarchyOption row, UserScopeContext scope) =>
        HasWholeStandardAccess(row, scope) || row.DivisionIds.Any(scope.DivisionIds.Contains);

    private static bool HasWholeStandardAccess(FinanceReportHierarchyOption row, UserScopeContext scope) =>
        scope.HasTenantWideScope() ||
        scope.HasAcademicYearWideScope(row.AcademicYearId) ||
        scope.WildcardMediumBoardIds.Contains(row.BoardId) ||
        scope.WildcardMediumStageMediumIds.Contains(row.MediumId) ||
        scope.WildcardStandardMediumStageIds.Contains(row.StageId) ||
        scope.WildcardDivisionStandardIds.Contains(row.StandardId);

    private static void EnsureSelectionsAreAccessible(
        FinanceReportFilterDto filters,
        IReadOnlyCollection<FinanceReportHierarchyOption> allowedRows)
    {
        EnsureSelection(filters.BoardId, allowedRows.Select(row => row.BoardId), "BoardId");
        EnsureSelection(filters.MediumId, allowedRows.Select(row => row.MediumId), "MediumId");
        EnsureSelections(filters.OrganizationIds, allowedRows.Select(row => row.StageId), "OrganizationIds");
        EnsureSelections(filters.ClassIds, allowedRows.Select(row => row.StandardId), "ClassIds");
        EnsureSelections(filters.DivisionIds, allowedRows.SelectMany(row => row.DivisionIds), "DivisionIds");
    }

    private static void EnsureRequestedYearsAreAccessible(
        FinanceReportFilterDto filters,
        IReadOnlyCollection<FinanceReportHierarchyOption> allowedRows,
        UserScopeContext scope)
    {
        var requestedIds = (filters.AcademicYearIds ?? [])
            .Concat(filters.BatchId.HasValue ? [filters.BatchId.Value] : [])
            .Distinct()
            .ToList();
        var allowedIds = allowedRows.Select(row => row.AcademicYearId).ToHashSet();

        foreach (var yearId in requestedIds)
        {
            if (!allowedIds.Contains(yearId) &&
                !scope.AcademicYearIds.Contains(yearId) &&
                !scope.HasAcademicYearWideScope(yearId))
            {
                throw AccessDenied("AcademicYearId", yearId);
            }
        }
    }

    private static void NormalizeAggregateAcademicYears(
        FinanceReportRequestDto request,
        IReadOnlyCollection<AcademicYear> academicYears,
        UserScopeContext scope)
    {
        var allowedIds = academicYears
            .Where(year => scope.HasAcademicYearWideScope(year.Id))
            .Select(year => year.Id)
            .ToHashSet();
        var requestedIds = request.Filters.AcademicYearIds?.ToList() ?? [];

        if (requestedIds.Count == 0)
        {
            requestedIds = allowedIds.ToList();
        }

        var deniedId = requestedIds.FirstOrDefault(id => !allowedIds.Contains(id));
        if (deniedId != Guid.Empty)
        {
            throw AccessDenied("AcademicYearId", deniedId);
        }

        if (requestedIds.Count == 0)
        {
            throw new BusinessException(FinanceReportRequestGuard.AccessDenied)
                .WithData("Reason", "This aggregate needs full access to at least one academic year.");
        }

        request.Filters.AcademicYearIds = requestedIds.Distinct().ToList();
    }

    private static void EnsureSelection(Guid? requestedId, IEnumerable<Guid> allowedIds, string field)
    {
        if (requestedId.HasValue && !allowedIds.Contains(requestedId.Value))
        {
            throw AccessDenied(field, requestedId.Value);
        }
    }

    private static void EnsureSelections(
        IEnumerable<Guid>? requestedIds,
        IEnumerable<Guid> allowedIds,
        string field)
    {
        if (requestedIds == null)
        {
            return;
        }

        var allowed = allowedIds.ToHashSet();
        var deniedId = requestedIds.FirstOrDefault(id => !allowed.Contains(id));
        if (deniedId != Guid.Empty)
        {
            throw AccessDenied(field, deniedId);
        }
    }

    private static void EnsureIdentifiersExist(
        IEnumerable<Guid>? requestedIds,
        IReadOnlySet<Guid> existingIds,
        string field)
    {
        if (requestedIds == null)
        {
            return;
        }

        var missingId = requestedIds.FirstOrDefault(id => !existingIds.Contains(id));
        if (missingId != Guid.Empty)
        {
            throw AccessDenied(field, missingId);
        }
    }

    private static BusinessException AccessDenied(string field, Guid id) =>
        new BusinessException(FinanceReportRequestGuard.AccessDenied)
            .WithData("Field", field)
            .WithData("Id", id);

}

internal sealed record FinanceReportOptionsScope(
    List<FinanceReportOptionDto> AcademicYears,
    IReadOnlyList<FinanceReportHierarchyOption> Hierarchy,
    IReadOnlySet<string> ReportTypes,
    bool SummaryYearWide);

public sealed record FinanceReportHierarchyOption(
    Guid AcademicYearId,
    string AcademicYearName,
    Guid BoardId,
    string BoardName,
    Guid MediumId,
    string MediumName,
    Guid StageId,
    string StageName,
    Guid StandardId,
    string StandardName,
    IReadOnlyCollection<FinanceReportNamedOption> Divisions)
{
    public IReadOnlyCollection<Guid> DivisionIds => Divisions.Select(division => division.Id).ToList();
}

public sealed record FinanceReportNamedOption(Guid Id, string Name);
