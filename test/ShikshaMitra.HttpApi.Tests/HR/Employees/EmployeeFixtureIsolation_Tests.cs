using System;
using System.Threading.Tasks;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
public sealed class EmployeeFixtureIsolation_Tests(ShikshaMitraApiTestFactory factory)
	: ShikshaMitraApiTestBase(factory)
{
	[Fact]
	public async Task Another_fixture_cannot_replace_the_current_employee_defaults()
	{
		Factory.SeededShiftId.ShouldNotBe(Guid.Empty);
		await Task.Run(() =>
		{
			EmployeeTestHelper.DefaultRoleId = Guid.NewGuid();
			EmployeeTestHelper.DefaultShiftId = Guid.NewGuid();
			EmployeeTestHelper.DefaultAcademicYearId = Guid.NewGuid();
			EmployeeTestHelper.DefaultBoardId = Guid.NewGuid();
			EmployeeTestHelper.DefaultMediumId = Guid.NewGuid();
			EmployeeTestHelper.DefaultMediumStageId = Guid.NewGuid();
		});

		EmployeeTestHelper.DefaultRoleId.ShouldBe(Factory.SeededRoleId);
		EmployeeTestHelper.DefaultShiftId.ShouldBe(Factory.SeededShiftId);
		EmployeeTestHelper.DefaultAcademicYearId.ShouldBe(Factory.SeededAcademicYearId);
		EmployeeTestHelper.DefaultBoardId.ShouldBe(Factory.SeededBoardId);
		EmployeeTestHelper.DefaultMediumId.ShouldBe(Factory.SeededMediumId);
		EmployeeTestHelper.DefaultMediumStageId.ShouldBe(Factory.SeededMediumStageId);
	}
}
