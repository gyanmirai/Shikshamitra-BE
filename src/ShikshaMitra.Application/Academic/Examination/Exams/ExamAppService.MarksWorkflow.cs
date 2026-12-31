using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Entities;
using System;
using Volo.Abp;
using System.Linq;

using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Identity;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;
using ShikshaMitra.Academic.Examination.SeatAllocation;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.Academic.Examination.Exams;

public partial class ExamAppService
{
	private async Task<ExamMarksWorkflowState> GetOrCreateWorkflowStateAsync(Guid examId, Guid subjectId, Guid divisionId, bool autoSave = true)
	{
		var existing = (await examMarksWorkflowStateRepository.GetListAsync(
			w => w.ExamId == examId && w.SubjectId == subjectId && w.DivisionId == divisionId))
			.FirstOrDefault();

		if (existing != null) return existing;

		var state = new ExamMarksWorkflowState(GuidGenerator.Create(), examId, subjectId, divisionId, CurrentTenant.Id);
		await examMarksWorkflowStateRepository.InsertAsync(state, autoSave: autoSave);
		return state;
	}

	internal async Task<Exam> EnsureMarksWorkflowTargetAsync(Guid examId, Guid subjectId, Guid divisionId)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureMarksDivisionAccessAsync(exam, divisionId);

		if (exam.ExamSubjects.All(s => s.SubjectId != subjectId))
		{
			throw new UserFriendlyException("Selected subject does not belong to this exam.");
		}

		await EnsureElectiveSubjectUsableForDivisionAsync(exam, subjectId, divisionId);

