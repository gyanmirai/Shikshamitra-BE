using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.StudentAcademic360;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Records;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Students.Records;

[ApiController]
[Route("api/students/records/{studentId:guid}/academic")]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View)]
public class StudentProfileAcademicController(IStudentProfileAcademicAppService service) : AbpController
{
	[HttpGet("timetable")]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
	public async Task<Result<StudentProfileTimetable>> GetTimetableAsync(Guid studentId, [FromQuery] Guid academicYearId) =>
		Result.Success(await service.GetTimetableAsync(studentId, academicYearId));

	[HttpGet("subject-performance")]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Dashboard.View)]
	public async Task<Result<StudentProfileAcademicList<StudentProfileSubjectPerformanceDto>>> GetSubjectPerformanceAsync(
		Guid studentId, [FromQuery] Guid academicYearId) =>
		Result.Success(await service.GetSubjectPerformanceAsync(studentId, academicYearId));

	[HttpGet("learning-tasks")]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
	public async Task<Result<StudentProfileLearningTaskPage>> GetLearningTasksAsync(Guid studentId,
		[FromQuery] Guid academicYearId, [FromQuery] StudentProfileAcademicPageInput input) =>
		Result.Success(await service.GetLearningTasksAsync(studentId, academicYearId, input));

	[HttpGet("learning-tasks/{id:guid}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
	public async Task<Result<StudentProfileAcademicDetail<StudentProfileLearningTaskDto>>> GetLearningTaskAsync(
		Guid studentId, [FromQuery] Guid academicYearId, Guid id) =>
		Result.Success(await service.GetLearningTaskAsync(studentId, academicYearId, id));

	[HttpGet("exams")]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ScheduleExam.View)]
	public async Task<Result<StudentProfileAcademicPage<StudentProfileExamDto>>> GetExamsAsync(Guid studentId,
		[FromQuery] Guid academicYearId, [FromQuery] StudentProfileExamPageInput input) =>
		Result.Success(await service.GetExamsAsync(studentId, academicYearId, input));

	[HttpGet("exams/{id:guid}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ScheduleExam.View)]
	public async Task<Result<StudentProfileAcademicDetail<StudentProfileExamDto>>> GetExamAsync(
		Guid studentId, [FromQuery] Guid academicYearId, Guid id) =>
		Result.Success(await service.GetExamAsync(studentId, academicYearId, id));
}
