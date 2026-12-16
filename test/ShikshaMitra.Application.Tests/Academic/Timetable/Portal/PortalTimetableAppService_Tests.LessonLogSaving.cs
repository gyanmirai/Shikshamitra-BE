using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Common;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;
using TimetableEntity = ShikshaMitra.Academic.Timetable.Timetables.Timetable;

namespace ShikshaMitra.Academic.Timetable.Portal;

public partial class PortalTimetableAppService_Tests
{
    [Fact]
    public Task Saves_a_lesson_log_and_marks_its_period_as_logged() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        using var actor = SignInForDailyGrid(tenantId, fixture);
        var period = (await ReadLessonLogPeriodsAsync(fixture)).Single();
        period.CanLog.ShouldBeTrue();
        var input = LessonLogInput(fixture, period.Key);

        var saved = await GetRequiredService<ILessonLogPeriodsAppService>().SaveAsync(input);
        var stored = await GetRequiredService<IRepository<PeriodLessonLog, Guid>>().GetAsync(saved.Id);

        saved.PeriodKey.ShouldBe(period.Key);
        stored.TenantId.ShouldBe(tenantId);
        stored.DivisionId.ShouldBe(fixture.Timetable.DivisionId);
        stored.ClassConducted.ShouldBeTrue();
        stored.TopicCovered.ShouldBe("Equivalent fractions");
        stored.Notes.ShouldBe("Used number lines.");
        stored.PeriodStartUtc.ShouldBe(period.Start.UtcDateTime);
        stored.PeriodEndUtc.ShouldBe(period.End.UtcDateTime);
        saved.SavedAt.ShouldBeGreaterThan(DateTimeOffset.MinValue);
        var refreshed = (await ReadLessonLogPeriodsAsync(fixture)).Single();
        refreshed.IsLogged.ShouldBeTrue();
        refreshed.CanLog.ShouldBeFalse();
    });

    [Fact]
    public Task Rejects_a_second_log_for_the_same_period_after_a_subject_slot_resave() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        using var actor = SignInForDailyGrid(tenantId, fixture);
        var service = GetRequiredService<ILessonLogPeriodsAppService>();
        var period = (await ReadLessonLogPeriodsAsync(fixture)).Single();
        var input = LessonLogInput(fixture, period.Key);
        var first = await service.SaveAsync(input);

        var slot = fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period);
        var subject = slot.Subjects.Single();
        slot.Subjects.Remove(subject);
        slot.AddSubject(new TimetableSlotSubject(Guid.NewGuid(), slot.Id, subject.SubjectId, subject.TeacherId));
        await GetRequiredService<IRepository<TimetableEntity, Guid>>().UpdateAsync(fixture.Timetable, true);

        input.TopicCovered = "A different topic";
        var error = await Should.ThrowAsync<BusinessException>(() => service.SaveAsync(input));
        error.Code.ShouldBe("Academic:LessonLog:AlreadySaved");
        var stored = (await GetRequiredService<IRepository<PeriodLessonLog, Guid>>().GetListAsync()).Single();
        stored.Id.ShouldBe(first.Id);
        stored.TopicCovered.ShouldBe("Equivalent fractions");
    });

    [Fact]
    public Task The_lesson_log_database_rejects_duplicate_keys_without_a_scheduled_teacher() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var writer = GetRequiredService<IPeriodLessonLogWriter>();
        var timetableId = Guid.NewGuid();
        var slotId = Guid.NewGuid();
        var subjectId = Guid.NewGuid();
        var start = new DateTime(2026, 12, 7, 3, 0, 0, DateTimeKind.Utc);
        PeriodLessonLog CreateEntry() =>
            new(Guid.NewGuid(), tenantId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                Guid.NewGuid(), new DateOnly(2026, 12, 7), timetableId, slotId, subjectId, null, start,
                start.AddMinutes(45), true, false, null, "Class was dismissed early.", null);

        var first = CreateEntry();
        await writer.InsertAsync(first);
        var error = await Should.ThrowAsync<BusinessException>(() => writer.InsertAsync(CreateEntry()));
        error.Code.ShouldBe(PeriodLessonLogRules.AlreadySaved);
        (await GetRequiredService<IRepository<PeriodLessonLog, Guid>>().GetListAsync()).Single().Id.ShouldBe(first.Id);
    });

    private async Task<Fixture> SeedLessonLogScheduleAsync(Guid tenantId)
    {
        var fixture = await Seed(tenantId);
        var employee = await CreateLessonLogEmployeeAsync(tenantId, fixture.User.Id, EmployeeStatusType.Active);
        fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period).Subjects.Single().AssignTeacher(employee.Id);
        await GetRequiredService<IRepository<TimetableEntity, Guid>>().UpdateAsync(fixture.Timetable, true);
        await GrantDailyGridScopeAsync(tenantId, fixture);
        return fixture with { Date = fixture.Date.AddDays(-7) };
    }

    private static SaveLessonLogInput LessonLogInput(Fixture fixture, LessonLogPeriodKey key) => new()
    {
        AcademicYearId = fixture.Year.Id,
        AcademicMediumId = fixture.Medium.Id,
        PeriodKey = key,
        ClassConducted = true,
        TopicCovered = "  Equivalent fractions  ",
        Notes = "  Used number lines.  "
    };
}
