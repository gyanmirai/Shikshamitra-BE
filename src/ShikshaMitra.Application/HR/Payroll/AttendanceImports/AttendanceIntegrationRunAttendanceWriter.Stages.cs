using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

public partial class AttendanceIntegrationRunAttendanceWriter
{
	private async Task ValidateStagesAsync(List<ParsedIntegrationRow> rows, Dictionary<string, EmployeeAttendance> existing)
	{
		var supplied = rows.Where(x => x.Row.EducationMediumStageId.HasValue).ToList();
		if (supplied.Count == 0)
			return;

		var employeeScope = LazyServiceProvider.LazyGetRequiredService<HrEmployeeScopeQueryService>();
		var stageScope = LazyServiceProvider.LazyGetRequiredService<HrMediumStageScopeReader>();
		var academicYears = LazyServiceProvider.LazyGetRequiredService<IAcademicYearRepository>();
		var assignments = await employeeScope.BuildEmployeeStageLookupAsync(supplied.Select(x => x.Row.EmployeeId));
		var stages = await stageScope.GetByStageIdsAsync(supplied.Select(x => x.Row.EducationMediumStageId!.Value).Distinct().ToList());
		var yearIds = stages.Values.Select(x => x.AcademicYearId).Distinct().ToList();
		var years = (await AsyncExecuter.ToListAsync((await academicYears.GetQueryableAsync())
			.Where(x => yearIds.Contains(x.Id))
			.Select(x => new { x.Id, x.StartDate, x.EndDate }))).ToDictionary(x => x.Id);
		foreach (var item in supplied)
		{
			var employee = item.Row.EmployeeId;
			var stage = item.Row.EducationMediumStageId!.Value;
			var date = item.AttendanceDate;
			var recorded = existing.GetValueOrDefault(BuildAttendanceKey(employee, date))?.EducationMediumStageId;
			if ((recorded.HasValue && recorded != stage) ||
				!assignments.TryGetValue(employee, out var assigned) || !assigned.Contains(stage) ||
				!stages.TryGetValue(stage, out var scope) || !years.TryGetValue(scope.AcademicYearId, out var year) ||
				date < DateOnly.FromDateTime(year.StartDate) || date > DateOnly.FromDateTime(year.EndDate))
				throw new BusinessException(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
		}
	}
}
