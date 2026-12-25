using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Academic.Timetable.Substitutions;

public partial class SubstitutionAppService_Tests
{
	private static readonly DateTime LeaveDate = DateTime.UtcNow.Date.AddDays(9);

	[Theory]
	[InlineData(EmployeeLeaveStatusType.Approved, false)]
	[InlineData(EmployeeLeaveStatusType.Pending, true)]
	[InlineData(EmployeeLeaveStatusType.Cancelled, true)]
	[InlineData(EmployeeLeaveStatusType.Rejected, true)]
	public async Task GetSuggestedTeachersAsync_Should_Exclude_Teacher_On_Approved_Leave(
		EmployeeLeaveStatusType status, bool offered)
	{
		var teacher = await CreateEmployeeAsync(Guid.NewGuid(), "Leave", "Teacher");
		await InsertLeaveAsync(teacher, LeaveDate.AddDays(-1), LeaveDate.AddDays(1), status);

		(await SuggestAsync("10:00", "10:45")).ShouldBe(offered ? [teacher.Id] : []);
	}

	[Fact]
	public async Task GetSuggestedTeachersAsync_Should_Offer_Teacher_The_Day_After_Leave_Ends()
	{
		var teacher = await CreateEmployeeAsync(Guid.NewGuid(), "Returned", "Teacher");
		await InsertLeaveAsync(teacher, LeaveDate.AddDays(-3), LeaveDate.AddDays(-1));

		(await SuggestAsync("10:00", "10:45")).ShouldBe([teacher.Id]);
	}

	[Theory]
	[InlineData("09:00", "09:45", false)]
	[InlineData("11:45", "12:30", false)]
	[InlineData("12:00", "12:45", true)]
	public async Task GetSuggestedTeachersAsync_Should_Only_Block_Approved_Half_Day_Hours(
		string start, string end, bool offered)
	{
		var teacher = await CreateEmployeeAsync(Guid.NewGuid(), "Half", "Day");
		var leave = await NewLeaveAsync(teacher, LeaveDate, LeaveDate, halfDay: true, LeaveShiftHalf.First);
		var date = DateOnly.FromDateTime(LeaveDate);
		var shift = new EmployeeShiftAssignment(Guid.NewGuid(), teacher.Id,
			new EmployeeWorkShift(Guid.NewGuid(), null, "Day", new TimeOnly(9, 0), new TimeOnly(15, 0)), date.AddDays(-30));
		leave.RecordApproval(LeavePaidType.Paid, 0.5m,
			HalfDayLeaveWindowResolver.Resolve(shift, date, LeaveShiftHalf.First, TimeZoneInfo.Utc));
		await GetRequiredService<IEmployeeLeaveRepository>().InsertAsync(leave, autoSave: true);

		(await SuggestAsync(start, end)).ShouldBe(offered ? [teacher.Id] : []);
	}

	[Fact]
	public async Task GetSuggestedTeachersAsync_Should_Block_The_Day_When_Half_Day_Hours_Are_Unknown()
	{
		var teacher = await CreateEmployeeAsync(Guid.NewGuid(), "Older", "HalfDay");
		var leave = await NewLeaveAsync(teacher, LeaveDate, LeaveDate, halfDay: true);
		leave.UpdateLeaveStatus(EmployeeLeaveStatusType.Approved, null);
		await GetRequiredService<IEmployeeLeaveRepository>().InsertAsync(leave, autoSave: true);

		(await SuggestAsync("14:00", "14:45")).ShouldBeEmpty();
	}

