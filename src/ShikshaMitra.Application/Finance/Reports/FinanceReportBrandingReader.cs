using System;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp.DependencyInjection;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.Finance.Reports;

public sealed record FinanceReportBranding(SchoolBrandingDto Institute, byte[]? Logo);

public class FinanceReportBrandingReader(ITenantRepository tenants, SchoolIdentityDocumentService documents)
    : ITransientDependency
{
    public Task<FinanceReportBranding?> ReadAsync(Guid? tenantId, FinanceReportIdentityScope? scope)
        => ReadAsync(tenantId, scope?.AcademicYearId, scope?.BoardId, scope?.MediumId, scope?.OrganizationId);

    public async Task<FinanceReportBranding?> ReadAsync(Guid? tenantId, Guid? yearId,
        Guid? boardId, Guid? mediumId, Guid? organizationId)
    {
        if (!tenantId.HasValue)
            return null;

        var institute = InstituteBranding.Read(await tenants.GetAsync(tenantId.Value));
        var logo = await documents.LoadOptionalLogoAsync(boardId, mediumId, yearId, organizationId);
        return new(institute, logo);
    }
}
