using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Homework;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.HomeworkAssignment;

/// <summary>
/// Application service for homework feedback and assessment
/// </summary>
[Authorize]
public class HomeworkFeedbackAppService : ApplicationService, IHomeworkFeedbackAppService
{
	private readonly IRepository<HomeworkAssignmentEntity, Guid> _homeworkRepository;
	private readonly IStudentSubmissionRepository _submissionRepository;
	private readonly IRepository<AssessmentRubric, Guid> _rubricRepository;
	private readonly IRepository<Student, Guid> _studentRepository;
	private readonly IRepository<Standard, Guid> _standardRepository;
	private readonly IRepository<Subject, Guid> _subjectRepository;
	private readonly IAsyncQueryableExecuter _asyncExecuter;
	private readonly StudentSubmissionManager _submissionManager;
	private readonly HomeworkAppService _homeworkAppService;
	private readonly LearningTaskFeedbackEventCapture _feedbackEvents;
	private readonly LearningTaskEnrollmentEligibility _eligibility;

	public HomeworkFeedbackAppService(
		IRepository<HomeworkAssignmentEntity, Guid> homeworkRepository,
		IStudentSubmissionRepository submissionRepository,
		IRepository<AssessmentRubric, Guid> rubricRepository,
		IRepository<Student, Guid> studentRepository,
		IRepository<Standard, Guid> standardRepository,
		IRepository<Subject, Guid> subjectRepository,
		IAsyncQueryableExecuter asyncExecuter,
		StudentSubmissionManager submissionManager,
		HomeworkAppService homeworkAppService,
		LearningTaskFeedbackEventCapture feedbackEvents,
		LearningTaskEnrollmentEligibility eligibility
	)
	{
		_homeworkRepository = homeworkRepository;
		_submissionRepository = submissionRepository;
		_rubricRepository = rubricRepository;
		_studentRepository = studentRepository;
		_standardRepository = standardRepository;
		_subjectRepository = subjectRepository;
		_asyncExecuter = asyncExecuter;
		_submissionManager = submissionManager;
		_homeworkAppService = homeworkAppService;
		_feedbackEvents = feedbackEvents;
		_eligibility = eligibility;
	}

