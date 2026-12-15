using System;
using System.Collections.Generic;
using ShikshaMitra.Security.UserScope;

namespace ShikshaMitra.Finance.Reports;

public class FinanceReportExecutionScope
{
    public Guid? TenantId { get; set; }
    public UserScopeContext UserScope { get; set; } = new();
    public List<Guid> AllowedStandardIds { get; set; } = [];
    public List<Guid> AllowedWholeStandardIds { get; set; } = [];
    public List<Guid> AllowedDivisionIds { get; set; } = [];
    public FinanceOutstandingReportScope? OutstandingReport { get; set; }
    public FinanceReportPdfScope? Pdf { get; set; }
    public Dictionary<Guid, string>? OrganizationNames { get; set; }
}

public sealed record FinanceOutstandingReportScope(
    string AcademicYear, List<FinanceReportHierarchyOption> Hierarchy,
    Guid? BoardId, Guid? MediumId, Guid? OrganizationId);

public sealed record FinanceReportIdentityScope(Guid AcademicYearId, Guid BoardId, Guid MediumId, Guid OrganizationId);

public sealed record FinanceReportPdfScope(
    IReadOnlyList<string> AcademicYears, FinanceReportIdentityScope? Identity, List<string> AppliedFilters)
{
    internal Guid[] FilterAcademicYearIds { get; init; } = [];
    internal Guid[] FilterOrganizationIds { get; init; } = [];
}
