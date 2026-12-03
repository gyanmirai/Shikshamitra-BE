using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

public partial class StudentRecordPlacementService
{
	private StudentOnboardingRollRuleReader RollRules => LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>();

	internal async Task<StudentRecordPlacementPayload> GetRollNumberChangeSourceAsync(Student student) =>
		EnsureAssignedRollSource(student, await FindCurrentEnrollmentAsync(student));

	internal async Task<StudentRecordPlacementPayload> PrepareRollNumberChangeAsync(Student student, StudentRecordPlacementPayload current, int number, string reason)
	{
		await ValidateRollNumberChangeAsync(student, current, number, reason, await GetCurrentRollCasesAsync(student.Id, current));
		return new StudentRecordPlacementPayload
		{
			AcademicYearId = current.AcademicYearId, StandardId = current.StandardId, DivisionId = current.DivisionId, RollNumber = number
		};
	}

	internal async Task ApplyRollNumberChangeAsync(Guid studentId, StudentRecordPlacementPayload proposed, string reason)
	{
		var student = (await access.EnsureWritableAsync(studentId, placement: true)).Student;
		var enrollment = await FindCurrentEnrollmentAsync(student) ?? throw new BusinessException(StudentRecordsErrorCodes.RollNumberChangeRequiresAssignedRoll);
		var current = EnsureAssignedRollSource(student, enrollment);
		if (current.AcademicYearId != proposed.AcademicYearId || current.StandardId != proposed.StandardId || current.DivisionId != proposed.DivisionId)
			throw new BusinessException("Students:Records:StaleSnapshot");
		if (proposed.RollNumber is not { } number) throw new BusinessException(StudentOnboardingErrorCodes.RollNumberInvalid);
		var linkedCases = await GetCurrentRollCasesAsync(studentId, current);
		await ValidateRollNumberChangeAsync(student, current, number, reason, linkedCases);

		var attendanceDate = AttendanceSchoolDate.Today((await attendancePolicies.ResolveAsync(current.AcademicYearId, Clock.Now.Date)).Options, Clock.Now);
		await RollRules.RecordIssuedAsync(current.AcademicYearId, current.StandardId, current.DivisionId, Math.Max(current.RollNumber!.Value, number));
		enrollment.ChangePlacement(current.StandardId, current.DivisionId, number, attendanceDate);
		student.AssignRollNo(number);
		await enrollments.UpdateAsync(enrollment);
		await students.UpdateAsync(student);
		foreach (var linked in linkedCases.Where(c => c.Status != StudentOnboardingStatus.Completed))
		{
			linked.SynchronizeProvisioningRoll(enrollment.Id, number);
			await cases.UpdateAsync(linked);
		}
		var renewal = await renewals.FindAsync(r => r.TenantId == CurrentTenant.Id && r.StudentId == studentId &&
			r.AcademicYearId == current.AcademicYearId && r.StandardId == current.StandardId && r.DivisionId == current.DivisionId &&
			r.StudentEnrollmentId == enrollment.Id && r.Status == "Provisioning");
		if (renewal != null)
		{
			renewal.ChangeProvisioningPlacement(current.StandardId, current.DivisionId, number);
			await renewals.UpdateAsync(renewal);
		}
	}

	private static StudentRecordPlacementPayload EnsureAssignedRollSource(Student student, StudentEnrollment? enrollment)
	{
		var current = EnsureActivePlacementSource(student, enrollment, StudentRecordsErrorCodes.RollNumberChangeRequiresAssignedRoll);
		if (current.RollNumber is null or <= 0 || student.RollNo != current.RollNumber)
			throw new BusinessException(StudentRecordsErrorCodes.RollNumberChangeRequiresAssignedRoll);
		return current;
	}

	private async Task<List<StudentOnboardingCase>> GetCurrentRollCasesAsync(Guid studentId, StudentRecordPlacementPayload current)
	{
		var linkedEnrollment = (await enrollments.GetQueryableAsync()).Where(e => e.TenantId == CurrentTenant.Id &&
			e.StudentId == studentId && e.AcademicYearId == current.AcademicYearId && e.IsActive);
		return await AsyncExecuter.ToListAsync((await cases.GetQueryableAsync()).Where(c => c.TenantId == CurrentTenant.Id && c.StudentId == studentId &&
			c.AcademicYearId == current.AcademicYearId && c.IntendedStandardId == current.StandardId && c.DivisionId == current.DivisionId &&
			c.Status != StudentOnboardingStatus.Cancelled && linkedEnrollment.Any(e => e.Id == c.StudentEnrollmentId)));
	}

	private async Task ValidateRollNumberChangeAsync(Student student, StudentRecordPlacementPayload current, int number, string reason,
		List<StudentOnboardingCase> linkedCases)
	{
		if (number == current.RollNumber) throw new BusinessException("Students:Records:NoChanges");
		await recordScope.EnsureTargetPlacementAsync(current.AcademicYearId, current.StandardId, current.DivisionId);
		var division = await divisions.GetAsync(d => d.Id == current.DivisionId && d.TenantId == CurrentTenant.Id);
		if (student.IsIdentifierLocked("roll") || linkedCases.Any(c => c.IsIdentifierLocked("roll")) ||
			StudentOnboardingAppService.IsIdentifierGroupLocked(division.ExtraProperties, current.AcademicYearId, "roll"))
			throw new BusinessException("Students:Onboarding:IdentifierLocked");
		var ruleJson = await RollRules.CaptureAsync(student.Id, current.AcademicYearId, current.StandardId, current.DivisionId);
		var rule = StudentOnboardingRollRuleReader.Parse(ruleJson);
		if (rule.HasValue && OnboardingRuleConfiguration.Text(rule.Value, "assignmentMode", "manual") is not ("manual" or "both"))
			throw new BusinessException(StudentRecordsErrorCodes.RollNumberChangeManualUnavailable);
		await RollRules.ValidateAsync(student.Id, current.AcademicYearId, current.StandardId, current.DivisionId, number, reason, ruleJson,
			includeExistingRecordsPlacement: true);
	}
}