	[Fact]
	public async Task AssignAsync_Should_Reject_Teacher_On_Approved_Leave_Sent_Directly()
	{
		var away = await CreateEmployeeAsync(Guid.NewGuid(), "Away", "Teacher");
		// An available namesake must not be assigned in place of the chosen teacher.
		await CreateEmployeeAsync(Guid.NewGuid(), "Away", "Teacher");
		var current = await CreateEmployeeAsync(Guid.NewGuid(), "Current", "Teacher");
		var duty = await CreateAssignedSubstitutionAsync(current);
		await InsertLeaveAsync(away, duty.Date, duty.Date);
		var actorId = Guid.NewGuid();
		await CreateEmployeeAsync(actorId, "Administrative", "User");
		await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), null, actorId), autoSave: true);

		using (_currentPrincipalAccessor.Change(BuildPrincipal(actorId, "admin")))
		{
			await Should.ThrowAsync<UserFriendlyException>(() => _substitutionAppService.AssignAsync(duty.Id,
				new AssignSubstituteDto { SubstituteTeacherId = away.Id, SubstituteTeacherName = away.EmployeeName }));
		}

		(await _substitutionRepository.GetAsync(duty.Id)).SubstituteTeacherId.ShouldBe(current.Id);
	}

	[Fact]
	public async Task Existing_Duty_Should_Be_Flagged_When_The_Substitute_Later_Goes_On_Leave()
	{
		var userId = Guid.NewGuid();
		var substitute = await CreateEmployeeAsync(userId, "Later", "Leave");
		var duty = await CreateAssignedSubstitutionAsync(substitute);

		using (_currentPrincipalAccessor.Change(BuildPrincipal(userId)))
		{
			(await _substitutionAppService.GetMyDutiesAsync(new GetSubstitutionsInput())).Items.Single()
				.ConflictStatus.ShouldBe("Clear");

			var leave = await InsertLeaveAsync(substitute, duty.Date, duty.Date);
			var flagged = (await _substitutionAppService.GetMyDutiesAsync(new GetSubstitutionsInput())).Items.Single();
			flagged.ConflictStatus.ShouldBe("Hard Block");
			flagged.ConflictReason.ShouldBe("Substitute is on approved leave. Assign another teacher.");

			leave.Cancel(allowApproved: true);
			await GetRequiredService<IEmployeeLeaveRepository>().UpdateAsync(leave, autoSave: true);
			(await _substitutionAppService.GetMyDutiesAsync(new GetSubstitutionsInput())).Items.Single()
				.ConflictStatus.ShouldBe("Clear");
		}
	}

	private async Task<Guid?[]> SuggestAsync(string start, string end) =>
		(await _substitutionAppService.GetSuggestedTeachersAsync(new SuggestedTeacherInput
		{
			Date = new DateTimeOffset(LeaveDate), StartTime = start, EndTime = end
		})).Select(x => x.TeacherId).ToArray();

	private async Task<EmployeeLeave> NewLeaveAsync(Employee employee, DateTime start, DateTime end, bool halfDay = false,
		LeaveShiftHalf? half = null)
	{
		var year = await GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(new AcademicYear(Guid.NewGuid(), null,
			"Leave policy year", new DateTime(2001, 4, 1), new DateTime(2002, 3, 31)), autoSave: true);
		var policy = await GetRequiredService<IRepository<LeavePolicy, Guid>>().InsertAsync(new LeavePolicy(Guid.NewGuid(), null,
			year.Id, "School leave", year.StartDate, year.EndDate, HrPolicyStatus.Active), autoSave: true);
		var rule = await GetRequiredService<IRepository<LeavePolicyRule, Guid>>().InsertAsync(new LeavePolicyRule(Guid.NewGuid(), null,
			policy.Id, LeavePaidType.Paid, LeaveEntitlementMode.Limited, LeaveAccrualPolicyType.Yearly, 30, false, null, false, null,
			true, 0, 30, true, null, false), autoSave: true);
		return EmployeeLeave.Create(Guid.NewGuid(), null, employee.Id, policy.Id, rule.Id, LeavePaidType.Paid,
			new DateTimeOffset(start), new DateTimeOffset(end), "Private reason", halfDay, shiftHalf: half);
	}

	private async Task<EmployeeLeave> InsertLeaveAsync(Employee employee, DateTime start, DateTime end,
		EmployeeLeaveStatusType status = EmployeeLeaveStatusType.Approved)
	{
		var leave = await NewLeaveAsync(employee, start, end);
		leave.UpdateLeaveStatus(status, null);
		return await GetRequiredService<IEmployeeLeaveRepository>().InsertAsync(leave, autoSave: true);
	}
}
