using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Dashboard;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.TenantSettings.AcademicSetups;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Xunit;
using TimetableEntity = ShikshaMitra.Academic.Timetable.Timetables.Timetable;

namespace ShikshaMitra.Academic.Timetable.Portal;

public partial class PortalTimetableAppService_Tests
{
    [Fact]
    public Task Academic_attention_counts_future_uncovered_periods_and_ended_missing_logs_in_scope() =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var fixture = await SeedLessonLogScheduleAsync(tenantId);
            var subjectId = fixture.Timetable.Slots.Single(slot => slot.SlotType == SlotType.Period).Subjects.Single().SubjectId;
            var uncovered = new TimetableSlot(Guid.NewGuid(), fixture.Timetable.Id, TimetableDayOfWeek.Monday,
                3, new(9, 30), new(10, 15), SlotType.Period);
            uncovered.AddSubject(new(Guid.NewGuid(), uncovered.Id, subjectId));
            fixture.Timetable.AddSlot(uncovered);
            await GetRequiredService<IRepository<TimetableEntity, Guid>>().UpdateAsync(fixture.Timetable, true);
            var sibling = await Insert(await GetRequiredService<DivisionManager>().CreateAsync(fixture.Timetable.StandardId, "B", 30));
            var siblingSchedule = new TimetableEntity(Guid.NewGuid(), tenantId, fixture.Timetable.StandardId, sibling.Id);
            var siblingPeriod = new TimetableSlot(Guid.NewGuid(), siblingSchedule.Id, TimetableDayOfWeek.Monday,
                3, new(9, 30), new(10, 15), SlotType.Period);
            siblingPeriod.AddSubject(new(Guid.NewGuid(), siblingPeriod.Id, subjectId));
            siblingSchedule.AddSlot(siblingPeriod);
            siblingSchedule.Publish();
            await Insert(siblingSchedule);
            using var actor = SignInForDailyGrid(tenantId, fixture);
            var context = await GetRequiredService<AcademicInsightsContextReader>().ReadAsync(AttentionInput(fixture));
            var instant = EffectiveTimetableDay.At(fixture.Date, new(9, 20)).UtcDateTime;
            var reader = GetRequiredService<AcademicInsightsAttentionReader>();

            var attention = await reader.ReadAsync(context, instant, canReadTimetable: true, canReadLessonLogs: true);
            attention.Date.ShouldBe(fixture.Date);
            attention.Status.ShouldBe("ready");
            attention.Items.Single(item => item.Key == "uncoveredPeriods").Count.ShouldBe(1);
            attention.Items.Single(item => item.Key == "missingLessonLogs").Count.ShouldBe(1);
            var divisionCounts = await reader.ReadDailyCountsByDivisionAsync(context, fixture.Date, instant,
                canReadTimetable: true, canReadLessonLogs: true);
            divisionCounts.Uncovered.ShouldNotBeNull().Keys.ToArray().ShouldBe([fixture.Timetable.DivisionId]);
            divisionCounts.Uncovered![fixture.Timetable.DivisionId].ShouldBe(1);
            divisionCounts.MissingLogs.ShouldNotBeNull()[fixture.Timetable.DivisionId].ShouldBe(1);

