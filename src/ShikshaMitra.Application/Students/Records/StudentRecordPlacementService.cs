using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public partial class StudentRecordPlacementService(
	IStudentRepository students, IRepository<StudentEnrollment, Guid> enrollments,
	IRepository<Division, Guid> divisions, IRepository<Standard, Guid> standards,
	IRepository<StudentOnboardingCase, Guid> cases, IRepository<StudentSeatReservation, Guid> reservations,
	IRepository<StudentRecordRenewalCase, Guid> renewals,
	StudentScopeAccessService scope, StudentRecordsAccessService access, OnboardingFeeReadinessReader finance, StudentRecordsEnrollmentScopeService recordScope,
	AttendancePolicyResolver attendancePolicies) : ApplicationService, ITransientDependency
{
	public async Task<StudentRecordPlacementPayload> GetAsync(Guid studentId)
	{
		var student = await access.GetScopedStudentAsync(studentId);
		var enrollment = await CurrentEnrollmentAsync(student);
		return new() { AcademicYearId = enrollment.AcademicYearId, StandardId = enrollment.StandardId ?? Guid.Empty,
			DivisionId = enrollment.DivisionId ?? Guid.Empty, RollNumber = enrollment.RollNumber };
	}

	internal async Task<StudentRecordPlacementPayload> GetDivisionChangeSourceAsync(Student student) =>
		EnsureActivePlacementSource(student, await FindCurrentEnrollmentAsync(student), StudentRecordsErrorCodes.DivisionChangeRequiresActiveEnrollment);

	internal async Task<StudentDivisionChangeOptionsDto> GetDivisionChangeOptionsAsync(StudentRecordPlacementPayload current)
	{
		var divisionQuery = await recordScope.GetTargetDivisionsAsync(current.AcademicYearId, current.StandardId);
		var standard = await standards.GetAsync(s => s.Id == current.StandardId && s.TenantId == CurrentTenant.Id);
		return new StudentDivisionChangeOptionsDto
		{
			AcademicYearId = current.AcademicYearId, StandardName = standard.Name,
			DivisionId = current.DivisionId, RollNumber = current.RollNumber,
			Snapshot = StudentRecordPayloadService.Hash(JsonSerializer.Serialize(current, StudentRecordPayloadService.JsonOptions)),
			Divisions = await AsyncExecuter.ToListAsync(divisionQuery.Where(d => d.Id != current.DivisionId)
				.OrderBy(d => d.Name).ThenBy(d => d.Id).Select(d => new StudentDivisionChangeOptionDto(d.Id, d.Name)))
		};
	}

	internal async Task<StudentRecordPlacementPayload> PrepareDivisionChangeAsync(Guid studentId, StudentRecordPlacementPayload current, Guid divisionId)
	{
		var proposed = new StudentRecordPlacementPayload
		{
			AcademicYearId = current.AcademicYearId, StandardId = current.StandardId, DivisionId = divisionId, RollNumber = current.RollNumber
		};
		var target = await GetDivisionChangeTargetAsync(current, proposed);
		await ValidateDivisionAvailabilityAsync(studentId, proposed, target.Strength, Clock.Now.ToUniversalTime(), divisionOnly: true);
		return proposed;
	}

	private static StudentRecordPlacementPayload EnsureActivePlacementSource(Student student, StudentEnrollment? enrollment, string errorCode)
	{
		if (student.Status != StudentLifeCycleStatusEnum.Enrolled || enrollment is not { IsActive: true, StandardId: { } standardId, DivisionId: { } divisionId } ||
			enrollment.AcademicYearId != student.AcademicYearId || standardId != student.StandardId || divisionId != student.DivisionId)
			throw new BusinessException(errorCode);
		return new StudentRecordPlacementPayload
		{
			AcademicYearId = enrollment.AcademicYearId, StandardId = standardId, DivisionId = divisionId, RollNumber = enrollment.RollNumber
		};
	}

	private async Task<Division> GetDivisionChangeTargetAsync(StudentRecordPlacementPayload current, StudentRecordPlacementPayload proposed)
	{
		if (proposed.DivisionId == current.DivisionId) throw new BusinessException("Students:Records:NoChanges");
		if (proposed.AcademicYearId != current.AcademicYearId || proposed.StandardId != current.StandardId || proposed.RollNumber != current.RollNumber)
			throw new BusinessException(StudentRecordsErrorCodes.DivisionChangeTargetInvalid);
		var targets = await recordScope.GetTargetDivisionsAsync(current.AcademicYearId, current.StandardId);
		return await AsyncExecuter.FirstOrDefaultAsync(targets.Where(d => d.Id == proposed.DivisionId))
			?? throw new BusinessException(StudentRecordsErrorCodes.DivisionChangeTargetInvalid);
	}

	public async Task ApplyAsync(Guid studentId, StudentRecordPlacementPayload input, bool divisionOnly = false)
	{
		var allowed = await access.EnsureWritableAsync(studentId, placement: true);
		var student = allowed.Student;
		var enrollment = await FindCurrentEnrollmentAsync(student) ?? throw new BusinessException(divisionOnly
			? StudentRecordsErrorCodes.DivisionChangeRequiresActiveEnrollment : "Students:Records:EnrollmentMissing");
		Division division;
		if (divisionOnly)
		{
			var source = EnsureActivePlacementSource(student, enrollment, StudentRecordsErrorCodes.DivisionChangeRequiresActiveEnrollment);
			division = await GetDivisionChangeTargetAsync(source, input);
		}
		else
		{
			if (enrollment.AcademicYearId != input.AcademicYearId || !enrollment.IsActive)
				throw new BusinessException("Students:Records:UseYearEndTransition");
			await scope.EnsureCanAccessStandardAsync(input.StandardId, "change student placement");
			await scope.EnsureCanAccessDivisionAsync(input.DivisionId, "change student placement");
			await recordScope.EnsureTargetPlacementAsync(input.AcademicYearId, input.StandardId, input.DivisionId);
			division = await divisions.GetAsync(input.DivisionId);
		}
		var standard = await standards.GetAsync(input.StandardId, includeDetails: true);
		if (standard.TenantId != CurrentTenant.Id || division.TenantId != CurrentTenant.Id || division.StandardId != standard.Id ||
			standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId != input.AcademicYearId)
			throw new BusinessException(StudentOnboardingErrorCodes.PlacementInvalid);
		await EnsureClassFinancialImpactAsync(enrollment, input.StandardId);
		var now = Clock.Now.ToUniversalTime();
		var seatNumber = await ValidateDivisionAvailabilityAsync(studentId, input, division.Strength, now, divisionOnly);
		var stage = standard.EducationMediumStage; var medium = stage.EducationMedium;
		var provisioningCase = await cases.FindAsync(c => c.TenantId == CurrentTenant.Id && c.StudentId == studentId &&
			c.StudentEnrollmentId == enrollment.Id && c.Status != StudentOnboardingStatus.Completed && c.Status != StudentOnboardingStatus.Cancelled);
		if (provisioningCase != null)
		{
			if (!input.RollNumber.HasValue) throw new BusinessException(StudentOnboardingErrorCodes.RollNumberInvalid);
			var item = provisioningCase;
			if (item.SeatReservationId.HasValue)
			{
				var old = await reservations.GetAsync(r => r.Id == item.SeatReservationId.Value && r.TenantId == CurrentTenant.Id);
				old.ReleaseCommittedForRecordChange("Approved Records placement change", now);
				await reservations.UpdateAsync(old);
			}
			var seat = new StudentSeatReservation(GuidGenerator.Create(), CurrentTenant.Id, item.Id,
				input.AcademicYearId, standard.Id, division.Id, seatNumber, now, now.AddMinutes(1));
			seat.Commit(now);
			await reservations.InsertAsync(seat);
			item.ChangeProvisioningPlacement(medium.EducationBoardId, medium.Id, stage.Id, standard.Id, division.Id, seat.Id, input.RollNumber.Value);
			await cases.UpdateAsync(item);
		}
		var renewal = await renewals.FindAsync(r => r.TenantId == CurrentTenant.Id && r.StudentId == studentId &&
			r.AcademicYearId == input.AcademicYearId && r.StudentEnrollmentId == enrollment.Id && r.Status == "Provisioning");
		if (renewal != null)
		{
			renewal.ChangeProvisioningPlacement(standard.Id, division.Id, input.RollNumber);
			await renewals.UpdateAsync(renewal);
		}
		var attendanceDate = AttendanceSchoolDate.Today((await attendancePolicies.ResolveAsync(enrollment.AcademicYearId, Clock.Now.Date)).Options, Clock.Now);
		if (enrollment.StandardId.HasValue && enrollment.DivisionId.HasValue && enrollment.RollNumber.HasValue &&
			(enrollment.DivisionId != input.DivisionId || enrollment.RollNumber != input.RollNumber))
			await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>().RecordIssuedAsync(
				enrollment.AcademicYearId, enrollment.StandardId.Value, enrollment.DivisionId.Value, enrollment.RollNumber.Value);
		await LazyServiceProvider.LazyGetRequiredService<HouseManagement.HouseManagementPlacementService>()
			.DepartAsync(enrollment, medium.Id, division.Id);
		enrollment.ChangePlacement(standard.Id, division.Id, input.RollNumber, attendanceDate);
		student.UpdateAcademicPlacement(input.AcademicYearId, medium.EducationBoardId, medium.Id, stage.Id, standard.Id, division.Id);
		student.AssignRollNo(input.RollNumber);
		if (input.RollNumber.HasValue) await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>()
			.RecordIssuedAsync(input.AcademicYearId, input.StandardId, input.DivisionId, input.RollNumber.Value);
		await enrollments.UpdateAsync(enrollment);
		await students.UpdateAsync(student);
	}

	private async Task<int> ValidateDivisionAvailabilityAsync(Guid studentId, StudentRecordPlacementPayload input, int strength, DateTime now, bool divisionOnly)
	{
		var occupied = await enrollments.CountAsync(e => e.TenantId == CurrentTenant.Id && e.StudentId != studentId &&
			e.AcademicYearId == input.AcademicYearId && e.DivisionId == input.DivisionId && e.IsActive);
		var reserved = await reservations.CountAsync(r => r.TenantId == CurrentTenant.Id && r.AcademicYearId == input.AcademicYearId &&
			r.DivisionId == input.DivisionId && r.Status == StudentSeatReservationStatus.Reserved && r.ExpiresAt > now);
		if (occupied + reserved >= strength) throw new BusinessException(divisionOnly
			? StudentRecordsErrorCodes.DivisionChangeDivisionFull : StudentOnboardingErrorCodes.DivisionFull);
		if (input.RollNumber is { } roll)
		{
			if (divisionOnly)
			{
				var rolls = await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>()
					.GetReservedNumbersAsync(studentId, input.AcademicYearId, input.StandardId, input.DivisionId, "null");
				if (rolls.Contains(roll)) throw new BusinessException(StudentRecordsErrorCodes.DivisionChangeRollConflict);
			}
			else if (await enrollments.AnyAsync(e => e.TenantId == CurrentTenant.Id && e.StudentId != studentId &&
					e.AcademicYearId == input.AcademicYearId && e.DivisionId == input.DivisionId && e.IsActive && e.RollNumber == roll) ||
				await cases.AnyAsync(c => c.TenantId == CurrentTenant.Id && c.StudentId != studentId &&
					c.AcademicYearId == input.AcademicYearId && c.DivisionId == input.DivisionId && c.RollNumber == roll &&
					!c.StudentEnrollmentId.HasValue && c.Status != StudentOnboardingStatus.Completed && c.Status != StudentOnboardingStatus.Cancelled))
				throw new BusinessException(StudentOnboardingErrorCodes.RollNumberDuplicate);
		}
		return occupied + reserved + 1;
	}
	public async Task ValidateImpactAsync(Guid studentId, StudentRecordPlacementPayload input)
	{
		var allowed = await access.EnsureWritableAsync(studentId, placement: true);
		var enrollment = await CurrentEnrollmentAsync(allowed.Student);
		if (enrollment.AcademicYearId != input.AcademicYearId) throw new BusinessException("Students:Records:UseYearEndTransition");
		await scope.EnsureCanAccessStandardAsync(input.StandardId, "validate placement class");
		await scope.EnsureCanAccessDivisionAsync(input.DivisionId, "validate placement division");
		await recordScope.EnsureTargetPlacementAsync(input.AcademicYearId, input.StandardId, input.DivisionId);
		await EnsureClassFinancialImpactAsync(enrollment, input.StandardId);
	}
	private async Task EnsureClassFinancialImpactAsync(StudentEnrollment enrollment, Guid targetStandardId)
	{
		if (enrollment.StandardId != targetStandardId && await finance.HasAssignmentAsync(enrollment.StudentId, enrollment.AcademicYearId))
			throw new BusinessException("Students:Records:FinancialPlacementImpactRequired");
	}
	public async Task ApplyStatusAsync(Guid studentId, StudentRecordStatusPayload input)
	{
		var student = (await access.EnsureWritableAsync(studentId)).Student;
		if (input.Status is not (StudentLifeCycleStatusEnum.Enrolled or StudentLifeCycleStatusEnum.InActive) ||
			student.Status is not (StudentLifeCycleStatusEnum.Enrolled or StudentLifeCycleStatusEnum.InActive))
			throw new BusinessException("Students:Records:UseExitOrReturnTransition");
		student.ChangeOperationalStatus(input.Status == StudentLifeCycleStatusEnum.Enrolled ? StudentStatus.Active : StudentStatus.Inactive,
			"Student Records governed status change");
		var enrollment = await CurrentEnrollmentAsync(student);
		var attendanceDate = AttendanceSchoolDate.Today((await attendancePolicies.ResolveAsync(enrollment.AcademicYearId, Clock.Now.Date)).Options, Clock.Now);
		if (input.Status == StudentLifeCycleStatusEnum.Enrolled)
		{
			enrollment.Activate(attendanceDate);
			await ApplyAsync(studentId, new StudentRecordPlacementPayload { AcademicYearId = enrollment.AcademicYearId,
				StandardId = enrollment.StandardId ?? Guid.Empty, DivisionId = enrollment.DivisionId ?? Guid.Empty, RollNumber = enrollment.RollNumber });
		}
		else
			await LazyServiceProvider.LazyGetRequiredService<HouseManagement.HouseManagementPlacementService>()
				.DeactivateAsync(enrollment, attendanceDate);
		await enrollments.UpdateAsync(enrollment);
		await students.UpdateAsync(student);
	}
	private async Task<StudentEnrollment> CurrentEnrollmentAsync(Student student) =>
		await FindCurrentEnrollmentAsync(student)
		?? throw new BusinessException("Students:Records:EnrollmentMissing");

	private Task<StudentEnrollment?> FindCurrentEnrollmentAsync(Student student) =>
		enrollments.FindAsync(e => e.TenantId == CurrentTenant.Id && e.StudentId == student.Id && e.AcademicYearId == student.AcademicYearId);
}
