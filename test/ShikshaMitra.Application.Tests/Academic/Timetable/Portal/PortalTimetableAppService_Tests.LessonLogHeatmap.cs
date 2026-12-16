using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using TimetableEntity = ShikshaMitra.Academic.Timetable.Timetables.Timetable;

namespace ShikshaMitra.Academic.Timetable.Portal;

public partial class PortalTimetableAppService_Tests
{
    [Theory]
    [InlineData(EmployeeLeaveStatusType.Approved, false, "excused")]
    [InlineData(EmployeeLeaveStatusType.Approved, true, "missing")]
    [InlineData(EmployeeLeaveStatusType.Pending, false, "missing")]
    [InlineData(EmployeeLeaveStatusType.Cancelled, false, "missing")]
    public Task Lesson_log_heatmap_excuses_approved_full_day_leave_only(
        EmployeeLeaveStatusType status, bool halfDay, string expectedStatus) => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        var slot = fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period);
        var teacherId = slot.Subjects.Single().TeacherId!.Value;
        await InsertHeatmapLeaveAsync(tenantId, fixture, teacherId, status, halfDay);
        using var admin = SignInForDailyGrid(tenantId, fixture with { User = await CreateHeatmapAdminAsync(tenantId) });

        var teacher = (await ReadHeatmapAsync(fixture)).Rows.Single();
        teacher.TeacherId.ShouldBe(teacherId);
        teacher.ApprovedHalfDayLeave.ShouldBe(halfDay && status == EmployeeLeaveStatusType.Approved);
        teacher.HasUnspecifiedHalfDayLeave.ShouldBe(halfDay && status == EmployeeLeaveStatusType.Approved);
        var period = teacher.Periods.Single();
        period.Status.ShouldBe(expectedStatus);
        period.ExcuseReason.ShouldBe(expectedStatus == "excused" ? "approvedLeave" : null);
    });

    [Theory]
    [InlineData(LeaveHalfDaySession.Morning, "excused", "missing", "approvedMorningLeave")]
    [InlineData(LeaveHalfDaySession.Afternoon, "missing", "excused", "approvedAfternoonLeave")]
    public Task Lesson_log_heatmap_excuses_only_periods_wholly_in_the_approved_half_day_session(
        LeaveHalfDaySession session, string morningStatus, string afternoonStatus, string reason) => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        var morning = fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period);
        var assignment = morning.Subjects.Single();
        var teacherId = assignment.TeacherId!.Value;

        TimetableSlot AddPeriod(int number, TimeOnly start, TimeOnly end)
        {
            var slot = new TimetableSlot(Guid.NewGuid(), fixture.Timetable.Id, TimetableDayOfWeek.Monday,
                number, start, end, SlotType.Period);
            slot.AddSubject(new(Guid.NewGuid(), slot.Id, assignment.SubjectId, teacherId));
            fixture.Timetable.AddSlot(slot);
            return slot;
        }

        var endsAtNoon = AddPeriod(3, new(11, 30), new(12, 0));
        var acrossNoon = AddPeriod(4, new(11, 50), new(12, 10));
        var startsAtNoon = AddPeriod(5, new(12, 0), new(12, 30));
        var afternoon = AddPeriod(6, new(13, 0), new(13, 45));
        await GetRequiredService<IRepository<TimetableEntity, Guid>>().UpdateAsync(fixture.Timetable, true);
        await InsertHeatmapLeaveAsync(tenantId, fixture, teacherId, EmployeeLeaveStatusType.Approved, true, session);
        using var admin = SignInForDailyGrid(tenantId, fixture with { User = await CreateHeatmapAdminAsync(tenantId) });

        var row = (await ReadHeatmapAsync(fixture)).Rows.Single();
        row.ApprovedHalfDayLeave.ShouldBeTrue();
        row.HasUnspecifiedHalfDayLeave.ShouldBeFalse();
        var cells = row.Periods.ToDictionary(period => period.Key.SlotId);
        foreach (var slot in new[] { morning, endsAtNoon })
        {
            cells[slot.Id].Status.ShouldBe(morningStatus);
            cells[slot.Id].ExcuseReason.ShouldBe(morningStatus == "excused" ? reason : null);
        }
        foreach (var slot in new[] { startsAtNoon, afternoon })
        {
            cells[slot.Id].Status.ShouldBe(afternoonStatus);
            cells[slot.Id].ExcuseReason.ShouldBe(afternoonStatus == "excused" ? reason : null);
        }
        cells[acrossNoon.Id].Status.ShouldBe("missing");
        cells[acrossNoon.Id].ExcuseReason.ShouldBeNull();
    });

    [Fact]
    public Task Lesson_log_heatmap_transfers_responsibility_on_confirmed_cover_and_credits_the_saved_teacher() =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var fixture = await SeedLessonLogScheduleAsync(tenantId);
            var slot = fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period);
            var subject = slot.Subjects.Single();
            var originalTeacherId = subject.TeacherId!.Value;
            var coverUser = await Insert(new IdentityUser(Guid.NewGuid(), "heatmap-cover", "heatmap-cover@school.test", tenantId));
            var cover = await CreateLessonLogEmployeeAsync(tenantId, coverUser.Id, EmployeeStatusType.Active);
            await GrantDailyGridScopeAsync(tenantId, fixture with { User = coverUser });
            SubstitutionRequest DutyEndingAt(TimeOnly end) => new(Guid.NewGuid(), tenantId,
                fixture.Date.ToDateTime(TimeOnly.MinValue), "1", slot.StartTime, end,
                "Class 8", "A", "Mathematics", "Original teacher", "Classroom",
                "Private staffing reason", SubstitutionPriority.Normal, SubstitutionSource.Manual, true,
                academicYearId: fixture.Year.Id, standardId: fixture.Timetable.StandardId, divisionId: fixture.Timetable.DivisionId,
                timetableId: fixture.Timetable.Id, timetableSlotId: slot.Id, timetableSlotSubjectId: subject.Id,
                subjectId: subject.SubjectId, originalTeacherId: fixture.User.Id);
            var duty = DutyEndingAt(slot.EndTime);
            duty.Assign(cover.Id, cover.EmployeeName, null, null, null, "Low", SubstitutionConflictStatus.Clear, null, false);
            await Insert(duty);
            using var admin = SignInForDailyGrid(tenantId, fixture with { User = await CreateHeatmapAdminAsync(tenantId) });

            var pending = (await ReadHeatmapAsync(fixture)).Rows.Single();
            pending.TeacherId.ShouldBe(originalTeacherId);
            pending.Periods.Single().Status.ShouldBe("missing");

            var partial = DutyEndingAt(slot.EndTime.AddMinutes(-10));
            partial.Assign(cover.Id, cover.EmployeeName, null, null, null, "Low", SubstitutionConflictStatus.Clear, null, false);
            partial.Acknowledge(null);
            await Insert(partial);
            var unresolved = (await ReadHeatmapAsync(fixture)).Rows.Single();
            unresolved.TeacherId.ShouldBe(originalTeacherId);
            unresolved.Periods.Single().Status.ShouldBe("unavailable");

            duty.Acknowledge(null);
            await GetRequiredService<IRepository<SubstitutionRequest, Guid>>().UpdateAsync(duty, true);
            var confirmed = (await ReadHeatmapAsync(fixture)).Rows;
            var excused = confirmed.Single(row => row.TeacherId == originalTeacherId).Periods.Single();
            excused.Status.ShouldBe("excused");
            excused.ExcuseReason.ShouldBe("confirmedSubstitution");
            var awaitingLog = confirmed.Single(row => row.TeacherId == cover.Id).Periods.Single();
            awaitingLog.Status.ShouldBe("missing");
            awaitingLog.IsSubstitution.ShouldBeTrue();

            using (SignInForDailyGrid(tenantId, fixture with { User = coverUser }))
                await GetRequiredService<ILessonLogPeriodsAppService>().SaveAsync(LessonLogInput(fixture, awaitingLog.Key));

            var saved = (await ReadHeatmapAsync(fixture)).Rows;
            saved.Single(row => row.TeacherId == cover.Id).Periods.Single().Status.ShouldBe("logged");
            saved.Single(row => row.TeacherId == originalTeacherId).Periods.Single().Status.ShouldBe("excused");

            var managerUser = await Insert(new IdentityUser(Guid.NewGuid(), "cover-manager", "cover-manager@school.test", tenantId));
            var manager = await CreateLessonLogEmployeeAsync(tenantId, managerUser.Id, EmployeeStatusType.Active);
            await GrantDailyGridScopeAsync(tenantId, fixture with { User = managerUser });
            cover.AssignReportingManager(manager.Id);
            await GetRequiredService<IEmployeeRepository>().UpdateAsync(cover, true);
            using var managerIdentity = SignInForDailyGrid(tenantId, fixture with { User = managerUser });
            var managedRow = (await ReadHeatmapAsync(fixture)).Rows.Single();
            managedRow.TeacherId.ShouldBe(cover.Id);
            managedRow.Periods.Single().Status.ShouldBe("logged");
        });

    [Fact]
    public Task Lesson_log_heatmap_keeps_a_saved_log_when_leave_is_approved_later() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        LessonLogPeriodKey key;
        using (SignInForDailyGrid(tenantId, fixture))
        {
            key = (await ReadLessonLogPeriodsAsync(fixture)).Single().Key;
            await GetRequiredService<ILessonLogPeriodsAppService>().SaveAsync(LessonLogInput(fixture, key));
        }
        await InsertHeatmapLeaveAsync(tenantId, fixture, key.ScheduledTeacherId!.Value, EmployeeLeaveStatusType.Approved, false);
        using var admin = SignInForDailyGrid(tenantId, fixture with { User = await CreateHeatmapAdminAsync(tenantId) });

        var cell = (await ReadHeatmapAsync(fixture)).Rows.Single().Periods.Single();
        cell.Status.ShouldBe("logged");
        cell.ExcuseReason.ShouldBeNull();
    });

    [Fact]
    public Task Lesson_log_heatmap_denies_staff_without_reportees_even_with_timetable_scope() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        using var teacher = SignInForDailyGrid(tenantId, fixture);

        await Should.ThrowAsync<AbpAuthorizationException>(() => ReadHeatmapAsync(fixture));
    });

    [Fact]
    public Task Lesson_log_heatmap_filters_the_reporting_hierarchy_and_admin_rows_by_selected_medium() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await SeedLessonLogScheduleAsync(tenantId);
        var managerUser = await Insert(new IdentityUser(Guid.NewGuid(), "heatmap-manager", "heatmap-manager@school.test", tenantId));
        var indirectUser = await Insert(new IdentityUser(Guid.NewGuid(), "heatmap-indirect", "heatmap-indirect@school.test", tenantId));
        var peerUser = await Insert(new IdentityUser(Guid.NewGuid(), "heatmap-peer", "heatmap-peer@school.test", tenantId));
        var manager = await CreateLessonLogEmployeeAsync(tenantId, managerUser.Id, EmployeeStatusType.Active);
        var indirect = await CreateLessonLogEmployeeAsync(tenantId, indirectUser.Id, EmployeeStatusType.Active);
        var peer = await CreateLessonLogEmployeeAsync(tenantId, peerUser.Id, EmployeeStatusType.Active);
        await GrantDailyGridScopeAsync(tenantId, fixture with { User = managerUser });
        var employees = GetRequiredService<IEmployeeRepository>();
        var timetables = GetRequiredService<IRepository<TimetableEntity, Guid>>();
        var originalAssignment = fixture.Timetable.Slots.Single(slot => slot.SlotType == SlotType.Period).Subjects.Single();
        var directId = originalAssignment.TeacherId!.Value;
        var direct = await employees.GetAsync(directId);
        direct.AssignReportingManager(manager.Id);
        indirect.AssignReportingManager(direct.Id);
        await employees.UpdateAsync(direct, true);
        await employees.UpdateAsync(indirect, true);

        var indirectPeriod = new TimetableSlot(Guid.NewGuid(), fixture.Timetable.Id, TimetableDayOfWeek.Monday, 3,
            new(9, 30), new(10, 0), SlotType.Period);
        indirectPeriod.AddSubject(new(Guid.NewGuid(), indirectPeriod.Id, originalAssignment.SubjectId, indirect.Id));
        fixture.Timetable.AddSlot(indirectPeriod);
        var peerPeriod = new TimetableSlot(Guid.NewGuid(), fixture.Timetable.Id, TimetableDayOfWeek.Monday, 4,
            new(10, 0), new(10, 30), SlotType.Period);
        peerPeriod.AddSubject(new(Guid.NewGuid(), peerPeriod.Id, originalAssignment.SubjectId, peer.Id));
        fixture.Timetable.AddSlot(peerPeriod);
        await timetables.UpdateAsync(fixture.Timetable, true);

        var otherMedium = await Insert(await GetRequiredService<EducationMediumManager>()
            .CreateAsync(fixture.Medium.EducationBoardId, "Gujarati"));
        var otherStage = await Insert(await GetRequiredService<EducationMediumStageManager>()
            .CreateAsync(otherMedium.Id, "Primary"));
        var otherClass = await Insert(await GetRequiredService<StandardManager>()
            .CreateAsync(otherStage.Id, "Class 8", 12, null));
        var otherDivision = await Insert(await GetRequiredService<DivisionManager>()
            .CreateAsync(otherClass.Id, "A", 30));
        var otherSubject = await Insert(new Subject(Guid.NewGuid(), tenantId, "Gujarati", "#008967", otherMedium.Id));
        var otherTimetable = new TimetableEntity(Guid.NewGuid(), tenantId, otherClass.Id, otherDivision.Id);
        var gujarati = new TimetableSlot(Guid.NewGuid(), otherTimetable.Id, TimetableDayOfWeek.Monday, 1,
            new(8, 30), new(9, 15), SlotType.Period);
        gujarati.AddSubject(new(Guid.NewGuid(), gujarati.Id, otherSubject.Id, indirect.Id));
        otherTimetable.AddSlot(gujarati);
        otherTimetable.Publish();
        await Insert(otherTimetable);

        var otherSelection = fixture with { Medium = otherMedium };
        using (SignInForDailyGrid(tenantId, fixture with { User = managerUser }))
        {
            var rows = (await ReadHeatmapAsync(fixture)).Rows;
            rows.Select(row => row.TeacherId).ShouldBe(new[] { direct.Id, indirect.Id }, ignoreOrder: true);
            rows.Select(row => row.Periods.Single().SubjectName).ShouldAllBe(subject => subject == "Mathematics");
            await Should.ThrowAsync<AbpAuthorizationException>(() => ReadHeatmapAsync(otherSelection));
        }

        await Insert(new UserScopeAssignment(Guid.NewGuid(), tenantId, managerUser.Id,
            academicYearId: fixture.Year.Id, educationBoardId: otherMedium.EducationBoardId,
            educationMediumId: otherMedium.Id, educationMediumStageId: otherStage.Id,
            standardId: otherClass.Id, divisionId: otherDivision.Id));
        ScopeLocalReuseInvalidator.ClearCurrentUnitOfWork(GetRequiredService<IUnitOfWorkManager>());
        using (SignInForDailyGrid(tenantId, fixture with { User = managerUser }))
        {
            var row = (await ReadHeatmapAsync(otherSelection)).Rows.Single();
            row.TeacherId.ShouldBe(indirect.Id);
            row.Periods.Single().SubjectName.ShouldBe("Gujarati");
        }

        using var admin = SignInForDailyGrid(tenantId, fixture with { User = await CreateHeatmapAdminAsync(tenantId) });
        (await ReadHeatmapAsync(fixture)).Rows.Select(row => row.TeacherId)
            .ShouldBe(new[] { direct.Id, indirect.Id, peer.Id }, ignoreOrder: true);
        (await ReadHeatmapAsync(otherSelection)).Rows.Single().Periods.Single().SubjectName.ShouldBe("Gujarati");
    });

    [Fact]
    public Task Lesson_log_heatmap_does_not_attribute_ambiguous_legacy_assignments_or_leave() =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var fixture = await SeedLessonLogScheduleAsync(tenantId);
            await CreateLessonLogEmployeeAsync(tenantId, fixture.User.Id, EmployeeStatusType.Active);
            var subject = fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period).Subjects.Single();
            var employeeId = subject.TeacherId!.Value;
            subject.AssignTeacher(fixture.User.Id);
            await GetRequiredService<IRepository<TimetableEntity, Guid>>().UpdateAsync(fixture.Timetable, true);
            await InsertHeatmapLeaveAsync(tenantId, fixture, employeeId, EmployeeLeaveStatusType.Approved, false);
            using var admin = SignInForDailyGrid(tenantId, fixture with { User = await CreateHeatmapAdminAsync(tenantId) });

            var row = (await ReadHeatmapAsync(fixture)).Rows.Single();
            row.TeacherId.ShouldBe(fixture.User.Id);
            row.TeacherName.ShouldBeNull();
            row.Periods.Single().Status.ShouldBe("unavailable");
            row.Periods.Single().ExcuseReason.ShouldBeNull();
        });

    [Fact]
    public Task Lesson_log_heatmap_excludes_school_closures_and_keeps_future_periods_upcoming() =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var past = await SeedLessonLogScheduleAsync(tenantId);
            var future = past with { Date = past.Date.AddDays(14) };
            using var admin = SignInForDailyGrid(tenantId, past with { User = await CreateHeatmapAdminAsync(tenantId) });
            (await ReadHeatmapAsync(future)).Rows.Single().Periods.Single().Status.ShouldBe("upcoming");

            var calendar = CreateDailyGridCalendar(tenantId, past);
            calendar.Publish(past.User.Id);
            await Insert(calendar);
            await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id,
                past.Date.ToDateTime(TimeOnly.MinValue), DayType.Holiday, "School closed"));
            (await ReadHeatmapAsync(past)).Rows.ShouldBeEmpty();
        });

    private Task<LessonLogHeatmapDto> ReadHeatmapAsync(Fixture fixture) =>
        GetRequiredService<ILessonLogHeatmapAppService>().GetAsync(new LessonLogHeatmapInput
        {
            Date = fixture.Date, AcademicYearId = fixture.Year.Id, AcademicMediumId = fixture.Medium.Id
        });

    private async Task<IdentityUser> CreateHeatmapAdminAsync(Guid tenantId)
    {
        var role = await Insert(new IdentityRole(Guid.NewGuid(), "admin", tenantId));
        var user = new IdentityUser(Guid.NewGuid(), "heatmap-admin", "heatmap-admin@school.test", tenantId);
        user.AddRole(role.Id);
        return await Insert(user);
    }

    private async Task InsertHeatmapLeaveAsync(Guid tenantId, Fixture fixture, Guid teacherId,
        EmployeeLeaveStatusType status, bool halfDay, LeaveHalfDaySession? session = null)
    {
        var policy = await Insert(new LeavePolicy(Guid.NewGuid(), tenantId, fixture.Year.Id, "School leave",
            fixture.Year.StartDate, fixture.Year.EndDate, HrPolicyStatus.Active));
        var rule = await Insert(new LeavePolicyRule(Guid.NewGuid(), tenantId, policy.Id, LeavePaidType.Paid,
            LeaveEntitlementMode.Limited, LeaveAccrualPolicyType.Yearly, 30, false, null, false, null,
            true, 0, 30, true, null, false));
        var date = new DateTimeOffset(fixture.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(5.5));
        var leave = new EmployeeLeave(Guid.NewGuid(), tenantId, teacherId, policy.Id, rule.Id,
            LeavePaidType.Paid, halfDay, date, date, "Private leave details", string.Empty, session);
        leave.UpdateLeaveStatus(status, null);
        await Insert(leave);
    }
}
