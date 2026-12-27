using System;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollApprovalPostgres_Tests
{
	private async Task CheckLargeStaffPageAsync(Guid originalId, Guid templateId)
	{
		var id = Guid.NewGuid();
		await WithDatabaseAsync(async db =>
		{
			var original = await db.Set<PayrollSubmission>().SingleAsync(x => x.Id == originalId);
			var template = await db.Set<Employee>().SingleAsync(x => x.Id == templateId);
			var batch = new PayrollSubmission(id, TenantId, original.AcademicYearId, original.Month,
				original.SourceRunId, original.InputRevision, original.SubmitterId, original.ApproverId, false,
				original.SettingsVersion, null, 50000, 500, original.SubmittedAt);
			batch.Resolve(1, PayrollSubmission.Withdrawn, original.SubmittedAt, "withdraw");
			db.Add(batch);
			for (var i = 0; i < 500; i++)
			{
				var values = db.Entry(template).CurrentValues.Clone();
				var employeeId = Guid.NewGuid();
				var previewId = Guid.NewGuid();
				var item = new RunPayrollItem { EmployeeId = employeeId, EmployeeName = $"Staff {i:D4}",
					EmployeeIdentifier = $"HIS{i:D4}", NetPay = 100, PayableDays = 31 };
				values[nameof(Employee.Id)] = employeeId;
				values[nameof(Employee.UserId)] = null;
				values[nameof(Employee.EmployeeCode)] = item.EmployeeIdentifier;
				values[nameof(Employee.FirstName)] = item.EmployeeName;
				values[nameof(Employee.EmployeeStatusType)] = EmployeeStatusType.Active;
				values[nameof(Employee.PanNo)] = $"HISAA{i:D4}A";
				values[nameof(Employee.AdharNo)] = i.ToString("D12");
				db.Add((Employee)values.ToObject());
				db.Add(new PayrollPreviewEmployee(previewId, TenantId, original.SourceRunId, employeeId, item.EmployeeName,
					item.EmployeeIdentifier, JsonSerializer.Serialize(item), 31, 100));
				db.Add(new PayrollSubmissionEmployee(Guid.NewGuid(), TenantId, id, employeeId, previewId, "history", 100));
			}
		});

		var url = $"/api/payroll/run/submissions/{id}/staff";
		var page = await GetAndReadAsync<PayrollSubmissionStaffPageDto>($"{url}?offset=475&size=25");
		page.Submission.StaffCount.ShouldBe(500);
		page.TotalCount.ShouldBe(500);
		page.Items.Count.ShouldBe(25);
		page.Items[^1].EmployeeIdentifier.ShouldBe("HIS0499");
		var matching = await GetAndReadAsync<PayrollSubmissionStaffPageDto>($"{url}?search=HIS04&offset=75&size=25&descending=true");
		matching.Submission.StaffCount.ShouldBe(500);
		matching.TotalCount.ShouldBe(100);
		matching.Items[0].EmployeeIdentifier.ShouldBe("HIS0424");
		var empty = await GetAndReadAsync<PayrollSubmissionStaffPageDto>($"{url}?search=HIS04&offset=100&size=25");
		empty.Items.ShouldBeEmpty();
		empty.TotalCount.ShouldBe(100);
		empty.Submission.Id.ShouldBe(id);
		using var oversized = await Client.GetAsync($"{url}?size=101");
		oversized.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}
}
