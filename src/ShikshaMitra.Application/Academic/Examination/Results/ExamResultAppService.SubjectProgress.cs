using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results.Dtos;

namespace ShikshaMitra.Academic.Examination.Results;

public partial class ExamResultAppService
{
    private static IReadOnlyList<ExamSubjectProgressDto> BuildSubjectProgress(
        Dictionary<Guid, HashSet<Guid>> applicableSubjects,
        HashSet<(Guid StudentId, Guid SubjectId)> completedEntries,
        IReadOnlyList<ProgressMark> progressMarks,
        Dictionary<Guid, ExamMarksWorkflowStatus> workflowStates,
        Dictionary<Guid, string> subjectNames)
    {
        var entriesBySubject = progressMarks.Where(mark => completedEntries.Contains((mark.StudentId, mark.SubjectId)))
            .ToLookup(mark => mark.SubjectId);
        return applicableSubjects.Values.SelectMany(subjectIds => subjectIds).GroupBy(id => id).Select(subject =>
        {
            var entries = entriesBySubject[subject.Key];
            var absences = entries.Count(mark => mark.AttendanceStatus == ExamAttendanceStatus.Absent ||
                mark.AttendanceStatus == ExamAttendanceStatus.Present && mark.IsAbsent);
            var otherAttendance = entries.Count(mark => mark.AttendanceStatus is ExamAttendanceStatus.MedicalLeave or ExamAttendanceStatus.Exempted);
            var completed = entries.Count();
            var required = subject.Count();
            var status = workflowStates.GetValueOrDefault(subject.Key, ExamMarksWorkflowStatus.Draft);
            var awaitingReview = status is ExamMarksWorkflowStatus.Submitted or ExamMarksWorkflowStatus.UnderVerification
                ? completed : 0;
            return new ExamSubjectProgressDto(subject.Key, subjectNames.GetValueOrDefault(subject.Key, "Unnamed subject"),
                required, completed - absences - otherAttendance, absences, otherAttendance, required - completed,
                awaitingReview, (int)status);
        }).OrderBy(row => row.SubjectName, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.SubjectId).ToList();
    }

    private sealed record ProgressMark(Guid StudentId, Guid SubjectId, ExamAttendanceStatus AttendanceStatus, bool IsAbsent);
}
