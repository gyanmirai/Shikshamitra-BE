using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Timetable.Settings.WeeklyLectureSlots;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Common;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Curriculum;

public partial class SubjectAssignmentAppService
{
	public async Task<List<CoreElectiveSubjectResponseDto>> GetCoreElectiveSubjectsAsync(Guid academicMediumId)
	{
		try
		{
			var coreSubjects = await subjectRepository.GetListAsync(s =>
				s.EducationMediumId == academicMediumId && s.Status == SubjectMasterStatus.Active
			);
			var electiveGroups = await electiveGroupRepository.GetListAsync(eg =>
				eg.AcademicMediumId == academicMediumId && eg.Status == SubjectMasterStatus.Active
			);

			var result = new List<CoreElectiveSubjectResponseDto>();
			foreach (var coreSubject in coreSubjects)
			{
				var subjectDto = new CoreElectiveSubjectResponseDto
				{
					Id = coreSubject.Id,
					Name = coreSubject.Name,
					SubjectType = SubjectType.Core,
					Color = coreSubject.Color,
				};
				result.Add(subjectDto);

			}

			foreach (var electiveGroup in electiveGroups)
			{
				var subjectDto = new CoreElectiveSubjectResponseDto
				{
					Id = electiveGroup.Id,
					Name = electiveGroup.Name,
					SubjectType = SubjectType.Elective,
					Color = electiveGroup.Color,
					Subjects = electiveGroup.Subjects
						.Where(es => es.Subject.Status == SubjectMasterStatus.Active)
						.Select(es => new CoreElectiveSubjectDetailDto
						{
							Id = es.SubjectId,
							Name = es.Subject.Name,
							Color = es.Subject.Color,
						}).ToList()
				};
				result.Add(subjectDto);
			}
			return result;
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to retrieve core and elective subjects");
			throw new UserFriendlyException("Failed to retrieve subjects. Please try again later.");
		}
	}

	// ── New world-class endpoints ──────────────────────────────────────

	public async Task<SetupHealthDto> GetSetupHealthAsync(Guid assignmentId)
	{
		var query = await assignmentRepository.WithDetailsAsync(a => a.Teachers, a => a.Documents, a => a.Chapters, a => a.Subject);
		var assignment = await AsyncExecuter.FirstOrDefaultAsync(
			query.Where(a => a.Id == assignmentId)
		) ?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(AssignedSubject), assignmentId);

		var metrics = await BuildSubjectAssignmentReadMetricsAsync(new List<AssignedSubject> { assignment }, assignment.StandardId);
		var readMetrics = GetReadMetrics(metrics, assignment);

		var missing = new List<string>();
		if (string.IsNullOrWhiteSpace(assignment.SubjectCode)) missing.Add("Subject code is missing");
		if (!assignment.Teachers.Any(t => t.TeacherType == SubjectTeacherType.Primary)) missing.Add("Primary teacher is not assigned");
		if (string.IsNullOrWhiteSpace(assignment.LearningGoals)) missing.Add("Learning goals are missing");
		if (string.IsNullOrWhiteSpace(assignment.Description)) missing.Add("Description is missing");
		if (assignment.Chapters.Count == 0) missing.Add("No syllabus chapters added");
		else if (assignment.Chapters.Count < 3) missing.Add("Add at least 3 chapters for a complete syllabus");
		if (readMetrics.WeeklyPeriods == 0) missing.Add("Weekly periods not set");
		if (assignment.Documents.Count == 0) missing.Add("No documents attached");

