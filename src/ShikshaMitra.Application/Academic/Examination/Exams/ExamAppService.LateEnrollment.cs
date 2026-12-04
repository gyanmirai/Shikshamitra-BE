using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Examination.Exams;

public partial class ExamAppService
{
	private const string LateExamEnrollmentMessage = "Marks and attendance are disabled because the student enrolled after the exam date.";

	private async Task<IQueryable<StudentEnrollment>> GetLateExamEnrollmentsAsync(Exam exam, ExamSubject subject, Guid divisionId)
	{
		var tenantId = CurrentTenant.Id;
		var enrollments = (await studentEnrollmentRepository.GetQueryableAsync()).Where(enrollment =>
			enrollment.TenantId == tenantId && enrollment.IsActive &&
			enrollment.StandardId == exam.StandardId && enrollment.DivisionId == divisionId);
		if (!subject.ExamDate.HasValue) return enrollments.Where(_ => false);

		var examDate = subject.ExamDate.Value.Date;
		var nextSchoolDayUtc = ExamScheduleStatusResolver.ToScheduledInstant(examDate.AddDays(1), examDate).UtcDateTime;
		var onboardingCases = await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentOnboardingCase, Guid>>()
			.GetQueryableAsync();

		return enrollments.Where(enrollment => enrollment.AttendanceStartDate.HasValue
			? enrollment.AttendanceStartDate.Value > examDate
			: enrollment.CreationTime >= nextSchoolDayUtc && onboardingCases.Any(onboarding =>
				onboarding.Id == enrollment.OnboardingCaseId && onboarding.TenantId == tenantId &&
				!onboarding.IsHistoricalBackfill));
	}

	private async Task<IQueryable<Student>> GetMarkableStudentsQueryAsync(Exam exam, ExamSubject subject, Guid divisionId)
	{
		var (students, _) = await GetEligibleStudentsQueryAsync(exam, subject.SubjectId, divisionId);
		var lateEnrollments = await GetLateExamEnrollmentsAsync(exam, subject, divisionId);
		return students.Where(student => !lateEnrollments.Any(enrollment =>
			enrollment.StudentId == student.Id && enrollment.AcademicYearId == student.AcademicYearId));
	}
}
