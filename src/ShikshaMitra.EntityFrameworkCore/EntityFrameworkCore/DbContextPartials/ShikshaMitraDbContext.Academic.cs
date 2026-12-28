using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.SeatAllocation;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.Homework;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.QuestionBank;
using ShikshaMitra.Academic.QuestionPapers;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Academic.Timetable.Settings.LectureSlots;
using ShikshaMitra.Academic.Timetable.Settings.WeeklyLectureSlots;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Timetable.RoomAvailability;
using ShikshaMitra.Academic.Timetable.Substitutions;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
    // ───────────────────────────────────────────────
    // Academic — Curriculum
    // ───────────────────────────────────────────────
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<SubjectAuditLog> SubjectAuditLogs => Set<SubjectAuditLog>();
    public DbSet<ElectiveGroup> ElectiveGroups => Set<ElectiveGroup>();
    public DbSet<AssignedSubject> StandardSubjectAssignments => Set<AssignedSubject>();
    public DbSet<TeacherSubjectAllocation> TeacherSubjectAllocations => Set<TeacherSubjectAllocation>();
    public DbSet<StudentElectiveSelection> StudentElectiveSelections => Set<StudentElectiveSelection>();
    public DbSet<StudentElectivePreferenceSubmission> StudentElectivePreferenceSubmissions => Set<StudentElectivePreferenceSubmission>();
    public DbSet<StudentElectiveCorrection> StudentElectiveCorrections => Set<StudentElectiveCorrection>();
    public DbSet<LessonPlan> LessonPlans => Set<LessonPlan>();
    public DbSet<TeacherDiary> TeacherDiaries => Set<TeacherDiary>();
    public DbSet<PeriodLessonLog> PeriodLessonLogs => Set<PeriodLessonLog>();

    // ───────────────────────────────────────────────
    // Academic — Class Teacher
    // ───────────────────────────────────────────────
    public DbSet<ClassTeacher> ClassTeachers => Set<ClassTeacher>();

    // ───────────────────────────────────────────────
    // Academic — Syllabus
    // ───────────────────────────────────────────────
    public DbSet<AssignedSubjectChapter> SubjectChapters => Set<AssignedSubjectChapter>();
    public DbSet<ChapterProgress> ChapterProgresses => Set<ChapterProgress>();
    public DbSet<ChapterProgressLog> ChapterProgressLogs => Set<ChapterProgressLog>();
    public DbSet<LearningResource> LearningResources => Set<LearningResource>();

    // ───────────────────────────────────────────────
    // Academic — Homework & Assignments
    // ───────────────────────────────────────────────
    public DbSet<HomeworkAssignmentType> HomeworkAssignmentTypes => Set<HomeworkAssignmentType>();
    public DbSet<HomeworkAssignmentEntity> HomeworkAssignments => Set<HomeworkAssignmentEntity>();
    public DbSet<StudentSubmissionEntity> StudentSubmissions => Set<StudentSubmissionEntity>();
    public DbSet<ShikshaMitra.Academic.Mobile.MobileSubmissionOperation> MobileSubmissionOperations => Set<ShikshaMitra.Academic.Mobile.MobileSubmissionOperation>();
    public DbSet<ShikshaMitra.Academic.Mobile.MobileSubmissionSnapshot> MobileSubmissionSnapshots => Set<ShikshaMitra.Academic.Mobile.MobileSubmissionSnapshot>();
    public DbSet<HomeworkType> HomeworkTypes => Set<HomeworkType>();
    public DbSet<AssignmentType> AssignmentTypes => Set<AssignmentType>();
    public DbSet<HomeworkDivisionSchedule> HomeworkDivisionSchedules => Set<HomeworkDivisionSchedule>();
    public DbSet<AssignmentEntity> Assignments => Set<AssignmentEntity>();
    public DbSet<AssignmentDivisionSchedule> AssignmentDivisionSchedules => Set<AssignmentDivisionSchedule>();
    public DbSet<AssessmentRubric> AssessmentRubrics => Set<AssessmentRubric>();
    public DbSet<AssessmentRubricCriterion> AssessmentRubricCriteria => Set<AssessmentRubricCriterion>();
    public DbSet<RubricEvaluation> RubricEvaluations => Set<RubricEvaluation>();
    public DbSet<RubricCriterionScore> RubricCriterionScores => Set<RubricCriterionScore>();

    // ───────────────────────────────────────────────
    // Academic — Examination
    // ───────────────────────────────────────────────
    public DbSet<GradingScale> GradingScales => Set<GradingScale>();
    public DbSet<ExamType> ExamTypes => Set<ExamType>();
    public DbSet<Exam> Exams => Set<Exam>();
    public DbSet<ExamSubject> ExamSubjects => Set<ExamSubject>();
    public DbSet<ExamSubjectDivision> ExamSubjectDivisions => Set<ExamSubjectDivision>();
    public DbSet<ExamMark> ExamMarks => Set<ExamMark>();
    public DbSet<ExamMarksWorkflowState> ExamMarksWorkflowStates => Set<ExamMarksWorkflowState>();
    public DbSet<ExamSeatAllocation> ExamSeatAllocations => Set<ExamSeatAllocation>();
    public DbSet<ExamSeatingPlan> ExamSeatingPlans => Set<ExamSeatingPlan>();
    public DbSet<ExamSeatingPlanSubject> ExamSeatingPlanSubjects => Set<ExamSeatingPlanSubject>();
    public DbSet<ExamSeatingPublication> ExamSeatingPublications => Set<ExamSeatingPublication>();
    public DbSet<SeatingPlanAuditLog> SeatingPlanAuditLogs => Set<SeatingPlanAuditLog>();

    // Question Bank
    public DbSet<QuestionBankSetting> QuestionBankSettings => Set<QuestionBankSetting>();
    public DbSet<QuestionBankItem> QuestionBankItems => Set<QuestionBankItem>();
    public DbSet<QuestionOption> QuestionOptions => Set<QuestionOption>();
    public DbSet<QuestionAttachment> QuestionAttachments => Set<QuestionAttachment>();
    public DbSet<QuestionTag> QuestionTags => Set<QuestionTag>();
    public DbSet<QuestionUsageLog> QuestionUsageLogs => Set<QuestionUsageLog>();

    // Question Papers
    public DbSet<QuestionPaperSetting> QuestionPaperSettings => Set<QuestionPaperSetting>();
    public DbSet<QuestionPaper> QuestionPapers => Set<QuestionPaper>();
    public DbSet<QuestionPaperSection> QuestionPaperSections => Set<QuestionPaperSection>();
    public DbSet<QuestionPaperQuestion> QuestionPaperQuestions => Set<QuestionPaperQuestion>();
    public DbSet<QuestionPaperBlueprint> QuestionPaperBlueprints => Set<QuestionPaperBlueprint>();
    public DbSet<QuestionPaperBlueprintChapterRule> QuestionPaperBlueprintChapterRules => Set<QuestionPaperBlueprintChapterRule>();
    public DbSet<QuestionPaperBlueprintDifficultyRule> QuestionPaperBlueprintDifficultyRules => Set<QuestionPaperBlueprintDifficultyRule>();
    public DbSet<QuestionPaperBlueprintBloomRule> QuestionPaperBlueprintBloomRules => Set<QuestionPaperBlueprintBloomRule>();

    // Result lifecycle
    public DbSet<ExamResultHeader> ExamResultHeaders => Set<ExamResultHeader>();
    public DbSet<ExamResultDetail> ExamResultDetails => Set<ExamResultDetail>();
    public DbSet<ExamResultAuditLog> ExamResultAuditLogs => Set<ExamResultAuditLog>();
    public DbSet<ReportCardTemplate> ReportCardTemplates => Set<ReportCardTemplate>();
    public DbSet<ReportCardTemplateRevision> ReportCardTemplateRevisions => Set<ReportCardTemplateRevision>();

    // ───────────────────────────────────────────────
    // Academic — Timetable (Settings)
    // ───────────────────────────────────────────────
    public DbSet<WeeklyLectureSlot> WeeklyLectureSlots => Set<WeeklyLectureSlot>();
    public DbSet<WeeklyLectureSlotSubject> WeeklyLectureSlotSubjects => Set<WeeklyLectureSlotSubject>();
    public DbSet<LectureSlotConfig> LectureSlotConfigs => Set<LectureSlotConfig>();
    public DbSet<LectureSlotGroup> LectureSlotGroups => Set<LectureSlotGroup>();
    public DbSet<LectureSlotTimeSlot> LectureSlotTimeSlots => Set<LectureSlotTimeSlot>();

    // ───────────────────────────────────────────────
    // Academic — Timetable
    // ───────────────────────────────────────────────
    public DbSet<Timetable> Timetables => Set<Timetable>();
    public DbSet<TimetableSlot> TimetableSlots => Set<TimetableSlot>();
    public DbSet<TimetableSlotSubject> TimetableSlotSubjects => Set<TimetableSlotSubject>();

    // ───────────────────────────────────────────────
    // Academic — Room Availability
    // ───────────────────────────────────────────────
    public DbSet<RoomReservation> RoomReservations => Set<RoomReservation>();
    public DbSet<RoomRecurringConfig> RoomRecurringConfigs => Set<RoomRecurringConfig>();
    public DbSet<RoomMaintenanceBlock> RoomMaintenanceBlocks => Set<RoomMaintenanceBlock>();
    public DbSet<RoomConfig> RoomConfigs => Set<RoomConfig>();
    public DbSet<RoomAuditLog> RoomAuditLogs => Set<RoomAuditLog>();
    public DbSet<SubstitutionRequest> AcademicSubstitutionRequests => Set<SubstitutionRequest>();
    public DbSet<TeacherAvailability> AcademicTeacherAvailabilities => Set<TeacherAvailability>();
    public DbSet<SubstitutionAuditLog> AcademicSubstitutionAuditLogs => Set<SubstitutionAuditLog>();
    public DbSet<SubstitutionNotificationLog> AcademicSubstitutionNotificationLogs => Set<SubstitutionNotificationLog>();

    // ───────────────────────────────────────────────
    // Academic — Calendar
    // ───────────────────────────────────────────────
    public DbSet<AcademicCalendar> AcademicCalendars => Set<AcademicCalendar>();
    public DbSet<AcademicCalendarDay> AcademicCalendarDays => Set<AcademicCalendarDay>();
    public DbSet<AcademicCalendarWorkingHour> AcademicCalendarWorkingHours => Set<AcademicCalendarWorkingHour>();
    public DbSet<AcademicCalendarSetting> AcademicCalendarSettings => Set<AcademicCalendarSetting>();
    public DbSet<CalendarImpactLog> CalendarImpactLogs => Set<CalendarImpactLog>();
    public DbSet<AcademicCalendarAuditLog> AcademicCalendarAuditLogs => Set<AcademicCalendarAuditLog>();
    public DbSet<AcademicCalendarAuditReviewNote> AcademicCalendarAuditReviewNotes => Set<AcademicCalendarAuditReviewNote>();
}
