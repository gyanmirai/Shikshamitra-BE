using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceDeviceEventApi_Tests;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
public class AttendanceDevicePostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Split_punches_and_racing_replays_across_hosts_create_one_mark_and_one_delivery()
	{
		using var first = new PayrollPostgresTestFactory();
		var setup = new AttendanceDeviceEventApi_Tests(first);
		var employee = await setup.CreateStaffAsync();
		using var a = first.CreateClient();
		using var second = new AttachedFactory();
		using var b = second.CreateClient();
		await new Scenario(first).RunAsync(employee, a, b);
	}

	private sealed class Scenario(ShikshaMitraApiTestFactory factory) : AttendanceApiTestBase(factory)
	{
		internal async Task RunAsync(Guid employee, HttpClient a, HttpClient b)
		{
			using var enabled = await a.PostAsJsonAsync("/api/attendance/automated-notifications",
				new AutomatedNotificationsSettingsDto
				{
					EmployeeAttendanceStatusType = EmployeeAttendanceStatusType.Present,
					NotificationMethods = [NotificationMethodType.Email]
				}, JsonOptions);
			enabled.StatusCode.ShouldBe(HttpStatusCode.Created, await enabled.Content.ReadAsStringAsync());

			async Task<JsonElement> PostAsync(HttpClient host, object item)
			{
				var payload = new { integrationProvider = "test-device", events = new[] { item } };
				using var response = await host.PostAsJsonAsync(Route, payload, JsonOptions);
				response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
				return (await response.Content.ReadFromJsonAsync<JsonElement[]>(JsonOptions))!.Single();
			}

			var start = Punch(employee, "in", "08:00");
			var end = Punch(employee, "out", "17:00");
			var first = await PostAsync(a, end);
			first.GetProperty("status").GetString().ShouldBe("pending");
			var replies = await Task.WhenAll(PostAsync(a, start), PostAsync(b, start));
			replies.ShouldAllBe(x => x.GetProperty("status").GetString() == "applied");
			replies.Select(x => x.GetProperty("id").GetGuid()).Distinct().Count().ShouldBe(1);
			var replay = await PostAsync(b, end);
			replay.GetProperty("id").GetGuid().ShouldBe(first.GetProperty("id").GetGuid());
			replies.ShouldAllBe(x => x.GetProperty("batchId").GetGuid() == replay.GetProperty("batchId").GetGuid());
			var mark = await GetAttendanceAsync(employee, Date);
			mark.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			var history = await b.GetFromJsonAsync<PagedResultDto<NotificationInfoDto>>(
				"/api/attendance/notifications", JsonOptions);
			history!.TotalCount.ShouldBe(1);
			history.Items.Single().DeliveryStatus.ShouldBe("PENDING");
			history.Items.Single().AttendanceDate.ShouldBe(Date);
		}
	}
}