            var period = (await ReadLessonLogPeriodsAsync(fixture)).Single();
            await GetRequiredService<ILessonLogPeriodsAppService>().SaveAsync(LessonLogInput(fixture, period.Key));
            var afterSave = await reader.ReadAsync(context,
                EffectiveTimetableDay.At(fixture.Date, new(10, 30)).UtcDateTime, canReadTimetable: true, canReadLessonLogs: true);
            afterSave.Items.ShouldAllBe(item => item.Count == 0);
        });

    [Fact]
    public Task Academic_attention_excludes_excused_logs_and_observes_a_published_closure() =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var fixture = await SeedLessonLogScheduleAsync(tenantId);
            var teacherId = fixture.Timetable.Slots.Single(slot => slot.SlotType == SlotType.Period).Subjects.Single().TeacherId!.Value;
            await InsertHeatmapLeaveAsync(tenantId, fixture, teacherId, EmployeeLeaveStatusType.Approved, false);
            using var actor = SignInForDailyGrid(tenantId, fixture);
            var context = await GetRequiredService<AcademicInsightsContextReader>().ReadAsync(AttentionInput(fixture));
            var reader = GetRequiredService<AcademicInsightsAttentionReader>();
            var instant = EffectiveTimetableDay.At(fixture.Date, new(9, 20)).UtcDateTime;

            var attention = await reader.ReadAsync(context, instant, canReadTimetable: false, canReadLessonLogs: true);
            attention.Items.Single().Key.ShouldBe("missingLessonLogs");
            attention.Items.Single().Count.ShouldBe(0);

            var calendar = CreateDailyGridCalendar(tenantId, fixture);
            calendar.Publish(fixture.User.Id);
            await Insert(calendar);
            await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id,
                fixture.Date.ToDateTime(TimeOnly.MinValue), DayType.EmergencyClosure, "Closed"));
            var closed = await reader.ReadAsync(context, instant, canReadTimetable: true, canReadLessonLogs: true);
            closed.Items.ShouldAllBe(item => item.Count == 0);
            var outsideYear = await reader.ReadAsync(context, instant.AddYears(-1), canReadTimetable: true, canReadLessonLogs: false);
            outsideYear.Status.ShouldBe("unavailable");
            outsideYear.Items.ShouldBeEmpty();
        });

    [Fact]
    public Task Academic_attention_keeps_lesson_log_counts_admin_only_and_denies_personal_accounts() =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var fixture = await SeedLessonLogScheduleAsync(tenantId);
            var service = GetRequiredService<IAcademicInsightsAppService>();
            var input = AttentionInput(fixture);
            using (SignInForDailyGrid(tenantId, fixture))
            {
                var attention = await service.GetAttentionAsync(input);
                attention.Items.Single().Key.ShouldBe("uncoveredPeriods");
                var overview = await service.GetClassOverviewAsync(input);
                overview.Rows.ShouldAllBe(row => row.UncoveredPeriods.HasValue);
                overview.Rows.Sum(row => row.UncoveredPeriods).ShouldBe(attention.Items.Single().Count);
                overview.Rows.ShouldAllBe(row => row.MissingLessonLogs == null);
                overview.Rows.Single().SavedTimetables.ShouldBe(1);
                overview.Rows.Single().WeeklyEntries.ShouldBe(fixture.Timetable.Slots.Count);
            }

            var admin = await CreateHeatmapAdminAsync(tenantId);
            using (SignInForDailyGrid(tenantId, fixture with { User = admin }))
            {
                var attention = await service.GetAttentionAsync(input);
                attention.Items.Select(item => item.Key).ShouldContain("missingLessonLogs");
                var overview = await service.GetClassOverviewAsync(input);
                overview.Rows.ShouldAllBe(row => row.MissingLessonLogs.HasValue);
                overview.Rows.Sum(row => row.MissingLessonLogs)
                    .ShouldBe(attention.Items.Single(item => item.Key == "missingLessonLogs").Count);
                overview.Rows.ShouldAllBe(row => row.PublishedTaskSchedules.HasValue && row.SubmissionsWithoutRecordedReview.HasValue);
            }

            var student = await Insert(new IdentityRole(Guid.NewGuid(), "Student", tenantId));
            fixture.User.AddRole(student.Id);
            await GetRequiredService<IRepository<IdentityUser, Guid>>().UpdateAsync(fixture.User, true);
            using (SignInForDailyGrid(tenantId, fixture))
            {
                await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetAttentionAsync(input));
                await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetClassOverviewAsync(input));
            }
        });

    private static AcademicInsightsInput AttentionInput(Fixture fixture) => new()
    {
        AcademicYearId = fixture.Year.Id, BoardId = fixture.Medium.EducationBoardId, EducationMediumId = fixture.Medium.Id
    };

    [Fact]
    public Task Academic_attention_and_lesson_plan_workspace_share_the_overdue_class_cohort() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        using var actor = SignInForDailyGrid(tenantId, fixture);
        var dashboard = GetRequiredService<IAcademicInsightsAppService>();
        var input = AttentionInput(fixture);
        (await dashboard.GetAttentionAsync(input)).OverdueLessonPlans.ShouldNotBeNull().Count.ShouldBe(0);

        var timetable = fixture.Timetable;
        var assignment = timetable.Slots.Single(slot => slot.SlotType == SlotType.Period).Subjects.Single();
        var sibling = await Insert(await GetRequiredService<DivisionManager>().CreateAsync(timetable.StandardId, "B", 30));
        var now = GetRequiredService<IClock>().Now.ToUniversalTime();
        var today = EffectiveTimetableDay.At(EffectiveTimetableDay.SchoolDate(now), TimeOnly.MinValue).UtcDateTime;
        var chapterId = Guid.NewGuid();
        LessonPlan Plan(string topic, DateTime date, Guid? ownerId = null, Guid? divisionId = null, Guid? yearId = null) => new(
            Guid.NewGuid(), tenantId, yearId ?? fixture.Year.Id, ownerId ?? assignment.TeacherId!.Value, timetable.StandardId,
            divisionId ?? timetable.DivisionId, assignment.SubjectId, chapterId, date, topic, 20);
        var draft = Plan("Draft yesterday", today.AddSeconds(-1));
        var revision = Plan("Revision yesterday", today.AddDays(-1));
        revision.RequestChanges(fixture.User.Id, "Update examples");
        var submitted = Plan("Submitted yesterday", today.AddDays(-1));
        submitted.Submit();
        var approved = Plan("Approved yesterday", today.AddDays(-1));
        approved.Approve(fixture.User.Id, null);
        var rejected = Plan("Rejected yesterday", today.AddDays(-1));
        rejected.Reject(fixture.User.Id, null);
        var plans = GetRequiredService<IRepository<LessonPlan, Guid>>();
        await plans.InsertManyAsync([draft, revision, submitted, approved, rejected, Plan("Today", today),
            Plan("Future", today.AddDays(1)), Plan("Other teacher", today.AddDays(-1), ownerId: Guid.NewGuid()),
            Plan("Other division", today.AddDays(-1), divisionId: sibling.Id),
            Plan("Other year", today.AddDays(-1), yearId: Guid.NewGuid())], autoSave: true);

        var overdue = (await dashboard.GetAttentionAsync(input)).OverdueLessonPlans.ShouldNotBeNull();
        overdue.Count.ShouldBe(2);
        overdue.Classes.Single().StandardId.ShouldBe(timetable.StandardId);
        overdue.Classes.Single().Count.ShouldBe(2);
        var overview = await dashboard.GetClassOverviewAsync(input);
        overview.Rows.Single().DivisionId.ShouldBe(timetable.DivisionId);
        overview.Rows.Single().OverdueLessonPlans.ShouldBe(overdue.Count);
        overview.Rows.Single().SavedLessonPlans.ShouldBe(7);
        var request = new GetLessonPlanWorkspaceInput
        {
            AcademicYearId = input.AcademicYearId, BoardId = input.BoardId, AcademicMediumId = input.EducationMediumId,
            StandardId = timetable.StandardId, View = "lessonList", OverdueOnly = true, MaxResultCount = 10
        };
        var workspace = GetRequiredService<ILessonPlanAppService>();
        var page = await workspace.GetWorkspaceAsync(request);
        page.TotalCount.ShouldBe(overdue.Count);
        page.Items.Select(plan => plan.Id).ShouldBe([draft.Id, revision.Id], ignoreOrder: true);

        draft.Submit();
        await plans.UpdateAsync(draft, autoSave: true);
        (await dashboard.GetAttentionAsync(input)).OverdueLessonPlans!.Count.ShouldBe(1);
        (await workspace.GetWorkspaceAsync(request)).Items.Single().Id.ShouldBe(revision.Id);
        request.DivisionId = sibling.Id;
        await Should.ThrowAsync<AbpAuthorizationException>(() => workspace.GetWorkspaceAsync(request));
    });
}