	/// <summary>
	/// Gets all submissions for a homework - shows ALL students in division
	/// </summary>
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
	public async Task<HomeworkSubmissionsResponseDto> GetSubmissionsAsync(
		Guid academicMediumId,
		GetHomeworkSubmissionsFilterDto filter
	)
		=> await ReadSubmissionsAsync(academicMediumId, filter, null);

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
	public async Task<HomeworkSubmissionDto> GetSubmissionAsync(Guid academicMediumId, Guid studentId,
		GetHomeworkSubmissionsFilterDto filter)
	{
		var result = await ReadSubmissionsAsync(academicMediumId, filter, studentId);
		var submission = result.Data.SingleOrDefault()
			?? throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);
		if (submission.Status == (int)SubmissionStatus.Draft)
			throw new BusinessException("ShikshaMitra.Submission:NotSubmittedYet")
				.WithData("StudentId", studentId)
				.WithData("HomeworkId", filter.HomeworkId);
		return submission;
	}

	private async Task<HomeworkSubmissionsResponseDto> ReadSubmissionsAsync(Guid academicMediumId,
		GetHomeworkSubmissionsFilterDto filter, Guid? studentId)
	{
		// 1. Validate homework exists and belongs to medium
		var homeworkQuery = await _homeworkRepository.WithDetailsAsync(
			h => h.DivisionSchedules,
			h => h.HomeworkType!,
			h => h.HomeworkAssignmentType!
		);
		var homework = await _asyncExecuter.FirstOrDefaultAsync(
			homeworkQuery.Where(h => h.Id == filter.HomeworkId && h.EducationMediumId == academicMediumId)
		);

		if (homework == null)
		{
			throw new BusinessException("ShikshaMitra.Homework:NotFound")
				.WithData("HomeworkId", filter.HomeworkId);
		}

		if (filter.Lightweight || studentId.HasValue)
		{
			var scoped = await _homeworkAppService.ApplyCurrentUserScopeAsync(await _homeworkRepository.GetQueryableAsync());
			if (!CurrentUser.Id.HasValue || homework.StandardId != filter.ClassId || homework.SubjectId != filter.SubjectId ||
				!await _asyncExecuter.AnyAsync(scoped.Where(row => row.Id == homework.Id)))
				throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);
		}

		// 2. Validate homework is assigned to the requested division
		// Support both V1 (direct DivisionId) and V2 (DivisionSchedules collection)
		var isAssignedToDivision = (homework.DivisionId.HasValue && homework.DivisionId.Value == filter.DivisionId)
			|| homework.DivisionSchedules.Any(ds => ds.DivisionId == filter.DivisionId);

		if (!homework.DivisionId.HasValue && !homework.DivisionSchedules.Any())
		{
			throw new BusinessException("ShikshaMitra.Homework:InvalidHomework")
				.WithData("Message", "Homework does not have a division assigned");
		}

		if (!isAssignedToDivision)
		{
			throw new BusinessException("ShikshaMitra.Homework:NotAssignedToDivision")
				.WithData("DivisionId", filter.DivisionId);
		}
		await _homeworkAppService.EnsureCurrentUserCanEvaluateDivisionAsync(homework, filter.DivisionId);

		// Current onboarding activates enrollment without setting the legacy admission approval flag.
		var studentsQuery = await _studentRepository.GetQueryableAsync();
		var students = await _asyncExecuter.ToListAsync(
			studentsQuery.Where(s =>
				(!studentId.HasValue || s.Id == studentId.Value)
				&& s.DivisionId == filter.DivisionId
				&& s.StandardId == filter.ClassId
				&& s.AcademicMediumId == academicMediumId
				&& s.Status == StudentLifeCycleStatusEnum.Enrolled
				&& !s.IsDeleted
			).OrderBy(student => student.Id).Select(student => new
			{
				student.Id, student.RollNo, student.GrNo, student.GrNumber, student.FirstName, student.MiddleName, student.LastName
			})
		);

		var lateStudents = await _eligibility.GetLateStudentIdsAsync(homework.AcademicYearId, filter.DivisionId,
			LearningTaskEnrollmentEligibility.AssignedDate(homework, filter.DivisionId), students.Select(student => student.Id).ToArray());

		// 4. Get existing submissions for this homework and division
		if (studentId.HasValue && (students.Count == 0 || lateStudents.Contains(studentId.Value)))
			throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);
		var submissionsQuery = (await _submissionRepository.GetQueryableAsync()).Where(row =>
			row.HomeworkAssignmentId == filter.HomeworkId && row.DivisionId == filter.DivisionId &&
			(!studentId.HasValue || row.StudentId == studentId.Value));
		if (studentId.HasValue)
			submissionsQuery = await EvaluationSubmissionRead.KeepLatestAsync(submissionsQuery, _asyncExecuter);
		var submissions = await _asyncExecuter.ToListAsync(EvaluationSubmissionRead.Project(submissionsQuery,
			filter.Lightweight && !studentId.HasValue));

		// Use the latest row if legacy data already contains duplicate submissions.
		var submissionDict = submissions
			.GroupBy(s => s.StudentId)
			.ToDictionary(
				g => g.Key,
				g => g.OrderByDescending(s => s.SubmissionDate ?? DateTimeOffset.MinValue)
					.ThenByDescending(s => s.CreationTime)
					.First());

		// 5. Resolve homework type name: prefer new HomeworkType, fall back to legacy HomeworkAssignmentType
		var homeworkTypeName = homework.HomeworkType?.Name
			?? homework.HomeworkAssignmentType?.Name
			?? "Homework";
		var taskRubricTotalMarks = await _asyncExecuter.FirstOrDefaultAsync((await _rubricRepository.GetQueryableAsync()).Where(r =>
				r.HomeworkId == homework.Id &&
				!r.IsTemplate &&
				r.Status != RubricStatus.Archived)
			.OrderByDescending(r => r.CreationTime)
			.Select(r => (decimal?)r.TotalMarks));

		// 6. Build response - Left join students with submissions
		var submissionDtos = new List<HomeworkSubmissionDto>();

		foreach (var student in students)
		{
			var submission = submissionDict.ContainsKey(student.Id)
				? submissionDict[student.Id]
				: null;

			var dto = new HomeworkSubmissionDto
			{
				Id = submission?.Id.ToString() ?? Guid.Empty.ToString(),
				StudentId = student.Id,
				IsLateJoiner = lateStudents.Contains(student.Id),
				EligibilityReason = lateStudents.Contains(student.Id) ? LearningTaskEnrollmentEligibility.LateJoinerReason : null,
				RollNumber = student.RollNo?.ToString() ?? string.Empty,
				GrNumber = student.GrNumber ?? student.GrNo?.ToString() ?? string.Empty,
				StudentName =
					$"{student.FirstName} {student.MiddleName} {student.LastName}".Trim(),
				Homework = homework.Title,
				HomeworkType = homeworkTypeName,
				SubmissionType = (int) homework.SubmissionType,
				SubmissionDate = submission?.SubmissionDate?.ToString("dd-MM-yyyy"),
				DueDate = homework.DueDate?.ToString("dd-MM-yyyy")
					?? homework.DivisionSchedules.FirstOrDefault(ds => ds.DivisionId == filter.DivisionId)?.DueDate.ToString("dd-MM-yyyy")
					?? string.Empty,
				Marks = submission?.Marks,
				TotalMarks = submission?.TotalMarks ?? taskRubricTotalMarks,
				Feedback = submission?.Feedback,
				Remarks = submission?.Remarks,
				Status = (int) (submission?.Status ?? SubmissionStatus.NotSubmitted),
				SubmissionStatusLabel = GetSubmissionStatusLabel(submission?.Status ?? SubmissionStatus.NotSubmitted),
				EvaluationStatus = GetEvaluationStatus(submission?.Status, submission?.Feedback),
				FeedbackStatus = string.IsNullOrWhiteSpace(submission?.Feedback) ? "Feedback Pending" : "Feedback Added",
				Percentage = CalculatePercentage(submission?.Marks, submission?.TotalMarks ?? taskRubricTotalMarks),
				SubmittedContent = submission?.Status == SubmissionStatus.Draft ? null : submission?.SubmittedContent,
				SubmittedDocumentUrl = submission?.Status == SubmissionStatus.Draft ? null : submission?.SubmittedDocumentUrl,
				OriginalFileName = submission?.Status == SubmissionStatus.Draft ? null : submission?.OriginalFileName,
				SubmissionAttachments = SubmissionAttachmentMapper.Map(submission)
			};

			if (dto.IsLateJoiner)
			{
				dto.EvaluationStatus = "Not Applicable";
				dto.SubmissionStatusLabel = "Not Applicable";
				dto.FeedbackStatus = "Not Applicable";
			}
			submissionDtos.Add(dto);
		}

		// 7. Sort by roll number
		submissionDtos = submissionDtos.OrderBy(s =>
		{
			if (int.TryParse(s.RollNumber, out var rollNo))
				return rollNo;
			return int.MaxValue;
		}).ToList();

		// 8. Build and return response
		return new HomeworkSubmissionsResponseDto
		{
			HomeworkId = homework.Id.ToString(),
			HomeworkTitle = homework.Title,
			ClassId = filter.ClassId.ToString(),
			DivisionId = filter.DivisionId.ToString(),
			SubjectId = filter.SubjectId.ToString(),
			SubmissionType = (int) homework.SubmissionType,
			Summary = BuildSummary(submissionDtos),
			Data = submissionDtos
		};
	}

	private static EvaluationWorkspaceSummaryDto BuildSummary(List<HomeworkSubmissionDto> submissions)
	{
		submissions = submissions.Where(row => !row.IsLateJoiner).ToList();
		var reviewedRows = submissions.Where(s => s.Marks.HasValue && s.TotalMarks.HasValue).ToList();

		return new EvaluationWorkspaceSummaryDto
		{
			TotalStudents = submissions.Count,
			Submitted = submissions.Count(s => s.Status is (int)SubmissionStatus.Submitted or (int)SubmissionStatus.Late or (int)SubmissionStatus.Reviewed or (int)SubmissionStatus.NeedsReview),
			NotSubmitted = submissions.Count(s => s.Status is (int)SubmissionStatus.NotSubmitted or (int)SubmissionStatus.Draft),
			Reviewed = submissions.Count(s => s.Status == (int)SubmissionStatus.Reviewed),
			NeedsReview = submissions.Count(s => s.Status is (int)SubmissionStatus.Submitted or (int)SubmissionStatus.Late or (int)SubmissionStatus.NeedsReview),
			Late = submissions.Count(s => s.Status == (int)SubmissionStatus.Late),
			TotalMarks = reviewedRows.Select(s => s.TotalMarks).FirstOrDefault(x => x.HasValue),
			AverageMarks = reviewedRows.Count == 0 ? null : Math.Round(reviewedRows.Average(s => s.Marks!.Value), 2)
		};
	}

	private static decimal? CalculatePercentage(decimal? marks, decimal? totalMarks)
	{
		return marks.HasValue && totalMarks.HasValue && totalMarks.Value > 0
			? Math.Round(marks.Value / totalMarks.Value * 100, 2)
			: null;
	}

	private static string GetEvaluationStatus(SubmissionStatus? status, string? feedback)
	{
		if (status == SubmissionStatus.Reviewed)
		{
			return "Reviewed";
		}

		if (status == SubmissionStatus.NeedsReview)
		{
			return "Needs Review";
		}

		if (!string.IsNullOrWhiteSpace(feedback))
		{
			return "Reviewed";
		}

		return status is SubmissionStatus.Submitted or SubmissionStatus.Late
			? "Needs Review"
			: "Not Started";
	}

	private static string GetSubmissionStatusLabel(SubmissionStatus status)
	{
		return status switch
		{
			SubmissionStatus.NotSubmitted => "Not Submitted",
			SubmissionStatus.NeedsReview => "Needs Review",
			_ => status.ToString()
		};
	}

	/// <summary>
	/// Gives or updates feedback for a student's homework
	/// </summary>
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
	[UnitOfWork(true)]
	public virtual async Task<FeedbackResponseDto> GiveFeedbackAsync(
		Guid homeworkId,
		Guid studentId,
		Guid academicMediumId,
		GiveFeedbackDto input
	)
	{
		// 1. Validate homework (load with DivisionSchedules to support V2 homeworks)
		var homeworkQuery = await _homeworkRepository.WithDetailsAsync(h => h.DivisionSchedules);
		var homework = await _asyncExecuter.FirstOrDefaultAsync(
			homeworkQuery.Where(h => h.Id == homeworkId && h.EducationMediumId == academicMediumId)
		);

		if (homework == null)
		{
			throw new BusinessException("ShikshaMitra.Homework:NotFound")
				.WithData("HomeworkId", homeworkId);
		}
		EnsureHomeworkOpenForEvaluation(homework);

		var student = await _asyncExecuter.FirstOrDefaultAsync((await _studentRepository.GetQueryableAsync())
			.Where(x => x.Id == studentId).Select(x => new { x.DivisionId }))
			?? throw new EntityNotFoundException(typeof(Student), studentId);

		// 3. Validate feedback data
		EnsureFeedbackStatusAllowed(input);

		// 4. Get or create submission
		var submission = await _submissionRepository.GetSubmissionByStudentAndHomeworkAsync(
			studentId,
			homeworkId
		);
		var divisionId = submission?.DivisionId ?? ResolveStudentDivisionForHomework(studentId, student.DivisionId, homework);
		await _homeworkAppService.EnsureCurrentUserCanEvaluateDivisionAsync(homework, divisionId);
		await _eligibility.EnsureEligibleAsync(homework.AcademicYearId, divisionId,
			LearningTaskEnrollmentEligibility.AssignedDate(homework, divisionId), studentId);
		if (!homework.IsPublishedForDivision(divisionId, DateTime.UtcNow))
			throw new BusinessException("ShikshaMitra.Homework:NotPublished");

		if (submission == null)
		{
			if (homework.SubmissionType != SubmissionType.InPersonSubmission)
			{
				throw new BusinessException("ShikshaMitra.Submission:CannotEvaluateMissingSubmission")
					.WithData("StudentId", studentId)
					.WithData("HomeworkId", homeworkId);
			}

			var dueDate = homework.DivisionSchedules.FirstOrDefault(ds => ds.DivisionId == divisionId)?.DueDate
				?? homework.DueDate
				?? DateTime.UtcNow;

			submission = await _submissionManager.CreateOrGetSubmissionAsync(
				homeworkId,
				studentId,
				divisionId,
				dueDate,
				CurrentTenant.Id
			);
		}

		EnsureSubmissionCanBeEvaluated(submission);

		// 5. Update feedback
		var preservedRemarks = input.Remarks ?? submission.Remarks;
		var previousStatus = submission.Status;
		var startsRevisionRequest = LearningTaskFeedbackEventCapture.StartsRevisionRequest(submission, input.Status);
		submission.UpdateFeedback(
			submission.Marks,
			submission.TotalMarks,
			input.Feedback,
			preservedRemarks,
			input.Status,
			CurrentUser.Id!.Value
		);

		// 6. Save changes
		await _submissionRepository.UpdateAsync(submission, autoSave: true);
		await _feedbackEvents.CaptureAsync(submission, previousStatus, CurrentUser.Id, startsRevisionRequest);

		// 7. Build and return response
		return new FeedbackResponseDto
		{
			Message = L["ShikshaMitra.Homework:FeedbackUpdatedSuccessfully"],
			Data = new FeedbackDataDto
			{
				SubmissionId = submission.Id.ToString(),
				StudentId = studentId.ToString(),
				HomeworkId = homeworkId.ToString(),
				Marks = submission.Marks,
				TotalMarks = submission.TotalMarks,
				Feedback = input.Feedback,
				Remarks = preservedRemarks,
				Status = input.Status.ToString()
			}
		};
	}

	/// <summary>
	/// Updates submission status only
	/// </summary>
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
	public async Task<MessageResponseDto> UpdateStatusAsync(
		Guid homeworkId,
		Guid studentId,
		Guid academicMediumId,
		UpdateSubmissionStatusDto input
	)
	{
		// 1. Validate homework (load with DivisionSchedules to support V2 homeworks)
		var homeworkQuery = await _homeworkRepository.WithDetailsAsync(h => h.DivisionSchedules);
		var homework = await _asyncExecuter.FirstOrDefaultAsync(
			homeworkQuery.Where(h => h.Id == homeworkId && h.EducationMediumId == academicMediumId)
		);

		if (homework == null)
		{
			throw new BusinessException("ShikshaMitra.Homework:NotFound")
				.WithData("HomeworkId", homeworkId);
		}
		EnsureHomeworkOpenForEvaluation(homework);

		var submission = await _submissionRepository.GetSubmissionByStudentAndHomeworkAsync(
			studentId,
			homeworkId
		);

		if (submission == null)
		{
			throw new BusinessException("ShikshaMitra.Submission:CannotUpdateMissingSubmission")
				.WithData("StudentId", studentId)
				.WithData("HomeworkId", homeworkId);
		}

		await _homeworkAppService.EnsureCurrentUserCanEvaluateDivisionAsync(homework, submission.DivisionId);
		await _eligibility.EnsureEligibleAsync(homework.AcademicYearId, submission.DivisionId,
			LearningTaskEnrollmentEligibility.AssignedDate(homework, submission.DivisionId), studentId);
		if (!homework.IsPublishedForDivision(submission.DivisionId, DateTime.UtcNow))
			throw new BusinessException("ShikshaMitra.Homework:NotPublished");
		EnsureStatusTransitionAllowed(submission, input.Status);

		// 3. Update status
		submission.UpdateStatus(input.Status);

		// 4. Save changes
		await _submissionRepository.UpdateAsync(submission, autoSave: true);

		// 5. Return response
		return new MessageResponseDto
		{
			Message = L["ShikshaMitra.Homework:StatusUpdatedSuccessfully"]
		};
	}

	private static void EnsureHomeworkOpenForEvaluation(HomeworkAssignmentEntity homework)
	{
		var published = homework.Status == HomeworkStatus.Published || homework.IsPublished || homework.HasPublishedDivisions;
		if (!published)
		{
			throw new BusinessException("ShikshaMitra.Homework:NotPublished");
		}

		if (homework.Status == HomeworkStatus.Closed)
		{
			throw new BusinessException("ShikshaMitra.Homework:Closed");
		}
	}

	private static void EnsureFeedbackStatusAllowed(GiveFeedbackDto input)
	{
		if (input.Status == SubmissionStatus.Reviewed && string.IsNullOrWhiteSpace(input.Feedback))
		{
			throw new BusinessException("ShikshaMitra.Submission:ReviewRequiresFeedback");
		}

		if (input.Status == SubmissionStatus.NeedsReview && string.IsNullOrWhiteSpace(input.Remarks))
		{
			throw new BusinessException("ShikshaMitra.Submission:ReviewChangeReasonRequired");
		}

		if (input.Status == SubmissionStatus.Excused && string.IsNullOrWhiteSpace(input.Remarks))
		{
			throw new BusinessException("ShikshaMitra.Submission:ExcuseReasonRequired");
		}
	}

	private static void EnsureSubmissionCanBeEvaluated(StudentSubmissionEntity submission)
	{
		if (submission.Status is SubmissionStatus.NotSubmitted or SubmissionStatus.Draft)
		{
			throw new BusinessException("ShikshaMitra.Submission:NotSubmittedYet")
				.WithData("SubmissionId", submission.Id);
		}
	}

	private static Guid ResolveStudentDivisionForHomework(Guid studentId, Guid? studentDivisionId, HomeworkAssignmentEntity homework)
	{
		var divisionId = studentDivisionId
			?? throw new BusinessException("ShikshaMitra.Homework:StudentDivisionRequired")
				.WithData("StudentId", studentId);

		if (homework.DivisionId.HasValue && homework.DivisionId.Value != divisionId)
		{
			throw new BusinessException("ShikshaMitra.Homework:StudentNotInAssignedDivision")
				.WithData("StudentId", studentId)
				.WithData("DivisionId", divisionId);
		}

		if (homework.DivisionSchedules.Any() &&
			homework.DivisionSchedules.All(ds => ds.DivisionId != divisionId))
		{
			throw new BusinessException("ShikshaMitra.Homework:StudentNotInAssignedDivision")
				.WithData("StudentId", studentId)
				.WithData("DivisionId", divisionId);
		}

		return divisionId;
	}

	private static void EnsureStatusTransitionAllowed(StudentSubmissionEntity submission, SubmissionStatus requestedStatus)
	{
		if (submission.Status == SubmissionStatus.Reviewed && requestedStatus != SubmissionStatus.Reviewed)
		{
			throw new BusinessException("ShikshaMitra.Submission:ReviewedSubmissionLocked")
				.WithData("SubmissionId", submission.Id);
		}

		if (requestedStatus == SubmissionStatus.Reviewed)
		{
			throw new BusinessException("ShikshaMitra.Submission:UseFeedbackToReview");
		}

		if (requestedStatus == SubmissionStatus.NotSubmitted && submission.SubmissionDate.HasValue)
		{
			throw new BusinessException("ShikshaMitra.Submission:CannotMarkSubmittedWorkNotSubmitted")
				.WithData("SubmissionId", submission.Id);
		}
	}
}
