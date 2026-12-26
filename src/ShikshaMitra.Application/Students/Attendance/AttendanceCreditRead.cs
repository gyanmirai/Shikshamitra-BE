using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.Students.Attendance;

/// <summary>Reads submitted attendance credits from caller-scoped students and days.</summary>
internal static class AttendanceCreditRead
{
    public static IQueryable<DailyCredit> Query(IQueryable<AttendanceEntry> entries, IQueryable<AttendanceDay> days)
    {
        var marks = from entry in entries
                    join day in days.Where(day => day.IsSubmitted) on entry.AttendanceDayId equals day.Id
                    where !entry.ExcludedFromPercentage && entry.ExpectedAtSubmission != false
                    select new
                    {
                        entry.StudentId,
                        day.Date,
                        entry.Status,
                        Credit = entry.PresentCredit ?? (entry.Status == AttendanceStatus.Present ? 1d : 0d),
                        entry.DenominatorCredit,
                        UpdatedAt = entry.LastModificationTime ?? entry.CreationTime
                    };

        return marks.GroupBy(mark => new { mark.StudentId, mark.Date }).Select(group => new DailyCredit
        {
            StudentId = group.Key.StudentId,
            Date = group.Key.Date,
            RecordedCount = group.Count(mark => mark.Status == AttendanceStatus.Present || mark.Status == AttendanceStatus.Absent),
            PresentCount = group.Count(mark => mark.Status == AttendanceStatus.Present),
            PresentCredit = group.Sum(mark => mark.Status == AttendanceStatus.Present || mark.Status == AttendanceStatus.Absent ? mark.Credit : 0),
            DenominatorCredit = group.Sum(mark => mark.Status == AttendanceStatus.Present || mark.Status == AttendanceStatus.Absent ? mark.DenominatorCredit : 0),
            UpdatedAt = group.Max(mark => mark.UpdatedAt)
        });
    }

    public static IQueryable<StudentCredit> QueryStudentSummaries(IQueryable<DailyCredit> days) =>
        days.GroupBy(day => day.StudentId).Select(group => new StudentCredit
        {
            StudentId = group.Key,
            RecordedDays = group.Count(day => day.RecordedCount == 1),
            PresentDays = group.Count(day => day.RecordedCount == 1 && day.PresentCount == 1),
            MissingDays = group.Count(day => day.RecordedCount != 1),
            PresentCredit = group.Sum(day => day.RecordedCount == 1 ? day.PresentCredit : 0),
            DenominatorCredit = group.Sum(day => day.RecordedCount == 1 ? day.DenominatorCredit : 0),
            UpdatedAt = group.Max(day => day.UpdatedAt)
        });

    public static AttendanceCalculationResult Calculate(IEnumerable<DailyCredit> rows) =>
        AttendanceCalculation.Calculate(rows.Select(row => new AttendanceCalculationDay(
            row.Date, true, row.RecordedCount == 1, row.PresentCredit, row.DenominatorCredit,
            row.RecordedCount != 1, row.PresentCount == 1 ? AttendanceStatus.Present : AttendanceStatus.Absent)));

    public static double? CalculateCohort(IEnumerable<DailyCredit> rows)
    {
        var totals = rows.GroupBy(row => row.StudentId).Select(Calculate).ToList();
        return AttendanceCalculation.CalculatePercentage(totals.Sum(result => result.PresentCredit), totals.Sum(result => result.DenominatorDays));
    }

    internal sealed class StudentCredit
    {
        public Guid StudentId { get; init; }
        public int RecordedDays { get; init; }
        public int PresentDays { get; init; }
        public int MissingDays { get; init; }
        public double PresentCredit { get; init; }
        public double DenominatorCredit { get; init; }
        public DateTime UpdatedAt { get; init; }
    }

    internal sealed class DailyCredit
    {
        public Guid StudentId { get; init; }
        public DateTime Date { get; init; }
        public int RecordedCount { get; init; }
        public int PresentCount { get; init; }
        public double PresentCredit { get; init; }
        public double DenominatorCredit { get; init; }
        public DateTime UpdatedAt { get; init; }
    }
}
