using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
public class StudentTeacherDashboardScope(AttendanceWorkspaceAccessService access,
	IRepository<Division, Guid> divisions) : ApplicationService, ITransientDependency
{
	public async Task<(List<StudentTeacherDashboardClassDto> Classes, List<StudentTeacherDashboardClassDto> Selected)> ReadAsync(
		Guid academicYearId, Guid? divisionId)
	{
		// This intentionally also applies to the development Admin preview: the preview changes
		// presentation only and does not borrow someone else's assignment or widen the projection.
		var assigned = await access.AssignedClassesAsync(academicYearId);
		var divisionIds = assigned.Select(item => item.DivisionId).ToArray();
		List<StudentTeacherDashboardClassDto> classes = divisionIds.Length == 0 ? [] :
			await AsyncExecuter.ToListAsync((await divisions.GetQueryableAsync())
				.Where(division => division.TenantId == CurrentTenant.Id && Enumerable.Contains(divisionIds, division.Id) &&
					division.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == academicYearId)
				.OrderBy(division => division.Standard.SortOrder).ThenBy(division => division.Standard.Name)
				.ThenBy(division => division.SortOrder).ThenBy(division => division.Name).ThenBy(division => division.Id)
				.Select(division => new StudentTeacherDashboardClassDto {
					BoardId = division.Standard.EducationMediumStage.EducationMedium.EducationBoardId,
					MediumId = division.Standard.EducationMediumStage.EducationMediumId,
					BoardName = division.Standard.EducationMediumStage.EducationMedium.EducationBoard.Type.ToString(),
					MediumName = division.Standard.EducationMediumStage.EducationMedium.Name,
					StandardId = division.StandardId, DivisionId = division.Id,
					ClassName = division.Standard.Name, DivisionName = division.Name
				}));
		if (!divisionId.HasValue) return (classes, classes);
		var selected = classes.Find(item => item.DivisionId == divisionId) ?? throw new AbpAuthorizationException();
		return (classes, [selected]);
	}
}
