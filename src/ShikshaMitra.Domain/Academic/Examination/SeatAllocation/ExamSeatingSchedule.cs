using System;
using System.Collections.Generic;
using ShikshaMitra.Academic.Examination.Exams;

namespace ShikshaMitra.Academic.Examination.SeatAllocation;

public static class ExamSeatingSchedule
{
    private static bool SubjectSchedulesOverlap(ExamSubject left, ExamSubject right) =>
        SubjectSchedulesOverlap(left.ExamDate, left.StartTime, left.EndTime,
            right.ExamDate, right.StartTime, right.EndTime);

    public static bool PlanSchedulesOverlap(
        IReadOnlyCollection<Guid> currentExamSubjectIds,
        IReadOnlyCollection<Guid> otherExamSubjectIds,
        IReadOnlyDictionary<Guid, ExamSubject> examSubjectsById)
    {
        foreach (var currentId in currentExamSubjectIds)
        {
            if (!examSubjectsById.TryGetValue(currentId, out var currentSubject))
                continue;

            foreach (var otherId in otherExamSubjectIds)
            {
                if (examSubjectsById.TryGetValue(otherId, out var otherSubject) &&
                    SubjectSchedulesOverlap(currentSubject, otherSubject))
                    return true;
            }
        }

        return false;
    }

    public static string BuildSessionKey(ExamSubject subject)
    {
        if (!subject.ExamDate.HasValue || !subject.StartTime.HasValue || !subject.EndTime.HasValue)
            return $"unscheduled:{subject.Id:N}";

        return string.Join(
            "|",
            subject.ExamDate.Value.ToString("yyyy-MM-dd"),
            subject.StartTime.Value.ToString("HH:mm:ss"),
            subject.EndTime.Value.ToString("HH:mm:ss"));
    }

    public static bool SubjectSchedulesOverlap(
        DateTime? leftDate, DateTime? leftStart, DateTime? leftEnd,
        DateTime? rightDate, DateTime? rightStart, DateTime? rightEnd)
    {
        if (!leftDate.HasValue || !rightDate.HasValue || leftDate.Value.Date != rightDate.Value.Date) return false;
        if (!leftStart.HasValue || !leftEnd.HasValue || !rightStart.HasValue || !rightEnd.HasValue) return true;
        return leftStart.Value.TimeOfDay < rightEnd.Value.TimeOfDay && rightStart.Value.TimeOfDay < leftEnd.Value.TimeOfDay;
    }
}
