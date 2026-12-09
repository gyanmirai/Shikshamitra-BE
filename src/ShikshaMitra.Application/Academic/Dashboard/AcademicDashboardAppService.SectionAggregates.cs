using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.QuestionBank;
using ShikshaMitra.Academic.QuestionPapers;
using ShikshaMitra.Academic.Examination.SeatAllocation;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Dashboard;

public partial class AcademicDashboardAppService
{
	private async Task<DashboardSectionSnapshot> ReadDashboardSectionAggregatesAsync(
		bool teacherScope, bool combinedDashboard, CombinedTeacherAllocations? combinedTeacher = null)
	{
		var teacherId = combinedTeacher?.TeacherId;
		if (teacherScope && combinedTeacher == null)
		{
			teacherId = await GetCurrentTeacherIdAsync();
		}

		var allocations = await _assignedSubjectRepository.GetQueryableAsync();
		if (combinedTeacher != null)
		{
			var allocationIds = combinedTeacher.Assignments.Select(assignment => assignment.Id).ToList();
			allocations = allocations.Where(assignment => allocationIds.Contains(assignment.Id));
		}
		else if (teacherScope)
		{
			allocations = teacherId.HasValue
				? allocations.Where(assignment => assignment.Teachers.Any(teacher => teacher.TeacherId == teacherId.Value))
				: allocations.Where(_ => false);
		}
		var standardIds = allocations.Select(assignment => assignment.StandardId);
		var subjectIds = allocations.Select(assignment => assignment.SubjectId);
		var divisions = await _divisionRepository.GetQueryableAsync();
		var subjects = await _subjectRepository.GetQueryableAsync();
		var exams = await _examRepository.GetQueryableAsync();
		var homeworks = await _homeworkRepository.GetQueryableAsync();
		var assignments = await _assignmentRepository.GetQueryableAsync();
		var questions = await _questionBankRepository.GetQueryableAsync();
		var papers = await _questionPaperRepository.GetQueryableAsync();
		if (teacherScope)
		{
			divisions = divisions.Where(division => standardIds.Contains(division.StandardId));
			subjects = subjects.Where(subject => subjectIds.Contains(subject.Id));
			exams = exams.Where(exam => standardIds.Contains(exam.StandardId));
			homeworks = homeworks.Where(homework => standardIds.Contains(homework.StandardId) && subjectIds.Contains(homework.SubjectId));
			assignments = assignments.Where(assignment => standardIds.Contains(assignment.StandardId) && subjectIds.Contains(assignment.SubjectId));
			questions = questions.Where(question => standardIds.Contains(question.StandardId) && subjectIds.Contains(question.SubjectId));
			papers = papers.Where(paper => standardIds.Contains(paper.StandardId) && subjectIds.Contains(paper.SubjectId));
		}
		var divisionIds = divisions.Select(division => division.Id);
		var timetables = await _timetableRepository.GetQueryableAsync();
		var submissions = await _submissionRepository.GetQueryableAsync();
		var results = await _examResultDetailRepository.GetQueryableAsync();
		if (teacherScope)
		{
			timetables = timetables.Where(timetable => divisionIds.Contains(timetable.DivisionId));
			var homeworkIds = homeworks.Select(homework => homework.Id);
			submissions = submissions.Where(submission => divisionIds.Contains(submission.DivisionId) &&
				(!submission.HomeworkAssignmentId.HasValue || homeworkIds.Contains(submission.HomeworkAssignmentId.Value)));
			results = results.Where(result => divisionIds.Contains(result.DivisionId));
		}

		var examCounts = await AsyncExecuter.ToListAsync(exams.GroupBy(exam => exam.Status)
			.Select(group => new { Status = group.Key, Count = group.Count() }));
		var timetableCounts = await AsyncExecuter.ToListAsync(timetables.GroupBy(timetable => timetable.Status)
			.Select(group => new { Status = group.Key, Count = group.Count() }));
		var submissionRows = await AsyncExecuter.ToListAsync(submissions.GroupBy(submission => submission.Status)
			.Select(group => new { Status = group.Key, Count = group.Count() }));
		var submissionCounts = submissionRows.ToDictionary(item => item.Status, item => item.Count);
		var pendingEvaluations = submissionCounts.GetValueOrDefault(SubmissionStatus.NeedsReview) +
			submissionCounts.GetValueOrDefault(SubmissionStatus.Submitted) + submissionCounts.GetValueOrDefault(SubmissionStatus.Late);
		var pendingTimetables = timetableCounts.Where(item => item.Status == TimetableStatus.Draft).Sum(item => item.Count);
		var pendingGradeEntries = examCounts.Where(item => item.Status == ExamStatus.Published).Sum(item => item.Count);

		// A missing employee keeps the legacy null-filter behavior for lesson and diary totals.
		var lessonPlans = await GetDashboardLessonPlanCountsAsync(teacherId);
		var diaries = await GetDashboardDiaryCountsAsync(teacherId);
		var questionCounts = await AsyncExecuter.ToListAsync(questions.GroupBy(question => question.Status)
			.Select(group => new DashboardQuestionCount(group.Key, group.Count())));
		var paperCounts = await AsyncExecuter.ToListAsync(papers.GroupBy(paper => new { paper.Status, paper.IsLocked })
			.Select(group => new DashboardPaperCount(group.Key.Status, group.Key.IsLocked, group.Count())));
		var seatingCounts = await GetDashboardSeatingCountsAsync();
		var calendarImpacts = await _calendarImpactRepository.CountAsync(impact => !impact.IsResolved);
		var students = await _studentRepository.GetQueryableAsync();
		var studentRows = await AsyncExecuter.ToListAsync(students.GroupBy(_ => 1)
			.Select(group => new DashboardStudentCounts(group.Count(),
				group.Count(student => student.StandardId.HasValue && student.DivisionId.HasValue))));
		var studentCounts = studentRows.SingleOrDefault();
		var allocationRows = await AsyncExecuter.ToListAsync(allocations.GroupBy(_ => 1)
			.Select(group => new
			{
				Count = group.Count(),
				Ready = group.Count(assignment => !combinedDashboard && assignment.Status != SubjectStatus.Archived &&
					assignment.Teachers.Any(teacher => teacher.TeacherType == SubjectTeacherType.Primary))
			}));
		var allocationCounts = allocationRows.SingleOrDefault();
		var readyAllocations = combinedDashboard
			? combinedTeacher?.ReadyCount ?? await CountCombinedReadyAllocationsAsync()
			: allocationCounts?.Ready ?? 0;
		var progress = await GetTenantDashboardProgressQueryAsync();
		var employees = await _employeeRepository.GetQueryableAsync();
		var rooms = await _roomRepository.GetQueryableAsync();
		var calendarSettings = await _calendarSettingRepository.GetQueryableAsync();
		var seatAllocations = await _seatAllocationRepository.GetQueryableAsync();
		var teacherCount = employees.Where(employee => employee.EmployeeGroup == EmployeeGroupType.Teaching)
			.GroupBy(_ => 1).Select(group => new { Kind = ReadinessCount.Teacher, Count = group.Count() });
		var subjectCount = subjects.GroupBy(_ => 1)
			.Select(group => new { Kind = ReadinessCount.Subject, Count = group.Count() });
		var divisionCount = divisions.GroupBy(_ => 1)
			.Select(group => new { Kind = ReadinessCount.Division, Count = group.Count() });
		var progressCount = progress.Where(item => item.Progress > 0).GroupBy(_ => 1)
			.Select(group => new { Kind = ReadinessCount.Progress, Count = group.Count() });
		var calendarSettingCount = calendarSettings.GroupBy(_ => 1)
			.Select(group => new { Kind = ReadinessCount.CalendarSetting, Count = group.Count() });
		var resultCount = results.Select(result => result.ExamId).Distinct().GroupBy(_ => 1)
			.Select(group => new { Kind = ReadinessCount.Result, Count = group.Count() });
		var roomCount = rooms.GroupBy(_ => 1)
			.Select(group => new { Kind = ReadinessCount.Room, Count = group.Count() });
		var seatAllocationCount = seatAllocations.GroupBy(_ => 1)
			.Select(group => new { Kind = ReadinessCount.SeatAllocation, Count = group.Count() });
		var readinessCounts = (await AsyncExecuter.ToListAsync(teacherCount.Concat(subjectCount).Concat(divisionCount)
			.Concat(progressCount).Concat(calendarSettingCount).Concat(resultCount).Concat(roomCount).Concat(seatAllocationCount)))
			.ToDictionary(row => row.Kind, row => row.Count);
		var metrics = new DashboardReadinessMetrics
		{
			StudentCount = studentCounts?.Total ?? 0,
			MappedStudentCount = studentCounts?.Mapped ?? 0,
			TeacherCount = readinessCounts.GetValueOrDefault(ReadinessCount.Teacher),
			SubjectCount = readinessCounts.GetValueOrDefault(ReadinessCount.Subject),
			AssignedSubjectCount = allocationCounts?.Count ?? 0,
			SubjectTeacherReadyCount = readyAllocations,
			DivisionCount = readinessCounts.GetValueOrDefault(ReadinessCount.Division),
			PublishedTimetableCount = timetableCounts.Where(item => item.Status == TimetableStatus.Published).Sum(item => item.Count),
			ActiveExamCount = examCounts.Sum(item => item.Count),
			ProgressTrackedCount = readinessCounts.GetValueOrDefault(ReadinessCount.Progress),
			PublishedTaskCount = await AsyncExecuter.CountAsync(homeworks.Where(homework =>
				homework.Status == HomeworkStatus.Published || homework.IsPublished ||
				(!combinedDashboard && homework.DivisionSchedules.Any(schedule => schedule.IsPublished)))) +
				await AsyncExecuter.CountAsync(assignments.Where(assignment =>
					assignment.Status == AssignmentStatus.Published ||
					(!combinedDashboard && assignment.DivisionSchedules.Any(schedule => schedule.IsPublished)))),
			CalendarSettingsCount = readinessCounts.GetValueOrDefault(ReadinessCount.CalendarSetting),
			ApprovedQuestionCount = questionCounts.Where(item => item.Status == QuestionStatus.Approved).Sum(item => item.Count),
			PublishedOrLockedPaperCount = paperCounts.Where(item => item.Status == QuestionPaperStatus.Published ||
				item.Status == QuestionPaperStatus.Locked || item.IsLocked).Sum(item => item.Count),
			SubmittedDiaryCount = diaries.Where(item => item.Status == TeacherDiaryStatus.Submitted).Sum(item => item.Count),
			ActiveLessonPlanCount = lessonPlans.Where(item => item.Status == LessonPlanStatus.Submitted ||
				item.Status == LessonPlanStatus.Approved || item.Status == LessonPlanStatus.NeedsChanges).Sum(item => item.Count),
			ResultReadyExamCount = readinessCounts.GetValueOrDefault(ReadinessCount.Result),
			RoomCount = readinessCounts.GetValueOrDefault(ReadinessCount.Room),
			CompleteSeatingPlanCount = seatingCounts.Where(item => item.Status == SeatingPlanStatus.Completed ||
				item.Status == SeatingPlanStatus.Published || item.IsLocked).Sum(item => item.Count),
			SeatAllocationCount = readinessCounts.GetValueOrDefault(ReadinessCount.SeatAllocation)
		};

		return new DashboardSectionSnapshot
		{
			ReadinessItems = BuildReadinessItems(metrics),
			ActionCenterItems = BuildActionCenterItems(pendingTimetables, pendingGradeEntries, pendingEvaluations,
				lessonPlans, diaries, paperCounts, seatingCounts, calendarImpacts),
			DataHealthItems = BuildDataHealthItems(metrics.SubjectCount == 0 || metrics.DivisionCount == 0 || metrics.AssignedSubjectCount == 0,
				pendingTimetables > 0, lessonPlans, diaries, questionCounts, paperCounts, seatingCounts, calendarImpacts),
			PendingEvaluations = pendingEvaluations,
			PendingGradeEntries = pendingGradeEntries,
			UpcomingExams = examCounts.Where(item => item.Status == ExamStatus.Pending).Sum(item => item.Count),
			ReviewedSubmissions = submissionCounts.GetValueOrDefault(SubmissionStatus.Reviewed),
			PendingSubmissions = submissionCounts.GetValueOrDefault(SubmissionStatus.NeedsReview) + submissionCounts.GetValueOrDefault(SubmissionStatus.Submitted),
			TotalSubmissions = submissionCounts.Values.Sum()
		};
	}

