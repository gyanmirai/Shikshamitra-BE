using System;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceRegisterCalculation_Tests
{
	[Fact]
	public async Task Incomplete_marks_use_only_the_scoped_staff_date_pairs_without_reloading_employees()
	{
		var day = new DateOnly(2026, 1, 15);
		var year = new AcademicYear(Guid.NewGuid(), Guid.NewGuid(), "2026",
			day.ToDateTime(TimeOnly.MinValue), day.AddMonths(6).ToDateTime(TimeOnly.MinValue));
		var employees = Substitute.For<IRepository<Employee, Guid>>();
		var groups = Substitute.For<IGroupRepository>();
		groups.GetListWithDetailsAsync(year.Id).Returns([]);
		var reader = new AttendanceCaptureModeReadLookupReader(
			Repository(year), employees, Repository<HrPolicyAssignment>(), Repository<AttendancePolicy>(),
			groups, new AsyncQueryableExecuter([]));
		var first = new EmployeeProjection { EmployeeId = Guid.NewGuid() };
		var second = new EmployeeProjection { EmployeeId = Guid.NewGuid() };

		var modes = await reader.ResolveIncompleteAsync([first, second],
			[(first.EmployeeId, day), (second.EmployeeId, day.AddDays(1)), (Guid.NewGuid(), day)]);

		modes.Count.ShouldBe(2);
		modes[(first.EmployeeId, day)].ShouldBe(AttendanceCaptureMode.Integrated);
		modes[(second.EmployeeId, day.AddDays(1))].ShouldBe(AttendanceCaptureMode.Integrated);
		await groups.Received(1).GetListWithDetailsAsync(year.Id);
		await employees.DidNotReceive().GetQueryableAsync();
	}

	[Fact]
	public void Unknown_sort_preserves_exception_priority_and_explicit_sorts_use_employee_id_for_ties()
	{
		var first = new GroupedRegisterProjection { EmployeeId = Guid.Empty, Present = 1 };
		var second = new GroupedRegisterProjection { EmployeeId = Guid.NewGuid(), Present = 1, HasExceptions = true, Locked = 1 };
		var absent = new GroupedRegisterProjection { EmployeeId = Guid.NewGuid(), Present = 2, HasExceptions = true, Absent = 1 };
		var rows = new[] { first, second, absent };
		AttendanceRegisterOrdering.Apply(rows, "unknown desc").ShouldBe(new[] { absent, second, first });
		AttendanceRegisterOrdering.Apply(rows.Reverse(), "present desc").ShouldBe(new[] { absent, first, second });
	}

	private static IRepository<T, Guid> Repository<T>(params T[] rows) where T : class, Volo.Abp.Domain.Entities.IEntity<Guid>
	{
		var repository = Substitute.For<IRepository<T, Guid>>();
		repository.GetQueryableAsync().Returns(rows.AsQueryable());
		return repository;
	}
}
