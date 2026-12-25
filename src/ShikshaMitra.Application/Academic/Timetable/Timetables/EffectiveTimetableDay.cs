using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Timetable.Substitutions;
using Volo.Abp;

namespace ShikshaMitra.Academic.Timetable.Timetables;

internal sealed record EffectiveTimetableDay(string? Type, string? Title, TimeSpan Start, TimeSpan End)
{
    private IReadOnlyList<(TimeSpan Start, TimeSpan End)> ClosureWindows { get; init; } = [];
    private static readonly TimeZoneInfo SchoolZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
    private const string DefaultErrorCode = "Academic:EffectiveTimetable:InvalidData";

    public bool IsWorkingDay => Type is not ("holiday" or "nonWorkingDay");

    public static EffectiveTimetableDay Resolve(IReadOnlyList<AcademicCalendarDay> exceptions, bool isWorkingDay,
        string errorCode = DefaultErrorCode)
    {
        var ordered = exceptions.OrderBy(day => day.Id).ToList();
        var closure = ordered.FirstOrDefault(day => day.DayType is DayType.Holiday or DayType.Vacation ||
            day.DayType == DayType.EmergencyClosure && !day.StartTime.HasValue && !day.EndTime.HasValue);
        if (closure != null)
            return new("holiday", closure.Title, TimeSpan.Zero, TimeSpan.FromDays(1));
        if (!isWorkingDay)
            return new("nonWorkingDay", null, TimeSpan.Zero, TimeSpan.FromDays(1));

        var start = TimeSpan.Zero;
        var end = TimeSpan.FromDays(1);
        var halfDays = ordered.Where(day => day.DayType == DayType.HalfDay).ToList();
        foreach (var halfDay in halfDays)
        {
            if (!halfDay.StartTime.HasValue || !halfDay.EndTime.HasValue || halfDay.EndTime <= halfDay.StartTime)
                throw Invalid(errorCode, "A published half day has invalid working hours.");
            var from = halfDay.StartTime.Value;
            var to = halfDay.EndTime.Value;
            if (from > start) start = from;
            if (to < end) end = to;
        }

        var partialClosures = ordered.Where(day => day.DayType == DayType.EmergencyClosure).ToList();
        var closureWindows = new List<(TimeSpan Start, TimeSpan End)>(partialClosures.Count);
        foreach (var partial in partialClosures)
        {
            if (!partial.StartTime.HasValue || !partial.EndTime.HasValue || partial.EndTime <= partial.StartTime)
                throw Invalid(errorCode, "A published emergency closure has invalid hours.");
            closureWindows.Add((partial.StartTime.Value, partial.EndTime.Value));
        }

        var schoolEvent = partialClosures.FirstOrDefault() ?? ordered.FirstOrDefault(day => day.DayType == DayType.Event);
        var type = halfDays.Count > 0 ? "halfDay" : schoolEvent != null ? "event" : null;
        return new(type, (halfDays.FirstOrDefault() ?? schoolEvent ?? ordered.FirstOrDefault())?.Title, start, end)
        {
            ClosureWindows = closureWindows
        };
    }

    public bool Contains(TimeOnly start, TimeOnly end)
    {
        var periodStart = start.ToTimeSpan();
        var periodEnd = end.ToTimeSpan();
        return IsWorkingDay && periodStart >= Start && periodEnd <= End &&
            !ClosureWindows.Any(window => periodStart < window.End && periodEnd > window.Start);
    }

    public static TimetableDayOfWeek Weekday(DateOnly date) => (TimetableDayOfWeek)(((int)date.DayOfWeek + 6) % 7);

    public static DateOnly SchoolDate(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, SchoolZone));

    public static DateTimeOffset At(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        return new(local, SchoolZone.GetUtcOffset(local));
    }

    public static bool IsConfirmed(SubstitutionRequest duty) =>
        duty.SubstituteTeacherId.HasValue && duty.ConflictStatus != SubstitutionConflictStatus.HardBlock &&
        (duty.Status is SubstitutionStatus.Acknowledged or SubstitutionStatus.Completed ||
            duty.Status == SubstitutionStatus.Assigned && !duty.AcknowledgementRequired);

    public static bool IsForAssignment(SubstitutionRequest duty, TimetableSlot slot, TimetableSlotSubject subject) =>
        duty.TimetableSlotId == slot.Id && duty.TimetableSlotSubjectId == subject.Id && duty.SubjectId == subject.SubjectId;

    public static SubstitutionRequest? ConfirmedFullPeriod(IEnumerable<SubstitutionRequest> duties, TimetableSlot slot,
        string errorCode = DefaultErrorCode)
    {
        var matches = duties.Where(duty => IsConfirmed(duty) && duty.StartTime == slot.StartTime && duty.EndTime == slot.EndTime)
            .Take(2).ToArray();
        if (matches.Length > 1)
            throw Invalid(errorCode, "The timetable has conflicting confirmed substitutions.");
        return matches.FirstOrDefault();
    }

    private static BusinessException Invalid(string code, string message) =>
        new BusinessException(code).WithData("Reason", message);
}