	private enum ReadinessCount { Teacher, Subject, Division, Progress, CalendarSetting, Result, Room, SeatAllocation }

	private async Task<int> CountCombinedReadyAllocationsAsync()
	{
		// The combined dashboard counts teacher links already loaded in its unit of work.
		var candidates = await _assignedSubjectRepository.GetListAsync(assignment =>
			assignment.Status != SubjectStatus.Archived &&
			assignment.Teachers.Any(teacher => teacher.TeacherType == SubjectTeacherType.Primary), includeDetails: false);
		return candidates.Count(assignment => assignment.Teachers.Any(teacher => teacher.TeacherType == SubjectTeacherType.Primary));
	}

	private sealed class DashboardSectionSnapshot
	{
		public List<AcademicDashboardReadinessItemDto> ReadinessItems { get; init; } = [];
		public List<AcademicDashboardActionCenterItemDto> ActionCenterItems { get; init; } = [];
		public List<AcademicDashboardDataHealthItemDto> DataHealthItems { get; init; } = [];
		public int PendingEvaluations { get; init; }
		public int PendingGradeEntries { get; init; }
		public int UpcomingExams { get; init; }
		public int ReviewedSubmissions { get; init; }
		public int PendingSubmissions { get; init; }
		public int TotalSubmissions { get; init; }
	}
}