		return new SetupHealthDto
		{
			AssignedSubjectId = assignment.Id,
			SubjectName = assignment.Subject?.Name,
			HealthScore = readMetrics.SetupHealthScore,
			MissingItems = missing
		};
	}

	public async Task<PublishReadinessDto> GetPublishReadinessAsync(Guid classId)
	{
		var query = await assignmentRepository.WithDetailsAsync(a => a.Teachers, a => a.Documents, a => a.Chapters, a => a.Subject);
		var assignments = await AsyncExecuter.ToListAsync(query.Where(a => a.StandardId == classId));

		var readMetrics = await BuildSubjectAssignmentReadMetricsAsync(assignments, classId);

		var issues = new List<PublishReadinessIssueDto>();
		foreach (var a in assignments)
		{

			if (!a.Teachers.Any(t => t.TeacherType == SubjectTeacherType.Primary))
			{
				issues.Add(new PublishReadinessIssueDto
				{
					SubjectId = a.Id,
					SubjectName = a.Subject?.Name,
					Severity = "Warning",
					Message = "Primary teacher is missing."
				});
			}

			if (string.IsNullOrWhiteSpace(a.LearningGoals))
			{
				issues.Add(new PublishReadinessIssueDto
				{
					SubjectId = a.Id,
					SubjectName = a.Subject?.Name,
					Severity = "Info",
					Message = "Learning goals are missing."
				});
			}

			if (a.Chapters.Count == 0)
			{
				issues.Add(new PublishReadinessIssueDto
				{
					SubjectId = a.Id,
					SubjectName = a.Subject?.Name,
					Severity = "Info",
					Message = "No syllabus chapters added."
				});
			}
		}

		var subjectsWithIssues = issues.DistinctBy(i => i.SubjectId).Count();
		var overallHealth = assignments.Count > 0
			? (int) assignments.Average(a => GetReadMetrics(readMetrics, a).SetupHealthScore)
			: 0;

		return new PublishReadinessDto
		{
			OverallHealth = overallHealth,
			ReadyToPublish = assignments.Count - subjectsWithIssues,
			NeedsAttention = subjectsWithIssues,
			Issues = issues
		};
	}

	public async Task<TeacherWorkloadDto> GetTeacherWorkloadAsync(Guid teacherId)
	{
		const int MaxAllowedWeeklyPeriods = 28;

		var teacherUser = await userRepository.FindAsync(teacherId)
			?? throw new UserFriendlyException("Teacher not found.");

		var query = await assignmentRepository.GetQueryableAsync();
		var assignedSubjects = await AsyncExecuter.ToListAsync(
			query.Where(a => a.Teachers.Any(t => t.TeacherId == teacherId && t.TeacherType == SubjectTeacherType.Primary))
				.OrderBy(a => a.Id)
				.Select(a => new TeacherSubjectSummaryDto
				{
					AssignedSubjectId = a.Id,
					SubjectName = a.Subject != null ? a.Subject.Name : null,
					ClassName = a.Standard != null ? a.Standard.Name : null,
					WeeklyPeriods = a.WeeklyPeriods
				})
		);

		var totalPeriods = assignedSubjects.Sum(a => a.WeeklyPeriods);
		var loadStatus = totalPeriods switch
		{
			<= 20 => "Balanced",
			<= MaxAllowedWeeklyPeriods => "High",
			_ => "Overloaded"
		};

		return new TeacherWorkloadDto
		{
			TeacherId = teacherId,
			TeacherName = $"{teacherUser.Name} {teacherUser.Surname}".Trim(),
			CurrentSubjectsCount = assignedSubjects.Count,
			CurrentWeeklyPeriods = totalPeriods,
			MaxAllowedWeeklyPeriods = MaxAllowedWeeklyPeriods,
			LoadStatus = loadStatus,
			AssignedSubjects = assignedSubjects
		};
	}

	public async Task<SubjectKpiDto> GetKpiAsync(Guid classId)
	{
		var query = await assignmentRepository.GetQueryableAsync();
		var summary = await AsyncExecuter.FirstOrDefaultAsync(query.Where(assignment => assignment.StandardId == classId)
			.GroupBy(_ => 1)
			.Select(group => new
			{
				Total = group.Count(),
				Core = group.Count(assignment => assignment.SubjectType == SubjectType.Core),
				Elective = group.Count(assignment => assignment.SubjectType == SubjectType.Elective),
				Optional = group.Count(assignment => assignment.SubjectType == SubjectType.Optional),
				WithTeacher = group.Count(assignment => assignment.Teachers.Any(teacher => teacher.TeacherType == SubjectTeacherType.Primary)),
				Published = group.Count(assignment => assignment.Status == SubjectStatus.Published),
				Draft = group.Count(assignment => assignment.Status == SubjectStatus.Draft),
				Health = group.Average(assignment => assignment.SetupHealthScore)
			}));
		if (summary == null) return new SubjectKpiDto();

		return new SubjectKpiDto
		{
			TotalSubjects = summary.Total,
			CoreSubjects = summary.Core,
			ElectiveSubjects = summary.Elective,
			OptionalSubjects = summary.Optional,
			SubjectsWithTeacher = summary.WithTeacher,
			SubjectsMissingTeacher = summary.Total - summary.WithTeacher,
			PublishedSubjects = summary.Published,
			DraftSubjects = summary.Draft,
			OverallHealthScore = (int)summary.Health
		};
	}

	[UnitOfWork(true)]
	[Authorize(EditPermission)]
	public async Task ArchiveAsync(Guid assignmentId)
	{
		var assignment = await ReadAssignmentWithTeachersAsync(assignmentId);
		await EnsureCurrentUserCanAccessAssignmentAsync(assignment, operation: "subject-assignment-archive");
		var groupAssignments = assignment.ElectiveGroupId.HasValue
			? await ReadGroupWithTeachersAsync(a => a.ElectiveGroupId == assignment.ElectiveGroupId && a.StandardId == assignment.StandardId)
			: new List<AssignedSubject> { assignment };

		var canNotify = await subjectNotifications.CanRecordAsync(deletion: true);
		await ArchiveAndNotifyAsync(groupAssignments, canNotify);
	}

	private async Task<AssignedSubject> ReadAssignmentWithTeachersAsync(Guid id) =>
		await AsyncExecuter.SingleOrDefaultAsync((await assignmentRepository.WithDetailsAsync()).Where(x => x.Id == id))
		?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(AssignedSubject), id);

	private async Task<List<AssignedSubject>> ReadGroupWithTeachersAsync(System.Linq.Expressions.Expression<Func<AssignedSubject, bool>> predicate) =>
		await AsyncExecuter.ToListAsync((await assignmentRepository.WithDetailsAsync(x => x.Teachers)).Where(predicate));

	private async Task ArchiveAndNotifyAsync(List<AssignedSubject> assignments, bool canNotify)
	{
		var notices = new List<CurriculumNoticeCapture>();
		foreach (var row in assignments)
		{
			var before = SubjectAllocationNotification.Before(row);
			row.ChangeStatus(SubjectStatus.Archived);
			SubjectAllocationNotification.Record(notices, row, before, capture: canNotify);
		}

		await assignmentRepository.UpdateManyAsync(assignments, autoSave: true);
		await subjectNotifications.CaptureAsync(notices, CurrentUser.Id);
	}

	[Authorize(EditPermission)]
	public async Task RestoreAsync(Guid assignmentId)
	{
		var assignment = await assignmentRepository.GetAsync(assignmentId);
		await EnsureCurrentUserCanAccessAssignmentAsync(assignment, operation: "subject-assignment-restore");
		if (assignment.Status != SubjectStatus.Archived)
		{
			throw new BusinessException("SubjectAssignment:OnlyArchivedAssignmentCanBeRestored")
				.WithData("AssignmentId", assignmentId)
				.WithData("CurrentStatus", assignment.Status);
		}

		var groupAssignments = assignment.ElectiveGroupId.HasValue
			? await assignmentRepository.GetListAsync(a =>
				a.ElectiveGroupId == assignment.ElectiveGroupId &&
				a.StandardId == assignment.StandardId &&
				a.Status == SubjectStatus.Archived)
			: new List<AssignedSubject> { assignment };

		await EnsureSubjectsAreNotAlreadyAssignedAsync(
			assignment.StandardId,
			groupAssignments.Select(a => a.SubjectId),
			groupAssignments.Select(a => a.Id));

		foreach (var groupAssignment in groupAssignments)
		{
			groupAssignment.ChangeStatus(SubjectStatus.Draft);
			groupAssignment.PublishedAt = null;
		}

		await assignmentRepository.UpdateManyAsync(groupAssignments, autoSave: true);
	}
}
