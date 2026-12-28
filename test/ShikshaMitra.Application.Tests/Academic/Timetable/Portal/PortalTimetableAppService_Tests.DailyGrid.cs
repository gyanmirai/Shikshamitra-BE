using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Xunit;
using TimetableEntity = ShikshaMitra.Academic.Timetable.Timetables.Timetable;

namespace ShikshaMitra.Academic.Timetable.Portal;

public partial class PortalTimetableAppService_Tests
{
    [Theory]
    [InlineData(DayType.Holiday, true)]
    [InlineData(DayType.Vacation, true)]
    [InlineData(DayType.EmergencyClosure, false)]
    public Task Daily_grid_only_applies_published_closures(DayType closure, bool tiedToYear) => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId);
        await GrantDailyGridScopeAsync(tenantId, fixture);
        using var actor = SignInForDailyGrid(tenantId, fixture);
        var calendar = await Insert(new AcademicCalendar(Guid.NewGuid(), tenantId, fixture.Medium.Id,
            tiedToYear ? fixture.Year.Id : null, "School", fixture.Year.StartDate, fixture.Year.EndDate));
        await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id,
            fixture.Date.ToDateTime(TimeOnly.MinValue), closure, "School closed"));

        (await ReadDailyGridAsync(fixture)).Periods.Count.ShouldBe(2);

        calendar.Publish(fixture.User.Id);
        await GetRequiredService<IRepository<AcademicCalendar, Guid>>().UpdateAsync(calendar, true);

        var row = await ReadDailyGridAsync(fixture);
        row.DayType.ShouldBe("holiday");
        row.DayTitle.ShouldBe("School closed");
        row.Periods.ShouldBeEmpty();
        (await Service.GetScheduleAsync(fixture.Request)).Days.Single().Periods.ShouldBeEmpty();
    });

    [Fact]
    public Task Timetables_keep_periods_outside_an_emergency_closure() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId);
        await GrantDailyGridScopeAsync(tenantId, fixture);
        using var actor = SignInForDailyGrid(tenantId, fixture);
        var calendar = CreateDailyGridCalendar(tenantId, fixture);
        calendar.Publish(fixture.User.Id);
        await Insert(calendar);

        var teaching = fixture.Timetable.Slots.Single(slot => slot.SlotType == SlotType.Period);
        var closure = await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id,
            fixture.Date.ToDateTime(TimeOnly.MinValue), DayType.EmergencyClosure, "Afternoon closure",
            startTime: teaching.EndTime.ToTimeSpan(), endTime: TimeSpan.FromHours(23)));

        var row = await ReadDailyGridAsync(fixture);
        row.DayTitle.ShouldBe("Afternoon closure");
        row.Periods.Single().SubjectName.ShouldBe("Mathematics");
        (await Service.GetScheduleAsync(fixture.Request)).Days.Single().Periods.ShouldHaveSingleItem();
        EffectiveTimetableDay.Resolve([closure], true).Contains(teaching.StartTime, teaching.EndTime.AddMinutes(1)).ShouldBeFalse();
    });

    [Fact]
    public Task Daily_grid_only_includes_periods_fully_inside_the_half_day() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId);
        await GrantDailyGridScopeAsync(tenantId, fixture);
        using var actor = SignInForDailyGrid(tenantId, fixture);
        var calendar = CreateDailyGridCalendar(tenantId, fixture);
        calendar.Publish(fixture.User.Id);
        await Insert(calendar);
        await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id,
            fixture.Date.ToDateTime(TimeOnly.MinValue), DayType.Event, "School event"));
        await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id,
            fixture.Date.ToDateTime(TimeOnly.MinValue), DayType.HalfDay, "Short school day",
            startTime: new TimeSpan(8, 30, 0), endTime: new TimeSpan(9, 20, 0)));

        var row = await ReadDailyGridAsync(fixture);

        row.DayType.ShouldBe("halfDay");
        row.DayTitle.ShouldBe("Short school day");
        row.Periods.Single().SubjectName.ShouldBe("Mathematics");
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Daily_grid_applies_confirmed_substitutions_and_removes_cancelled_cover(bool requiresAcknowledgement) =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var fixture = await Seed(tenantId);
            await GrantDailyGridScopeAsync(tenantId, fixture);
            using var actor = SignInForDailyGrid(tenantId, fixture);
            var slot = fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period);
            var subject = slot.Subjects.Single();
            var replacement = Guid.NewGuid();
            var duty = new SubstitutionRequest(Guid.NewGuid(), tenantId, fixture.Date.ToDateTime(TimeOnly.MinValue),
                "1", slot.StartTime, slot.EndTime, "Class 8", "A", "Mathematics", "Original teacher",
                "Classroom", "Private staffing reason", SubstitutionPriority.Normal, SubstitutionSource.Manual,
                requiresAcknowledgement, academicYearId: fixture.Year.Id, standardId: fixture.Student.StandardId,
                divisionId: fixture.Student.DivisionId, timetableId: fixture.Timetable.Id, timetableSlotId: slot.Id,
                timetableSlotSubjectId: subject.Id, subjectId: subject.SubjectId);
            duty.Assign(replacement, "Replacement teacher", null, null, null, "Low",
                SubstitutionConflictStatus.Clear, null, false);
            await Insert(duty);
            var duties = GetRequiredService<IRepository<SubstitutionRequest, Guid>>();
            if (requiresAcknowledgement)
            {
                var awaiting = (await ReadDailyGridAsync(fixture)).Periods.Single(period => period.SlotSubjectId == subject.Id);
                awaiting.CoverageStatus.ShouldBe("awaitingAcknowledgement");
                awaiting.EffectiveTeacherId.ShouldBeNull();
                duty.Acknowledge(null);
                await duties.UpdateAsync(duty, true);
            }

            var covered = (await ReadDailyGridAsync(fixture)).Periods.Single(period => period.SlotSubjectId == subject.Id);
            covered.CoverageStatus.ShouldBe("substituted");
            covered.EffectiveTeacherId.ShouldBe(replacement);
            covered.EffectiveTeacherName.ShouldBe("Replacement teacher");
            covered.SubstitutionId.ShouldBe(duty.Id);
            var input = DailyGridInput(fixture);
            input.TeacherId = replacement;
            var service = GetRequiredService<IDailyTimetableAppService>();
            var teacherGrid = await service.GetAsync(input);
            teacherGrid.TotalCount.ShouldBe(1);
            teacherGrid.Items.Single().Periods.Single().SlotSubjectId.ShouldBe(subject.Id);

            duty.Cancel(null);
            await duties.UpdateAsync(duty, true);
            var cancelled = (await ReadDailyGridAsync(fixture)).Periods.Single(period => period.SlotSubjectId == subject.Id);
            cancelled.EffectiveTeacherId.ShouldBeNull();
            cancelled.SubstitutionId.ShouldBeNull();
            (await service.GetAsync(input)).TotalCount.ShouldBe(0);
        });

    [Fact]
    public Task Daily_grid_excludes_sibling_divisions_before_counting_or_paging() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId);
        var sibling = await Insert(await GetRequiredService<DivisionManager>()
            .CreateAsync(fixture.Student.StandardId!.Value, "B", 30));
        var otherClass = await Insert(await GetRequiredService<StandardManager>()
            .CreateAsync(fixture.Student.AcademicMediumStageId!.Value, "Class 9", 13, null));
        var mismatchedSchedule = new TimetableEntity(Guid.NewGuid(), tenantId, otherClass.Id, fixture.Student.DivisionId!.Value);
        mismatchedSchedule.Publish();
        await Insert(mismatchedSchedule);
        await GrantDailyGridScopeAsync(tenantId, fixture);
        using var actor = SignInForDailyGrid(tenantId, fixture);
        var input = DailyGridInput(fixture);
        var service = GetRequiredService<IDailyTimetableAppService>();

        var result = await service.GetAsync(input);
        result.TotalCount.ShouldBe(1);
        result.Items.Single().DivisionId.ShouldBe(fixture.Student.DivisionId!.Value);
        result.Items.Single().TimetableId.ShouldBe(fixture.Timetable.Id);

        input.DivisionId = sibling.Id;
        await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetAsync(input));
    });

    private Task<UserScopeAssignment> GrantDailyGridScopeAsync(Guid tenantId, Fixture fixture) =>
        Insert(new UserScopeAssignment(Guid.NewGuid(), tenantId, fixture.User.Id,
            academicYearId: fixture.Year.Id, educationBoardId: fixture.Medium.EducationBoardId,
            educationMediumId: fixture.Medium.Id, educationMediumStageId: fixture.Student.AcademicMediumStageId,
            standardId: fixture.Student.StandardId, divisionId: fixture.Student.DivisionId));

    private IDisposable SignInForDailyGrid(Guid tenantId, Fixture fixture) =>
        GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AbpClaimTypes.UserId, fixture.User.Id.ToString()), new Claim(AbpClaimTypes.TenantId, tenantId.ToString())], "test")));

    private static AcademicCalendar CreateDailyGridCalendar(Guid tenantId, Fixture fixture) =>
        new(Guid.NewGuid(), tenantId, fixture.Medium.Id, fixture.Year.Id, "School", fixture.Year.StartDate, fixture.Year.EndDate);

    private async Task<DailyTimetableRowDto> ReadDailyGridAsync(Fixture fixture) =>
        (await GetRequiredService<IDailyTimetableAppService>().GetAsync(DailyGridInput(fixture))).Items.Single();

    private static DailyTimetableInput DailyGridInput(Fixture fixture) =>
        new() { Date = fixture.Date, AcademicYearId = fixture.Year.Id, AcademicMediumId = fixture.Medium.Id };
}
