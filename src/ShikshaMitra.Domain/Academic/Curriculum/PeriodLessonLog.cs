using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Academic.Curriculum;

public class PeriodLessonLog : CreationAuditedAggregateRoot<Guid>, IMultiTenant
{
    public Guid? TenantId { get; private set; }
    public Guid AcademicYearId { get; private set; }
    public Guid AcademicMediumId { get; private set; }
    public Guid StandardId { get; private set; }
    public Guid DivisionId { get; private set; }
    public Guid TeacherId { get; private set; }
    public DateOnly SchoolDate { get; private set; }
    public Guid TimetableId { get; private set; }
    public Guid SlotId { get; private set; }
    public Guid SubjectId { get; private set; }
    public Guid ScheduledTeacherKey { get; private set; }
    public DateTime PeriodStartUtc { get; private set; }
    public DateTime PeriodEndUtc { get; private set; }
    public bool IsSubstitution { get; private set; }
    public bool ClassConducted { get; private set; }
    public string? TopicCovered { get; private set; }
    public string? MissedReason { get; private set; }
    public string? Notes { get; private set; }

    protected PeriodLessonLog() { }

    public PeriodLessonLog(Guid id, Guid tenantId, Guid academicYearId, Guid academicMediumId, Guid standardId,
        Guid divisionId, Guid teacherId, DateOnly schoolDate, Guid timetableId, Guid slotId, Guid subjectId,
        Guid? scheduledTeacherId, DateTime periodStartUtc, DateTime periodEndUtc, bool isSubstitution,
        bool classConducted, string? topicCovered, string? missedReason, string? notes) : base(id)
    {
        TenantId = tenantId;
        AcademicYearId = academicYearId;
        AcademicMediumId = academicMediumId;
        StandardId = standardId;
        DivisionId = divisionId;
        TeacherId = teacherId;
        SchoolDate = schoolDate;
        TimetableId = timetableId;
        SlotId = slotId;
        SubjectId = subjectId;
        ScheduledTeacherKey = scheduledTeacherId ?? Guid.Empty;
        PeriodStartUtc = periodStartUtc;
        PeriodEndUtc = periodEndUtc;
        IsSubstitution = isSubstitution;
        ClassConducted = classConducted;
        TopicCovered = classConducted ? RequiredText(topicCovered, PeriodLessonLogRules.TopicMaxLength, "Enter the topic covered.") : null;
        MissedReason = classConducted ? null : RequiredText(missedReason, PeriodLessonLogRules.ReasonMaxLength, "Enter why the class did not take place.");
        Notes = string.IsNullOrWhiteSpace(notes) ? null : Check.Length(notes.Trim(), nameof(notes), PeriodLessonLogRules.NotesMaxLength);
    }

    private static string RequiredText(string? value, int maxLength, string message)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new UserFriendlyException(message);
        return Check.Length(value.Trim(), nameof(value), maxLength)!;
    }
}

public interface IPeriodLessonLogWriter
{
    Task InsertAsync(PeriodLessonLog log);
}
