using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.Statutory;

public class EsiPayrollConfigurationResolver(
	IRepository<EsiPayrollConfiguration, Guid> configurations,
	IPayrollInputRevisionStore revisions, ICurrentTenant tenant,
	IGuidGenerator guids, IUnitOfWorkManager units, IPayrollStatutoryReadStore reads) : ITransientDependency
{
	public const string BaselineKey = "ESIC_DEFAULT_ON_V1";
	// Calculation baseline, never a legal registration or coverage date.
	public static readonly DateTime BaselineMonth = new(1900, 1, 1);
	public async Task EnsureDefaultAsync()
	{
		if (tenant.Id == null) return;
		if (await configurations.AnyAsync()) return;
		if (units.Current?.Options.IsTransactional == true) { await InsertDefaultAsync(); return; }
		using var unit = units.Begin(requiresNew: true, isTransactional: true);
		await InsertDefaultAsync();
		await unit.CompleteAsync();
	}
	private async Task InsertDefaultAsync()
	{
		await revisions.LockAsync();
		if (!await configurations.AnyAsync())
			await configurations.InsertAsync(new EsiPayrollConfiguration(guids.Create(), tenant.Id,
				BaselineMonth, true, null, null, BaselineKey), autoSave: true);
	}
	public async Task<List<EsiPayrollConfiguration>> HistoryAsync()
	{
		var history = await reads.ConfigurationHistoryAsync();
		if (history.Count > 0 || tenant.Id == null) return history;
		await EnsureDefaultAsync();
		return await reads.ConfigurationHistoryAsync();
	}
	public async Task<EsiPayrollConfiguration?> ResolveAsync(DateTime month)
	{
		var monthStart = new DateTime(month.Year, month.Month, 1);
		var effective = await reads.EffectiveConfigurationAsync(monthStart);
		if (effective != null || tenant.Id == null) return effective;
		// An empty school can need a baseline. Never create one merely because
		// the requested month predates the school's first configured version.
		await EnsureDefaultAsync();
		return await reads.EffectiveConfigurationAsync(monthStart);
	}
}
