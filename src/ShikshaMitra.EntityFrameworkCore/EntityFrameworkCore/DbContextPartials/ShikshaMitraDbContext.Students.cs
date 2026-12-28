using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Compliance;
using ShikshaMitra.Students.Documents;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.Records.Settings;
using ShikshaMitra.Students.StudentEnrollments.Settings;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<AdmissionAssessmentSession> AdmissionAssessmentSessions => Set<AdmissionAssessmentSession>();
	public DbSet<AdmissionAssessmentSlotTemplate> AdmissionAssessmentSlotTemplates => Set<AdmissionAssessmentSlotTemplate>();
	public DbSet<AdmissionApplicationNumberingRule> AdmissionApplicationNumberingRules => Set<AdmissionApplicationNumberingRule>();
	public DbSet<AdmissionApplicationNumberCounter> AdmissionApplicationNumberCounters => Set<AdmissionApplicationNumberCounter>();
	public DbSet<AdmissionAssessmentSessionScope> AdmissionAssessmentSessionScopes => Set<AdmissionAssessmentSessionScope>();
	public DbSet<AdmissionAssessmentBookingBatch> AdmissionAssessmentBookingBatches => Set<AdmissionAssessmentBookingBatch>();
	public DbSet<AdmissionAssessmentAttempt> AdmissionAssessmentAttempts => Set<AdmissionAssessmentAttempt>();
    // ───────────────────────────────────────────────
    // Students — Core
    // ───────────────────────────────────────────────
    public DbSet<Student> Students => Set<Student>();
    public DbSet<StudentAdditionalDetail> StudentAdditionalDetails => Set<StudentAdditionalDetail>();
    public DbSet<StudentContactDetail> StudentContactDetails => Set<StudentContactDetail>();
    public DbSet<StudentFamilyDetail> StudentFamilyDetails => Set<StudentFamilyDetail>();
    public DbSet<StudentCommunicationDetail> StudentCommunicationDetails => Set<StudentCommunicationDetail>();
    public DbSet<StudentMedicalRecord> StudentMedicalRecords => Set<StudentMedicalRecord>();
    public DbSet<StudentPreviousSchoolDetail> StudentPreviousSchoolDetails => Set<StudentPreviousSchoolDetail>();
    public DbSet<StudentBankDetail> StudentBankDetails => Set<StudentBankDetail>();
    public DbSet<StudentDocument> StudentDocuments => Set<StudentDocument>();
    public DbSet<StudentIdentityCompliance> StudentIdentityCompliances => Set<StudentIdentityCompliance>();
    public DbSet<StudentDocumentAccessAudit> StudentDocumentAccessAudits => Set<StudentDocumentAccessAudit>();
    public DbSet<StudentNote> StudentNotes => Set<StudentNote>();
    public DbSet<StudentMyDayNote> StudentMyDayNotes => Set<StudentMyDayNote>();
    public DbSet<StudentMyDayAcknowledgement> StudentMyDayAcknowledgements => Set<StudentMyDayAcknowledgement>();
    public DbSet<StudentEnrollment> StudentEnrollments => Set<StudentEnrollment>();

    // ───────────────────────────────────────────────
    // Students — Document and admission-support settings
    // ───────────────────────────────────────────────
    public DbSet<StudentDocumentSetting> StudentDocumentSettings => Set<StudentDocumentSetting>();
    public DbSet<InquiryPreference> InquiryPreferences => Set<InquiryPreference>();
    public DbSet<EntranceExamSlot> EntranceExamSlots => Set<EntranceExamSlot>();
	public DbSet<DocumentType> DocumentTypes => Set<DocumentType>();
	public DbSet<AdmissionCycle> AdmissionCycles => Set<AdmissionCycle>();
	public DbSet<AdmissionCycleHistory> AdmissionCycleHistories => Set<AdmissionCycleHistory>();
	public DbSet<AdmissionCampus> AdmissionCampuses => Set<AdmissionCampus>();
	public DbSet<AdmissionOffering> AdmissionOfferings => Set<AdmissionOffering>();
	public DbSet<AdmissionClassRoomAllocation> AdmissionClassRoomAllocations => Set<AdmissionClassRoomAllocation>();
	public DbSet<AdmissionReferenceSequence> AdmissionReferenceSequences => Set<AdmissionReferenceSequence>();
	public DbSet<AdmissionInquiry> AdmissionInquiries => Set<AdmissionInquiry>();
	public DbSet<AdmissionWorkflowDefinition> AdmissionWorkflowDefinitions => Set<AdmissionWorkflowDefinition>();
	public DbSet<AdmissionWorkflowStageDefinition> AdmissionWorkflowStageDefinitions => Set<AdmissionWorkflowStageDefinition>();
	public DbSet<AdmissionWorkflowTransitionDefinition> AdmissionWorkflowTransitionDefinitions => Set<AdmissionWorkflowTransitionDefinition>();
	public DbSet<AdmissionWorkflowGovernanceSetting> AdmissionWorkflowGovernanceSettings => Set<AdmissionWorkflowGovernanceSetting>();
	public DbSet<AdmissionWorkflowGovernanceHistory> AdmissionWorkflowGovernanceHistories => Set<AdmissionWorkflowGovernanceHistory>();
	public DbSet<AdmissionWorkflowNotification> AdmissionWorkflowNotifications => Set<AdmissionWorkflowNotification>();
	public DbSet<AdmissionFormDefinition> AdmissionFormDefinitions => Set<AdmissionFormDefinition>();
	public DbSet<AdmissionFormSectionDefinition> AdmissionFormSectionDefinitions => Set<AdmissionFormSectionDefinition>();
	public DbSet<AdmissionFormFieldDefinition> AdmissionFormFieldDefinitions => Set<AdmissionFormFieldDefinition>();
	public DbSet<AdmissionFamily> AdmissionFamilies => Set<AdmissionFamily>();
	public DbSet<AdmissionGuardian> AdmissionGuardians => Set<AdmissionGuardian>();
	public DbSet<AdmissionApplicant> AdmissionApplicants => Set<AdmissionApplicant>();
	public DbSet<AdmissionApplication> AdmissionApplications => Set<AdmissionApplication>();
	public DbSet<AdmissionApplicationWorkflowInstance> AdmissionApplicationWorkflowInstances => Set<AdmissionApplicationWorkflowInstance>();
	public DbSet<AdmissionApplicationStageInstance> AdmissionApplicationStageInstances => Set<AdmissionApplicationStageInstance>();
	public DbSet<AdmissionWorkflowTransitionHistory> AdmissionWorkflowTransitionHistory => Set<AdmissionWorkflowTransitionHistory>();
	public DbSet<AdmissionFormInstance> AdmissionFormInstances => Set<AdmissionFormInstance>();
	public DbSet<AdmissionFormFieldValue> AdmissionFormFieldValues => Set<AdmissionFormFieldValue>();
	public DbSet<AdmissionFormSubmission> AdmissionFormSubmissions => Set<AdmissionFormSubmission>();
	public DbSet<AdmissionFormChangeHistory> AdmissionFormChangeHistories => Set<AdmissionFormChangeHistory>();
	public DbSet<AdmissionActivity> AdmissionActivities => Set<AdmissionActivity>();
	public DbSet<AdmissionInquiryManagement> AdmissionInquiryManagement => Set<AdmissionInquiryManagement>();
	public DbSet<AdmissionIntakeProfile> AdmissionIntakeProfiles => Set<AdmissionIntakeProfile>();
	public DbSet<AdmissionIntakeSetup> AdmissionIntakeSetups => Set<AdmissionIntakeSetup>();
	public DbSet<AdmissionParentRegistration> AdmissionParentRegistrations => Set<AdmissionParentRegistration>();
	public DbSet<AdmissionPublicInquiryLink> AdmissionPublicInquiryLinks => Set<AdmissionPublicInquiryLink>();
	public DbSet<AdmissionInquiryFollowUp> AdmissionInquiryFollowUps => Set<AdmissionInquiryFollowUp>();
	public DbSet<AdmissionDocumentEvidence> AdmissionDocumentEvidence => Set<AdmissionDocumentEvidence>();
	public DbSet<AdmissionDocumentReview> AdmissionDocumentReviews => Set<AdmissionDocumentReview>();
	public DbSet<AdmissionNote> AdmissionNotes => Set<AdmissionNote>();
	public DbSet<AdmissionApplicationDecisionHistory> AdmissionApplicationDecisionHistories => Set<AdmissionApplicationDecisionHistory>();
	public DbSet<AdmissionEligibilityEvaluation> AdmissionEligibilityEvaluations => Set<AdmissionEligibilityEvaluation>();
	public DbSet<AdmissionEligibilityException> AdmissionEligibilityExceptions => Set<AdmissionEligibilityException>();
	public DbSet<AdmissionReviewWorkItem> AdmissionReviewWorkItems => Set<AdmissionReviewWorkItem>();
	public DbSet<AdmissionReviewRecord> AdmissionReviewRecords => Set<AdmissionReviewRecord>();
	public DbSet<AdmissionReviewDecision> AdmissionReviewDecisions => Set<AdmissionReviewDecision>();
	public DbSet<AdmissionSeatPool> AdmissionSeatPools => Set<AdmissionSeatPool>();
	public DbSet<AdmissionSeatReservation> AdmissionSeatReservations => Set<AdmissionSeatReservation>();
	public DbSet<StudentOnboardingCase> StudentOnboardingCases => Set<StudentOnboardingCase>();
	public DbSet<StudentOnboardingStep> StudentOnboardingSteps => Set<StudentOnboardingStep>();
	public DbSet<StudentOnboardingEvent> StudentOnboardingEvents => Set<StudentOnboardingEvent>();
	public DbSet<StudentOnboardingPolicy> StudentOnboardingPolicies => Set<StudentOnboardingPolicy>();
	public DbSet<StudentOnboardingSettings> StudentOnboardingSettings => Set<StudentOnboardingSettings>();
	public DbSet<StudentRollNumberBatch> StudentRollNumberBatches => Set<StudentRollNumberBatch>();
	public DbSet<ShikshaMitra.Students.Portal.StudentPortalAccountLink> StudentPortalAccountLinks => Set<ShikshaMitra.Students.Portal.StudentPortalAccountLink>();
	public DbSet<ShikshaMitra.Students.Portal.StudentAppAccessRestriction> StudentAppAccessRestrictions => Set<ShikshaMitra.Students.Portal.StudentAppAccessRestriction>();
	public DbSet<ShikshaMitra.Students.Portal.StudentAppAccessEvent> StudentAppAccessEvents => Set<ShikshaMitra.Students.Portal.StudentAppAccessEvent>();
	public DbSet<StudentSeatReservation> StudentSeatReservations => Set<StudentSeatReservation>();
	public DbSet<StudentIdentifierSeries> StudentIdentifierSeries => Set<StudentIdentifierSeries>();
	public DbSet<StudentIdentifierAllocation> StudentIdentifierAllocations => Set<StudentIdentifierAllocation>();
	public DbSet<StudentGrUniquenessPolicy> StudentGrUniquenessPolicies => Set<StudentGrUniquenessPolicy>();
	public DbSet<StudentOnboardingServiceHandoff> StudentOnboardingServiceHandoffs => Set<StudentOnboardingServiceHandoff>();

    // ───────────────────────────────────────────────
    // Students — Records
    // ───────────────────────────────────────────────
    public DbSet<HouseSettings> HouseSettings => Set<HouseSettings>();
    public DbSet<StudentStatusHistory> StudentStatusHistories => Set<StudentStatusHistory>();
    public DbSet<StudentDashboardPreview> StudentDashboardPreviews => Set<StudentDashboardPreview>();
    public DbSet<StudentCertificate> StudentCertificates => Set<StudentCertificate>();
    public DbSet<StudentCertificateTemplate> StudentCertificateTemplates => Set<StudentCertificateTemplate>();
	public DbSet<StudentCertificateDesignTemplate> StudentCertificateDesignTemplates => Set<StudentCertificateDesignTemplate>();
	public DbSet<StudentCertificateDesignRevision> StudentCertificateDesignRevisions => Set<StudentCertificateDesignRevision>();
	public DbSet<StudentRecordChange> StudentRecordChanges => Set<StudentRecordChange>();
	public DbSet<StudentRecordCustomProfile> StudentRecordCustomProfiles => Set<StudentRecordCustomProfile>();
	public DbSet<StudentRecordChangeDecision> StudentRecordChangeDecisions => Set<StudentRecordChangeDecision>();
	public DbSet<StudentRecordDocumentEvent> StudentRecordDocumentEvents => Set<StudentRecordDocumentEvent>();
	public DbSet<StudentRecordPhotoDraft> StudentRecordPhotoDrafts => Set<StudentRecordPhotoDraft>();
	public DbSet<StudentRecordReportJob> StudentRecordReportJobs => Set<StudentRecordReportJob>();
	public DbSet<StudentRecordDuplicateReview> StudentRecordDuplicateReviews => Set<StudentRecordDuplicateReview>();
	public DbSet<StudentRecordTransition> StudentRecordTransitions => Set<StudentRecordTransition>();
	public DbSet<StudentRecordTransitionBatch> StudentRecordTransitionBatches => Set<StudentRecordTransitionBatch>();
	public DbSet<StudentRecordTransitionEvent> StudentRecordTransitionEvents => Set<StudentRecordTransitionEvent>();
	public DbSet<StudentRecordRenewalCase> StudentRecordRenewalCases => Set<StudentRecordRenewalCase>();
	public DbSet<StudentRecordReturnHandoff> StudentRecordReturnHandoffs => Set<StudentRecordReturnHandoff>();
	public DbSet<StudentGuardianAccessReview> StudentGuardianAccessReviews => Set<StudentGuardianAccessReview>();
	public DbSet<StudentIdCard> StudentIdCards => Set<StudentIdCard>();
	public DbSet<StudentIdCardTemplate> StudentIdCardTemplates => Set<StudentIdCardTemplate>();
	public DbSet<StudentIdCardAssignment> StudentIdCardAssignments => Set<StudentIdCardAssignment>();
	public DbSet<StudentRecordLegacyOverride> StudentRecordLegacyOverrides => Set<StudentRecordLegacyOverride>();
	public DbSet<ShikshaMitra.Students.StudentRecords.StudentRecordsConfiguration> StudentRecordsConfigurations => Set<ShikshaMitra.Students.StudentRecords.StudentRecordsConfiguration>();
	public DbSet<ShikshaMitra.Students.StudentRecords.StudentRecordsPolicyVersion> StudentRecordsPolicyVersions => Set<ShikshaMitra.Students.StudentRecords.StudentRecordsPolicyVersion>();

    // ───────────────────────────────────────────────
    // Students — Attendance
    // ───────────────────────────────────────────────
    public DbSet<AttendanceDay> AttendanceDays => Set<AttendanceDay>();
    public DbSet<AttendanceEntry> AttendanceEntries => Set<AttendanceEntry>();
    public DbSet<ShikshaMitra.Students.Attendance.Settings.StudentLeaveType> StudentLeaveTypes => Set<ShikshaMitra.Students.Attendance.Settings.StudentLeaveType>();
    public DbSet<ShikshaMitra.Students.Attendance.StudentLeave> StudentLeaves => Set<ShikshaMitra.Students.Attendance.StudentLeave>();
}
