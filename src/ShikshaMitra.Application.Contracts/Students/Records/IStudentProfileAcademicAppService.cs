using System;
using System.Threading.Tasks;
using ShikshaMitra.Academic.StudentAcademic360;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Records;

public interface IStudentProfileAcademicAppService : IApplicationService
{
	Task<StudentProfileTimetable> GetTimetableAsync(Guid studentId, Guid academicYearId);
	Task<StudentProfileAcademicList<StudentProfileSubjectPerformanceDto>> GetSubjectPerformanceAsync(Guid studentId, Guid academicYearId);
	Task<StudentProfileLearningTaskPage> GetLearningTasksAsync(Guid studentId, Guid academicYearId, StudentProfileAcademicPageInput input);
	Task<StudentProfileAcademicDetail<StudentProfileLearningTaskDto>> GetLearningTaskAsync(Guid studentId, Guid academicYearId, Guid id);
	Task<StudentProfileAcademicPage<StudentProfileExamDto>> GetExamsAsync(Guid studentId, Guid academicYearId, StudentProfileExamPageInput input);
	Task<StudentProfileAcademicDetail<StudentProfileExamDto>> GetExamAsync(Guid studentId, Guid academicYearId, Guid id);
}
