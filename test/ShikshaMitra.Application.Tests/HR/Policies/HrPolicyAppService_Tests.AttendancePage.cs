using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAppService_Tests
{
	[Fact]
	public async Task Attendance_page_matches_detailed_resolution_as_dated_overrides_start_and_expire()
	{
		var context = await CreatePolicyContextAsync();
		var employee = await CreateEmployeeAsync(await CreateUniqueRoleAsync());
		var group = await CreateRoleGroupAsync(context.AcademicYearId, employee.RoleId, "Attendance group");
		await CreateAssignmentWithImpactTokenAsync(BuildAssignment(context, "group", group.Id.ToString(),
			effectiveFrom: new DateTime(2026, 5, 1), effectiveTo: new DateTime(2026, 6, 30)));
		await CreateAssignmentWithImpactTokenAsync(BuildAssignment(context, "employee", employee.Id.ToString(),
			effectiveFrom: new DateTime(2026, 6, 1), effectiveTo: new DateTime(2026, 7, 31)));

		using var unit = _unitOfWorkManager.Begin(requiresNew: true);
		var staff = await GetRequiredService<IRepository<Employee, Guid>>().GetAsync(employee.Id);
		var resolver = GetRequiredService<HrPolicyResolver>();
		using var page = resolver.BeginReadBatch([staff], restrictAssignmentsToPage: true);
		var expected = new[] { "default", "group", "employee", "employee", "default" };
		for (var index = 0; index < expected.Length; index++)
		{
			var date = new DateTime(2026, 4 + index, 1);
			var attendance = await resolver.ResolveAsync(staff.Id, date, context.AcademicYearId, includeSteps: false);
			var detailed = await resolver.ResolveAsync(staff.Id, date, context.AcademicYearId);
			attendance.PolicySource.ShouldBe(expected[index]);
			(attendance.Assignment?.Id).ShouldBe(detailed.Assignment?.Id);
			attendance.ResolutionSteps.ShouldBeEmpty();
			detailed.ResolutionSteps.ShouldNotBeEmpty();
		}
		await unit.CompleteAsync();
	}
}
