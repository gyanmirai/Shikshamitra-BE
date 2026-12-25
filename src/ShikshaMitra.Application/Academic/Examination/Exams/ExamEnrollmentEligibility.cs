using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Academic.Examination.Exams;

public class ExamEnrollmentEligibility(
    IRepository<StudentEnrollment, Guid> enrollments,
    IRepository<StudentOnboardingCase, Guid> onboardingCases,
    ICurrentTenant currentTenant,
    IAsyncQueryableExecuter queries) : ITransientDependency
{
    public async Task<IQueryable<StudentEnrollment>> GetLateEnrollmentsAsync(
        Exam exam, DateTime? examDate, Guid divisionId)
    {
        var tenantId = currentTenant.Id;
        var candidates = (await enrollments.GetQueryableAsync()).Where(enrollment =>
            enrollment.TenantId == tenantId && enrollment.IsActive &&
            enrollment.StandardId == exam.StandardId && enrollment.DivisionId == divisionId);
        if (!examDate.HasValue)
            return candidates.Where(_ => false);

        var cases = await onboardingCases.GetQueryableAsync();
        return FilterLateEnrollments(candidates, cases, tenantId, examDate.Value.Date);
    }

    public async Task RemoveLatePapersAsync(Exam exam, Guid divisionId,
        IReadOnlyDictionary<Guid, Guid?> academicYearByStudent,
        Dictionary<Guid, HashSet<Guid>> applicableSubjects)
    {
        var papersByDate = exam.ExamSubjects.Where(paper => paper.ExamDate.HasValue)
            .ToLookup(paper => paper.ExamDate!.Value.Date, paper => paper.SubjectId);
        if (papersByDate.Count == 0 || academicYearByStudent.Count == 0)
            return;

        var earliest = papersByDate.Min(group => group.Key);
        var studentIds = academicYearByStudent.Keys.ToArray();
        var late = await GetLateEnrollmentsAsync(exam, earliest, divisionId);
        var affected = await queries.ToListAsync(late
            .Where(enrollment => Enumerable.Contains(studentIds, enrollment.StudentId))
            .Select(enrollment => new
            {
                enrollment.StudentId, enrollment.AcademicYearId,
                enrollment.AttendanceStartDate, enrollment.CreationTime
            }));

        foreach (var enrollment in affected)
        {
            if (academicYearByStudent[enrollment.StudentId] != enrollment.AcademicYearId ||
                !applicableSubjects.TryGetValue(enrollment.StudentId, out var subjects))
                continue;

            var start = enrollment.AttendanceStartDate ??
                ExamScheduleStatusResolver.GetInstitutionNow(enrollment.CreationTime);
            foreach (var group in papersByDate.Where(group => group.Key < start.Date))
                subjects.ExceptWith(group);
        }
    }

    private static IQueryable<StudentEnrollment> FilterLateEnrollments(
        IQueryable<StudentEnrollment> candidates, IQueryable<StudentOnboardingCase> cases,
        Guid? tenantId, DateTime examDate)
    {
        var nextSchoolDayUtc = ExamScheduleStatusResolver.ToScheduledInstant(examDate.AddDays(1), examDate).UtcDateTime;
        return candidates.Where(enrollment => enrollment.AttendanceStartDate.HasValue
            ? enrollment.AttendanceStartDate.Value > examDate
            : enrollment.CreationTime >= nextSchoolDayUtc && cases.Any(onboarding =>
                onboarding.Id == enrollment.OnboardingCaseId && onboarding.TenantId == tenantId &&
                !onboarding.IsHistoricalBackfill));
    }
}
