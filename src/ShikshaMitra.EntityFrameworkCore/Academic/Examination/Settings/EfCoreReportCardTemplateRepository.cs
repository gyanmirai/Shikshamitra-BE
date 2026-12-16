using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.Academic.Examination.Settings;

[ExposeServices(typeof(IReportCardTemplateRepository))]
public class EfCoreReportCardTemplateRepository(IDbContextProvider<ShikshaMitraDbContext> provider)
	: EfCoreRepository<ShikshaMitraDbContext, ReportCardTemplate, Guid>(provider), IReportCardTemplateRepository, ITransientDependency
{
	public async Task LockForActivationAsync(Guid tenantId, Guid standardId)
	{
		var db = await GetDbContextAsync();
		if (db.Database.IsNpgsql())
			await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"academic_ReportCardTemplates\" WHERE \"TenantId\" = {tenantId} AND \"StandardId\" = {standardId} FOR UPDATE");
	}

	public override async Task<ReportCardTemplate> InsertAsync(ReportCardTemplate entity, bool autoSave = false,
		CancellationToken cancellationToken = default)
	{
		try
		{
			return await base.InsertAsync(entity, autoSave, cancellationToken);
		}
		catch (DbUpdateException exception) when (exception.InnerException is PostgresException
			{ SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ReportCardTemplateConfiguration.ClassIndexName })
		{
			throw new AbpDbConcurrencyException();
		}
	}
}
