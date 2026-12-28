using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollAdjustmentReader(
	IRepository<PayrollAdjustment, Guid> payrollAdjustmentRepository,
	IAsyncQueryableExecuter asyncExecuter,
	IEarningComponentRepository earningComponents,
	ICurrentTenant currentTenant)
	: ITransientDependency
{
	public Task ValidateEarningComponentAsync(PayrollAdjustmentRequest request) =>
		ValidateEarningComponentAsync(request.EarningComponentId, request.IsEarning);

	internal async Task ValidateEarningComponentAsync(Guid? earningComponentId, bool isEarning)
	{
		if (earningComponentId is not Guid componentId) return;
		if (!isEarning || !await earningComponents.AnyAsync(component =>
			component.Id == componentId && component.IsActive && component.TenantId == currentTenant.Id))
			throw new BusinessException(HRErrorCodes.EmployeePayrollInvalidEarningComponent);
	}

	public async Task<List<PayrollAdjustmentEarningOption>> GetEarningOptionsAsync() =>
		await asyncExecuter.ToListAsync((await earningComponents.GetQueryableAsync())
			.Where(component => component.IsActive && component.TenantId == currentTenant.Id)
			.OrderBy(component => component.Name).ThenBy(component => component.Id)
			.Select(component => new PayrollAdjustmentEarningOption(component.Id, component.Name)));

	public async Task<List<PayrollAdjustmentDto>> GetListAsync(string monthYear, IReadOnlyCollection<Guid> employeeIds)
	{
		var adjustments = await GetByEmployeeAsync(monthYear, employeeIds);
		return adjustments.Values
			.SelectMany(x => x)
			.OrderBy(x => x.EmployeeId)
			.ThenBy(x => x.CreationTime)
			.Select(PayrollRunProjection.ToAdjustmentDto)
			.ToList();
	}

	public async Task<Dictionary<Guid, List<PayrollAdjustment>>> GetByEmployeeAsync(
		string monthYear,
		IReadOnlyCollection<Guid> employeeIds)
	{
		if (employeeIds.Count == 0)
		{
			return new Dictionary<Guid, List<PayrollAdjustment>>();
		}

		var query = await payrollAdjustmentRepository.GetQueryableAsync();
		return (await asyncExecuter.ToListAsync(query.Where(x =>
				x.MonthYear == monthYear &&
				employeeIds.Contains(x.EmployeeId))))
			.GroupBy(x => x.EmployeeId)
			.ToDictionary(g => g.Key, g => g.OrderBy(x => x.CreationTime).ToList());
	}

	public async Task<PayrollAdjustment> GetOrThrowAsync(Guid id)
	{
		var query = await payrollAdjustmentRepository.GetQueryableAsync();
		return await asyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Id == id))
			?? throw new BusinessException(HRErrorCodes.PayrollAdjustmentNotFound);
	}
}
