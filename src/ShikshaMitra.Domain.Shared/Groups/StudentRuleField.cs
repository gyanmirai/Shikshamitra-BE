namespace ShikshaMitra.Groups;

/// <summary>
/// Fields available for student rule filtering
/// </summary>
public enum StudentRuleField
{
    /// <summary>
    /// Filter by class/standard
    /// </summary>
    Class = 0,

    /// <summary>
    /// Filter by section/division
    /// </summary>
    Section = 1,

    /// <summary>
    /// Filter by gender
    /// </summary>
    Gender = 2,

    /// <summary>
    /// Filter by admission status (lifecycle status)
    /// </summary>
    AdmissionStatus = 3,

    /// <summary>
    /// Filter by student name
    /// </summary>
    Name = 4,
    LastName = 5,
    House = 6,
    AdmissionApproval = 8,
    PendingFees = 9,
    OverdueFees = 10,
    PendingCharges = 11,
    FeeCollectionStatus = 12,
    FeeStructureAssigned = 13,
    StudentEnrollmentDate = 14,
    StudentAbsentOn = 15,
    StudentHalfDayOn = 16,
    StudentLeaveRecordedOn = 17,
    PaidFees = 18,
    TotalConcession = 19,
    RefundedFees = 20,
    OnboardingStatus = 21,
    PublishedExamName = 22,
    PublishedExamGrade = 23,
    PublishedExamPercentage = 24,
    PublishedExamResult = 25,
    LearningTaskTitle = 26,
    LearningTaskSubmissionStatus = 27
}
