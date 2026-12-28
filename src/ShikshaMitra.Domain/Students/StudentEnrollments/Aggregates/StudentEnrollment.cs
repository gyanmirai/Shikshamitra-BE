using System;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentEnrollments;

/// <summary>
/// Aggregate root representing a student's formal enrollment in a specific academic year,
/// standard, and division.
///
/// <para>
/// This is the operational record created after a student's admission is approved.
/// It tracks the active enrollment state for the academic period.
/// </para>
/// </summary>
public partial class StudentEnrollment : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    /// <inheritdoc/>
    public Guid? TenantId { get; private set; }

    /// <summary>Reference to the enrolled <see cref="Student"/>.</summary>
    public Guid StudentId { get; private set; }

    /// <summary>Academic year of this enrollment.</summary>
    public Guid AcademicYearId { get; private set; }

    /// <summary>Standard (class) the student is enrolled in.</summary>
    public Guid? StandardId { get; private set; }

    /// <summary>Division the student is assigned to.</summary>
    public Guid? DivisionId { get; private set; }

	/// <summary>Year-and-division scoped roll number. The Student root keeps a compatibility projection.</summary>
	public int? RollNumber { get; private set; }

	/// <summary>Onboarding case that created this operational enrollment.</summary>
	public Guid? OnboardingCaseId { get; private set; }

    /// <summary>Indicates whether this enrollment is currently active.</summary>
    public bool IsActive { get; private set; }

    /// <summary>First school date on which this enrollment is officially effective.</summary>
    public DateTime? AdmissionEffectiveDate { get; private set; }

    private StudentEnrollment() { /* For ORM */ }

    private StudentEnrollment(
        Guid id,
        Guid? tenantId,
        Guid studentId,
        Guid academicYearId,
        Guid? standardId,
        Guid? divisionId,
		int? rollNumber = null,
		Guid? onboardingCaseId = null,
		DateTime? admissionEffectiveDate = null)
        : base(id)
    {
        TenantId      = tenantId;
        StudentId     = studentId;
        AcademicYearId = academicYearId;
        StandardId    = standardId;
        DivisionId    = divisionId;
		RollNumber = rollNumber;
		OnboardingCaseId = onboardingCaseId;
		AdmissionEffectiveDate = admissionEffectiveDate?.Date;
        IsActive      = true;
    }

    public static StudentEnrollment Create(
        Guid id,
        Guid? tenantId,
        Guid studentId,
        Guid academicYearId,
        Guid? standardId,
        Guid? divisionId,
		int? rollNumber = null,
		Guid? onboardingCaseId = null,
		DateTime? admissionEffectiveDate = null) => new(id, tenantId, studentId, academicYearId, standardId, divisionId, rollNumber, onboardingCaseId, admissionEffectiveDate);

	/// <summary>Records a verified effective admission date; an inactive enrollment may be reopened with a new effective date.</summary>
	public void ConfirmAdmissionEffectiveDate(DateTime date)
	{
		if (IsActive && AdmissionEffectiveDate.HasValue && AdmissionEffectiveDate.Value.Date != date.Date)
			throw new BusinessException("Students:AdmissionEffectiveDateAlreadyConfirmed");
		AdmissionEffectiveDate = date.Date;
	}

    /// <summary>Marks this enrollment as inactive (e.g. student transferred out).</summary>
    public void Deactivate(DateTime? effectiveDate = null) { CaptureAttendancePlacement(effectiveDate); IsActive = false; RecordAttendancePlacement(effectiveDate, deactivate: true); }

    /// <summary>Re-activates a previously deactivated enrollment.</summary>
    public void Activate(DateTime? effectiveDate = null) { CaptureAttendancePlacement(effectiveDate); IsActive = true; RecordAttendancePlacement(effectiveDate); }

    public void AssignDivision(Guid? divisionId) { CaptureAttendancePlacement(null); DivisionId = divisionId; RecordAttendancePlacement(null); }

	public void ChangePlacement(Guid standardId, Guid divisionId, int? rollNumber, DateTime? effectiveDate = null)
	{
		if (rollNumber.HasValue && rollNumber <= 0) throw new ArgumentOutOfRangeException(nameof(rollNumber));
		Check.NotDefaultOrNull<Guid>(standardId, nameof(standardId));
		Check.NotDefaultOrNull<Guid>(divisionId, nameof(divisionId));
		CaptureAttendancePlacement(effectiveDate);
		StandardId = Check.NotDefaultOrNull<Guid>(standardId, nameof(standardId));
		DivisionId = Check.NotDefaultOrNull<Guid>(divisionId, nameof(divisionId));
		RollNumber = rollNumber;
		RecordAttendancePlacement(effectiveDate);
	}

	public void LinkOnboardingCase(Guid onboardingCaseId)
	{
		if (OnboardingCaseId.HasValue)
		{
			if (OnboardingCaseId == onboardingCaseId) return;
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
		}
		OnboardingCaseId = Check.NotDefaultOrNull<Guid>(onboardingCaseId, nameof(onboardingCaseId));
	}

	/// <summary>Transaction-local staging for a validated cohort swap; never commit this intermediate value.</summary>
	public void StageRollReassignment(int? expectedNumber)
	{
		if (!IsActive || RollNumber != expectedNumber) throw new BusinessException(StudentRollNumberErrorCodes.StalePreview);
		CaptureAttendancePlacement(null);
		RollNumber = null;
	}
}
