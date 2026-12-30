using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using ClassTeacherEntity = ShikshaMitra.Academic.ClassTeacher.ClassTeacher;

namespace ShikshaMitra.Academic.Dashboard;

[RemoteService(false)]
public class AcademicInsightsTeachingReader(IRepository<ClassTeacherEntity, Guid> classTeachers,
	IRepository<AssignedSubject, Guid> subjects, IRepository<ChapterProgress, Guid> progress,
	IRepository<AssignedSubjectChapter, Guid> chapters, IRepository<LessonPlan, Guid> lessons,
	IRepository<Timetable.Timetables.Timetable, Guid> timetables, IRepository<Exam, Guid> exams,
	IRepository<Employee, Guid> employees, IRepository<Standard, Guid> standards) : ApplicationService
{
	public static int ToDayOfWeek(int sourceDay) => (sourceDay + 1) % 7;
	public async Task<AcademicInsightSectionDto> ClassroomsAsync(AcademicInsightsContext c)
	{
		var ids = c.DivisionIds;
		var mapped = await ReadMappedDivisionIdsAsync(c);
		return new() { Key = "classrooms", Status = ids.Length == 0 ? "empty" : "ready", Summary = "Active class teacher mappings. Metrics cover the full selected scope; the chart shows up to 120 divisions.",
			Metrics = [new("divisions", "Divisions", ids.Length), new("mapped", "Mapped divisions", mapped.Count)],
			Series = [new("class-mapping", c.Divisions.OrderBy(x => x.Label).Take(120).Select(x => new AcademicInsightPointDto(x.Id.ToString(), x.Label,
				mapped.Contains(x.Id) ? 1 : 0, Status: mapped.Contains(x.Id) ? "mapped" : "unmapped")).ToList())] };
	}
	internal async Task<HashSet<Guid>> ReadMappedDivisionIdsAsync(AcademicInsightsContext c) =>
		(await AsyncExecuter.ToListAsync(AcademicInsightsClassTeacherQuery.ForContext(await classTeachers.GetQueryableAsync(), c)
			.Select(x => x.DivisionId).Distinct())).ToHashSet();

	public async Task<AcademicInsightSectionDto> CurriculumAsync(AcademicInsightsContext c)
	{
		var query = await ReadScopedProgressAsync(c);
		var rows = await AsyncExecuter.ToListAsync(query.GroupBy(x => new { x.SubjectId, x.SubjectCode }).Select(g => new { g.Key.SubjectId, g.Key.SubjectCode, Average = g.Average(x => (double)x.Progress), Count = g.Count() }));
		return new() { Key = "curriculum", Status = rows.Count == 0 ? "empty" : "ready", Summary = "Recorded chapter progress only. Metrics cover all records; the chart shows up to 30 subjects. No planned target is inferred.",
			Metrics = [new("recorded-progress", "Average recorded progress", rows.Count == 0 ? null : rows.Sum(x => x.Average * x.Count) / rows.Sum(x => x.Count), "%")],
			Series = [new("recorded-progress", rows.OrderBy(x => x.SubjectCode).Take(30).Select(x => new AcademicInsightPointDto(x.SubjectId.ToString(), x.SubjectCode, Math.Round(x.Average, 1))).ToList())] };
	}

	internal async Task<Dictionary<Guid, (double Average, int Count)>> ReadProgressByDivisionAsync(AcademicInsightsContext c)
	{
		var rows = await AsyncExecuter.ToListAsync((await ReadScopedProgressAsync(c)).GroupBy(x => x.DivisionId)
			.Select(g => new { DivisionId = g.Key, Average = g.Average(x => (double)x.Progress), Count = g.Count() }));
		return rows.ToDictionary(row => row.DivisionId, row => (row.Average, row.Count));
	}

	private sealed class ScopedProgress
	{
		public Guid DivisionId { get; init; }
		public Guid SubjectId { get; init; }
		public string SubjectCode { get; init; } = "";
		public int Progress { get; init; }
	}

	private async Task<IQueryable<ScopedProgress>> ReadScopedProgressAsync(AcademicInsightsContext c)
	{
		var divisions = c.DivisionIds; var standards = c.StandardIds;
		var progressQuery = await progress.GetQueryableAsync();
		var latestIds = LatestProgressIds(progressQuery.Where(x => Enumerable.Contains(divisions, x.DivisionId)));
		return from p in progressQuery
			join chapter in await chapters.GetQueryableAsync() on p.ChapterId equals chapter.Id
			join subject in await subjects.GetQueryableAsync() on chapter.AssignedSubjectId equals subject.Id
			where chapter.TenantId == c.TenantId && subject.TenantId == c.TenantId && latestIds.Contains(p.Id) && Enumerable.Contains(standards, subject.StandardId)
			select new ScopedProgress { DivisionId = p.DivisionId, SubjectId = subject.Id, SubjectCode = subject.SubjectCode, Progress = p.Progress };
	}
	internal static IQueryable<Guid> LatestProgressIds(IQueryable<ChapterProgress> query) => query.GroupBy(x => new { x.ChapterId, x.DivisionId })
		.Select(g => g.OrderByDescending(x => x.CreationTime).ThenByDescending(x => x.Id).Select(x => x.Id).First());
	public async Task<AcademicInsightSectionDto> LessonsAsync(AcademicInsightsContext c)
	{
		var query = await ReadScopedLessonPlansAsync(c);
		var rows = await AsyncExecuter.ToListAsync(query.GroupBy(x => x.Status).Select(g => new { Status = g.Key, Count = g.Count() }));
		return new() { Key = "lesson", Status = rows.Count == 0 ? "empty" : "ready", Summary = "Lesson plan review states for your own/reporting teachers and exact active class teacher assignments within the selected scope.",
			Series = [new("status", rows.Select(x => new AcademicInsightPointDto(x.Status.ToString(), x.Status.ToString(), x.Count)).ToList())],
			Metrics = [new("plans", "Lesson plans", rows.Sum(x => x.Count))] };
	}

	internal async Task<AcademicInsightOverdueLessonPlansDto> CountOverdueLessonPlansAsync(AcademicInsightsContext context, DateTime now)
	{
		var overdue = await ReadOverdueLessonPlansAsync(context, now);
		var classes = await AsyncExecuter.ToListAsync(
			from plan in overdue
			join standard in await standards.GetQueryableAsync() on plan.StandardId equals standard.Id
			where standard.TenantId == context.TenantId
			group plan by new { standard.Id, standard.Name } into classPlans
			orderby classPlans.Key.Name, classPlans.Key.Id
			select new AcademicInsightOverdueLessonPlanClassDto(classPlans.Key.Id, classPlans.Key.Name, classPlans.Count()));
		return new(classes.Sum(row => row.Count), classes);
	}

	internal async Task<IQueryable<LessonPlan>> ReadOverdueLessonPlansAsync(AcademicInsightsContext context, DateTime now)
	{
		var today = EffectiveTimetableDay.At(EffectiveTimetableDay.SchoolDate(now), TimeOnly.MinValue).UtcDateTime;
		return (await ReadScopedLessonPlansAsync(context)).Where(plan => plan.PlannedDate < today &&
			(plan.Status == LessonPlanStatus.Draft || plan.Status == LessonPlanStatus.NeedsChanges));
	}

	internal async Task<Dictionary<Guid, (int Saved, int Overdue)>> ReadPlanCountsByDivisionAsync(AcademicInsightsContext context, DateTime now)
	{
		var today = EffectiveTimetableDay.At(EffectiveTimetableDay.SchoolDate(now), TimeOnly.MinValue).UtcDateTime;
		var rows = await AsyncExecuter.ToListAsync((await ReadScopedLessonPlansAsync(context)).GroupBy(x => x.DivisionId)
			.Select(g => new { DivisionId = g.Key, Saved = g.Count(), Overdue = g.Count(x => x.PlannedDate < today &&
				(x.Status == LessonPlanStatus.Draft || x.Status == LessonPlanStatus.NeedsChanges)) }));
		return rows.ToDictionary(row => row.DivisionId, row => (row.Saved, row.Overdue));
	}

	internal async Task<IQueryable<LessonPlan>> ReadScopedLessonPlansAsync(AcademicInsightsContext c)
	{
		var ids = c.DivisionIds;
		var query = (await lessons.GetQueryableAsync()).Where(x => x.TenantId == c.TenantId && x.AcademicYearId == c.Input.AcademicYearId && Enumerable.Contains(ids, x.DivisionId));
		if (c.Input.StandardId is { } standardId)
			query = query.Where(plan => plan.StandardId == standardId);

		if (!c.Scope.IsAdmin)
		{
			var ownEmployees = (await employees.GetQueryableAsync()).Where(x => x.TenantId == c.TenantId && x.UserId == CurrentUser.Id).Select(x => x.Id);
			var classDivisions = await AsyncExecuter.ToArrayAsync(AcademicInsightsClassTeacherQuery.ForContext(await classTeachers.GetQueryableAsync(), c)
				.Where(x => ownEmployees.Contains(x.TeacherId)).Select(x => x.DivisionId).Distinct());
			query = await LazyServiceProvider.LazyGetRequiredService<LessonPlanAppService>()
				.ApplyInsightsOwnerScopeAsync(query, c.Scope.IsAdmin, classDivisions);
		}
		return query;
	}
	public async Task<AcademicInsightSectionDto> TimetableAsync(AcademicInsightsContext c)
	{
		var query = await ReadScopedTimetablesAsync(c);
		var count = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.SelectMany(x => x.Slots).GroupBy(x => new { x.Day, x.Sequence }).Select(g => new { g.Key.Day, g.Key.Sequence, Count = g.Count() }));
		return new() { Key = "timetable", Status = count == 0 ? "empty" : "ready", Summary = "Scheduled periods across assigned divisions; cells count slots, not timetable conflicts.",
			Metrics = [new("timetables", "Timetables", count)], Series = [new("periods", rows.OrderBy(x => x.Day).ThenBy(x => x.Sequence).Select(x =>
				new AcademicInsightPointDto($"{x.Day}:{x.Sequence}", $"{x.Day} / {x.Sequence}", x.Count, ToDayOfWeek((int)x.Day), x.Sequence)).ToList())] };
	}
	internal async Task<(Dictionary<Guid, int> Saved, Dictionary<Guid, int> Entries)> ReadTimetableCountsByDivisionAsync(AcademicInsightsContext c)
	{
		var query = await ReadScopedTimetablesAsync(c);
		var saved = await AsyncExecuter.ToListAsync(query.GroupBy(x => x.DivisionId)
			.Select(g => new { DivisionId = g.Key, Count = g.Count() }));
		var entries = await AsyncExecuter.ToListAsync(query.SelectMany(x => x.Slots, (timetable, slot) => timetable.DivisionId)
			.GroupBy(division => division).Select(g => new { DivisionId = g.Key, Count = g.Count() }));
		return (saved.ToDictionary(row => row.DivisionId, row => row.Count),
			entries.ToDictionary(row => row.DivisionId, row => row.Count));
	}

	private async Task<IQueryable<Timetable.Timetables.Timetable>> ReadScopedTimetablesAsync(AcademicInsightsContext c)
	{
		var ids = c.DivisionIds; var standards = c.StandardIds;
		return (await timetables.GetQueryableAsync()).Where(x => x.TenantId == c.TenantId &&
			Enumerable.Contains(ids, x.DivisionId) && Enumerable.Contains(standards, x.StandardId));
	}

	public async Task<AcademicInsightSectionDto> ExamsAsync(AcademicInsightsContext c)
	{
		var standards = c.StandardIds; var divisions = c.DivisionIds;
		var rows = await AsyncExecuter.ToListAsync((await exams.GetQueryableAsync()).Where(x => x.TenantId == c.TenantId && Enumerable.Contains(standards, x.StandardId) &&
			x.ExamDivisions.Any(d => Enumerable.Contains(divisions, d.DivisionId))).GroupBy(x => x.Status).Select(g => new { Status = g.Key, Count = g.Count() }));
		return new() { Key = "exams", Status = rows.Count == 0 ? "empty" : "ready", Summary = "Exam stages for assigned classes and divisions.",
			Metrics = [new("exams", "Exams", rows.Sum(x => x.Count))], Series = [new("stages", rows.Select(x => new AcademicInsightPointDto(x.Status.ToString(), x.Status.ToString(), x.Count)).ToList())] };
	}
}