		return exam;
	}

	private static MarksWorkflowActionResponseDto BuildWorkflowResponse(string message, Guid examId, MarksWorkflowActionInput input, ExamMarksWorkflowStatus status)
	{
		return new MarksWorkflowActionResponseDto
		{
			Message = message,
			ExamId = examId,
			DivisionId = input.DivisionId,
			SubjectId = input.SubjectId,
			WorkflowStatus = (int) status,
			UpdatedAt = DateTime.UtcNow
		};
	}

	// ─── 1. Save Draft ─────────────────────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Add)]
	[UnitOfWork(true)]
	public virtual async Task<MarksWorkflowActionResponseDto> SaveDraftAsync(Guid examId, MarksWorkflowActionInput input)
	{
		await EnsureMarksWorkflowTargetAsync(examId, input.SubjectId, input.DivisionId);
		await LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>().LockAsync(examId, input.SubjectId, input.DivisionId);
		var state = await GetOrCreateWorkflowStateAsync(examId, input.SubjectId, input.DivisionId);

		EnsureMarksEditableState(state);

		// Draft keeps the status at Draft (0); if already beyond Draft, do not regress.
		if (state.Status == ExamMarksWorkflowStatus.Draft)
			await examMarksWorkflowStateRepository.UpdateAsync(state, autoSave: true);

		return BuildWorkflowResponse("Draft saved successfully.", examId, input, state.Status);
	}

	// ─── 2. Submit Marks ───────────────────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Add)]
	[UnitOfWork(true)]
	public virtual async Task<MarksWorkflowActionResponseDto> SubmitMarksAsync(Guid examId, MarksWorkflowActionInput input)
	{
		var notification = LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>();
		await notification.LockAsync(examId, input.SubjectId, input.DivisionId);
		var exam = await EnsureMarksWorkflowTargetAsync(examId, input.SubjectId, input.DivisionId);
		var state = await GetOrCreateWorkflowStateAsync(examId, input.SubjectId, input.DivisionId);

		if (state.Status is not (ExamMarksWorkflowStatus.Draft or ExamMarksWorkflowStatus.ChangesRequested))
			throw new UserFriendlyException("Marks can only be submitted from Draft or Changes Requested status.");

		var subject = exam.ExamSubjects.First(item => item.SubjectId == input.SubjectId);
		var enrolledStudents = await GetMarkableStudentsQueryAsync(exam, subject, input.DivisionId);
		var enteredMarks = (await examMarkRepository.GetQueryableAsync()).Where(m =>
			m.ExamId == examId && m.SubjectId == input.SubjectId && m.DivisionId == input.DivisionId);
		if (await AsyncExecuter.AnyAsync(enrolledStudents.Where(student => !enteredMarks.Any(mark => mark.StudentId == student.Id))))
			throw new UserFriendlyException("All students must have marks entered before submission.");

		var validation = await ValidateMarksAsync(examId, input);
		if (!validation.IsValid)
			throw new UserFriendlyException("Please resolve blocking marks validation issues before submission.");

		var submitterId = CurrentUser.Id ?? throw new UserFriendlyException("Sign in to submit marks for review.");
		state.Submit(submitterId);
		await examMarksWorkflowStateRepository.UpdateAsync(state, autoSave: true);
		await notification.CaptureAsync(state);

		return BuildWorkflowResponse("Marks submitted for verification.", examId, input, ExamMarksWorkflowStatus.Submitted);
	}

	// ─── 3. Verify Marks ───────────────────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Verify)]
	[UnitOfWork(true)]
	public virtual async Task<MarksWorkflowActionResponseDto> VerifyMarksAsync(Guid examId, MarksWorkflowActionInput input)
	{
		var notification = LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>();
		await notification.LockAsync(examId, input.SubjectId, input.DivisionId);
		await EnsureMarksWorkflowTargetAsync(examId, input.SubjectId, input.DivisionId);
		var state = await GetOrCreateWorkflowStateAsync(examId, input.SubjectId, input.DivisionId);

		if (state.Status != ExamMarksWorkflowStatus.Submitted)
			throw new UserFriendlyException("Marks can only be verified from Submitted status.");
		var submitterId = state.SubmittedByUserId ?? state.LastModifierId
			?? throw new UserFriendlyException("The original submitter is unknown. Request corrections so the marks can be resubmitted.");
		EnsureIndependentMarksReviewer(submitterId);

		var validation = await ValidateMarksAsync(examId, input);
		if (!validation.IsValid)
			throw new UserFriendlyException("Please resolve blocking marks validation issues before verification.");

		state.TransitionTo(ExamMarksWorkflowStatus.Verified);
		await examMarksWorkflowStateRepository.UpdateAsync(state, autoSave: true);

		return BuildWorkflowResponse("Marks verified successfully.", examId, input, ExamMarksWorkflowStatus.Verified);
	}

	// ─── 4. Publish and Lock Marks ─────────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Publish)]
	[UnitOfWork(true)]
	public virtual async Task<MarksWorkflowActionResponseDto> PublishAndLockAsync(Guid examId, MarksWorkflowActionInput input)
	{
		await EnsureMarksWorkflowTargetAsync(examId, input.SubjectId, input.DivisionId);
		await LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>().LockAsync(examId, input.SubjectId, input.DivisionId);
		var state = await GetOrCreateWorkflowStateAsync(examId, input.SubjectId, input.DivisionId);

		if (state.Status != ExamMarksWorkflowStatus.Verified)
			throw new UserFriendlyException("Marks can only be published from Verified status.");

		var validation = await ValidateMarksAsync(examId, input);
		if (!validation.IsValid)
			throw new UserFriendlyException("Please resolve blocking marks validation issues before publishing.");

		// Publish all marks for this exam/subject/division
		var marks = await examMarkRepository.GetListAsync(m =>
			m.ExamId == examId && m.SubjectId == input.SubjectId && m.DivisionId == input.DivisionId);

		if (marks.Count == 0)
			throw new UserFriendlyException("No marks found to publish.");

		foreach (var mark in marks)
			mark.Publish();

		await examMarkRepository.UpdateManyAsync(marks, autoSave: true);

		state.TransitionTo(ExamMarksWorkflowStatus.Published);
		await examMarksWorkflowStateRepository.UpdateAsync(state, autoSave: true);

		return BuildWorkflowResponse("Marks published and locked successfully.", examId, input, ExamMarksWorkflowStatus.Published);
	}

	// ─── 6. Update Student Attendance ──────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Add)]
	[UnitOfWork(true)]
	public virtual async Task<UpdateStudentAttendanceResponseDto> UpdateStudentAttendanceAsync(
		Guid examId, Guid studentId, Guid subjectId, UpdateStudentAttendanceDto input)
	{
		var student = await studentRepository.GetAsync(studentId);

		var divisionId = student.DivisionId
			?? throw new UserFriendlyException("Student is not assigned to a division.");

		await EnsureMarksWorkflowTargetAsync(examId, subjectId, divisionId);
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureStudentCanTakeSubjectAsync(exam, subjectId, student);
		await LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>().LockAsync(examId, subjectId, divisionId);
		await EnsureOfficialResultAllowsMarkChangesAsync(examId, divisionId);

		// Check for locked state
		var state = (await examMarksWorkflowStateRepository.GetListAsync(
			w => w.ExamId == examId && w.SubjectId == subjectId && w.DivisionId == divisionId))
			.FirstOrDefault();

		if (state != null)
		{
			EnsureMarksEditableState(state);
		}

		if (!Enum.IsDefined(typeof(ExamAttendanceStatus), input.AttendanceStatus))
			throw new UserFriendlyException("Invalid attendance status.");

		var attendanceStatus = (ExamAttendanceStatus) input.AttendanceStatus;

		var existing = (await examMarkRepository.GetListAsync(m =>
			m.ExamId == examId && m.StudentId == studentId && m.SubjectId == subjectId))
			.FirstOrDefault();

		EnsureMarkMatchesDivision(existing, divisionId);
		if (existing?.IsPublished == true)
			throw new BusinessException("Academic:Exam:MarksAlreadyPublished", "Cannot update attendance as marks have already been published");

		if (existing != null)
		{
			existing.UpdateAttendance(attendanceStatus);
			await examMarkRepository.UpdateAsync(existing, autoSave: true);
		}
		else
		{
			var mark = new ExamMark(
				GuidGenerator.Create(),
				examId,
				studentId,
				subjectId,
				divisionId,
				marksObtained: null,
				isAbsent: attendanceStatus != ExamAttendanceStatus.Present,
				feedback: null,
				CurrentTenant.Id);
			mark.UpdateAttendance(attendanceStatus);
			await examMarkRepository.InsertAsync(mark, autoSave: true);
		}

		return new UpdateStudentAttendanceResponseDto
		{
			Message = "Attendance updated successfully.",
			ExamId = examId,
			StudentId = studentId,
			SubjectId = subjectId,
			AttendanceStatus = input.AttendanceStatus
		};
	}

	// ─── 7. Get Marks Summary ──────────────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.View)]
	public async Task<GetExamMarksSummaryResponseDto> GetMarksSummaryAsync(GetExamMarksSummaryInput input)
	{
		var exam = await examRepository.GetAsync(input.ExamId, includeDetails: true);
		await EnsureMarksDivisionAccessAsync(exam, input.DivisionId);

		var examSubject = exam.ExamSubjects.FirstOrDefault(s => s.SubjectId == input.SubjectId)
			?? throw new UserFriendlyException("Subject not found in this exam.");

		var subjectName = await AsyncExecuter.FirstOrDefaultAsync((await subjectRepository.GetQueryableAsync()).Where(s => s.Id == input.SubjectId).Select(s => s.Name));
		var divisionName = await AsyncExecuter.FirstOrDefaultAsync((await divisionRepository.GetQueryableAsync()).Where(d => d.Id == input.DivisionId).Select(d => d.Name));
		var standardName = await AsyncExecuter.FirstOrDefaultAsync((await standardRepository.GetQueryableAsync()).Where(s => s.Id == exam.StandardId).Select(s => s.Name));
		var enrolledStudents = await GetMarkableStudentsQueryAsync(exam, examSubject, input.DivisionId);
		var totalStudents = await AsyncExecuter.CountAsync(enrolledStudents);
		var marksEntered = await AsyncExecuter.CountAsync((await examMarkRepository.GetQueryableAsync()).Where(m =>
			m.ExamId == input.ExamId && m.SubjectId == input.SubjectId && m.DivisionId == input.DivisionId &&
			(m.MarksObtained.HasValue || m.AttendanceStatus != ExamAttendanceStatus.Present) &&
			enrolledStudents.Any(student => student.Id == m.StudentId)));
		var pending = totalStudents - marksEntered;

		var allWorkflowStates = await examMarksWorkflowStateRepository.GetListAsync(
			w => w.ExamId == input.ExamId && w.DivisionId == input.DivisionId);
		var requiredSubjectIds = await GetRequiredSubjectIdsForDivisionAsync(exam, input.DivisionId);

		var publishedSubjectIds = allWorkflowStates
			.Where(w => w.Status == ExamMarksWorkflowStatus.Published)
			.Select(w => w.SubjectId)
			.ToHashSet();

		var pendingPublishedCount = requiredSubjectIds.Count(subjectId => !publishedSubjectIds.Contains(subjectId));

		var workflowState = allWorkflowStates.FirstOrDefault(w => w.SubjectId == input.SubjectId);

		return new GetExamMarksSummaryResponseDto
		{
			ExamId = exam.Id,
			ExamName = exam.ExamName,
			SubjectName = subjectName ?? string.Empty,
			ClassName = standardName ?? string.Empty,
			DivisionName = divisionName ?? string.Empty,
			MaxMarks = examSubject.TotalMarks ?? 0,
			PassingMarks = examSubject.PassingMarks ?? 0,
			ExamDate = examSubject.ExamDate,
			TotalStudents = totalStudents,
			MarksEntered = marksEntered,
			Pending = pending < 0 ? 0 : pending,
			WorkflowStatus = workflowState != null ? (int) workflowState.Status : (int) ExamMarksWorkflowStatus.Draft,
			PendingPublishedCount = pendingPublishedCount
		};
	}

	// ─── 8. Bulk Save Marks ────────────────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Add)]
	[UnitOfWork(true)]
	public virtual async Task<MarksWorkflowActionResponseDto> BulkSaveMarksAsync(Guid examId, BulkSaveMarksInputDto input)
	{
		var exam = await EnsureMarksWorkflowTargetAsync(examId, input.SubjectId, input.DivisionId);
		await LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>().LockAsync(examId, input.SubjectId, input.DivisionId);
		await EnsureOfficialResultAllowsMarkChangesAsync(examId, input.DivisionId);
		var state = await GetOrCreateWorkflowStateAsync(examId, input.SubjectId, input.DivisionId, autoSave: false);

		EnsureMarksEditableState(state);

		var examSubject = exam.ExamSubjects.FirstOrDefault(s => s.SubjectId == input.SubjectId)
			?? throw new UserFriendlyException("Subject not found in this exam");

		if (input.Rows.Count == 0)
			throw new UserFriendlyException("At least one marks row is required.");

		var duplicateStudentIds = input.Rows
			.GroupBy(r => r.StudentId)
			.Where(g => g.Count() > 1)
			.Select(g => g.Key)
			.ToList();

		if (duplicateStudentIds.Count > 0)
			throw new UserFriendlyException("Duplicate student marks rows are not allowed.");

		var studentIds = input.Rows.Select(row => row.StudentId).ToList();
		var existingMarks = await examMarkRepository.GetListAsync(m =>
			m.ExamId == examId && m.SubjectId == input.SubjectId && studentIds.Contains(m.StudentId));
		var marksLookup = existingMarks.ToDictionary(m => m.StudentId);
		var studentQuery = await studentRepository.GetQueryableAsync();
		var students = await AsyncExecuter.ToListAsync(studentQuery
			.Where(student => studentIds.Contains(student.Id))
			.Select(student => new { student.Id, student.DivisionId }));
		var studentsById = students.ToDictionary(student => student.Id);
		var enrolledStudents = (await GetEnrolledExamStudentsQueryAsync(exam.StandardId, [input.DivisionId]))
			.Where(student => studentIds.Contains(student.Id));
		var lateEnrollments = await GetLateExamEnrollmentsAsync(exam, examSubject, input.DivisionId);
		var eligibility = await AsyncExecuter.ToListAsync(enrolledStudents.Select(student => new
		{
			student.Id,
			IsLate = lateEnrollments.Any(enrollment => enrollment.StudentId == student.Id &&
				enrollment.AcademicYearId == student.AcademicYearId)
		}));
		var isLateByStudentId = eligibility.ToDictionary(student => student.Id, student => student.IsLate);
		var electiveGroupId = await GetElectiveGroupIdForSubjectAsync(exam.StandardId, input.SubjectId);
		var selections = electiveGroupId.HasValue
			? await studentElectiveSelectionRepository.GetListAsync(selection =>
				studentIds.Contains(selection.StudentId) && selection.ElectiveGroupId == electiveGroupId.Value)
			: new List<StudentElectiveSelection>();
		var selectionsByStudent = selections.GroupBy(selection => selection.StudentId)
			.ToDictionary(group => group.Key, group => group.First());

		// Validate the complete submission before mutating marks or flushing the unit of work.
		foreach (var row in input.Rows)
		{
			if (!studentsById.TryGetValue(row.StudentId, out var student))
				throw new EntityNotFoundException(typeof(Student), row.StudentId);
			if (student.DivisionId != input.DivisionId)
				throw new UserFriendlyException("Student does not belong to the selected division.");
			if (!isLateByStudentId.TryGetValue(row.StudentId, out var isLate))
				throw new UserFriendlyException("Student is not actively enrolled in the selected exam division.");
			if (isLate)
				throw new UserFriendlyException(LateExamEnrollmentMessage);
			if (electiveGroupId.HasValue)
			{
				if (!selectionsByStudent.TryGetValue(row.StudentId, out var selection) || !selection.IsLocked)
					throw new UserFriendlyException("Elective subject assignment is pending for this student. Please lock elective subject selection before entering marks.");
				if (selection.SelectedSubjectId != input.SubjectId)
					throw new UserFriendlyException("This student is not assigned to the selected elective subject.");
			}

			marksLookup.TryGetValue(row.StudentId, out var mark);
			EnsureMarkMatchesDivision(mark, input.DivisionId);
			if (mark?.IsPublished == true)
				throw new BusinessException("Academic:Exam:MarksAlreadyPublished", "Cannot update marks as they have already been published");

			if (row.ObtainedMarks.HasValue && (row.ObtainedMarks.Value < 0 || row.ObtainedMarks.Value > (examSubject.TotalMarks ?? 100)))
				throw new UserFriendlyException($"Obtained marks must be between 0 and {examSubject.TotalMarks ?? 100}");
		}

		var marksToInsert = new List<ExamMark>();
		var marksToUpdate = new List<ExamMark>();
		foreach (var row in input.Rows)
		{
			var attendanceStatus = (ExamAttendanceStatus) row.AttendanceStatus;
			var isPresent = attendanceStatus == ExamAttendanceStatus.Present;
			marksLookup.TryGetValue(row.StudentId, out var existing);

			if (existing != null)
			{
				existing.UpdateAttendance(attendanceStatus);
				if (isPresent)
					existing.Update(row.ObtainedMarks, isAbsent: false, row.Feedback);
				marksToUpdate.Add(existing);
			}
			else
			{
				var mark = new ExamMark(
					GuidGenerator.Create(),
					examId,
					row.StudentId,
					input.SubjectId,
					input.DivisionId,
					marksObtained: isPresent ? row.ObtainedMarks : null,
					isAbsent: !isPresent,
					feedback: isPresent ? row.Feedback : null,
					CurrentTenant.Id);
				mark.UpdateAttendance(attendanceStatus);
				marksToInsert.Add(mark);
			}
		}
		if (marksToInsert.Count > 0)
			await examMarkRepository.InsertManyAsync(marksToInsert, autoSave: false);
		if (marksToUpdate.Count > 0)
			await examMarkRepository.UpdateManyAsync(marksToUpdate, autoSave: false);
		await CurrentUnitOfWork!.SaveChangesAsync();

		return BuildWorkflowResponse("Bulk marks saved successfully.", examId, new MarksWorkflowActionInput { SubjectId = input.SubjectId, DivisionId = input.DivisionId }, state.Status);
	}

	// ─── 9. Validate Marks ─────────────────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.View)]
	public async Task<MarksValidationResponseDto> ValidateMarksAsync(Guid examId, MarksWorkflowActionInput input)
	{
		var response = new MarksValidationResponseDto { IsValid = true };

		var exam = await EnsureMarksWorkflowTargetAsync(examId, input.SubjectId, input.DivisionId);
		var examSubject = exam.ExamSubjects.FirstOrDefault(s => s.SubjectId == input.SubjectId)
			?? throw new UserFriendlyException("Subject not found in this exam");

		var enrolledStudents = await AsyncExecuter.ToListAsync(
			(await GetMarkableStudentsQueryAsync(exam, examSubject, input.DivisionId))
				.Select(student => new { student.Id, student.FirstName, student.MiddleName, student.LastName }));

		var existingMarks = await examMarkRepository.GetListAsync(m =>
			m.ExamId == examId && m.SubjectId == input.SubjectId && m.DivisionId == input.DivisionId);
		var marksLookup = existingMarks.ToDictionary(m => m.StudentId);

		var maxMarks = examSubject.TotalMarks ?? 100;
		var passThreshold = examSubject.PassingMarks ?? (maxMarks * 0.33);

		foreach (var student in enrolledStudents)
		{
			marksLookup.TryGetValue(student.Id, out var mark);
			var studentName = $"{student.FirstName} {student.MiddleName} {student.LastName}".Trim();

			if (mark == null)
			{
				response.Blockers.Add(new MarksValidationErrorDto
				{
					Code = "MISSING_ATTENDANCE",
					Message = $"Attendance status is missing for {studentName}.",
					StudentId = student.Id,
					StudentName = studentName
				});
				continue;
			}

			if (mark.AttendanceStatus == ExamAttendanceStatus.Present)
			{
				if (!mark.MarksObtained.HasValue)
				{
					response.Blockers.Add(new MarksValidationErrorDto
					{
						Code = "MISSING_MARKS",
						Message = $"Marks are missing for present student {studentName}.",
						StudentId = student.Id,
						StudentName = studentName
					});
				}
				else
				{
					if (mark.MarksObtained.Value > maxMarks)
					{
						response.Blockers.Add(new MarksValidationErrorDto
						{
							Code = "MARKS_EXCEED_TOTAL",
							Message = $"Marks for {studentName} ({mark.MarksObtained.Value}) exceed total marks ({maxMarks}).",
							StudentId = student.Id,
							StudentName = studentName
						});
					}

					if (mark.MarksObtained.Value < 0)
					{
						response.Blockers.Add(new MarksValidationErrorDto
						{
							Code = "MARKS_NEGATIVE",
							Message = $"Marks for {studentName} ({mark.MarksObtained.Value}) cannot be negative.",
							StudentId = student.Id,
							StudentName = studentName
						});
					}

					if (mark.MarksObtained.Value == 0)
					{
						response.Warnings.Add(new MarksValidationErrorDto
						{
							Code = "ZERO_MARKS_PRESENT",
							Message = $"Present student {studentName} scored zero marks.",
							StudentId = student.Id,
							StudentName = studentName
						});
					}
				}
			}
			else
			{
				if (mark.MarksObtained.HasValue)
				{
					response.Warnings.Add(new MarksValidationErrorDto
					{
						Code = "MARKS_FOR_ABSENT_STUDENT",
						Message = $"Student {studentName} is absent but has obtained marks recorded.",
						StudentId = student.Id,
						StudentName = studentName
					});
				}
			}
		}

		// Analytics checks
		var gradedPresent = existingMarks.Where(m => m.MarksObtained.HasValue && m.AttendanceStatus == ExamAttendanceStatus.Present).ToList();
		if (gradedPresent.Count > 0)
		{
			var fails = gradedPresent.Count(m => m.MarksObtained!.Value < passThreshold);
			var failPercentage = (double) fails / gradedPresent.Count * 100;
			if (failPercentage > 50)
			{
				response.Warnings.Add(new MarksValidationErrorDto
				{
					Code = "HIGH_FAIL_PERCENTAGE",
					Message = $"Unusually high failure rate detected: {Math.Round(failPercentage, 1)}% of students failed this subject."
				});
			}

			var distinctMarks = gradedPresent.Select(m => m.MarksObtained!.Value).Distinct().ToList();
			if (gradedPresent.Count > 1 && distinctMarks.Count == 1)
			{
				response.Warnings.Add(new MarksValidationErrorDto
				{
					Code = "IDENTICAL_MARKS",
					Message = "All students graded have identical marks recorded."
				});
			}
		}

		response.IsValid = response.Blockers.Count == 0;
		return response;
	}

	// ─── 10. Request Changes ───────────────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Verify)]
	[UnitOfWork(true)]
	public virtual async Task<MarksWorkflowActionResponseDto> RequestChangesAsync(Guid examId, RequestChangesInputDto input)
	{
		var notification = LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>();
		await notification.LockAsync(examId, input.SubjectId, input.DivisionId);
		await EnsureMarksWorkflowTargetAsync(examId, input.SubjectId, input.DivisionId);
		var state = await GetOrCreateWorkflowStateAsync(examId, input.SubjectId, input.DivisionId);

		if (state.Status != ExamMarksWorkflowStatus.Submitted)
			throw new UserFriendlyException("Changes can only be requested from Submitted status.");
		EnsureIndependentMarksReviewer(state.SubmittedByUserId ?? state.LastModifierId);

		if (string.IsNullOrWhiteSpace(input.ReviewerNote))
			throw new UserFriendlyException("Reviewer note is required when requesting marks correction.");

		state.TransitionTo(ExamMarksWorkflowStatus.ChangesRequested);
		state.SetReviewerNote(input.ReviewerNote.Trim());
		await examMarksWorkflowStateRepository.UpdateAsync(state, autoSave: true);
		await notification.CaptureAsync(state);

		return BuildWorkflowResponse("Correction requested and note recorded.", examId, new MarksWorkflowActionInput { SubjectId = input.SubjectId, DivisionId = input.DivisionId }, ExamMarksWorkflowStatus.ChangesRequested);
	}

	// ─── 11. Unlock Marks ──────────────────────────────────────────────────────

	private void EnsureIndependentMarksReviewer(Guid? submitterId)
	{
		if (!CurrentUser.Id.HasValue || CurrentUser.Id == submitterId)
			throw new UserFriendlyException("A different staff member must review submitted marks.");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Unlock)]
	[UnitOfWork(true)]
	public virtual async Task<MarksWorkflowActionResponseDto> UnlockMarksAsync(Guid examId, UnlockWorkflowInputDto input)
	{
		await EnsureMarksWorkflowTargetAsync(examId, input.SubjectId, input.DivisionId);
		await LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>().LockAsync(examId, input.SubjectId, input.DivisionId);
		await EnsureOfficialResultAllowsMarkChangesAsync(examId, input.DivisionId);
		var state = await GetOrCreateWorkflowStateAsync(examId, input.SubjectId, input.DivisionId);

		if (state.Status != ExamMarksWorkflowStatus.Published)
			throw new UserFriendlyException("Marks can only be unlocked from Published status.");

		if (string.IsNullOrWhiteSpace(input.Reason))
			throw new UserFriendlyException("Unlock reason is required.");

		// Reset publish state for all marks
		var marks = await examMarkRepository.GetListAsync(m =>
			m.ExamId == examId && m.SubjectId == input.SubjectId && m.DivisionId == input.DivisionId);

		foreach (var mark in marks)
		{
			mark.Unpublish();
		}
		if (marks.Count > 0)
			await examMarkRepository.UpdateManyAsync(marks, autoSave: false);

		state.TransitionTo(ExamMarksWorkflowStatus.Draft);
		state.SetUnlockReason(input.Reason.Trim());
		await examMarksWorkflowStateRepository.UpdateAsync(state, autoSave: true);

		return BuildWorkflowResponse("Marks unlocked successfully back to Draft.", examId, new MarksWorkflowActionInput { SubjectId = input.SubjectId, DivisionId = input.DivisionId }, ExamMarksWorkflowStatus.Draft);
	}
}
