using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceDeviceEventApi_Tests
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Excess_punches_stay_in_review_while_complete_pairs_apply_once()
	{
		var ambiguous = await CreateStaffAsync();
		var clear = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		object[] events =
		[
			Punch(ambiguous, "in", "08:00", "a1"), Punch(ambiguous, "out", "17:00", "a2"),
			Punch(clear, "in", "08:30", "b1"), Punch(clear, "out", "17:30", "b2"),
			Punch(ambiguous, "out", "18:00", "a3")
		];
		var result = await SendAsync(provider, events);
		foreach (var index in new[] { 0, 1, 4 })
		{
			result[index].GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceDeviceAmbiguousPair);
			result[index].GetProperty("canRetry").GetBoolean().ShouldBeFalse();
		}
		result[2].GetProperty("status").GetString().ShouldBe("applied");
		result[3].GetProperty("batchId").GetGuid().ShouldBe(result[2].GetProperty("batchId").GetGuid());
		var replay = await SendAsync(provider, events);
		replay.Select(x => x.GetProperty("id").GetGuid()).ShouldBe(result.Select(x => x.GetProperty("id").GetGuid()));
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Mixed_policies_isolate_the_exception_and_share_valid_batch_receipts_on_replay()
	{
		var manual = await CreateStaffAsync(AttendanceCaptureMode.ManualStatus);
		var first = await CreateStaffAsync();
		var second = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		object[] events =
		[
			Punch(manual, "in", "08:00", "a1"), Punch(manual, "out", "17:00", "a2"),
			Punch(first, "in", "08:30", "b1"), Punch(first, "out", "17:30", "b2"),
			Punch(second, "out", "17:45", "c2"), Punch(second, "in", "08:45", "c1")
		];
		var result = await SendAsync(provider, events);
		result.Take(2).ShouldAllBe(x => x.GetProperty("errorCode").GetString() == HRErrorCodes.AttendanceDevicePolicyRequired);
		result.Skip(2).ShouldAllBe(x => x.GetProperty("status").GetString() == "applied");
		var replay = await SendAsync(provider, events);
		replay.Select(x => x.GetProperty("id").GetGuid()).ShouldBe(result.Select(x => x.GetProperty("id").GetGuid()));
		var batch = result[2].GetProperty("batchId").GetGuid();
		replay.Skip(2).ShouldAllBe(x => x.GetProperty("batchId").GetGuid() == batch);
		var schoolOffset = TimeSpan.FromHours(5.5);
		(await GetAttendanceAsync(first, Date)).TimeIn!.Value.ToOffset(schoolOffset).Minute.ShouldBe(30);
		(await GetAttendanceAsync(second, Date)).TimeIn!.Value.ToOffset(schoolOffset).Minute.ShouldBe(45);
	}
}
