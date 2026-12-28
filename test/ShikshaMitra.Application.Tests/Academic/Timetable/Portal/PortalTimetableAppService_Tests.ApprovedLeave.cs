using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Dashboard;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.Timetable.Portal;

public partial class PortalTimetableAppService_Tests
{
    [Theory]
    [InlineData(EmployeeLeaveStatusType.Approved, false, "uncovered")]
    [InlineData(EmployeeLeaveStatusType.Pending, false, "scheduled")]
    [InlineData(EmployeeLeaveStatusType.Cancelled, false, "scheduled")]
    [InlineData(EmployeeLeaveStatusType.Approved, true, "scheduled")]
    public Task Daily_grid_and_attention_show_periods_left_uncovered_by_approved_leave(
        EmployeeLeaveStatusType status, bool halfDayWithoutHours, string expected) => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        var teacherId = TeachingPeriod(fixture).Subjects.Single().TeacherId!.Value;
        await InsertHeatmapLeaveAsync(tenantId, fixture, teacherId, status, halfDayWithoutHours);
        using var actor = SignInForDailyGrid(tenantId, fixture);

        var period = (await ReadDailyGridAsync(fixture)).Periods.Single(item => item.Kind == "period");
        period.CoverageStatus.ShouldBe(expected);
        period.OriginalTeacherId.ShouldBe(teacherId);
        period.EffectiveTeacherId.ShouldBe(expected == "scheduled" ? teacherId : null);

        var context = await GetRequiredService<AcademicInsightsContextReader>().ReadAsync(AttentionInput(fixture));
        var attention = await GetRequiredService<AcademicInsightsAttentionReader>().ReadAsync(context,
            EffectiveTimetableDay.At(fixture.Date, new(8, 0)).UtcDateTime, canReadTimetable: true, canReadLessonLogs: false);
        attention.Items.Single().Count.ShouldBe(expected == "uncovered" ? 1 : 0);
    });

    [Theory]
    [InlineData(false, "substituted")]
    [InlineData(true, "awaitingAcknowledgement")]
    public Task Daily_grid_flags_cover_when_the_substitute_goes_on_leave(bool awaitingAcknowledgement, string expected) => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        var slot = TeachingPeriod(fixture);
        var subject = slot.Subjects.Single();
        var coverUser = await Insert(new IdentityUser(Guid.NewGuid(), "leave-cover", "leave-cover@school.test", tenantId));
        var substitute = await CreateLessonLogEmployeeAsync(tenantId, coverUser.Id, EmployeeStatusType.Active);
        var duty = new SubstitutionRequest(Guid.NewGuid(), tenantId, fixture.Date.ToDateTime(TimeOnly.MinValue),
            "1", slot.StartTime, slot.EndTime, "Class 8", "A", "Mathematics", "Original teacher", "Classroom", "Private reason",
            SubstitutionPriority.Normal, SubstitutionSource.Manual, awaitingAcknowledgement, academicYearId: fixture.Year.Id,
            standardId: fixture.Student.StandardId, divisionId: fixture.Student.DivisionId, timetableId: fixture.Timetable.Id,
            timetableSlotId: slot.Id, timetableSlotSubjectId: subject.Id, subjectId: subject.SubjectId);
        duty.Assign(substitute.Id, "Lesson Teacher", null, null, null, "Low", SubstitutionConflictStatus.Clear, null, awaitingAcknowledgement);
        await Insert(duty);
        using var actor = SignInForDailyGrid(tenantId, fixture);

        (await ReadDailyGridAsync(fixture)).Periods.Single(item => item.Kind == "period").CoverNeedsReview.ShouldBeFalse();
        await InsertHeatmapLeaveAsync(tenantId, fixture, substitute.Id, EmployeeLeaveStatusType.Approved, false);

        var period = (await ReadDailyGridAsync(fixture)).Periods.Single(item => item.Kind == "period");
        period.CoverageStatus.ShouldBe(expected);
        period.CoverNeedsReview.ShouldBeTrue();
    });

    private static TimetableSlot TeachingPeriod(Fixture fixture) =>
        fixture.Timetable.Slots.Single(slot => slot.SlotType == SlotType.Period);
}
