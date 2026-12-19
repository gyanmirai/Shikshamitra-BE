using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceTracking;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Validation;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceTrackingAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private readonly IAttendanceTrackingAppService _attendanceTracking;

	public AttendanceTrackingAppService_Tests()
	{
		_attendanceTracking = GetRequiredService<IAttendanceTrackingAppService>();
	}

	[Fact]
	public async Task GetDateWiseAsync_Should_Deny_When_UserScope_Has_No_MediumStages()
	{
		var input = new GetAttendanceDateWiseInput
		{
			AttendanceDate = DateTime.UtcNow.ToString("dd-MM-yyyy"),
			Status = AttendanceTrackingStatus.Present,
			EducationMediumStageId = Guid.NewGuid(),
			Page = 1,
			PageSize = 10
		};

		var ex = await Should.ThrowAsync<BusinessException>(async () =>
			await _attendanceTracking.GetDateWiseAsync(input));

		ex.Code.ShouldBe(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
	}

	[Theory]
	[InlineData("15-05-2026", true)]
	[InlineData("not-a-date", false)]
	public async Task GetDateWiseAsync_Rejects_Invalid_Date_Or_Stage(string date, bool missingStage)
	{
		var input = new GetAttendanceDateWiseInput
		{
			AttendanceDate = date,
			Status = AttendanceTrackingStatus.Present,
			EducationMediumStageId = missingStage ? Guid.Empty : Guid.NewGuid(),
			Page = 1,
			PageSize = 10
		};

		await Should.ThrowAsync<AbpValidationException>(() => _attendanceTracking.GetDateWiseAsync(input));
	}

	[Theory]
	[InlineData("08-05-2026")]
	[InlineData("13-05-2026")]
	public async Task GetEmployeeWiseAsync_Should_Deny_When_UserScope_Has_No_MediumStages(string start)
	{
		var input = EmployeeRange(start, "15-05-2026");
		var ex = await Should.ThrowAsync<BusinessException>(() => _attendanceTracking.GetEmployeeWiseAsync(input));

		ex.Code.ShouldBe(HRErrorCodes.TakeAttendanceMediumStageOutOfScope);
	}

	[Theory]
	[InlineData("15-05-2026", "05-05-2026")]
	[InlineData("04-02-2026", "15-05-2026")]
	[InlineData("garbage", "15-05-2026")]
	public async Task GetEmployeeWiseAsync_Rejects_Invalid_Date_Range(string start, string end)
	{
		var input = EmployeeRange(start, end);
		await Should.ThrowAsync<AbpValidationException>(() => _attendanceTracking.GetEmployeeWiseAsync(input));
	}

	private static GetAttendanceEmployeeWiseInput EmployeeRange(string start, string end) => new()
	{
		EmployeeId = Guid.NewGuid(),
		StartDate = start,
		EndDate = end,
		EducationMediumStageId = Guid.NewGuid(),
		Page = 1,
		PageSize = 10
	};
}
