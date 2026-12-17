using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Dashboard;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.TenantSettings.AcademicSetups;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.Timetable.Portal;

public partial class PortalTimetableAppService_Tests
{
    [Fact]
    public Task Weekly_teaching_counts_school_days_and_matches_the_class_plan_drilldown() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        var timetable = fixture.Timetable;
        var standardId = timetable.StandardId;
        var divisionId = timetable.DivisionId;
        var sibling = await Insert(await GetRequiredService<DivisionManager>().CreateAsync(standardId, "B", 30));
        var assignment = timetable.Slots.Single(slot => slot.SlotType == SlotType.Period).Subjects.Single();
        var subjectId = assignment.SubjectId;
        var teacherId = assignment.TeacherId!.Value;
        var monday = fixture.Date.AddDays(-((int)fixture.Date.DayOfWeek + 6) % 7);
        LessonPlan Plan(DateOnly date, Guid division, string topic) => new(Guid.NewGuid(), tenantId, fixture.Year.Id,
            teacherId, standardId, division, subjectId, Guid.NewGuid(), EffectiveTimetableDay.At(date, new(0, 10)).UtcDateTime, topic, 20);

        var planned = await Insert(Plan(monday, divisionId, "Monday plan"));
        var rejected = Plan(monday, divisionId, "Rejected plan");
        rejected.Reject(fixture.User.Id, null);
        await Insert(rejected);
        await Insert(Plan(monday.AddDays(7), divisionId, "Next Monday"));
        await Insert(Plan(monday, sibling.Id, "Sibling plan"));

        Task<PeriodLessonLog> Log(DateOnly date, Guid division, bool conducted, bool substitute) => Insert(new PeriodLessonLog(
            Guid.NewGuid(), tenantId, fixture.Year.Id, fixture.Medium.Id, standardId, division, teacherId, date, timetable.Id, Guid.NewGuid(),
            subjectId, substitute ? Guid.NewGuid() : teacherId, EffectiveTimetableDay.At(date, new(8, 0)).UtcDateTime,
            EffectiveTimetableDay.At(date, new(8, 45)).UtcDateTime, substitute, conducted, "Topic", "Missed", null));
        await Log(monday, divisionId, true, true);
        await Log(monday, divisionId, false, false);
        await Log(monday, sibling.Id, true, false);
        await Log(monday.AddDays(-1), divisionId, true, false);

        var input = new AcademicTeachingWeekInput
        {
            AcademicYearId = fixture.Year.Id, BoardId = fixture.Medium.EducationBoardId, EducationMediumId = fixture.Medium.Id,
            StandardId = standardId, DivisionId = divisionId, WeekOf = monday.AddDays(2)
        };
        var dashboard = GetRequiredService<IAcademicInsightsAppService>();
        using (SignInForDailyGrid(tenantId, fixture))
            await Should.ThrowAsync<AbpAuthorizationException>(() => dashboard.GetTeachingWeekAsync(input));

        using var admin = SignInForDailyGrid(tenantId, fixture with { User = await CreateHeatmapAdminAsync(tenantId) });
        var week = await dashboard.GetTeachingWeekAsync(input);
        week.WeekStart.ShouldBe(monday);
        week.WeekEnd.ShouldBe(monday.AddDays(6));
        var row = week.Classes.Single();
        row.StandardId.ShouldBe(standardId);
        row.Days.Single(day => day.Date == monday).Planned.ShouldBe(1);
        row.Days.Single(day => day.Date == monday).Taught.ShouldBe(1);
        row.Days.Sum(day => day.Planned).ShouldBe(1);
        row.Days.Sum(day => day.Taught).ShouldBe(1);

        var page = await GetRequiredService<ILessonPlanAppService>().GetWorkspaceAsync(new()
        {
            AcademicYearId = input.AcademicYearId, BoardId = input.BoardId, AcademicMediumId = input.EducationMediumId,
            StandardId = standardId, DivisionId = divisionId, WeekOf = monday, View = "lessonList", MaxResultCount = 10
        });
        page.Items.Single().Id.ShouldBe(planned.Id);
    });
}
