using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterLookupReader(
	Lazy<IRepository<EducationMediumStage, Guid>> mediumStageRepository,
	IAbpLazyServiceProvider services,
	Lazy<StaffHolidayReader> staffHolidays,
	Lazy<IRepository<Employee, Guid>> employeeRepository,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	// Summary reads with no possible holidays never need the policy graph.
	private HrAttendanceWorkCalendarResolver Calendars => services.LazyGetRequiredService<HrAttendanceWorkCalendarResolver>();

	internal async Task<Dictionary<Guid, string>> GetYearStagesAsync(List<Guid> assignedIds, Guid academicYearId)
	{
		if (assignedIds.Count == 0) return [];

		// Only the directory maps both parents. Let EF join them without resolving
		// a separate repository for each level of the academic hierarchy.
		var directory = services.LazyGetRequiredService<IEmployeeDirectoryReader<EducationMediumStage>>();
		var stages = await directory.GetQueryableAsync();
		var query = stages.Where(stage => assignedIds.Contains(stage.Id)
			&& stage.EducationMedium.EducationBoard.AcademicYearId == academicYearId);
		return (await asyncExecuter.ToListAsync(query.Select(stage => new { stage.Id, stage.Name })))
			.ToDictionary(stage => stage.Id, stage => stage.Name);
	}

	internal async Task<Dictionary<Guid, string>> BuildStageNameLookupAsync(IEnumerable<Guid> stageIds)
	{
		var ids = stageIds.Distinct().ToList();
		if (ids.Count == 0)
		{
			return new Dictionary<Guid, string>();
		}

		var query = await mediumStageRepository.Value.GetQueryableAsync();
		return (await asyncExecuter.ToListAsync(query.Where(stage => ids.Contains(stage.Id))
			.Select(stage => new { stage.Id, stage.Name }))).ToDictionary(stage => stage.Id, stage => stage.Name);
	}
}