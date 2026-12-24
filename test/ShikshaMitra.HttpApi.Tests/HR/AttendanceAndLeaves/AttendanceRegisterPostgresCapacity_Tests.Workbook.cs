using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.HR.AttendanceAndLeaves.Import;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceDeviceEventApi_Tests;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterPostgresCapacity_Tests
{
	[PayrollPostgresFact]
	public async Task Attendance_workbook_batches_staff_checks_and_preserves_confirmed_rows()
	{
		using var factory = new PayrollPostgresTestFactory();
		await new Scenario(factory, output).ImportWorkbookAsync();
	}

	private sealed partial class Scenario
	{
		internal async Task ImportWorkbookAsync()
		{
			using var client = Factory.CreateClient();
			var school = await CreateSchoolAsync(client, "Workbook", Date, 101);
			var tenant = Guid.Parse(client.DefaultRequestHeaders.GetValues(TestAuthHandler.TestTenantIdHeader).Single());
			foreach (var count in new[] { 1, 100 })
			{
				var offset = count == 1 ? 0 : 1;
				using var upload = AttendanceWorkbook(offset, count);
				using var commands = new SqlCommandCount();
				var start = Stopwatch.GetTimestamp();
				using var preview = await client.PostAsync("/api/attendance-import/preview", upload);
				var previewCount = commands.Count;
				output.WriteLine($"Workbook preview rows={count} ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} SQL={previewCount}");
				preview.IsSuccessStatusCode.ShouldBeTrue(await preview.Content.ReadAsStringAsync());
				var result = (await preview.Content.ReadFromJsonAsync<AttendanceImportPreviewResponseDto>(JsonOptions))!;
				result.Summary.ValidRows.ShouldBe(count, string.Join(", ", result.Rows.First().Errors));
				result.CanConfirm.ShouldBeTrue();

				var locks = commands.ShiftLocks;
				start = Stopwatch.GetTimestamp();
				var request = new AttendanceImportConfirmRequestDto { PreviewToken = result.PreviewToken! };
				using var confirm = await client.PostAsJsonAsync("/api/attendance-import/confirm", request, JsonOptions);
				var confirmCount = commands.Count - previewCount;
				output.WriteLine($"Workbook confirm rows={count} ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} SQL={confirmCount} shiftLocks={commands.ShiftLocks - locks}");
				confirm.IsSuccessStatusCode.ShouldBeTrue(await confirm.Content.ReadAsStringAsync());
				var saved = (await confirm.Content.ReadFromJsonAsync<AttendanceImportConfirmResponseDto>(JsonOptions))!;
				saved.CreatedCount.ShouldBe(count);
				saved.ReplacedCount.ShouldBe(0);
				previewCount.ShouldBeLessThan(60);
				confirmCount.ShouldBeLessThan(60);
				locks.ShouldBe(1);
				(commands.ShiftLocks - locks).ShouldBe(1);
				using var replay = await client.PostAsJsonAsync("/api/attendance-import/confirm", request, JsonOptions);
				replay.StatusCode.ShouldBe(System.Net.HttpStatusCode.BadRequest);
			}
			await AssertTimetableMatchesAsync(Date, school.Staff.ToArray(), tenant);
			using var vendor = Factory.CreateClient();
			var other = await CreateSchoolAsync(vendor, "Vendor", Date, 100);
			var batch = new AttendanceIntegrationRunRequestDto
			{
				FileName = "vendor.json", IntegrationProvider = "gate", ExternalCorrelationId = "complete-day",
				Rows = other.Staff.Select(id => new AttendanceIntegrationRunRowDto
				{
					EmployeeId = id, AttendanceDate = $"{Date:yyyy-MM-dd}", Status = EmployeeAttendanceStatusType.Present,
					TimeIn = $"{Date:yyyy-MM-dd}T09:00:00+05:30", TimeOut = $"{Date:yyyy-MM-dd}T17:00:00+05:30"
				}).ToList()
			};
			using var sql = new SqlCommandCount();
			using var response = await vendor.PostAsJsonAsync("/api/hr/attendance/integration-runs", batch, JsonOptions);
			output.WriteLine($"Complete days rows=100 SQL={sql.Count} shiftLocks={sql.ShiftLocks}");
			response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
			var receipt = (await response.Content.ReadFromJsonAsync<AttendanceIntegrationRunResponseDto>(JsonOptions))!;
			receipt.CreatedCount.ShouldBe(100);
			sql.Count.ShouldBeLessThan(60);
			sql.ShiftLocks.ShouldBe(1);
			var otherTenant = Guid.Parse(vendor.DefaultRequestHeaders.GetValues(TestAuthHandler.TestTenantIdHeader).Single());
			await AssertTimetableMatchesAsync(Date, other.Staff.ToArray(), otherTenant);
		}

		private static MultipartFormDataContent AttendanceWorkbook(int offset, int count)
		{
			using var workbook = new XLWorkbook();
			var sheet = workbook.AddWorksheet("Attendance");
			string[] headers = ["Attendance Date", "Staff Code", "Time In", "Time Out", "Status", "Remarks", "Staff Name", "Contact No"];
			for (var column = 0; column < headers.Length; column++)
				sheet.Cell(1, column + 1).Value = headers[column];
			for (var i = 0; i < count; i++)
			{
				sheet.Cell(i + 2, 1).Value = Date.ToString("dd-MM-yyyy");
				sheet.Cell(i + 2, 2).Value = $"CAP{offset + i:D4}";
				sheet.Cell(i + 2, 3).Value = "09:00 AM";
				sheet.Cell(i + 2, 4).Value = "05:00 PM";
			}

			using var bytes = new MemoryStream();
			workbook.SaveAs(bytes);
			var file = new ByteArrayContent(bytes.ToArray());
			file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
			return new MultipartFormDataContent { { file, "File", $"attendance-{offset}.xlsx" } };
		}
	}
}
