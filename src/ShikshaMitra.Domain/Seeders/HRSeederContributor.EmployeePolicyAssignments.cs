using Volo.Abp.Domain.Repositories;
using ShikshaMitra.Groups;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.TenantSettings.AcademicYears;

namespace ShikshaMitra.Seeders;

public partial class HRSeederContributor
{
	private async Task SeedDemoHrPolicyAssignmentsAsync(List<Guid> activeEmployeeIds)
	{
		if (!ShouldSeedDemoPolicyScenarios())
		{
			return;
		}

		var currentStartYear = _clock.Now.Year;
		var academicYears = (await _academicYearRepository.GetListAsync())
			.Where(x =>
				x.Name.StartsWith((currentStartYear - 1).ToString(), StringComparison.OrdinalIgnoreCase) ||
				x.Name.StartsWith(currentStartYear.ToString(), StringComparison.OrdinalIgnoreCase))
			.OrderBy(x => x.StartDate)
			.ToList();
		if (academicYears.Count == 0)
		{
			return;
		}

		var employees = (await _employeeRepository.GetQueryableAsync())
			.AsEnumerable()
			.Where(e => activeEmployeeIds.Count == 0 || activeEmployeeIds.Contains(e.Id))
			.Where(IsSeededDemoEmployee)
			.ToList();
		var shifts = await _shiftRepository.GetListAsync();
		var insertedCount = 0;
		var updatedGroupMemberCount = 0;

		foreach (var academicYear in academicYears)
		{
			var result = await SeedDemoAcademicYearPolicyAssignmentsAsync(academicYear, employees, shifts);
			insertedCount += result.Inserted;
			updatedGroupMemberCount += result.MembersAdded;
		}

		if (insertedCount > 0 || updatedGroupMemberCount > 0)
		{
			await CurrentUnitOfWork.SaveChangesAsync();
		}

		_logger.LogInformation("[HRSeeder] Demo HR policy assignments inserted={InsertedCount}, group employee members added={UpdatedGroupMemberCount}", insertedCount, updatedGroupMemberCount);
	}
}
