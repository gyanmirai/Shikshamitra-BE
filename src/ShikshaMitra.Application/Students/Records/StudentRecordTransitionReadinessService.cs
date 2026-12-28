using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Library.Clearance;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Transport;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

public sealed class StudentRecordTransitionSnapshot
{
	public Guid AcademicYearId { get; set; }
	public Guid BoardId { get; set; }
	public Guid MediumId { get; set; }
	public Guid StageId { get; set; }
	public Guid? StandardId { get; set; }
	public Guid? DivisionId { get; set; }
	public int? RollNumber { get; set; }
	public StudentLifeCycleStatusEnum StudentStatus { get; set; }
	public Guid EnrollmentId { get; set; }
	public bool EnrollmentActive { get; set; }
}

[RemoteService(false)]
public class StudentRecordTransitionReadinessService(
	StudentRecordsAccessService access,
	IRepository<StudentEnrollment, Guid> enrollments,
	IRepository<StudentOnboardingCase, Guid> onboarding,
	IRepository<ExamResultDetail, Guid> results,
	IRepository<ExamResultHeader, Guid> headers,
	IRepository<Exam, Guid> exams,
	LibraryStudentClearanceReader library,
	IRepository<TransportMember, Guid> transportMembers,
	StudentTransitionFinanceClearanceReader finance,
	IRepository<StudentRecordTransition, Guid> transitions)
	: ApplicationService, ITransientDependency
{
	public async Task<(Student Student, StudentEnrollment Enrollment)> GetSourceAsync(Guid studentId, Guid yearId, bool writable = true)
	{
		var student = writable ? (await access.EnsureWritableAsync(studentId, placement: true)).Student : await access.GetScopedStudentAsync(studentId);
		var enrollment = await enrollments.FindAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == studentId && x.AcademicYearId == yearId)
			?? throw new BusinessException("Students:Records:EnrollmentMissing");
		if (student.AcademicYearId != yearId) throw new BusinessException("Students:Records:InvalidTransitionYear");
		return (student, enrollment);
	}
	internal Task<bool> HasPendingSchoolExitAsync(Guid studentId, Guid yearId) => transitions.AnyAsync(x =>
		x.TenantId == CurrentTenant.Id && x.StudentId == studentId && x.AcademicYearId == yearId &&
		(x.Outcome == "Withdraw" || x.Outcome == "Transfer" || x.Outcome == "Graduate") &&
		(x.Status == "Submitted" || x.Status == "Approved" || x.Status == "Scheduled" || x.Status == "Held" || x.Status == "Exception"));

	public async Task<StudentRecordTransitionPreviewRowDto> PreviewAsync(Guid yearId, StudentRecordTransitionInput input, StudentRecordsPolicy policy, bool checkStamps, bool validateDate = true)
	{
		var source = await GetSourceAsync(input.StudentId, yearId);
		var row = new StudentRecordTransitionPreviewRowDto { StudentId = input.StudentId, Outcome = input.Outcome,
			StudentConcurrencyStamp = source.Student.ConcurrencyStamp, EnrollmentConcurrencyStamp = source.Enrollment.ConcurrencyStamp };
		if (!policy.IsMasked("Identity", await access.GetDatabaseRoleNamesAsync())) row.StudentName = string.Join(" ", new[] { source.Student.FirstName, source.Student.MiddleName, source.Student.LastName }.Where(x => !string.IsNullOrWhiteSpace(x)));
		if (!StudentSchoolExitOutstanding.IsExit(input.Outcome)) Add(row, "InvalidTransition", "Choose a School Exit type.");
		if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 1000) Add(row, "InvalidPayload", "Provide a transition reason up to 1000 characters.");
		if (input.EffectiveDate == default) Add(row, "EffectiveDateNotAllowed", "Choose an effective date.");
		else if (validateDate) ValidateDate(row, input.EffectiveDate, policy);
		if (!source.Enrollment.IsActive || source.Student.Status == StudentLifeCycleStatusEnum.Left) Add(row, "InvalidTransition", "Only an active enrollment can exit school.");
		if (checkStamps && (input.StudentConcurrencyStamp != source.Student.ConcurrencyStamp || input.EnrollmentConcurrencyStamp != source.Enrollment.ConcurrencyStamp))
			Add(row, "StaleSnapshot", "The student or source enrollment changed after preview. Refresh the preview.");
		if (input.TargetAcademicYearId.HasValue || input.TargetStandardId.HasValue || input.TargetDivisionId.HasValue || input.RollNumber.HasValue)
			Add(row, "InvalidPlacement", "This outcome does not create a new-year placement.");
		if (policy.Transitions.OutcomeChecks.TryGetValue(input.Outcome, out var checks))
			await AddOwnerChecksAsync(row, source.Student.Id, source.Enrollment.AcademicYearId, source.Enrollment.StandardId, checks,
				input.Outcome == "Withdraw" ? input.EffectiveDate : null);
		StudentSchoolExitOutstanding.Complete(row); return row;
	}
	public async Task ValidateCapacityAsync(Guid studentId, Guid yearId, Guid divisionId, int? roll, int strength)
	{
		var occupied = await enrollments.CountAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId != studentId && x.AcademicYearId == yearId && x.DivisionId == divisionId && x.IsActive);
		if (occupied >= strength) throw new BusinessException(StudentOnboardingErrorCodes.DivisionFull);
		if (roll.HasValue && (roll <= 0 || await enrollments.AnyAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId != studentId && x.AcademicYearId == yearId && x.DivisionId == divisionId && x.RollNumber == roll && x.IsActive) ||
			await onboarding.AnyAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId != studentId && x.AcademicYearId == yearId && x.DivisionId == divisionId && x.RollNumber == roll && x.Status != StudentOnboardingStatus.Completed && x.Status != StudentOnboardingStatus.Cancelled)))
			throw new BusinessException(StudentOnboardingErrorCodes.RollNumberDuplicate);
	}

	private async Task AddOwnerChecksAsync(StudentRecordTransitionPreviewRowDto row, Guid studentId, Guid academicYearId, Guid? standardId, StudentRecordsOutcomeChecks checks, DateTime? withdrawalDate = null)
	{
		if (checks.RequireAcademicResult)
		{
			var resultQuery = await results.GetQueryableAsync(); var headerQuery = await headers.GetQueryableAsync(); var examQuery = await exams.GetQueryableAsync();
			if (!await AsyncExecuter.AnyAsync(resultQuery.Where(x => x.TenantId == CurrentTenant.Id && x.StudentId == studentId && x.ResultStatus != ExamStudentResultStatus.Withheld &&
				headerQuery.Any(h => h.Id == x.ResultHeaderId && h.TenantId == CurrentTenant.Id && (h.Status == ExamResultStatus.Published || h.Status == ExamResultStatus.Frozen)) &&
				examQuery.Any(e => e.Id == x.ExamId && e.TenantId == CurrentTenant.Id && e.StandardId == standardId))))
				Add(row, "AcademicResultRequired", "Publish an available source-class academic result before this transition.");
		}
		var isExit = StudentSchoolExitOutstanding.IsExit(row.Outcome);
		var evidence = new SortedDictionary<string, string>();
		if (checks.RequireFinanceClearance || withdrawalDate.HasValue || isExit)
		{
			var clearance = await finance.GetAsync(studentId, academicYearId, withdrawalDate, checks.RequireFinanceClearance, isExit);
			if (clearance.Proration != null && await AuthorizationService.IsGrantedAsync(
				ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View))
				row.Proration = clearance.Proration;
			if (!clearance.Cleared) Add(row, isExit && clearance.OutstandingOnly ? "OutstandingFees" : "FinanceClearanceRequired", clearance.Detail);
			if (clearance.OutstandingOnly) evidence["Finance"] = clearance.Evidence;
		}
		if (checks.RequireLibraryClearance || isExit)
		{
			var pending = await library.GetOutstandingIssueIdsAsync(studentId);
			if (pending.Count > 0) { Add(row, isExit ? "OutstandingBooks" : "LibraryClearanceRequired", "Outstanding books remain recorded in Library."); evidence["Library"] = JsonSerializer.Serialize(pending); }
		}
		row.OutstandingEvidence = JsonSerializer.Serialize(evidence);
		if (checks.RequireTransportClearance && await transportMembers.AnyAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == studentId && x.CurrentRouteId.HasValue && x.Status == TransportMemberStatus.Active))
			Add(row, "TransportClearanceRequired", "Close the current route assignment in Transport before continuing.");
	}
	public static string Capture(Student student, StudentEnrollment enrollment) => JsonSerializer.Serialize(new StudentRecordTransitionSnapshot
	{
		AcademicYearId = enrollment.AcademicYearId, BoardId = student.AcademicBoardId!.Value, MediumId = student.AcademicMediumId,
		StageId = student.AcademicMediumStageId!.Value, StandardId = enrollment.StandardId, DivisionId = enrollment.DivisionId,
		RollNumber = enrollment.RollNumber, StudentStatus = student.Status, EnrollmentId = enrollment.Id, EnrollmentActive = enrollment.IsActive
	});
	private void ValidateDate(StudentRecordTransitionPreviewRowDto row, DateTime date, StudentRecordsPolicy policy)
	{
		var days = (date.Date - AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now)).TotalDays;
		if ((days < 0 && (!policy.Transitions.AllowPastDates || -days > policy.Transitions.MaxPastDays)) || (days > 0 && (!policy.Transitions.AllowFutureDates || days > policy.Transitions.MaxFutureDays)))
			Add(row, "EffectiveDateNotAllowed", "The effective date falls outside this school's permitted range.");
	}
	public static void Add(StudentRecordTransitionPreviewRowDto row, string code, string message) => row.Issues.Add(new()
	{
		Code = code.Contains(':') || code.StartsWith("Students.", StringComparison.Ordinal) ? code : "Students:Records:" + code,
		Message = message
	});
}
