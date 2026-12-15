using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Academic.StudentAcademic360;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View)]
public class StudentProfileAcademicAppService(
	StudentRecordsAccessService records,
	StudentScopeAccessService scope,
	IRepository<AcademicYear, Guid> years,
	AcademicStudentPlacementReader placements,
	StudentProfileTimetableReader timetable,
	StudentProfileLearningTaskReader tasks,
	StudentProfileExamReader exams) : ApplicationService, IStudentProfileAcademicAppService
{
	private static readonly string[] LearningTaskStatuses =
		["pending", "late", "draft", "submitted", "submittedEditable", "checked", "completed"];
	private static readonly string[] ExamStatuses = ["upcoming", "ongoing", "completed"];

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
	public async Task<StudentProfileTimetable> GetTimetableAsync(Guid studentId, Guid academicYearId)
	{
		var context = await ResolveAsync(studentId, academicYearId);
		return context.Placement is { } placement
			? await timetable.GetAsync(placement)
			: new(studentId, academicYearId, context.Availability, []);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Dashboard.View)]
	public async Task<StudentProfileAcademicList<StudentProfileSubjectPerformanceDto>> GetSubjectPerformanceAsync(Guid studentId, Guid academicYearId)
	{
		var context = await ResolveAsync(studentId, academicYearId, requireAdmissionDate: true);
		var rows = context.Placement is { } placement ? await exams.GetSubjectPerformanceAsync(placement) : [];
		return new(studentId, academicYearId, context.Availability, rows);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
	public async Task<StudentProfileLearningTaskPage> GetLearningTasksAsync(Guid studentId, Guid academicYearId, StudentProfileAcademicPageInput input)
	{
		var status = NormalizeStatus(input.Status, LearningTaskStatuses);
		var context = await ResolveAsync(studentId, academicYearId);
		if (context.Placement is not { } placement)
			return new(studentId, academicYearId, context.Availability, [], 0, input.PageNumber, input.PageSize, []);

		var (items, totalCount, subjects) = await tasks.GetListAsync(placement, input.PageNumber, input.PageSize, status, input.SubjectId);
		return new(studentId, academicYearId, context.Availability, items, totalCount, input.PageNumber, input.PageSize, subjects);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
	public async Task<StudentProfileAcademicDetail<StudentProfileLearningTaskDto>> GetLearningTaskAsync(Guid studentId, Guid academicYearId, Guid id)
	{
		var context = await ResolveAsync(studentId, academicYearId);
		var item = context.Placement is { } placement ? await tasks.GetAsync(placement, id) : null;
		return new(studentId, academicYearId, context.Availability, item);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ScheduleExam.View)]
	public async Task<StudentProfileAcademicPage<StudentProfileExamDto>> GetExamsAsync(Guid studentId, Guid academicYearId, StudentProfileExamPageInput input)
	{
		var status = NormalizeStatus(input.Status, ExamStatuses);
		var context = await ResolveAsync(studentId, academicYearId, requireAdmissionDate: true);
		if (context.Placement is not { } placement)
			return new(studentId, academicYearId, context.Availability, [], 0, input.PageNumber, input.PageSize);

		var (items, totalCount) = await exams.GetExamsAsync(placement, input.PageNumber, input.PageSize, status, input.Search, input.SubjectId);
		return new(studentId, academicYearId, context.Availability, items, totalCount, input.PageNumber, input.PageSize);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ScheduleExam.View)]
	public async Task<StudentProfileAcademicDetail<StudentProfileExamDto>> GetExamAsync(Guid studentId, Guid academicYearId, Guid id)
	{
		var context = await ResolveAsync(studentId, academicYearId, requireAdmissionDate: true);
		if (context.Placement is not { } placement)
			return new(studentId, academicYearId, context.Availability, null);

		var canViewResults = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View);
		return new(studentId, academicYearId, context.Availability, await exams.GetExamAsync(placement, id, canViewResults));
	}

	private async Task<AcademicPlacementRead> ResolveAsync(Guid studentId, Guid academicYearId, bool requireAdmissionDate = false)
	{
		if (academicYearId == Guid.Empty)
			throw new AbpValidationException([new ValidationResult("Select an academic year.", [nameof(academicYearId)])]);

		var access = await records.EnsureReadableAsync(studentId);
		if (access.Access != "Full")
			throw new AbpAuthorizationException("Full student profile access is required.");

		var year = await years.FindAsync(year => year.TenantId == CurrentTenant.Id && year.Id == academicYearId);
		if (year == null)
			return new(null, "noEnrollment");

		await scope.EnsureCanAccessAcademicYearAsync(academicYearId, "student profile academics");
		var context = await placements.ReadAsync(access.Student, year, MobileAcademicContextAppService.SchoolToday);
		if (context.Placement is not { } placement)
			return context;

		await scope.EnsureCanAccessPlacementAsync(academicYearId, placement.StandardId, placement.DivisionId, "student profile academics");
		return requireAdmissionDate && !placement.AdmissionEffectiveDate.HasValue
			? new(null, "admissionDateRequired")
			: context;
	}

	private static string? NormalizeStatus(string? status, string[] options)
	{
		status = status?.Trim();
		if (string.IsNullOrEmpty(status) || status.Equals("all", StringComparison.OrdinalIgnoreCase))
			return null;

		return options.FirstOrDefault(option => option.Equals(status, StringComparison.OrdinalIgnoreCase))
			?? throw new AbpValidationException([new ValidationResult("Select a valid status.", [nameof(status)])]);
	}
}
