using Volo.Abp.Domain.Repositories;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.Settings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Seeders;

public partial class HRSeederContributor
{
	private async Task SeedEarningComponentsAsync()
	{
		var earningComponents = BuildSeedEarningComponentSpecs();
		var existingComponents = await _earningComponentRepository.GetListAsync();
		var existingByName = existingComponents
			.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
		var hasPendingChanges = false;

		foreach (var component in earningComponents)
		{
			if (existingByName.TryGetValue(component.Name, out var existingComponent))
			{
				await _earningComponentManager.UpdateAsync(
					existingComponent,
					component.Name,
					component.Description,
					component.ComponentType,
					component.CalculationType,
					component.Amount,
					component.Percentage,
					null,
					component.DependOn,
					component.VisibleInPayslip,
					component.DisplayOrder);
				if (!existingComponent.IsActive)
				{
					existingComponent.Activate();
				}

				await _earningComponentRepository.UpdateAsync(existingComponent, autoSave: false);
				hasPendingChanges = true;
				continue;
			}

			var newComponent = await _earningComponentManager.CreateAsync(
				component.Name,
				component.Description,
				component.ComponentType,
				component.CalculationType,
				component.Amount,
				component.Percentage,
				null,
				component.DependOn,
				component.VisibleInPayslip,
				component.DisplayOrder
			);
			await _earningComponentRepository.InsertAsync(newComponent, autoSave: false);
			hasPendingChanges = true;
		}

		if (hasPendingChanges)
		{
			await CurrentUnitOfWork.SaveChangesAsync();
		}
	}

	private async Task SeedDeductionComponentsAsync()
	{
		var deductionComponents = BuildSeedDeductionComponentSpecs();
		var existingComponents = await _deductionComponentRepository.GetListAsync();
		var existingByName = existingComponents
			.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
		var hasPendingChanges = false;

		foreach (var component in deductionComponents)
		{
			if (existingByName.TryGetValue(component.Name, out var existingComponent))
			{
				await _deductionComponentManager.UpdateAsync(
					existingComponent,
					component.Name,
					component.Description,
					component.ComponentType,
					component.CalculationType,
					component.Amount,
					component.Percentage,
					null,
					component.DependOn,
					component.VisibleInPayslip,
					component.DisplayOrder);
				if (!existingComponent.IsActive)
				{
					existingComponent.Activate();
				}

				await _deductionComponentRepository.UpdateAsync(existingComponent, autoSave: false);
				hasPendingChanges = true;
				continue;
			}

			var newComponent = await _deductionComponentManager.CreateAsync(
				component.Name,
				component.Description,
				component.ComponentType,
				component.CalculationType,
				component.Amount,
				component.Percentage,
				null,
				component.DependOn,
				component.VisibleInPayslip,
				component.DisplayOrder
			);
			await _deductionComponentRepository.InsertAsync(newComponent, autoSave: false);
			hasPendingChanges = true;
		}

		if (hasPendingChanges)
		{
			await CurrentUnitOfWork.SaveChangesAsync();
		}
	}
}
