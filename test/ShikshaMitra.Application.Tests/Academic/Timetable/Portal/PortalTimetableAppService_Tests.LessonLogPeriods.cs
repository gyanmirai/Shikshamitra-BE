using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Xunit;
using TimetableEntity = ShikshaMitra.Academic.Timetable.Timetables.Timetable;

namespace ShikshaMitra.Academic.Timetable.Portal;

public partial class PortalTimetableAppService_Tests
{
    [Fact]
    public Task Lesson_log_period_key_survives_regenerated_associations() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId);
        var employee = await CreateLessonLogEmployeeAsync(tenantId, fixture.User.Id, EmployeeStatusType.Active);
        await GrantDailyGridScopeAsync(tenantId, fixture);
        using var actor = SignInForDailyGrid(tenantId, fixture);
        var slot = fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period);
        var original = slot.Subjects.Single();
        original.AssignTeacher(fixture.User.Id);
        var schedules = GetRequiredService<IRepository<TimetableEntity, Guid>>();
        await schedules.UpdateAsync(fixture.Timetable, true);

        var first = (await ReadLessonLogPeriodsAsync(fixture)).Single();
        first.Key.Date.ShouldBe(fixture.Date);
        first.Key.TimetableId.ShouldBe(fixture.Timetable.Id);
        first.Key.SlotId.ShouldBe(slot.Id);
        first.Key.SubjectId.ShouldBe(original.SubjectId);
        first.Key.ScheduledTeacherId.ShouldBe(employee.Id);
        first.SubjectName.ShouldBe("Mathematics");
        first.IsSubstitution.ShouldBeFalse();
        first.Start.Offset.ShouldBe(TimeSpan.FromMinutes(330));

        slot.Subjects.Remove(original);
        slot.AddSubject(new TimetableSlotSubject(Guid.NewGuid(), slot.Id, original.SubjectId, employee.Id));
        await schedules.UpdateAsync(fixture.Timetable, true);

        (await ReadLessonLogPeriodsAsync(fixture)).Single().Key.ShouldBe(first.Key);
    });

    [Fact]
    public Task Lesson_log_ownership_moves_only_after_substitute_confirmation() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId);
        var scheduledTeacher = await CreateLessonLogEmployeeAsync(tenantId, fixture.User.Id, EmployeeStatusType.Active);
        var otherUser = await Insert(new IdentityUser(Guid.NewGuid(), "cover", "cover@school.test", tenantId));
        var coverTeacher = await CreateLessonLogEmployeeAsync(tenantId, otherUser.Id, EmployeeStatusType.Active);
        var coverFixture = fixture with { User = otherUser };
        await GrantDailyGridScopeAsync(tenantId, fixture);
        await GrantDailyGridScopeAsync(tenantId, coverFixture);
        var slot = fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period);
        var subject = slot.Subjects.Single();
        subject.AssignTeacher(scheduledTeacher.Id);
        await GetRequiredService<IRepository<TimetableEntity, Guid>>().UpdateAsync(fixture.Timetable, true);

        SubstitutionRequest DutyFor(Guid? originalTeacherId, bool acknowledgementRequired) => new(
            Guid.NewGuid(), tenantId, fixture.Date.ToDateTime(TimeOnly.MinValue),
            "1", slot.StartTime, slot.EndTime, "Class 8", "A", "Mathematics", "Teacher", "Classroom",
            "Staffing", SubstitutionPriority.Normal, SubstitutionSource.Manual, acknowledgementRequired,
            academicYearId: fixture.Year.Id, standardId: fixture.Timetable.StandardId, divisionId: fixture.Timetable.DivisionId,
            timetableId: fixture.Timetable.Id, timetableSlotId: slot.Id, timetableSlotSubjectId: subject.Id,
            subjectId: subject.SubjectId, originalTeacherId: originalTeacherId);
        var mismatchedDuty = DutyFor(Guid.NewGuid(), acknowledgementRequired: false);
        mismatchedDuty.Assign(coverTeacher.Id, "Cover teacher", null, null, null, "Low", SubstitutionConflictStatus.Clear, null, false);
        await Insert(mismatchedDuty);
        var duty = DutyFor(fixture.User.Id, acknowledgementRequired: true);
        duty.Assign(coverTeacher.Id, "Cover teacher", null, null, null, "Low", SubstitutionConflictStatus.Clear, null, false);
        await Insert(duty);

        using (SignInForDailyGrid(tenantId, coverFixture))
            (await ReadLessonLogPeriodsAsync(coverFixture)).ShouldBeEmpty();
        using (SignInForDailyGrid(tenantId, fixture))
            (await ReadLessonLogPeriodsAsync(fixture)).Single().IsSubstitution.ShouldBeFalse();

        duty.Acknowledge(null);
        await GetRequiredService<IRepository<SubstitutionRequest, Guid>>().UpdateAsync(duty, true);
        using (SignInForDailyGrid(tenantId, fixture))
            (await ReadLessonLogPeriodsAsync(fixture)).ShouldBeEmpty();
        using (SignInForDailyGrid(tenantId, coverFixture))
            (await ReadLessonLogPeriodsAsync(coverFixture)).Single().IsSubstitution.ShouldBeTrue();

        duty.Cancel(null);
        await GetRequiredService<IRepository<SubstitutionRequest, Guid>>().UpdateAsync(duty, true);
        var legacyDuty = DutyFor(null, acknowledgementRequired: false);
        legacyDuty.Assign(coverTeacher.Id, "Cover teacher", null, null, null, "Low", SubstitutionConflictStatus.Clear, null, false);
        await Insert(legacyDuty);
        using (SignInForDailyGrid(tenantId, fixture))
            (await ReadDailyGridAsync(fixture)).Periods.Single(period => period.Kind == "period").EffectiveTeacherId.ShouldBe(coverTeacher.Id);
        using (SignInForDailyGrid(tenantId, coverFixture))
            (await ReadLessonLogPeriodsAsync(coverFixture)).Single().IsSubstitution.ShouldBeTrue();
    });

    [Fact]
    public Task Lesson_log_periods_exclude_published_closures() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId);
        var employee = await CreateLessonLogEmployeeAsync(tenantId, fixture.User.Id, EmployeeStatusType.Active);
        var slot = fixture.Timetable.Slots.Single(item => item.SlotType == SlotType.Period);
        slot.Subjects.Single().AssignTeacher(employee.Id);
        await GetRequiredService<IRepository<TimetableEntity, Guid>>().UpdateAsync(fixture.Timetable, true);
        await GrantDailyGridScopeAsync(tenantId, fixture);
        using var actor = SignInForDailyGrid(tenantId, fixture);
        (await ReadLessonLogPeriodsAsync(fixture)).Length.ShouldBe(1);

        var calendar = CreateDailyGridCalendar(tenantId, fixture);
        calendar.Publish(fixture.User.Id);
        await Insert(calendar);
        await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id,
            fixture.Date.ToDateTime(TimeOnly.MinValue), DayType.EmergencyClosure, "Closed"));

        (await ReadLessonLogPeriodsAsync(fixture)).ShouldBeEmpty();
    });

    [Fact]
    public Task Lesson_log_scope_requires_one_unambiguous_active_employee_link() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId);
        await GrantDailyGridScopeAsync(tenantId, fixture);
        using var actor = SignInForDailyGrid(tenantId, fixture);

        await Should.ThrowAsync<AbpAuthorizationException>(() => ReadLessonLogPeriodsAsync(fixture));
        await CreateLessonLogEmployeeAsync(tenantId, fixture.User.Id, EmployeeStatusType.Inactive);
        await Should.ThrowAsync<AbpAuthorizationException>(() => ReadLessonLogPeriodsAsync(fixture));
        await CreateLessonLogEmployeeAsync(tenantId, fixture.User.Id, EmployeeStatusType.Active);
        await Should.ThrowAsync<AbpAuthorizationException>(() => ReadLessonLogPeriodsAsync(fixture));
    });

    private async Task<LessonLogPeriodDto[]> ReadLessonLogPeriodsAsync(Fixture fixture) =>
        (await GetRequiredService<ILessonLogPeriodsAppService>().GetMyPeriodsAsync(new LessonLogPeriodsInput
        {
            Date = fixture.Date,
            AcademicYearId = fixture.Year.Id,
            AcademicMediumId = fixture.Medium.Id
        })).Periods.ToArray();

    private async Task<Employee> CreateLessonLogEmployeeAsync(Guid tenantId, Guid userId, EmployeeStatusType status)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var role = await Insert(new IdentityRole(Guid.NewGuid(), $"teacher-{suffix[..8]}", tenantId));
        var details = new EmployeeBasicInfo(
            ProfilePictureBlobName: null, LastName: "Teacher", FirstName: "Lesson", MiddleName: null,
            ShortName: "Lesson", EmployeeStatusType: status, DateOfBirth: new DateOnly(1990, 1, 1),
            FamilyCast: null, CastType: null, GenderType: null, Religion: null, MaritalStatus: null, BloodGroup: null,
            MobileNo: null, SecondaryMobileNo: null, Email: $"{suffix[..12]}@school.test",
            PanNo: $"ABCDE{suffix[..4].ToUpperInvariant()}F", AdharNo: $"1{Math.Abs((long)suffix.GetHashCode()):D11}"[..12],
            Address1: null, Address2: null, Address3: null, Department: "Academics", Designation: "Teacher",
            DateOfJoining: new DateOnly(2025, 1, 1), EmployeeGroup: null, Qualification: null, RoleId: role.Id,
            IdentificationMark1: null, City: null, State: null, Country: null, PinCode: null, ShiftId: null);
        return await Insert(new Employee(Guid.NewGuid(), tenantId, userId, $"LP{suffix[..10]}", details,
            new BankDetails(null, null, null, null, null), null));
    }
}
