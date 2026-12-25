using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using Shouldly;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	private sealed partial class Scenario
	{
		private async Task VerifySinglePunchAsync(Gate gate)
		{
			// Keep the external references distinct from the gate load, but unchanged across hosts.
			var index = gate.Staff.Length - 1;
			async Task<AttendanceDeviceEventDto> SubmitAsync(bool arrival, bool replay)
			{
				using var commands = new SqlCommandCount();
				var sent = await SendPunchesAsync(gate, gate.Host(replay ? 1 : 0), index, 1, arrival);
				sent.Error.ShouldBeNull();
				output.WriteLine($"Single arrival={arrival} replay={replay} SQL={commands.Count} locks={commands.ShiftLocks}");
				commands.ShiftLocks.ShouldBe(arrival || replay ? 0 : 1);
				// Allow incidental host reads, but catch a return to separate staff and policy reads.
				var budget = replay ? 7 : arrival ? 9 : 30;
				commands.Count.ShouldBeInRange(1, budget);
				return sent.Rows.Single();
			}

			var start = await SubmitAsync(true, false);
			(await SubmitAsync(true, true)).Id.ShouldBe(start.Id);
			var end = await SubmitAsync(false, false);
			var duplicate = await SubmitAsync(false, true);
			duplicate.Id.ShouldBe(end.Id);
			duplicate.BatchId.ShouldBe(end.BatchId);
			duplicate.Id.ShouldNotBe(start.Id);
		}
	}
}
