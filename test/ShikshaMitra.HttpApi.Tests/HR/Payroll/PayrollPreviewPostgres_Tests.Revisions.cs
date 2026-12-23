using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollPreviewPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Payroll_scopes_attendance_to_its_month_and_keeps_only_unchanged_reviews_on_recalculation()
	{
		const string month = "2026-04";
		var employee = await RecordAttendanceAsync(new DateOnly(2026, 4, 11));
		var other = Guid.Empty;
		var employeeCode = string.Empty;
		var otherCode = string.Empty;
		await WithDatabaseAsync(async db =>
		{
			employeeCode = await db.Set<Employee>().Where(x => x.Id == employee).Select(x => x.EmployeeCode).SingleAsync();
			var colleague = await db.Set<Employee>().Where(x => x.Id != employee && !x.EmployeeCode.StartsWith("PERF-") && x.DateOfJoining <= new DateOnly(2026, 4, 30))
				.OrderBy(x => x.EmployeeCode).Select(x => new { x.Id, x.EmployeeCode, x.DateOfJoining, x.EmployeeStatusType })
				.FirstAsync(x => x.EmployeeStatusType == EmployeeStatusType.Active);
			other = colleague.Id;
			otherCode = colleague.EmployeeCode;
			db.Set<EmployeeAttendance>().Add(new EmployeeAttendance
			{
				TenantId = TenantId, EmployeeId = other, AttendanceDate = new DateOnly(2026, 4, 12),
				StatusType = EmployeeAttendanceStatusType.Present, Remarks = "Synthetic payroll fixture"
			});
			await db.SaveChangesAsync();
		});
		var original = await StartAsync(month, refresh: true);
		await ExecuteAsync(original.Id);
		var command = new PayrollRunReviewRequest
		{
			Month = month, PreviewRunId = original.Id, AcademicYearId = original.AcademicYearId,
			EmployeeIds = [employee, other], OperationId = Guid.NewGuid()
		};
		var reviewed = await Client.PostAsJsonAsync("/api/payroll/run/reviews", command);
		reviewed.StatusCode.ShouldBe(HttpStatusCode.OK, await reviewed.Content.ReadAsStringAsync());
		var before = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{original.Id}/employees?search={Uri.EscapeDataString(otherCode)}");
		var retained = before.Items.Single(x => x.EmployeeId == other);
		retained.ReviewStatus.ShouldBe(ReviewStatuses.Reviewed);

		await ChangeAttendanceAsync(new DateOnly(2026, 6, 12));
		(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{original.Id}")).IsCurrent.ShouldBeTrue();
		(await StartAsync(month)).Id.ShouldBe(original.Id);

		await ChangeAttendanceAsync(new DateOnly(2026, 4, 11));
		(await GetAndReadAsync<PayrollPreviewStatusDto>($"{Previews}/{original.Id}")).IsCurrent.ShouldBeFalse();
		(await Client.PostAsJsonAsync("/api/payroll/run/reviews", command)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var replacement = await StartAsync(month);
		await ExecuteAsync(replacement.Id);
		var after = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{replacement.Id}/employees?search={Uri.EscapeDataString(otherCode)}");
		var changed = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{replacement.Id}/employees?search={Uri.EscapeDataString(employeeCode)}");
		changed.Items.Single(x => x.EmployeeId == employee).ReviewStatus.ShouldBe(ReviewStatuses.Pending);
		var unchanged = after.Items.Single(x => x.EmployeeId == other);
		unchanged.ReviewStatus.ShouldBe(ReviewStatuses.Reviewed);
		unchanged.ReviewedAt.ShouldBe(retained.ReviewedAt);
		unchanged.ReviewedByUserId.ShouldBe(retained.ReviewedByUserId);
	}
}
