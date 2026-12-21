using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Common;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Uow;
using Volo.Abp.Validation;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.QuestionBank;
using ShikshaMitra.Academic.QuestionPapers;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.Academic.Curriculum;

[RemoteService(IsEnabled = false)]
public class ChapterAppService(
	IRepository<AssignedSubject, Guid> assignedSubjectRepository,
	IGuidGenerator guidGenerator,
	IRepository<Syllabus.ChapterProgress, Guid> progressRepository,
	IRepository<HomeworkAssignmentEntity, Guid> homeworkRepository,
	IRepository<AssignmentEntity, Guid> assignmentRepository,
	IRepository<AssessmentRubric, Guid> rubricRepository,
	IRepository<LessonPlan, Guid> lessonPlanRepository,
	IRepository<TeacherDiary, Guid> teacherDiaryRepository,
	IRepository<QuestionBankItem, Guid> questionBankRepository,
	IRepository<QuestionPaperBlueprintChapterRule, Guid> blueprintChapterRuleRepository,
	IRepository<Division, Guid> divisionRepository,
	IUserScopeAccessService userScopeAccessService,
	IRepository<Employee, Guid> employeeRepository,
	IRepository<TeacherSubjectAllocation, Guid> teacherSubjectAllocationRepository,
	IReportingManagerAccessService reportingManagerAccessService
) : ApplicationService, IChapterAppService
{
	public async Task<List<ChapterLookupDto>> GetLookupAsync(Guid standardId, Guid subjectId, Guid? divisionId = null)
	{
		var assigned = await GetReadAssignmentAsync(standardId, subjectId, divisionId, includeChapters: false);
		return await AsyncExecuter.ToListAsync((await assignedSubjectRepository.GetQueryableAsync())
			.Where(row => row.Id == assigned.Id).SelectMany(row => row.Chapters)
			.OrderBy(chapter => chapter.ChapterNumber).Select(chapter => new ChapterLookupDto
			{ Id = chapter.Id, ChapterNumber = chapter.ChapterNumber, ChapterName = chapter.ChapterName }));
	}

	[UnitOfWork(true)]
	public async Task<ApiSuccessResponseDto> CreateAsync(Guid standardId, Guid subjectId, List<CreateChapterDto> input)
	{
		var assignedSubject = (await assignedSubjectRepository.GetListAsync(
				a => a.StandardId == standardId && a.SubjectId == subjectId,
				includeDetails: true
			)).FirstOrDefault()
			?? throw new BusinessException("Academic:Chapter:001", "Subject not assigned to this class");
		if (!await HasTeacherSubjectAccessAsync(assignedSubject))
		{
			await userScopeAccessService.EnsureCurrentUserCanAccessAsync(assignedSubject, operation: "chapter-create");
		}

		if (input.Select(x => x.ChapterNo).Distinct().Count() != input.Count)
		{
			throw new BusinessException("Academic:Chapter:005", "Duplicate chapter numbers are not allowed.");
		}

		var notices = new List<CurriculumNoticeCapture>();
		bool? canNotify = null;
		foreach (var createChapterDto in input)
		{
			if (assignedSubject.Chapters.Any(c => c.ChapterNumber == createChapterDto.ChapterNo))
			{
				throw new BusinessException("Academic:Chapter:004", $"Chapter number {createChapterDto.ChapterNo} already exists.");
			}

			var chapter = assignedSubject.AddChapter(
				guidGenerator.Create(),
				createChapterDto.ChapterNo,
				createChapterDto.ChapterName,
				createChapterDto.StartDate,
				createChapterDto.EndDate,
				createChapterDto.Documents ?? [],
				createChapterDto.Description
			);
			chapter.TenantId = assignedSubject.TenantId;
			ApplyPlanningDetails(chapter, createChapterDto);
			if (SyllabusNotificationRevision.Content(assignedSubject, chapter) is { } content)
			{
				canNotify ??= await LazyServiceProvider.LazyGetRequiredService<SyllabusNotificationAccess>().CanCaptureAsync(assignedSubject);
				if (SyllabusNotificationRevision.Record(assignedSubject, chapter, before: null, content, canNotify.Value) is { } notice)
					notices.Add(notice);
			}
		}

		assignedSubject.RecalculateSetupHealth();
		await assignedSubjectRepository.UpdateAsync(assignedSubject, autoSave: true);
		await CaptureSyllabusNoticesAsync(notices);

		return new ApiSuccessResponseDto { Message = "Chapters created successfully." };
	}

	public async Task<List<ChapterDto>> GetByStandardAndSubjectAsync(Guid standardId, Guid subjectId, Guid? divisionId = null)
	{
		var assignedSubject = await GetReadAssignmentAsync(standardId, subjectId, divisionId, includeChapters: true);

		var chapters = assignedSubject.Chapters.OrderBy(c => c.ChapterNumber).ToList();
		var dtos = ObjectMapper.Map<List<AssignedSubjectChapter>, List<ChapterDto>>(chapters);
		ApplyResourceStatusFallback(dtos);
		foreach (var dto in dtos)
		{
			dto.StandardId = assignedSubject.StandardId;
			dto.SubjectId = assignedSubject.SubjectId;
		}

		await EnrichLinkedPlanningStatusesAsync(assignedSubject, dtos, divisionId);

		return dtos;
	}

	private async Task<AssignedSubject> GetReadAssignmentAsync(Guid standardId, Guid subjectId, Guid? divisionId, bool includeChapters)
	{
		var query = includeChapters ? await assignedSubjectRepository.WithDetailsAsync()
			: await assignedSubjectRepository.GetQueryableAsync();
		var assignedSubject = await AsyncExecuter.FirstOrDefaultAsync(query.Where(row => row.StandardId == standardId && row.SubjectId == subjectId))
			?? throw new BusinessException("Academic:Chapter:002", "Subject not assigned to this class");
		if (!await HasTeacherSubjectAccessAsync(assignedSubject))
			await userScopeAccessService.EnsureCurrentUserCanAccessAsync(assignedSubject, operation: "chapter-read");
		if (divisionId.HasValue && !await divisionRepository.AnyAsync(division => division.Id == divisionId.Value && division.StandardId == standardId))
			throw new BusinessException("Academic:Chapter:006", "Division does not belong to the selected class.");
		return assignedSubject;
	}

	private async Task<bool> HasTeacherSubjectAccessAsync(AssignedSubject assignedSubject)
	{
		// Subject allocation is an explicit resource-level grant. It must be checked
		// before the hierarchical UserScope fallback, including for users who also
		// have tenant-wide scope (for example HODs/teachers with broad permissions).
		// Returning early for tenant-wide scope made the explicit teacher assignment
		// unusable and caused valid chapter requests to be rejected by UserScope.
		if (!CurrentUser.Id.HasValue)
		{
			return false;
		}

		var employeeId = await AsyncExecuter.FirstOrDefaultAsync((await employeeRepository.GetQueryableAsync())
			.Where(candidate => candidate.UserId == CurrentUser.Id.Value).Select(candidate => (Guid?)candidate.Id));
		var employeeIds = new HashSet<Guid>();
		employeeIds.Add(CurrentUser.Id.Value);
		if (employeeId.HasValue)
		{
			employeeIds.Add(employeeId.Value);
		}

		var reporteeEmployeeIds = await reportingManagerAccessService
			.GetReporteeEmployeeIdsAsync(CurrentUser.Id.Value);
		employeeIds.UnionWith(reporteeEmployeeIds);
		if (employeeIds.Count == 0)
		{
			return false;
		}

		if (assignedSubject.Teachers?.Any(teacher => employeeIds.Contains(teacher.TeacherId)) == true)
		{
			return true;
		}
		if (await AsyncExecuter.AnyAsync((await assignedSubjectRepository.GetQueryableAsync())
			.Where(subject => subject.Id == assignedSubject.Id && subject.Teachers.Any(teacher => employeeIds.Contains(teacher.TeacherId)))))
			return true;

		return await teacherSubjectAllocationRepository.AnyAsync(allocation =>
			allocation.StandardId == assignedSubject.StandardId &&
			allocation.SubjectId == assignedSubject.SubjectId &&
			allocation.Teachers.Any(teacher => employeeIds.Contains(teacher.TeacherId)));
	}

	[UnitOfWork(true)]
	public async Task<ChapterDto> UpdateAsync(Guid id, CreateUpdateChapterDto updateChapterDto)
	{
		var assignedSubject =
			await assignedSubjectRepository.FindAsync(
				chapter => chapter.Chapters.Any(c => c.Id == id),
				includeDetails: true
			)
			?? throw new BusinessException("Academic:Chapter:003", "Chapter not found");
		if (!await HasTeacherSubjectAccessAsync(assignedSubject))
		{
			await userScopeAccessService.EnsureCurrentUserCanAccessAsync(assignedSubject, operation: "chapter-update");
		}

		var chapter = assignedSubject.Chapters.First(c => c.Id == id);
		var startDate = ResolveChapterDate(chapter.ChapterStartTime, updateChapterDto.StartDate);
		var endDate = ResolveChapterDate(chapter.ChapterEndTime, updateChapterDto.EndDate);
		var today = DateOnly.FromDateTime(Clock.Now);
		var errors = new List<ValidationResult>();
		if (startDate != chapter.ChapterStartTime && DateOnly.FromDateTime(startDate.DateTime) < today)
			errors.Add(new ValidationResult("Start Date cannot be in the past", [nameof(CreateUpdateChapterDto.StartDate)]));
		if (endDate != chapter.ChapterEndTime && DateOnly.FromDateTime(endDate.DateTime) < today)
			errors.Add(new ValidationResult("End Date cannot be in the past", [nameof(CreateUpdateChapterDto.EndDate)]));
		if (endDate < startDate)
			errors.Add(new ValidationResult("End Date cannot be before Start Date", [nameof(CreateUpdateChapterDto.EndDate)]));
		if (errors.Count != 0)
			throw new AbpValidationException("Validation failed", errors);

		var before = SyllabusNotificationRevision.Content(assignedSubject, chapter);
		chapter.UpdateDetails(
			updateChapterDto.ChapterNo,
			updateChapterDto.ChapterName,
			updateChapterDto.Description
		);
		chapter.UpdateDates(startDate, endDate);
		ApplyPlanningDetails(chapter, updateChapterDto);

		// Sync documents
		var incomingDocs = updateChapterDto.Documents ?? new List<string>();

		// Remove documents not in incoming list
		var removedDocs = chapter.Documents
			.Where(d => !incomingDocs.Contains(d.BlobName))
			.ToList();
		foreach (var doc in removedDocs)
		{
			chapter.RemoveDocument(doc);
			assignedSubject.RemoveDocument(doc.Id, doc.BlobName);
		}

		// Add new documents
		var existingBlobNames = chapter.Documents.Select(d => d.BlobName).ToHashSet();
		foreach (var blobName in incomingDocs)
		{
			if (!existingBlobNames.Contains(blobName))
			{
				var newDoc = new AssignedSubjectDocument(
					guidGenerator.Create(),
					assignedSubject.Id,
					chapter.Id,
					blobName
				);
				chapter.AddDocument(newDoc);
				assignedSubject.Documents.Add(newDoc);
			}
		}

		var content = SyllabusNotificationRevision.Content(assignedSubject, chapter);
		CurriculumNoticeCapture? notice = null;
		if (!string.Equals(before, content, StringComparison.Ordinal))
		{
			var allowed = content != null && await LazyServiceProvider.LazyGetRequiredService<SyllabusNotificationAccess>()
				.CanCaptureAsync(assignedSubject);
			notice = SyllabusNotificationRevision.Record(assignedSubject, chapter, before, content, allowed);
		}
		assignedSubject.RecalculateSetupHealth();
		await assignedSubjectRepository.UpdateAsync(assignedSubject, autoSave: true);
		if (notice != null) await CaptureSyllabusNoticesAsync([notice]);

		var dto = ObjectMapper.Map<AssignedSubjectChapter, ChapterDto>(chapter);
		ApplyResourceStatusFallback(new List<ChapterDto> { dto });
		dto.StandardId = assignedSubject.StandardId;
		dto.SubjectId = assignedSubject.SubjectId;
		await EnrichLinkedPlanningStatusesAsync(assignedSubject, new List<ChapterDto> { dto }, divisionId: null);
		return dto;
	}

	private static DateTimeOffset ResolveChapterDate(DateTimeOffset stored, DateTimeOffset submitted) =>
		stored.ToOffset(submitted.Offset).Date == submitted.Date ? stored : submitted;

	public async Task DeleteAsync(Guid id)
	{
		var assignedSubject =
			await assignedSubjectRepository.FindAsync(
				chapter => chapter.Chapters.Any(c => c.Id == id),
				includeDetails: true
			)
			?? throw new BusinessException("Academic:Chapter:003", "Chapter not found");
		if (!await HasTeacherSubjectAccessAsync(assignedSubject))
		{
			await userScopeAccessService.EnsureCurrentUserCanAccessAsync(assignedSubject, operation: "chapter-delete");
		}

		var chapter = assignedSubject.Chapters.First(c => c.Id == id);

		// Block deletion if the chapter is in use
		var usageParts = new System.Collections.Generic.List<string>();

		var progressCount = await progressRepository.CountAsync(p => p.ChapterId == id);
		if (progressCount > 0)
			usageParts.Add($"{progressCount} chapter progress record(s)");

		var homeworkCount = await homeworkRepository.CountAsync(h => h.ChapterId == id || (h.ChapterIdsJson != null && h.ChapterIdsJson.Contains(id.ToString())));
		if (homeworkCount > 0)
			usageParts.Add($"{homeworkCount} homework(s)");

		var assignmentCount = await assignmentRepository.CountAsync(a => a.ChapterIdsJson != null && a.ChapterIdsJson.Contains(id.ToString()));
		if (assignmentCount > 0)
			usageParts.Add($"{assignmentCount} assignment(s)");

		var lessonPlanCount = await lessonPlanRepository.CountAsync(l => l.ChapterId == id);
		if (lessonPlanCount > 0)
			usageParts.Add($"{lessonPlanCount} lesson plan(s)");

		var questionCount = await questionBankRepository.CountAsync(q => q.ChapterId == id);
		if (questionCount > 0)
			usageParts.Add($"{questionCount} question bank item(s)");

		var questionPaperBlueprintCount = await blueprintChapterRuleRepository.CountAsync(r => r.ChapterId == id);
		if (questionPaperBlueprintCount > 0)
			usageParts.Add($"{questionPaperBlueprintCount} question paper blueprint rule(s)");

		if (usageParts.Count > 0)
		{
			throw new BusinessException(CurriculumErrorCodes.ChapterIsInUse)
				.WithData("message", $"Cannot delete '{chapter.ChapterName}' because it is in use: {string.Join(", ", usageParts)}. Please remove these usages first.");
		}

		assignedSubject.RemoveChapter(id);
		SyllabusNotificationRevision.Clear(assignedSubject, id);
		assignedSubject.RecalculateSetupHealth();
		await assignedSubjectRepository.UpdateAsync(assignedSubject, autoSave: true);
	}

	private Task CaptureSyllabusNoticesAsync(IReadOnlyList<CurriculumNoticeCapture> notices) =>
		notices.Count == 0 ? Task.CompletedTask : LazyServiceProvider.LazyGetRequiredService<SubjectAllocationNotification>()
			.CaptureAsync(notices, CurrentUser.Id, SyllabusNotificationSource.Type);

	private static void ApplyPlanningDetails(AssignedSubjectChapter chapter, CreateChapterDto dto)
	{
		chapter.UpdatePlanningDetails(
			dto.UnitName,
			dto.TermName,
			dto.Topic,
			dto.EstimatedTeachingDays,
			dto.EstimatedPeriods,
			dto.RevisionDays,
			dto.BufferDays,
			dto.DifficultyLevel,
			dto.BloomLevel,
			dto.Tags,
			dto.LearningOutcomes,
			dto.SkillsCovered,
			dto.Prerequisites,
			dto.TeachingMethods,
			dto.ClassActivities,
			dto.CompletionCriteria,
			dto.TeacherNotes,
			dto.StudentSummary,
			dto.ParentSummary,
			dto.ReferenceLinks,
			dto.Worksheets,
			dto.AudioVideoMaterials,
			dto.BoardDocuments,
			dto.AssessmentMethod,
			dto.QuestionTypes,
			dto.MarksWeightage,
			dto.BloomCoverage,
			dto.DifficultyDistribution,
			string.IsNullOrWhiteSpace(dto.Visibility) ? "All" : dto.Visibility,
			dto.PublishStatus,
			dto.ReviewStatus,
			dto.NotifyOnPublish,
			dto.ProgressPercentage,
			dto.CoverageStatus,
			dto.LessonPlanStatus,
			dto.HomeworkStatus,
			dto.AssessmentStatus,
			dto.ResourceStatus,
			dto.QuestionCount,
			dto.HealthScore,
			dto.IsAiGenerated,
			dto.CopiedFromPreviousYear,
			dto.TemplateSource,
			dto.DependencyChapterIds,
			dto.VersionLabel
		);
	}

	private static void ApplyPlanningDetails(AssignedSubjectChapter chapter, CreateUpdateChapterDto dto)
	{
		chapter.UpdatePlanningDetails(
			dto.UnitName,
			dto.TermName,
			dto.Topic,
			dto.EstimatedTeachingDays,
			dto.EstimatedPeriods,
			dto.RevisionDays,
			dto.BufferDays,
			dto.DifficultyLevel,
			dto.BloomLevel,
			dto.Tags,
			dto.LearningOutcomes,
			dto.SkillsCovered,
			dto.Prerequisites,
			dto.TeachingMethods,
			dto.ClassActivities,
			dto.CompletionCriteria,
			dto.TeacherNotes,
			dto.StudentSummary,
			dto.ParentSummary,
			dto.ReferenceLinks,
			dto.Worksheets,
			dto.AudioVideoMaterials,
			dto.BoardDocuments,
			dto.AssessmentMethod,
			dto.QuestionTypes,
			dto.MarksWeightage,
			dto.BloomCoverage,
			dto.DifficultyDistribution,
			string.IsNullOrWhiteSpace(dto.Visibility) ? chapter.Visibility : dto.Visibility,
			dto.PublishStatus,
			dto.ReviewStatus,
			dto.NotifyOnPublish,
			dto.ProgressPercentage,
			dto.CoverageStatus,
			dto.LessonPlanStatus,
			dto.HomeworkStatus,
			dto.AssessmentStatus,
			dto.ResourceStatus,
			dto.QuestionCount,
			dto.HealthScore,
			dto.IsAiGenerated,
			dto.CopiedFromPreviousYear,
			dto.TemplateSource,
			dto.DependencyChapterIds,
			dto.VersionLabel
		);
	}

	private async Task EnrichLinkedPlanningStatusesAsync(
		AssignedSubject assignedSubject,
		List<ChapterDto> dtos,
		Guid? divisionId)
	{
		if (dtos.Count == 0)
		{
			return;
		}

		var chapterIds = dtos.Select(dto => dto.Id).ToList();
		var linkedByChapter = chapterIds.ToDictionary(id => id, _ => new ChapterLinkSummary());
		var progressSnapshots = new List<ChapterProgressSnapshot>();

		var lessonPlans = await AsyncExecuter.ToListAsync((await lessonPlanRepository.GetQueryableAsync()).Where(lp =>
			lp.StandardId == assignedSubject.StandardId &&
			lp.SubjectId == assignedSubject.SubjectId &&
			chapterIds.Contains(lp.ChapterId) &&
			(!divisionId.HasValue || lp.DivisionId == divisionId.Value) &&
			lp.Status != LessonPlanStatus.Rejected).Select(plan => new
			{ plan.Id, plan.ChapterId, plan.DivisionId, plan.PlannedDate, plan.CreationTime, plan.PlannedCompletionPercentage }));
		foreach (var lessonPlan in lessonPlans)
		{
			var summary = linkedByChapter[lessonPlan.ChapterId];
			summary.LessonPlans++;
			progressSnapshots.Add(new ChapterProgressSnapshot(
				lessonPlan.ChapterId,
				lessonPlan.DivisionId,
				lessonPlan.PlannedDate,
				lessonPlan.CreationTime,
				lessonPlan.PlannedCompletionPercentage,
				IsActual: false));
		}

		if (lessonPlans.Count > 0)
		{
			var lessonPlanIds = lessonPlans.Select(plan => plan.Id).ToList();
			var submittedDiaries = await AsyncExecuter.ToListAsync((await teacherDiaryRepository.GetQueryableAsync()).Where(diary =>
				lessonPlanIds.Contains(diary.LessonPlanId) &&
				diary.Status == TeacherDiaryStatus.Submitted).Select(diary => new
				{ diary.LessonPlanId, diary.CreationTime, diary.ActualDate, diary.LastModificationTime, diary.SubmittedAt, diary.ActualCompletionPercentage }));
			var diaryByLessonPlan = submittedDiaries
				.GroupBy(diary => diary.LessonPlanId)
				.ToDictionary(group => group.Key, group => group.OrderByDescending(diary => diary.CreationTime).First());
			var lessonPlanById = lessonPlans.ToDictionary(lessonPlan => lessonPlan.Id);
			foreach (var diary in diaryByLessonPlan.Values)
			{
				var lessonPlan = lessonPlanById[diary.LessonPlanId];
				progressSnapshots.Add(new ChapterProgressSnapshot(
					lessonPlan.ChapterId,
					lessonPlan.DivisionId,
					diary.ActualDate,
					diary.LastModificationTime ?? diary.SubmittedAt ?? diary.CreationTime,
					diary.ActualCompletionPercentage,
					IsActual: true));
			}
		}
		var progressByChapter = ChapterProgressCalculator.Calculate(progressSnapshots);

		var chapterIdSet = chapterIds.ToHashSet();
		var homeworks = await AsyncExecuter.ToListAsync((await homeworkRepository.GetQueryableAsync()).Where(hw =>
			hw.StandardId == assignedSubject.StandardId &&
			hw.SubjectId == assignedSubject.SubjectId &&
			(!divisionId.HasValue ||
				hw.DivisionId == divisionId.Value ||
				hw.DivisionSchedules.Any(schedule => schedule.DivisionId == divisionId.Value)))
			.Select(homework => new { homework.Id, homework.ChapterId, homework.ChapterIdsJson }));
		var homeworkChapterLinks = new Dictionary<Guid, List<Guid>>();
		foreach (var homework in homeworks)
		{
			foreach (var chapterId in ReadChapterLinks(homework.ChapterId, homework.ChapterIdsJson).Where(chapterIdSet.Contains))
			{
				linkedByChapter[chapterId].Homeworks++;
				AddLinkedTask(homeworkChapterLinks, homework.Id, chapterId);
			}
		}

		var assignments = await AsyncExecuter.ToListAsync((await assignmentRepository.GetQueryableAsync()).Where(assignment =>
			assignment.StandardId == assignedSubject.StandardId &&
			assignment.SubjectId == assignedSubject.SubjectId &&
			(!divisionId.HasValue ||
				assignment.DivisionId == divisionId.Value ||
				assignment.DivisionSchedules.Any(schedule => schedule.DivisionId == divisionId.Value)))
			.Select(assignment => new { assignment.Id, assignment.ChapterIdsJson }));
		var assignmentChapterLinks = new Dictionary<Guid, List<Guid>>();
		foreach (var assignment in assignments)
		{
			foreach (var chapterId in ReadChapterLinks(null, assignment.ChapterIdsJson).Where(chapterIdSet.Contains))
			{
				linkedByChapter[chapterId].Assessments++;
				AddLinkedTask(assignmentChapterLinks, assignment.Id, chapterId);
			}
		}

		var questionCounts = await AsyncExecuter.ToListAsync((await questionBankRepository.GetQueryableAsync()).Where(question =>
			question.StandardId == assignedSubject.StandardId &&
			question.SubjectId == assignedSubject.SubjectId &&
			question.ChapterId.HasValue &&
			chapterIds.Contains(question.ChapterId.Value) &&
			!question.IsArchived).GroupBy(question => question.ChapterId!.Value)
			.Select(group => new { ChapterId = group.Key, Count = group.Count() }));
		foreach (var questionGroup in questionCounts)
		{
			linkedByChapter[questionGroup.ChapterId].Questions += questionGroup.Count;
			linkedByChapter[questionGroup.ChapterId].Assessments++;
		}

		var blueprintChapterIds = await AsyncExecuter.ToListAsync((await blueprintChapterRuleRepository.GetQueryableAsync())
			.Where(rule => Enumerable.Contains(chapterIds, rule.ChapterId)).Select(rule => rule.ChapterId).Distinct());
		foreach (var chapterId in blueprintChapterIds)
		{
			linkedByChapter[chapterId].Assessments++;
		}

		await AddRubricAssessmentLinksAsync(homeworkChapterLinks, assignmentChapterLinks, linkedByChapter);

		foreach (var dto in dtos)
		{
			var summary = linkedByChapter[dto.Id];
			dto.LessonPlanStatus = summary.LessonPlans > 0 ? "Linked" : DefaultStatus(dto.LessonPlanStatus, "Not Linked");
			if (progressByChapter.TryGetValue(dto.Id, out var progressPercentage))
			{
				dto.ProgressPercentage = progressPercentage;
				dto.CoverageStatus = dto.ProgressPercentage switch
				{
					100 => "Completed",
					> 0 => "In Progress",
					_ => "Not Started"
				};
			}
			dto.HomeworkStatus = summary.Homeworks > 0 ? "Mapped" : DefaultStatus(dto.HomeworkStatus, "Not Mapped");
			dto.AssessmentStatus = summary.Assessments > 0 ? "Mapped" : DefaultStatus(dto.AssessmentStatus, "Not Mapped");
			dto.QuestionCount = summary.Questions > 0 ? summary.Questions : dto.QuestionCount;
		}
	}

	private async Task AddRubricAssessmentLinksAsync(
		Dictionary<Guid, List<Guid>> homeworkChapterLinks,
		Dictionary<Guid, List<Guid>> assignmentChapterLinks,
		Dictionary<Guid, ChapterLinkSummary> linkedByChapter)
	{
		var homeworkIds = homeworkChapterLinks.Keys.ToList();
		var assignmentIds = assignmentChapterLinks.Keys.ToList();
		if (homeworkIds.Count == 0 && assignmentIds.Count == 0)
		{
			return;
		}

		var rubrics = await AsyncExecuter.ToListAsync((await rubricRepository.GetQueryableAsync()).Where(rubric =>
			!rubric.IsTemplate &&
			rubric.Status != RubricStatus.Archived &&
			((rubric.HomeworkId.HasValue && homeworkIds.Contains(rubric.HomeworkId.Value)) ||
			 (rubric.AssignmentId.HasValue && assignmentIds.Contains(rubric.AssignmentId.Value))))
			.Select(rubric => new { rubric.HomeworkId, rubric.AssignmentId }));

		foreach (var rubric in rubrics)
		{
			if (rubric.HomeworkId.HasValue && homeworkChapterLinks.TryGetValue(rubric.HomeworkId.Value, out var homeworkChapterIds))
			{
				foreach (var chapterId in homeworkChapterIds)
				{
					linkedByChapter[chapterId].Assessments++;
				}
			}

			if (rubric.AssignmentId.HasValue && assignmentChapterLinks.TryGetValue(rubric.AssignmentId.Value, out var assignmentChapterIds))
			{
				foreach (var chapterId in assignmentChapterIds)
				{
					linkedByChapter[chapterId].Assessments++;
				}
			}
		}
	}

	private static void AddLinkedTask(Dictionary<Guid, List<Guid>> taskChapterLinks, Guid taskId, Guid chapterId)
	{
		if (!taskChapterLinks.TryGetValue(taskId, out var chapterIds))
		{
			chapterIds = new List<Guid>();
			taskChapterLinks[taskId] = chapterIds;
		}

		chapterIds.Add(chapterId);
	}

	private static readonly Regex ChapterLinkPattern = new("(?=(?<chapter>[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}))", RegexOptions.Compiled);

	private static HashSet<Guid> ReadChapterLinks(Guid? legacyChapterId, string? chapterIdsJson)
	{
		var ids = new HashSet<Guid>();
		if (legacyChapterId.HasValue) ids.Add(legacyChapterId.Value);
		if (!string.IsNullOrWhiteSpace(chapterIdsJson))
			foreach (Match match in ChapterLinkPattern.Matches(chapterIdsJson)) ids.Add(Guid.Parse(match.Groups["chapter"].Value));
		return ids;
	}

	private static string DefaultStatus(string? currentStatus, string fallback) =>
		string.IsNullOrWhiteSpace(currentStatus) ? fallback : currentStatus;

	private static void ApplyResourceStatusFallback(IEnumerable<ChapterDto> dtos)
	{
		foreach (var dto in dtos)
		{
			dto.ResourceStatus = DefaultStatus(
				dto.ResourceStatus,
				dto.Documents.Count > 0 ? "Ready" : "Missing");
		}
	}

	private sealed class ChapterLinkSummary
	{
		public int LessonPlans { get; set; }
		public int Homeworks { get; set; }
		public int Assessments { get; set; }
		public int Questions { get; set; }
	}
}
