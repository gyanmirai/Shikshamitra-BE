using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Academic.Curriculum;

internal static class ChapterPlanningProgressReader
{
	public static async Task<(IReadOnlyDictionary<Guid, int> LessonPlanCounts, IReadOnlyDictionary<Guid, int> Progress, IReadOnlyDictionary<Guid, int> ActualProgress, IReadOnlyDictionary<Guid, int> ApprovedPlannedProgress)> ReadAsync(
		IRepository<LessonPlan, Guid> lessonPlanRepository,
		IRepository<TeacherDiary, Guid> teacherDiaryRepository,
		IAsyncQueryableExecuter asyncExecuter,
		Guid standardId, Guid[] subjectIds, Guid[] chapterIds, Guid? divisionId, Guid? academicYearId = null)
	{
		var progressSnapshots = new List<ChapterProgressSnapshot>();
		var approvedPlanSnapshots = new List<ChapterProgressSnapshot>();

		var lessonPlans = await asyncExecuter.ToListAsync((await lessonPlanRepository.GetQueryableAsync()).Where(lp =>
			lp.StandardId == standardId &&
			Enumerable.Contains(subjectIds, lp.SubjectId) &&
			Enumerable.Contains(chapterIds, lp.ChapterId) &&
			(!divisionId.HasValue || lp.DivisionId == divisionId.Value) &&
			(!academicYearId.HasValue || lp.AcademicYearId == academicYearId.Value) &&
			lp.Status != LessonPlanStatus.Rejected).Select(plan => new
			{ plan.Id, plan.ChapterId, plan.DivisionId, plan.PlannedDate, plan.CreationTime, plan.PlannedCompletionPercentage, plan.Status }));
		foreach (var lessonPlan in lessonPlans)
		{
			var snapshot = new ChapterProgressSnapshot(
				lessonPlan.ChapterId,
				lessonPlan.DivisionId,
				lessonPlan.PlannedDate,
				lessonPlan.CreationTime,
				lessonPlan.PlannedCompletionPercentage,
				IsActual: false);
			progressSnapshots.Add(snapshot);
			if (lessonPlan.Status == LessonPlanStatus.Approved)
				approvedPlanSnapshots.Add(snapshot);
		}

		if (lessonPlans.Count > 0)
		{
			var lessonPlanIds = lessonPlans.Select(plan => plan.Id).ToList();
			var submittedDiaries = await asyncExecuter.ToListAsync((await teacherDiaryRepository.GetQueryableAsync()).Where(diary =>
				Enumerable.Contains(lessonPlanIds, diary.LessonPlanId) &&
				diary.Status == TeacherDiaryStatus.Submitted).Select(diary => new
				{ diary.LessonPlanId, diary.CreationTime, diary.ActualDate, diary.LastModificationTime, diary.SubmittedAt, diary.ActualCompletionPercentage }));
			var diaryByLessonPlan = submittedDiaries
				.GroupBy(diary => diary.LessonPlanId)
				.ToDictionary(group => group.Key, group => group.OrderByDescending(diary => diary.CreationTime).First());
			var lessonPlanById = lessonPlans.ToDictionary(lessonPlan => lessonPlan.Id);
			foreach (var diary in diaryByLessonPlan.Values)
			{
				var lessonPlan = lessonPlanById[diary.LessonPlanId];
				var snapshot = new ChapterProgressSnapshot(
					lessonPlan.ChapterId,
					lessonPlan.DivisionId,
					diary.ActualDate,
					diary.LastModificationTime ?? diary.SubmittedAt ?? diary.CreationTime,
					diary.ActualCompletionPercentage,
					IsActual: true);
				progressSnapshots.Add(snapshot);
			}
		}
		return (lessonPlans.GroupBy(plan => plan.ChapterId).ToDictionary(group => group.Key, group => group.Count()),
			ChapterProgressCalculator.Calculate(progressSnapshots),
			ChapterProgressCalculator.Calculate(progressSnapshots.Where(snapshot => snapshot.IsActual)),
			ChapterProgressCalculator.Calculate(approvedPlanSnapshots));
	}
}
