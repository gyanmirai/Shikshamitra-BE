using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Npgsql;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.Infrastructure.Auth;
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

			var before = await PayrollVersionsAsync(gate);
			var start = await SubmitAsync(true, false);
			(await SubmitAsync(true, true)).Id.ShouldBe(start.Id);
			(await PayrollVersionsAsync(gate)).ShouldBe(before);
			var end = await SubmitAsync(false, false);
			var posted = await PayrollVersionsAsync(gate);
			posted.SchoolRow.ShouldBe(before.SchoolRow);
			posted.MonthRevision.ShouldNotBe(before.MonthRevision);
			var duplicate = await SubmitAsync(false, true);
			(await PayrollVersionsAsync(gate)).ShouldBe(posted);
			duplicate.Id.ShouldBe(end.Id);
			duplicate.BatchId.ShouldBe(end.BatchId);
			duplicate.Id.ShouldNotBe(start.Id);
		}

		// Outside the timed work and command budgets. The gate load already created both rows.
		private static async Task<(string SchoolRow, Guid MonthRevision)> PayrollVersionsAsync(Gate gate)
		{
			var school = Guid.Parse(gate.School.Client.DefaultRequestHeaders.GetValues(TestAuthHandler.TestTenantIdHeader).Single());
			await using var connection = new NpgsqlConnection(Environment.GetEnvironmentVariable("PAYROLL_TEST_POSTGRES"));
			await connection.OpenAsync();
			await using var command = new NpgsqlCommand("""
				SELECT s.xmin::text, m."Revision" FROM "HR_PayrollInputRevisions" s
				JOIN "HR_PayrollMonthRevisions" m ON m."TenantId" = s."TenantId"
				WHERE s."Id" = @school AND s."TenantId" = @school AND m."Month" = @month
				""", connection);
			command.Parameters.AddWithValue("school", school);
			command.Parameters.AddWithValue("month", gate.School.First.ToString("yyyy-MM", CultureInfo.InvariantCulture));
			await using var reader = await command.ExecuteReaderAsync();
			(await reader.ReadAsync()).ShouldBeTrue();
			return (reader.GetString(0), reader.GetGuid(1));
		}
	}
}
