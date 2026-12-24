using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public sealed class LearningTaskEnrollmentEligibility(
	IRepository<StudentEnrollment, Guid> enrollments,
	IRepository<StudentOnboardingCase, Guid> onboardingCases,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public const string LateJoinerReason = "Joined after this task was assigned";

	public static DateTime AssignedDate(HomeworkAssignmentEntity task, Guid divisionId)
	{
		var schedule = task.DivisionSchedules.FirstOrDefault(row => row.DivisionId == divisionId);
		return schedule?.PublishedAt ?? schedule?.PublishDate ?? task.CreationTime;
	}

	public static DateTime AssignedDate(AssignmentEntity task, Guid divisionId)
	{
		var schedule = task.DivisionSchedules.FirstOrDefault(row => row.DivisionId == divisionId);
		return schedule?.PublishedAt ?? schedule?.PublishDate ?? task.CreationTime;
	}

	public async Task<HashSet<Guid>> GetLateStudentIdsAsync(Guid? academicYearId, Guid divisionId,
		DateTime assignedAt, Guid[]? studentIds = null)
	{
		var day = LearningTaskScheduleTimestamp.ToSchoolDate(assignedAt);
		var nextDayUtc = day.AddDays(1).AddMinutes(-330);
		var candidates = (await QueryEnrollmentStartsAsync()).Where(row => row.DivisionId == divisionId &&
			(!academicYearId.HasValue || row.AcademicYearId == academicYearId.Value));
		if (studentIds != null)
			candidates = candidates.Where(row => Enumerable.Contains(studentIds, row.StudentId));
		var late = candidates.Where(row => row.EffectiveDate.HasValue
			? row.EffectiveDate.Value > day
			: row.OnboardedAt.HasValue && row.OnboardedAt.Value >= nextDayUtc);
		return (await queries.ToListAsync(late.Select(row => row.StudentId))).ToHashSet();
	}

	public async Task<IQueryable<EnrollmentStart>> QueryEnrollmentStartsAsync()
	{
		var cases = await onboardingCases.GetQueryableAsync();
		var source = (await enrollments.GetQueryableAsync()).Where(row => row.IsActive && row.DivisionId.HasValue);
		return source.Select(row => new EnrollmentStart
		{
			StudentId = row.StudentId, AcademicYearId = row.AcademicYearId, DivisionId = row.DivisionId!.Value,
			EffectiveDate = row.AdmissionEffectiveDate ?? row.AttendanceStartDate,
			OnboardedAt = cases.Any(onboarding => onboarding.Id == row.OnboardingCaseId && !onboarding.IsHistoricalBackfill)
				? row.CreationTime : (DateTime?)null
		});
	}

	public async Task<List<EnrollmentStart>> GetEnrollmentStartsAsync(Guid[] divisionIds) =>
		await queries.ToListAsync((await QueryEnrollmentStartsAsync()).Where(row => Enumerable.Contains(divisionIds, row.DivisionId)));

	public sealed class EnrollmentStart
	{
		public Guid StudentId { get; init; }
		public Guid AcademicYearId { get; init; }
		public Guid DivisionId { get; init; }
		public DateTime? EffectiveDate { get; init; }
		public DateTime? OnboardedAt { get; init; }

		public bool JoinedAfter(DateTime assignedAt)
		{
			var day = LearningTaskScheduleTimestamp.ToSchoolDate(assignedAt);
			return EffectiveDate.HasValue ? EffectiveDate.Value.Date > day :
				OnboardedAt.HasValue && LearningTaskScheduleTimestamp.ToSchoolDate(OnboardedAt.Value) > day;
		}
	}

	public async Task EnsureEligibleAsync(Guid? academicYearId, Guid divisionId, DateTime assignedAt, Guid studentId)
	{
		if ((await GetLateStudentIdsAsync(academicYearId, divisionId, assignedAt, [studentId])).Contains(studentId))
			throw new BusinessException(HomeworkAssignmentErrorCodes.StudentJoinedAfterAssignment);
	}
}
