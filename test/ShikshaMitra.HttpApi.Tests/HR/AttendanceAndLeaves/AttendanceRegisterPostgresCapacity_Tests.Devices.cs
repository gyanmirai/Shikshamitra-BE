using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using Shouldly;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	private const string DeviceVariable = "HR_ATTENDANCE_DEVICE_TEST_POSTGRES";

	[AttendanceRegisterCapacityPostgresFact(DeviceVariable)]
	public async Task Concurrent_device_submissions_share_one_receipt_and_keep_timetable_in_sync()
	{
		using var factory = new AttendanceRegisterCapacityPostgresFactory(DeviceVariable);
		await new Scenario(factory, output).VerifyDeviceReplayAsync();
	}

	private sealed partial class Scenario
	{
		public async Task VerifyDeviceReplayAsync()
		{
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			var date = SeededAttendanceCalendar.WorkingDay;
			var (_, ids) = await SeedAsync(2, start: date.AddDays(-28));
			var request = new AttendanceIntegrationRunRequestDto
			{
				FileName = "school-gate.json", IntegrationProvider = "gate", ExternalCorrelationId = "batch-1",
				Rows = ids.Select(id => new AttendanceIntegrationRunRowDto
				{
					EmployeeId = id, AttendanceDate = $"{date:yyyy-MM-dd}", Status = EmployeeAttendanceStatusType.FullDayLeave
				}).ToList()
			};
			const string route = "/api/hr/attendance/integration-runs";
			async Task<AttendanceIntegrationRunResponseDto> SubmitAsync(HttpClient client)
			{
				using var response = await client.PostAsJsonAsync(route, request, JsonOptions);
				response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
				return (await response.Content.ReadFromJsonAsync<AttendanceIntegrationRunResponseDto>(JsonOptions))!;
			}

			using var other = Factory.CreateClient();
			var receipts = await Task.WhenAll(SubmitAsync(Client), SubmitAsync(other), SubmitAsync(Client));
			await AssertTimetableMatchesAsync(date, ids);
			receipts.ShouldAllBe(r => r.BatchId == receipts[0].BatchId && r.CreatedCount == 2 && r.ReplacedCount == 0);
			request.Rows.Reverse();
			(await SubmitAsync(other)).BatchId.ShouldBe(receipts[0].BatchId);

			foreach (var row in request.Rows)
			{
				row.Status = EmployeeAttendanceStatusType.Present;
				row.TimeIn = "08:00";
				row.TimeOut = "17:00";
			}
			using var conflict = await other.PostAsJsonAsync(route, request, JsonOptions);
			conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
			request.ExternalCorrelationId = "batch-2";
			(await SubmitAsync(Client)).ReplacedCount.ShouldBe(2);
			await AssertTimetableMatchesAsync(date, ids);
		}
	}
}
