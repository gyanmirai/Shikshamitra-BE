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
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.View)]
	public async Task<GetExamMarksResponseDto> GetMarksAsync(GetExamMarksInput input)
	{
		var exam = await examRepository.GetAsync(input.ExamId, includeDetails: true);
		await EnsureMarksDivisionAccessAsync(exam, input.DivisionId);
		if (input.StandardId.HasValue && input.StandardId != exam.StandardId)
			throw new UserFriendlyException("Selected class does not belong to this exam.");

		var examSubject = exam.ExamSubjects.FirstOrDefault(s => s.SubjectId == input.SubjectId)
			?? throw new UserFriendlyException("Subject not found in this exam");
		var (studentQuery, electiveGroupId) = await GetEligibleStudentsQueryAsync(exam, input.SubjectId, input.DivisionId);
		var lateEnrollments = await GetLateExamEnrollmentsAsync(exam, examSubject, input.DivisionId);
		var lateEnrollmentDates = (await AsyncExecuter.ToListAsync(lateEnrollments
			.Where(enrollment => studentQuery.Any(student => student.Id == enrollment.StudentId &&
				student.AcademicYearId == enrollment.AcademicYearId))
			.Select(enrollment => new { enrollment.StudentId, enrollment.AttendanceStartDate, enrollment.CreationTime })))
			.ToDictionary(enrollment => enrollment.StudentId, enrollment => DateOnly.FromDateTime(
				enrollment.AttendanceStartDate ?? ExamScheduleStatusResolver.GetInstitutionNow(enrollment.CreationTime)));
		// Keep the existing CLR search and null-first roll ordering while loading only display fields.
		var allStudents = await AsyncExecuter.ToListAsync(studentQuery.Select(student => new
		{
			student.Id,
			student.FirstName,
			student.MiddleName,
			student.LastName,
			student.GrNumber,
			student.GrNo,
			student.RollNo
		}));
		if (electiveGroupId.HasValue && allStudents.Count == 0)
			throw new UserFriendlyException("No student in this class and division is assigned to the selected elective subject. Configure marks for the elective subject selected by students.");

		// Apply search filter
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var q = input.Search.Trim().ToLower();
			allStudents = allStudents.Where(s =>
				string.Join(" ", new[] { s.FirstName, s.MiddleName, s.LastName }.Where(name => !string.IsNullOrWhiteSpace(name))).ToLower().Contains(q)
				|| (s.GrNumber ?? s.GrNo?.ToString() ?? string.Empty).ToLower().Contains(q)
				|| (s.RollNo?.ToString() ?? string.Empty).Contains(q)).ToList();
		}

		allStudents = allStudents.OrderBy(s => s.RollNo).ThenBy(s => s.Id).ToList();

		var totalCount = allStudents.Count;
		var totalPages = (int) Math.Ceiling(totalCount / (double) input.PageSize);
		var pagedStudents = allStudents.Skip((input.Page - 1) * input.PageSize).Take(input.PageSize).ToList();

		// Publication applies to the entire subject/division, even when search or paging hides marks.
		var markQuery = (await examMarkRepository.GetQueryableAsync()).Where(mark =>
			mark.ExamId == input.ExamId && mark.SubjectId == input.SubjectId && mark.DivisionId == input.DivisionId);
		var publication = await AsyncExecuter.FirstOrDefaultAsync(markQuery
			.GroupBy(mark => mark.ExamId)
			.Select(group => new { AllPublished = group.All(mark => mark.IsPublished) }));
		var studentIds = pagedStudents.Select(student => student.Id).ToList();
		var existingMarks = await AsyncExecuter.ToListAsync(markQuery.Where(mark => studentIds.Contains(mark.StudentId)));
		var marksLookup = existingMarks.ToDictionary(m => m.StudentId);

		var isPublished = publication?.AllPublished == true;

		// Fetch the specific grading scale configured for this subject
		ICollection<GradeRange> gradeRanges = new List<GradeRange>();
		double scaleTotal = 100.0;
		if (examSubject.GradeScalingId.HasValue)
		{
			var gradingScales = await gradingScaleRepository.WithDetailsAsync(gs => gs.GradeRanges);
			var customScale = await AsyncExecuter.FirstOrDefaultAsync(gradingScales.Where(gs => gs.Id == examSubject.GradeScalingId.Value));
			if (customScale != null)
			{
				gradeRanges = customScale.GradeRanges.OrderByDescending(gr => gr.MinMarks).ToList();
				if (double.TryParse(customScale.TotalMarks, out var parsedTotal))
				{
					scaleTotal = parsedTotal;
				}
			}
		}

		string? GetGrade(double? marks, double totalMarks)
		{
			if (marks == null || totalMarks == 0) return null;
			if (gradeRanges.Any())
			{
				var scaled = (marks.Value / totalMarks) * scaleTotal;
				return gradeRanges.FirstOrDefault(gr => scaled >= gr.MinMarks && scaled <= gr.MaxMarks)?.Grade;
			}
			var pct = (marks.Value / totalMarks) * 100;
			return pct >= 90 ? "A+" : pct >= 80 ? "A" : pct >= 70 ? "B+" : pct >= 60 ? "B"
				 : pct >= 50 ? "C+" : pct >= 40 ? "C" : pct >= 33 ? "D" : "F";
		}

		var items = pagedStudents.Select(student =>
		{
			marksLookup.TryGetValue(student.Id, out var mark);
			var assigned = mark != null;
			return new StudentExamMarksItemDto
			{
				StudentId = student.Id,
				LateEnrollmentDate = lateEnrollmentDates.TryGetValue(student.Id, out var lateDate) ? lateDate : null,
				StudentName = string.Join(" ", new[] { student.FirstName, student.MiddleName, student.LastName }.Where(name => !string.IsNullOrWhiteSpace(name))),
				GrNo = student.GrNumber ?? student.GrNo?.ToString(),
				RollNo = student.RollNo?.ToString(),
				ObtainedMarks = mark?.MarksObtained,
				TotalMarks = examSubject.TotalMarks,
				PassingMarks = examSubject.PassingMarks,
				Grade = assigned ? GetGrade(mark!.MarksObtained, examSubject.TotalMarks ?? 0) : null,
				Feedback = mark?.Feedback,
				Status = mark != null && (mark.MarksObtained.HasValue || mark.AttendanceStatus != ExamAttendanceStatus.Present) ? 1 : 0,
				AttendanceStatus = mark != null ? (int) mark.AttendanceStatus : (int) ExamAttendanceStatus.Present,
				GradeScalingId = examSubject.GradeScalingId
			};
		}).ToList();

		// Fetch workflow state for this exam/subject/division
		var workflowState = (await examMarksWorkflowStateRepository.GetListAsync(
			w => w.ExamId == input.ExamId && w.SubjectId == input.SubjectId && w.DivisionId == input.DivisionId))
			.FirstOrDefault();

		var workflowStatus = workflowState?.Status ?? ExamMarksWorkflowStatus.Draft;

		return new GetExamMarksResponseDto
		{
			ExamId = exam.Id,
			WorkflowStatus = (int) workflowStatus,
			IsDraft = workflowStatus == ExamMarksWorkflowStatus.Draft,
			IsSubmitted = workflowStatus == ExamMarksWorkflowStatus.Submitted,
			IsVerified = workflowStatus == ExamMarksWorkflowStatus.Verified,
			IsPublished = workflowStatus == ExamMarksWorkflowStatus.Published,
			IsMarksPublish = isPublished,
			CurrentPage = input.Page,
			PageSize = input.PageSize,
			TotalCount = totalCount,
			EligibleCount = allStudents.Count(student => !lateEnrollmentDates.ContainsKey(student.Id)),
			TotalPages = totalPages,
			Items = items
		};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Add)]
	[UnitOfWork(true)]
	public virtual async Task<UpdateStudentMarksResponseDto> UpdateStudentMarksAsync(Guid examId, Guid studentId, Guid subjectId, UpdateStudentMarksDto input)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanAccessExamAsync(exam);

		var examSubject = exam.ExamSubjects.FirstOrDefault(s => s.SubjectId == subjectId)
			?? throw new UserFriendlyException("Subject not found in this exam");

		// Verify student exists
		var student = await studentRepository.GetAsync(studentId);
		var divisionId = student.DivisionId
			?? throw new UserFriendlyException("Student is not assigned to a division.");
		await EnsureMarksDivisionAccessAsync(exam, divisionId);
		if (!await AsyncExecuter.AnyAsync((await GetEnrolledExamStudentsQueryAsync(exam.StandardId, [divisionId]))
			.Where(candidate => candidate.Id == studentId)))
			throw new UserFriendlyException("Student is not actively enrolled in the selected exam division.");
		var lateEnrollments = await GetLateExamEnrollmentsAsync(exam, examSubject, divisionId);
		if (await AsyncExecuter.AnyAsync(lateEnrollments.Where(enrollment =>
			enrollment.StudentId == studentId && enrollment.AcademicYearId == student.AcademicYearId)))
			throw new UserFriendlyException(LateExamEnrollmentMessage);
		await EnsureStudentCanTakeSubjectAsync(exam, subjectId, student);
		await LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>().LockAsync(examId, subjectId, divisionId);
		await EnsureOfficialResultAllowsMarkChangesAsync(examId, divisionId);
		await EnsureMarksEditableAsync(examId, subjectId, divisionId);

		// Check if marks are already published
		var existing = (await examMarkRepository.GetListAsync(m =>
			m.ExamId == examId && m.StudentId == studentId && m.SubjectId == subjectId))
			.FirstOrDefault();

		EnsureMarkMatchesDivision(existing, divisionId);

		if (existing?.IsPublished == true)
			throw new BusinessException("Academic:Exam:MarksAlreadyPublished", "Cannot update marks as they have already been published");

		var attendanceStatus = (ExamAttendanceStatus) input.AttendanceStatus;
		var isPresent = attendanceStatus == ExamAttendanceStatus.Present;

		// Validate: marks required only when student is Present
		if (isPresent && input.Marks == null)
			throw new UserFriendlyException("Obtained marks are required for present students.");

		var maxMarks = examSubject.TotalMarks ?? input.TotalMarks;
		if (input.Marks.HasValue && (input.Marks.Value < 0 || input.Marks.Value > maxMarks))
			throw new UserFriendlyException($"Obtained marks must be between 0 and {maxMarks}.");

		// Fetch the specific grading scale configured for this subject
		ICollection<GradeRange> gradeRanges = new List<GradeRange>();
		double scaleTotal = 100.0;
		if (examSubject.GradeScalingId.HasValue)
		{
			var gradingScales = await gradingScaleRepository.WithDetailsAsync(gs => gs.GradeRanges);
			var customScale = gradingScales.FirstOrDefault(gs => gs.Id == examSubject.GradeScalingId.Value);
			if (customScale != null)
			{
				gradeRanges = customScale.GradeRanges.OrderByDescending(gr => gr.MinMarks).ToList();
				if (double.TryParse(customScale.TotalMarks, out var parsedTotal))
				{
					scaleTotal = parsedTotal;
				}
			}
		}

		string? GetGrade(double marks, double totalMarks)
		{
			if (totalMarks == 0) return null;
			if (gradeRanges.Any())
			{
				var scaled = (marks / totalMarks) * scaleTotal;
				return gradeRanges.FirstOrDefault(gr => scaled >= gr.MinMarks && scaled <= gr.MaxMarks)?.Grade;
			}
			var pct = (marks / totalMarks) * 100;
			return pct >= 90 ? "A+" : pct >= 80 ? "A" : pct >= 70 ? "B+" : pct >= 60 ? "B"
				 : pct >= 50 ? "C+" : pct >= 40 ? "C" : pct >= 33 ? "D" : "F";
		}

		if (existing != null)
		{
			// Always update attendance first
			existing.UpdateAttendance(attendanceStatus);
			// Then overlay marks/feedback for present students
			if (isPresent)
				existing.Update(input.Marks!.Value, isAbsent: false, input.Feedback);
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
				marksObtained: isPresent ? input.Marks : null,
				isAbsent: !isPresent,
				feedback: isPresent ? input.Feedback : null,
				CurrentTenant.Id);
			mark.UpdateAttendance(attendanceStatus);
			await examMarkRepository.InsertAsync(mark, autoSave: true);
		}

		var grade = isPresent ? GetGrade(input.Marks!.Value, maxMarks) : null;

		return new UpdateStudentMarksResponseDto
		{
			Message = isPresent ? "Marks saved successfully." : "Attendance saved successfully.",
			Marks = isPresent ? input.Marks : null,
			TotalMarks = maxMarks,
			Grade = grade,
			Feedback = isPresent ? input.Feedback : null,
			AttendanceStatus = input.AttendanceStatus,
			GradeScalingId = examSubject.GradeScalingId
		};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Publish)]
	[UnitOfWork(true)]
	public virtual async Task<PublishMarksResponseDto> PublishMarksAsync(Guid examId, Guid divisionId)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureMarksDivisionAccessAsync(exam, divisionId);

		var subjectIds = exam.ExamSubjects.Select(s => s.SubjectId).Distinct().OrderBy(id => id).ToList();
		var workflowLock = LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>();
		foreach (var subjectId in subjectIds)
			await workflowLock.LockAsync(examId, subjectId, divisionId);

		var existingMarks = await examMarkRepository.GetListAsync(m =>
			m.ExamId == examId && m.DivisionId == divisionId);

		if (existingMarks.Count == 0)
			throw new UserFriendlyException("No marks found for this exam and division");

		if (existingMarks.All(m => m.IsPublished))
			throw new BusinessException("Academic:Exam:MarksAlreadyPublished", "Marks have already been published for this exam and division");

		var workflowStates = await examMarksWorkflowStateRepository.GetListAsync(w =>
			w.ExamId == examId &&
			w.DivisionId == divisionId &&
			subjectIds.Contains(w.SubjectId));

		var missingOrUnverifiedSubjectId = subjectIds.FirstOrDefault(subjectId =>
			workflowStates.FirstOrDefault(w => w.SubjectId == subjectId)?.Status != ExamMarksWorkflowStatus.Verified);
		if (missingOrUnverifiedSubjectId != Guid.Empty)
		{
			throw new UserFriendlyException("Marks can only be published after every subject workflow is verified.");
		}

		foreach (var subjectId in subjectIds)
		{
			var validation = await ValidateMarksAsync(examId, new MarksWorkflowActionInput
			{
				SubjectId = subjectId,
				DivisionId = divisionId
			});

			if (!validation.IsValid)
			{
				throw new UserFriendlyException("Please resolve blocking marks validation issues before publishing.");
			}
		}

		foreach (var mark in existingMarks)
			mark.Publish();

		await examMarkRepository.UpdateManyAsync(existingMarks, autoSave: true);

		foreach (var state in workflowStates)
		{
			state.TransitionTo(ExamMarksWorkflowStatus.Published);
		}

		await examMarksWorkflowStateRepository.UpdateManyAsync(workflowStates, autoSave: true);

		var studentCount = existingMarks.Select(m => m.StudentId).Distinct().Count();

		return new PublishMarksResponseDto
		{
			Message = "Marks published successfully for the division",
			ExamId = examId,
			DivisionId = divisionId,
			PublishedAt = DateTime.UtcNow,
			StudentsCount = studentCount
		};
	}
}
