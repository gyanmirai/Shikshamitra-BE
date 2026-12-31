using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.Templates;

public class EfCoreSalaryTemplateReadStore(
	IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICancellationTokenProvider cancellation) : ISalaryTemplateReadStore, ITransientDependency, IUnitOfWorkEnabled
{
	public async Task<IReadOnlyList<SalaryTemplateListEntry>> GetListAsync(bool activeOnly) =>
		await ListQuery(await contexts.GetDbContextAsync(), activeOnly).ToListAsync(cancellation.Token);

	public static ValueTask PrepareActiveAsync(ShikshaMitraDbContext db, CancellationToken token) =>
		SchoolReadPlans.CompileAsync(ListQuery(db, true), token);

	private static IQueryable<SalaryTemplateListEntry> ListQuery(ShikshaMitraDbContext db, bool activeOnly)
	{
		var templates = db.Set<SalaryStructureTemplate>().AsNoTracking();
		var versions = db.Set<SalaryStructureTemplateVersion>().AsNoTracking();
		if (activeOnly)
			templates = templates.Where(x => x.Status == SalaryTemplateStatus.Published && x.PublishedVersion.HasValue);

		return
			from template in templates
			join published in versions.Where(x => x.Status == SalaryTemplateStatus.Published)
				on new { TemplateId = template.Id, Number = template.PublishedVersion }
				equals new { published.TemplateId, Number = (int?)published.VersionNumber } into publishedVersions
			from published in publishedVersions.DefaultIfEmpty()
			join latest in versions
				on new { TemplateId = template.Id, Number = published == null ? (int?)template.LatestVersion : null }
				equals new { latest.TemplateId, Number = (int?)latest.VersionNumber } into latestVersions
			from latest in latestVersions.DefaultIfEmpty()
			orderby template.IsDefault descending, template.Name
			select new SalaryTemplateListEntry(template, published, latest, versions.Count(x => x.TemplateId == template.Id));
	}

	public async Task<SalaryTemplateComponents> GetComponentsAsync(string excludedDeductionName)
	{
		var db = await contexts.GetDbContextAsync();
		var earnings = await db.Set<EarningComponent>().AsNoTracking()
			.Where(x => x.IsActive)
			.OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name)
			.ToListAsync(cancellation.Token);
		var deductions = await db.Set<DeductionComponent>().AsNoTracking()
			.Where(x => x.IsActive && x.Name != excludedDeductionName)
			.OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name)
			.ToListAsync(cancellation.Token);
		return new SalaryTemplateComponents(earnings, deductions);
	}
}
