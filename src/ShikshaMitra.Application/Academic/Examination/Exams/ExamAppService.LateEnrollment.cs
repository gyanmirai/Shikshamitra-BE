using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Academic.Examination.Exams;

public partial class ExamAppService
{
	private const string LateExamEnrollmentMessage = "Marks and attendance are disabled because the student enrolled after the exam date.";

	private Task<IQueryable<StudentEnrollment>> GetLateExamEnrollmentsAsync(Exam exam, ExamSubject subject, Guid divisionId) =>
		LazyServiceProvider.LazyGetRequiredService<ExamEnrollmentEligibility>()
			.GetLateEnrollmentsAsync(exam, subject.ExamDate, divisionId);

	private async Task<IQueryable<Student>> GetMarkableStudentsQueryAsync(Exam exam, ExamSubject subject, Guid divisionId)
	{
		var (students, _) = await GetEligibleStudentsQueryAsync(exam, subject.SubjectId, divisionId);
		var lateEnrollments = await GetLateExamEnrollmentsAsync(exam, subject, divisionId);
		return students.Where(student => !lateEnrollments.Any(enrollment =>
			enrollment.StudentId == student.Id && enrollment.AcademicYearId == student.AcademicYearId));
	}
}
