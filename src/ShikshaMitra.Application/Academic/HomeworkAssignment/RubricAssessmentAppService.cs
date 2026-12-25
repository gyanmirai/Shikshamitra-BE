using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.HomeworkAssignment;

[Authorize]
[RemoteService(false)]
public class RubricAssessmentAppService(
	IRepository<AssessmentRubric, Guid> rubricRepository,
	IRepository<AssessmentRubricCriterion, Guid> criterionRepository,
	IRepository<RubricEvaluation, Guid> evaluationRepository,
	IRepository<RubricCriterionScore, Guid> scoreRepository,
	IRepository<HomeworkAssignmentEntity, Guid> homeworkRepository,
		IRepository<AssignmentEntity, Guid> assignmentRepository,
		IStudentSubmissionRepository submissionRepository,
		IUserScopeService userScopeService,
		HomeworkAppService homeworkAppService,
		LearningTaskFeedbackEventCapture feedbackEvents,
		LearningTaskEnrollmentEligibility eligibility

) : ApplicationService, IRubricAssessmentAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_SettingsRubricConfig.Add)]
	public async Task<AssessmentRubricDto> CreateAsync(CreateUpdateRubricDto input)
	{
		await EnsureTaskLinkIsValidAsync(input);
		EnsureCriteriaAreValid(input);

		var rubric = new AssessmentRubric(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			input.StandardId,
			input.SubjectId,
			input.AcademicMediumId,
			input.HomeworkId,
			input.AssignmentId,
			input.HomeworkTypeId,
			input.AssignmentTypeId,
			null,
			input.IsTemplate,
			input.AppliesToWorkType,
			input.ScoringModel,
			input.Visibility,
			input.Title,
			input.Description,
			input.EvaluationInstructions,
			input.StudentInstructions,
			SerializeList(input.Tags),
			SerializeList(input.PerformanceLevels));

		rubric.ReplaceCriteria(BuildCriteria(rubric.Id, input.Criteria, input.ScoringModel));
		await rubricRepository.InsertAsync(rubric, autoSave: true);
		return MapRubric(rubric);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_SettingsRubricConfig.View)]
	public async Task<List<AssessmentRubricDto>> GetListAsync(GetRubricsInput input)
	{
		var rubrics = await rubricRepository.GetListAsync(r =>
			(!input.StandardId.HasValue || r.StandardId == input.StandardId.Value) &&
			(!input.SubjectId.HasValue || r.SubjectId == input.SubjectId.Value) &&
			(!input.AcademicMediumId.HasValue || !r.AcademicMediumId.HasValue || r.AcademicMediumId == input.AcademicMediumId.Value) &&
			(!input.HomeworkId.HasValue || r.HomeworkId == input.HomeworkId.Value) &&
			(!input.AssignmentId.HasValue || r.AssignmentId == input.AssignmentId.Value) &&
			(!input.HomeworkTypeId.HasValue || !r.HomeworkTypeId.HasValue || r.HomeworkTypeId == input.HomeworkTypeId.Value) &&
			(!input.AssignmentTypeId.HasValue || !r.AssignmentTypeId.HasValue || r.AssignmentTypeId == input.AssignmentTypeId.Value) &&
			(!input.IsTemplate.HasValue || r.IsTemplate == input.IsTemplate.Value) &&
			(!input.AppliesToWorkType.HasValue || !r.AppliesToWorkType.HasValue ||
				r.AppliesToWorkType == input.AppliesToWorkType.Value || r.AppliesToWorkType == WorkType.Both) &&
			(!input.Status.HasValue || r.Status == input.Status.Value));

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim();
			rubrics = rubrics
				.Where(r => r.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
					(r.Description?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
				.ToList();
		}

		await LoadCriteriaAsync(rubrics);
		return rubrics.OrderBy(r => r.Title).Select(MapRubric).ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_SettingsRubricConfig.View)]
	public async Task<AssessmentRubricDto> GetAsync(Guid id)
	{
		var rubric = await rubricRepository.GetAsync(id);
		await LoadCriteriaAsync([rubric]);
		return MapRubric(rubric);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_SettingsRubricConfig.Add)]
	[UnitOfWork(true)]
	public virtual async Task<AssessmentRubricDto> UpdateAsync(Guid id, CreateUpdateRubricDto input)
	{
		await EnsureTaskLinkIsValidAsync(input);
		EnsureCriteriaAreValid(input);

		var rubric = await rubricRepository.GetAsync(id);
		await LockTaskRubricsAsync(rubric.HomeworkId, rubric.AssignmentId, input.HomeworkId, input.AssignmentId);
		if (rubric.Status == RubricStatus.Published)
		{
			await EnsureNoPublishedTaskRubricAsync(id, input.HomeworkId, input.AssignmentId);
		}
		rubric.UpdateDetails(
			input.StandardId,
			input.SubjectId,
			input.AcademicMediumId,
			input.HomeworkId,
			input.AssignmentId,
			input.HomeworkTypeId,
			input.AssignmentTypeId,
			rubric.SourceTemplateId,
			input.IsTemplate,
			input.AppliesToWorkType,
			input.ScoringModel,
			input.Visibility,
			input.Title,
			input.Description,
			input.EvaluationInstructions,
			input.StudentInstructions,
			SerializeList(input.Tags),
			SerializeList(input.PerformanceLevels));

		var oldCriteria = await criterionRepository.GetListAsync(c => c.RubricId == id);
		foreach (var criterion in oldCriteria)
		{
			await criterionRepository.DeleteAsync(criterion, autoSave: false);
		}

		rubric.ReplaceCriteria(BuildCriteria(rubric.Id, input.Criteria, input.ScoringModel));
		await rubricRepository.UpdateAsync(rubric, autoSave: true);
		return MapRubric(rubric);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
	[UnitOfWork(true)]
	public virtual async Task<AssessmentRubricDto> CreateFromTemplateAsync(Guid templateId, CreateRubricFromTemplateDto input)
	{
		var hasHomework = input.HomeworkId.HasValue;
		var hasAssignment = input.AssignmentId.HasValue;
		if (hasHomework == hasAssignment)
		{
			throw new BusinessException("AssessmentRubric:ExactlyOneTaskRequired");
		}

		var template = await rubricRepository.GetAsync(templateId);
		if (!template.IsTemplate)
		{
			throw new BusinessException("AssessmentRubric:TemplateRequired");
		}

		if (template.Status != RubricStatus.Published)
		{
			throw new BusinessException("AssessmentRubric:TemplateMustBePublished");
		}

		await LoadCriteriaAsync([template]);
		var targetWorkType = hasHomework ? WorkType.Homework : WorkType.Assignment;
		if (template.AppliesToWorkType.HasValue &&
			template.AppliesToWorkType.Value != targetWorkType &&
			template.AppliesToWorkType.Value != WorkType.Both)
		{
			throw new BusinessException("AssessmentRubric:TemplateWorkTypeMismatch");
		}

		await LockTaskRubricsAsync(input.HomeworkId, input.AssignmentId);
		var currentTaskRubrics = await rubricRepository.GetListAsync(rubric =>
			!rubric.IsTemplate &&
			rubric.Status != RubricStatus.Archived &&
			((hasHomework && rubric.HomeworkId == input.HomeworkId) ||
			 (hasAssignment && rubric.AssignmentId == input.AssignmentId)));
		var matchingTaskRubric = currentTaskRubrics.FirstOrDefault(rubric =>
			rubric.SourceTemplateId == template.Id && rubric.Status == RubricStatus.Published);
		if (matchingTaskRubric != null)
		{
			foreach (var obsoleteRubric in currentTaskRubrics.Where(rubric => rubric.Id != matchingTaskRubric.Id))
			{
				obsoleteRubric.Archive();
				await rubricRepository.UpdateAsync(obsoleteRubric, autoSave: true);
			}

			await LoadCriteriaAsync([matchingTaskRubric]);
			return MapRubric(matchingTaskRubric);
		}

		var cloneInput = new CreateUpdateRubricDto
		{
			StandardId = input.StandardId,
			SubjectId = input.SubjectId,
			AcademicMediumId = template.AcademicMediumId,
			HomeworkId = input.HomeworkId,
			AssignmentId = input.AssignmentId,
			IsTemplate = false,
			AppliesToWorkType = targetWorkType,
			ScoringModel = template.ScoringModel,
			Visibility = template.Visibility,
			Title = string.IsNullOrWhiteSpace(input.Title) ? template.Title : input.Title!,
			Description = string.IsNullOrWhiteSpace(input.Description) ? template.Description : input.Description,
			EvaluationInstructions = template.EvaluationInstructions,
			StudentInstructions = template.StudentInstructions,
			Tags = DeserializeList<string>(template.TagsJson),
			PerformanceLevels = DeserializeList<RubricPerformanceLevelDto>(template.PerformanceLevelsJson),
			Criteria = template.Criteria
				.OrderBy(c => c.DisplayOrder)
				.Select(c => new RubricCriterionInputDto
				{
					Title = c.Title,
					Description = c.Description,
					StudentDescription = c.StudentDescription,
					TeacherGuidance = c.TeacherGuidance,
					IsRequired = c.IsRequired,
					Points = c.Points,
					Weight = c.Weight,
					DisplayOrder = c.DisplayOrder
				})
				.ToList()
		};

		await EnsureTaskLinkIsValidAsync(cloneInput);
		var rubric = new AssessmentRubric(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			cloneInput.StandardId,
			cloneInput.SubjectId,
			cloneInput.AcademicMediumId,
			cloneInput.HomeworkId,
			cloneInput.AssignmentId,
			null,
			null,
			template.Id,
			false,
			cloneInput.AppliesToWorkType,
			cloneInput.ScoringModel,
			cloneInput.Visibility,
			cloneInput.Title,
			cloneInput.Description,
			cloneInput.EvaluationInstructions,
			cloneInput.StudentInstructions,
			SerializeList(cloneInput.Tags),
			SerializeList(cloneInput.PerformanceLevels));

		rubric.ReplaceCriteria(BuildCriteria(rubric.Id, cloneInput.Criteria, cloneInput.ScoringModel));
		rubric.Publish();
		foreach (var obsoleteRubric in currentTaskRubrics)
		{
			obsoleteRubric.Archive();
			await rubricRepository.UpdateAsync(obsoleteRubric, autoSave: true);
		}
		await rubricRepository.InsertAsync(rubric, autoSave: true);
		await LoadCriteriaAsync([rubric]);
		return MapRubric(rubric);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_SettingsRubricConfig.Add)]
	[UnitOfWork(true)]
	public virtual async Task PublishAsync(Guid id)
	{
		var rubric = await rubricRepository.GetAsync(id);
		await LockTaskRubricsAsync(rubric.HomeworkId, rubric.AssignmentId);
		await LoadCriteriaAsync([rubric]);
		EnsureRubricCanBePublished(rubric);
		await EnsureNoPublishedTaskRubricAsync(id, rubric.HomeworkId, rubric.AssignmentId);
		rubric.Publish();
		await rubricRepository.UpdateAsync(rubric, autoSave: true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_SettingsRubricConfig.Delete)]
	public async Task ArchiveAsync(Guid id)
	{
		var rubric = await rubricRepository.GetAsync(id);
		rubric.Archive();
		await rubricRepository.UpdateAsync(rubric, autoSave: true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_AssessmentAndFeedback.Add)]
	public async Task<RubricEvaluationDto> UpsertEvaluationAsync(Guid rubricId, UpsertRubricEvaluationDto input)
	{
		var rubric = await rubricRepository.GetAsync(rubricId);
		await LoadCriteriaAsync([rubric]);
		if (rubric.Status != RubricStatus.Published)
		{
			throw new BusinessException("AssessmentRubric:RubricMustBePublished");
		}

		var submission = await submissionRepository.GetAsync(input.StudentSubmissionId);
		EnsureSubmissionMatchesRubric(rubric, submission, input.StudentId);
		await EnsureCurrentUserCanAccessSubmissionAsync(submission, nameof(UpsertEvaluationAsync));
		EnsureScoresAreValid(rubric, input.Scores);

		var existing = await evaluationRepository.FirstOrDefaultAsync(e =>
			e.RubricId == rubricId && e.StudentSubmissionId == input.StudentSubmissionId);

		var evaluation = existing ?? new RubricEvaluation(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			rubricId,
			input.StudentSubmissionId,
			input.StudentId,
			CurrentUser.Id ?? Guid.Empty,
			input.Remarks);

		if (existing != null)
		{
			await LoadScoresAsync([evaluation]);
			evaluation.UpdateRemarks(input.Remarks);
			foreach (var score in evaluation.Scores.ToList())
			{
				await scoreRepository.DeleteAsync(score, autoSave: false);
			}
		}

		evaluation.ReplaceScores(input.Scores.Select(s => new RubricCriterionScore(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			evaluation.Id,
			s.CriterionId,
			s.Marks,
			s.Comments)));

		if (existing == null)
		{
			await evaluationRepository.InsertAsync(evaluation, autoSave: true);
		}
		else
		{
			await evaluationRepository.UpdateAsync(evaluation, autoSave: true);
		}

		return MapEvaluation(evaluation);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_AssessmentAndFeedback.View)]
	public async Task<List<RubricEvaluationDto>> GetEvaluationsAsync(Guid rubricId)
	{
		var rubric = await rubricRepository.GetAsync(rubricId);
		await EnsureCurrentUserCanAccessRubricAsync(rubric, nameof(GetEvaluationsAsync));
		var query = (await evaluationRepository.GetQueryableAsync()).Where(e => e.RubricId == rubricId);
		var submissions = await submissionRepository.GetQueryableAsync();
		if (rubric.HomeworkId.HasValue)
		{
			var homeworks = await homeworkRepository.WithDetailsAsync(homework => homework.DivisionSchedules);
			var homework = await AsyncExecuter.SingleAsync(homeworks.Where(homework => homework.Id == rubric.HomeworkId.Value));
			var divisions = await homeworkAppService.GetEvaluatableDivisionIdsAsync(homework);
			if (divisions.Count == 0) throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);
			submissions = submissions.Where(submission => submission.HomeworkAssignmentId == homework.Id && divisions.Contains(submission.DivisionId));
		}
		else if (rubric.AssignmentId.HasValue)
		{
			submissions = submissions.Where(submission => submission.AssignmentId == rubric.AssignmentId.Value);
		}
		else if (!CurrentUser.Id.HasValue || !(await userScopeService.GetUserScopeAsync(CurrentUser.Id.Value)).HasTenantWideScope())
		{
			throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);
		}
		var evaluations = await AsyncExecuter.ToListAsync(query.Where(e => submissions.Any(submission =>
			submission.Id == e.StudentSubmissionId && submission.StudentId == e.StudentId)));
		await LoadScoresAsync(evaluations);
		return evaluations.Select(MapEvaluation).ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_AssessmentAndFeedback.View)]
	public async Task<RubricEvaluationDto?> GetSubmissionEvaluationAsync(Guid rubricId, Guid submissionId, Guid studentId)
	{
		var rubric = await rubricRepository.GetAsync(rubricId);
		await EnsureCurrentUserCanAccessRubricAsync(rubric, nameof(GetSubmissionEvaluationAsync));
		var query = await submissionRepository.GetQueryableAsync();
		var submission = await AsyncExecuter.FirstOrDefaultAsync(query.Where(row => row.Id == submissionId)
			.Select(row => new { row.StudentId, row.HomeworkAssignmentId, row.AssignmentId, row.DivisionId }));
		if (submission == null) return null;
		EnsureSubmissionMatchesRubric(rubric, submission.StudentId, submission.HomeworkAssignmentId, submission.AssignmentId, studentId);
		if (submission.AssignmentId.HasValue)
		{
			var assignment = await assignmentRepository.GetAsync(submission.AssignmentId.Value, includeDetails: true);
			await EnsureCurrentUserCanAccessAssignmentDivisionAsync(assignment, submission.DivisionId, nameof(GetSubmissionEvaluationAsync));
		}
		else if (submission.HomeworkAssignmentId.HasValue)
		{
			await EnsureCurrentUserCanAccessHomeworkDivisionAsync(submission.HomeworkAssignmentId.Value, submission.DivisionId);
		}
		var evaluation = await evaluationRepository.FirstOrDefaultAsync(row => row.RubricId == rubricId &&
			row.StudentSubmissionId == submissionId && row.StudentId == studentId);
		if (evaluation == null) return null;
		await LoadScoresAsync([evaluation]);
		return MapEvaluation(evaluation);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_AssessmentAndFeedback.View)]
	public async Task<RubricEvaluationDto?> GetStudentAssignmentEvaluationAsync(Guid studentId, Guid assignmentId)
	{
		var submission = await submissionRepository.GetSubmissionByStudentAndAssignmentAsync(studentId, assignmentId);
		if (submission == null)
		{
			return null;
		}

		await EnsureCurrentUserCanAccessSubmissionAsync(submission, nameof(GetStudentAssignmentEvaluationAsync));
		var evaluation = await evaluationRepository.FirstOrDefaultAsync(e =>
			e.StudentSubmissionId == submission.Id && e.StudentId == studentId);
		if (evaluation == null)
		{
			return null;
		}

		await LoadScoresAsync([evaluation]);
		return MapEvaluation(evaluation);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_AssessmentAndFeedback.Add)]
	public async Task SubmitEvaluationAsync(Guid evaluationId)
	{
		var evaluation = await evaluationRepository.GetAsync(evaluationId);
		await EnsureCurrentUserCanAccessEvaluationAsync(evaluation, nameof(SubmitEvaluationAsync));
		await LoadScoresAsync([evaluation]);
		if (evaluation.Scores.Count == 0)
		{
			throw new BusinessException("AssessmentRubric:ScoresRequiredBeforeSubmit");
		}

		evaluation.Submit();
		await evaluationRepository.UpdateAsync(evaluation, autoSave: true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_AssessmentAndFeedback.Add)]
	[UnitOfWork(true)]
	public virtual async Task ApproveEvaluationAsync(Guid evaluationId)
	{
		var evaluation = await evaluationRepository.GetAsync(evaluationId);
		await EnsureCurrentUserCanAccessEvaluationAsync(evaluation, nameof(ApproveEvaluationAsync));
		await LoadScoresAsync([evaluation]);
		var rubric = await rubricRepository.GetAsync(evaluation.RubricId);
		await LoadCriteriaAsync([rubric]);
		var submission = await submissionRepository.GetAsync(evaluation.StudentSubmissionId);

		evaluation.Approve();
		var previousStatus = submission.Status;
		submission.UpdateFeedback(
			evaluation.TotalMarks,
			rubric.TotalMarks,
			evaluation.Remarks,
			evaluation.Remarks,
			SubmissionStatus.Reviewed,
			CurrentUser.Id ?? Guid.Empty);

		await evaluationRepository.UpdateAsync(evaluation, autoSave: false);
		await submissionRepository.UpdateAsync(submission, autoSave: true);
		await feedbackEvents.CaptureAsync(submission, previousStatus, CurrentUser.Id);
	}

	private async Task LockTaskRubricsAsync(params Guid?[] taskIds)
	{
		var ids = taskIds.OfType<Guid>().Distinct().ToArray();
		if (ids.Length > 0)
		{
			await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>()
				.AcquireAsync(CurrentTenant.Id, ids);
		}
	}

	private async Task EnsureNoPublishedTaskRubricAsync(Guid rubricId, Guid? homeworkId, Guid? assignmentId)
	{
		if (!homeworkId.HasValue && !assignmentId.HasValue)
		{
			return;
		}

		if (await rubricRepository.AnyAsync(rubric => rubric.Id != rubricId &&
			rubric.Status == RubricStatus.Published &&
			((homeworkId.HasValue && rubric.HomeworkId == homeworkId) ||
			 (assignmentId.HasValue && rubric.AssignmentId == assignmentId))))
		{
			throw new BusinessException("AssessmentRubric:TaskAlreadyHasPublishedRubric",
				"This task already has a published rubric. Archive it before publishing another.");
		}
	}

	private async Task EnsureTaskLinkIsValidAsync(CreateUpdateRubricDto input)
	{
		if (input.HomeworkId.HasValue && input.AssignmentId.HasValue)
		{
			throw new BusinessException("AssessmentRubric:OnlyOneTaskLinkAllowed");
		}

		if ((input.HomeworkId.HasValue || input.AssignmentId.HasValue) &&
			(!input.StandardId.HasValue || input.StandardId.Value == Guid.Empty ||
			!input.SubjectId.HasValue || input.SubjectId.Value == Guid.Empty))
		{
			throw new BusinessException("AssessmentRubric:RequiredFieldMissing");
		}

		if (input.HomeworkId.HasValue)
		{
			var homework = await homeworkRepository.GetAsync(input.HomeworkId.Value);
			if (homework.StandardId != input.StandardId!.Value || homework.SubjectId != input.SubjectId!.Value)
			{
				throw new BusinessException("AssessmentRubric:TaskDoesNotMatchSubject");
			}
		}

		if (input.AssignmentId.HasValue)
		{
			var assignment = await assignmentRepository.GetAsync(input.AssignmentId.Value);
			if (assignment.StandardId != input.StandardId!.Value || assignment.SubjectId != input.SubjectId!.Value)
			{
				throw new BusinessException("AssessmentRubric:TaskDoesNotMatchSubject");
			}

			var evaluation = AssignmentEvaluationResolver.Resolve(assignment, assignment.AssignmentType);
			if (!evaluation.IsRequired || evaluation.Method != EvaluationMethod.Rubric)
			{
				throw new BusinessException("AssessmentRubric:AssignmentRequiresRubricEvaluation")
					.WithData("AssignmentId", assignment.Id);
			}
		}
	}

	private static void EnsureCriteriaAreValid(CreateUpdateRubricDto input)
	{
		var criteria = input.Criteria;
		if (input.ScoringModel == RubricScoringModel.PerformanceLevels)
		{
			EnsurePerformanceLevelsAreValid(input.PerformanceLevels);
		}
		if (criteria.Count == 0)
		{
			throw new BusinessException("AssessmentRubric:CriteriaRequired");
		}

		if (criteria.Any(c => string.IsNullOrWhiteSpace(c.Title) ||
			(input.ScoringModel == RubricScoringModel.WeightedPercentage ? c.Weight is null or <= 0 or > 100 :
			 input.ScoringModel != RubricScoringModel.PerformanceLevels && c.Points is null or <= 0 or > 1000)))
		{
			throw new BusinessException("AssessmentRubric:InvalidCriteria");
		}
		if (criteria.Any(c =>
			(c.Points.HasValue && c.Points.Value != Math.Round(c.Points.Value, 2, MidpointRounding.AwayFromZero)) ||
			(c.Weight.HasValue && c.Weight.Value != Math.Round(c.Weight.Value, 2, MidpointRounding.AwayFromZero))))
		{
			throw new BusinessException("AssessmentRubric:InvalidCriteria", "Use no more than two decimal places for points and weights.");
		}
		if (input.ScoringModel == RubricScoringModel.Checklist && input.PerformanceLevels.Count == 0 && criteria.Any(c => c.Points != 1m))
		{
			throw new BusinessException("AssessmentRubric:InvalidChecklistItem", "Each checklist item must have a maximum of 1.");
		}
	}

	private static void EnsureRubricCanBePublished(AssessmentRubric rubric)
	{
		if (rubric.ScoringModel == RubricScoringModel.WeightedPercentage && rubric.TotalMarks != 100)
		{
			throw new BusinessException("AssessmentRubric:WeightMustEqual100");
		}

		if (rubric.ScoringModel == RubricScoringModel.PerformanceLevels)
		{
			EnsurePerformanceLevelsAreValid(DeserializeList<RubricPerformanceLevelDto>(rubric.PerformanceLevelsJson));
		}
	}

	private static void EnsurePerformanceLevelsAreValid(IReadOnlyCollection<RubricPerformanceLevelDto> levels)
	{
		if (levels.Count < 2)
		{
			throw new BusinessException("AssessmentRubric:PerformanceLevelsRequired");
		}

		if (levels.Any(level => string.IsNullOrWhiteSpace(level.Label) || level.Score < 0 || level.Score > 1000) || levels.Max(level => level.Score) <= 0)
		{
			throw new BusinessException("AssessmentRubric:InvalidPerformanceLevel");
		}

		if (levels.GroupBy(level => level.Label.Trim().ToUpperInvariant()).Any(group => group.Count() > 1))
		{
			throw new BusinessException("AssessmentRubric:DuplicatePerformanceLevel");
		}
	}

	private static void EnsureScoresAreValid(AssessmentRubric rubric, IReadOnlyCollection<RubricEvaluationScoreInputDto> scores)
	{
		var criteria = rubric.Criteria.ToDictionary(c => c.Id);
		var scoredCriterionIds = scores.Select(score => score.CriterionId).ToHashSet();
		if (criteria.Values.Any(criterion => criterion.IsRequired && !scoredCriterionIds.Contains(criterion.Id)))
		{
			throw new BusinessException("AssessmentRubric:AllCriteriaMustBeScored");
		}

		var duplicateCriterion = scores
			.GroupBy(s => s.CriterionId)
			.Any(g => g.Count() > 1);
		if (duplicateCriterion)
		{
			throw new BusinessException("AssessmentRubric:DuplicateCriterionScore");
		}

		var levels = DeserializeList<RubricPerformanceLevelDto>(rubric.PerformanceLevelsJson);
		foreach (var score in scores)
		{
			if (!criteria.TryGetValue(score.CriterionId, out var criterion))
			{
				throw new BusinessException("AssessmentRubric:InvalidCriterion");
			}

			if (score.Marks < 0 || score.Marks > rubric.GetCriterionMaximum(criterion))
			{
				throw new BusinessException("AssessmentRubric:ScoreOutOfRange");
			}
			if (levels.Count > 0 && !levels.Any(level => level.Score == score.Marks))
			{
				throw new BusinessException("AssessmentRubric:InvalidPerformanceLevel", "Choose a configured performance level.");
			}
			if (rubric.ScoringModel == RubricScoringModel.Checklist &&
				levels.Count == 0 &&
				score.Marks is not (0m or 1m))
			{
				throw new BusinessException("AssessmentRubric:InvalidChecklistScore", "Choose Met or Not met for each checklist item.");
			}
		}
	}

	private static void EnsureSubmissionMatchesRubric(
		AssessmentRubric rubric,
		StudentSubmissionEntity submission,
		Guid studentId) => EnsureSubmissionMatchesRubric(rubric, submission.StudentId, submission.HomeworkAssignmentId, submission.AssignmentId, studentId);

	private static void EnsureSubmissionMatchesRubric(
		AssessmentRubric rubric, Guid actualStudentId, Guid? homeworkId, Guid? assignmentId, Guid studentId)
	{
		if (actualStudentId != studentId)
		{
			throw new BusinessException("AssessmentRubric:SubmissionStudentMismatch");
		}

		if (rubric.HomeworkId.HasValue && homeworkId != rubric.HomeworkId.Value)
		{
			throw new BusinessException("AssessmentRubric:SubmissionTaskMismatch");
		}

		if (rubric.AssignmentId.HasValue && assignmentId != rubric.AssignmentId.Value)
		{
			throw new BusinessException("AssessmentRubric:SubmissionTaskMismatch");
		}
	}

	private async Task EnsureCurrentUserCanAccessRubricAsync(AssessmentRubric rubric, string operation)
	{
		if (!rubric.AssignmentId.HasValue)
		{
			return;
		}

		var assignment = await assignmentRepository.GetAsync(rubric.AssignmentId.Value, includeDetails: true);
		await EnsureCurrentUserCanAccessAssignmentDivisionAsync(assignment, null, operation);
	}

	private async Task EnsureCurrentUserCanAccessEvaluationAsync(RubricEvaluation evaluation, string operation)
	{
		var submission = await submissionRepository.GetAsync(evaluation.StudentSubmissionId);
		await EnsureCurrentUserCanAccessSubmissionAsync(submission, operation);
	}

	private async Task EnsureCurrentUserCanAccessSubmissionAsync(StudentSubmissionEntity submission, string operation)
	{
		if (!submission.AssignmentId.HasValue)
		{
			if (submission.HomeworkAssignmentId.HasValue)
				{
				var homeworks = await homeworkRepository.WithDetailsAsync(task => task.DivisionSchedules);
				var homework = await AsyncExecuter.SingleAsync(homeworks.Where(task => task.Id == submission.HomeworkAssignmentId.Value));
				await homeworkAppService.EnsureCurrentUserCanEvaluateDivisionAsync(homework, submission.DivisionId);
				await eligibility.EnsureEligibleAsync(homework.AcademicYearId, submission.DivisionId,
					LearningTaskEnrollmentEligibility.AssignedDate(homework, submission.DivisionId), submission.StudentId);
			}
			return;
		}

		var assignment = await assignmentRepository.GetAsync(submission.AssignmentId.Value, includeDetails: true);
		await EnsureCurrentUserCanAccessAssignmentDivisionAsync(assignment, submission.DivisionId, operation);
		await eligibility.EnsureEligibleAsync(assignment.AcademicYearId, submission.DivisionId,
			LearningTaskEnrollmentEligibility.AssignedDate(assignment, submission.DivisionId), submission.StudentId);
	}

	private async Task EnsureCurrentUserCanAccessHomeworkDivisionAsync(Guid homeworkId, Guid divisionId)
	{
		var homeworks = await homeworkRepository.WithDetailsAsync(homework => homework.DivisionSchedules);
		var homework = await AsyncExecuter.SingleAsync(homeworks.Where(homework => homework.Id == homeworkId));
		await homeworkAppService.EnsureCurrentUserCanEvaluateDivisionAsync(homework, divisionId);
	}

	private async Task EnsureCurrentUserCanAccessAssignmentDivisionAsync(
		AssignmentEntity assignment,
		Guid? divisionId,
		string operation)
	{
		if (!CurrentUser.Id.HasValue)
		{
			throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);
		}

		var scope = await userScopeService.GetUserScopeAsync(CurrentUser.Id.Value);
		var allowed = divisionId.HasValue
			? AssignmentScopePolicy.CanAccessDivision(scope, assignment, divisionId.Value)
			: AssignmentScopePolicy.CanAccessAggregate(scope, assignment);
		if (!allowed)
		{
			throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied)
				.WithData("AssignmentId", assignment.Id)
				.WithData("Operation", operation);
		}
	}

	private List<AssessmentRubricCriterion> BuildCriteria(Guid rubricId, IEnumerable<RubricCriterionInputDto> criteria, RubricScoringModel model)
	{
		return criteria
			.OrderBy(c => c.DisplayOrder)
			.Select((c, index) => new AssessmentRubricCriterion(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				rubricId,
				c.Title,
				c.Description,
				c.StudentDescription,
				c.TeacherGuidance,
				c.IsRequired,
				model is RubricScoringModel.PerformanceLevels or RubricScoringModel.WeightedPercentage ? null : c.Points,
				c.DisplayOrder > 0 ? c.DisplayOrder : index + 1,
				model == RubricScoringModel.WeightedPercentage ? c.Weight : null))
			.ToList();
	}

	private async Task LoadCriteriaAsync(IEnumerable<AssessmentRubric> rubrics)
	{
		var items = rubrics.ToList();
		if (items.Count == 0)
		{
			return;
		}

		var rubricIds = items.Select(rubric => rubric.Id).Distinct().ToList();
		var criteria = await criterionRepository.GetListAsync(criterion => rubricIds.Contains(criterion.RubricId));
		var criteriaByRubric = criteria.ToLookup(criterion => criterion.RubricId);
		foreach (var rubric in items)
		{
			rubric.SetCriteriaForRead(criteriaByRubric[rubric.Id].ToList());
		}
	}

	private async Task LoadScoresAsync(IEnumerable<RubricEvaluation> evaluations)
	{
		var items = evaluations.ToList();
		if (items.Count == 0)
		{
			return;
		}

		var evaluationIds = items.Select(evaluation => evaluation.Id).Distinct().ToList();
		var scores = await scoreRepository.GetListAsync(score => evaluationIds.Contains(score.EvaluationId));
		var scoresByEvaluation = scores.ToLookup(score => score.EvaluationId);
		foreach (var evaluation in items)
		{
			evaluation.SetScoresForRead(scoresByEvaluation[evaluation.Id].ToList());
		}
	}

	private static AssessmentRubricDto MapRubric(AssessmentRubric rubric)
	{
		return new AssessmentRubricDto
		{
			Id = rubric.Id,
			StandardId = rubric.StandardId,
			SubjectId = rubric.SubjectId,
			AcademicMediumId = rubric.AcademicMediumId,
			HomeworkId = rubric.HomeworkId,
			AssignmentId = rubric.AssignmentId,
			HomeworkTypeId = rubric.HomeworkTypeId,
			AssignmentTypeId = rubric.AssignmentTypeId,
			SourceTemplateId = rubric.SourceTemplateId,
			IsTemplate = rubric.IsTemplate,
			AppliesToWorkType = rubric.AppliesToWorkType,
			ScoringModel = rubric.ScoringModel,
			Visibility = rubric.Visibility,
			Title = rubric.Title,
			Description = rubric.Description,
			EvaluationInstructions = rubric.EvaluationInstructions,
			StudentInstructions = rubric.StudentInstructions,
			Tags = DeserializeList<string>(rubric.TagsJson),
			PerformanceLevels = DeserializeList<RubricPerformanceLevelDto>(rubric.PerformanceLevelsJson),
			TotalMarks = rubric.TotalMarks,
			Version = rubric.Version,
			Status = rubric.Status,
			CreationTime = rubric.CreationTime,
			LastModificationTime = rubric.LastModificationTime,
			Criteria = rubric.Criteria
				.OrderBy(c => c.DisplayOrder)
				.Select(c => new AssessmentRubricCriterionDto
				{
					Id = c.Id,
					RubricId = c.RubricId,
					Title = c.Title,
					Description = c.Description,
					StudentDescription = c.StudentDescription,
					TeacherGuidance = c.TeacherGuidance,
					IsRequired = c.IsRequired,
					Points = c.Points,
					Weight = c.Weight,
					DisplayOrder = c.DisplayOrder
				})
				.ToList()
		};
	}

	private static RubricEvaluationDto MapEvaluation(RubricEvaluation evaluation)
	{
		return new RubricEvaluationDto
		{
			Id = evaluation.Id,
			RubricId = evaluation.RubricId,
			StudentSubmissionId = evaluation.StudentSubmissionId,
			StudentId = evaluation.StudentId,
			EvaluatorId = evaluation.EvaluatorId,
			TotalMarks = evaluation.TotalMarks,
			Remarks = evaluation.Remarks,
			Status = evaluation.Status,
			Scores = evaluation.Scores.Select(s => new RubricCriterionScoreDto
			{
				Id = s.Id,
				EvaluationId = s.EvaluationId,
				CriterionId = s.CriterionId,
				Marks = s.Marks,
				Comments = s.Comments
			}).ToList()
		};
	}

	private static string? SerializeList<T>(IReadOnlyCollection<T>? items)
	{
		return items == null || items.Count == 0 ? null : JsonSerializer.Serialize(items);
	}

	private static List<T> DeserializeList<T>(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return [];
		}

		return JsonSerializer.Deserialize<List<T>>(json) ?? [];
	}
}
