using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Xunit;

namespace ShikshaMitra.Finance.Fees;

public class ChargeAudienceResolver_Tests
{
	private readonly IStudentRepository _studentRepository = Substitute.For<IStudentRepository>();
	private readonly IRepository<StudentFeeStructure, Guid> _studentFeeStructureRepository =
		Substitute.For<IRepository<StudentFeeStructure, Guid>>();
	private readonly ChargeAudienceResolver _resolver;
	private readonly Guid _year = Guid.NewGuid();
	private readonly Guid _board = Guid.NewGuid();
	private readonly Guid _medium = Guid.NewGuid();
	private readonly Guid _standard = Guid.NewGuid();

	public ChargeAudienceResolver_Tests()
	{
		_resolver = new ChargeAudienceResolver(_studentRepository, _studentFeeStructureRepository, new AsyncQueryableExecuter([]));
	}

	[Fact]
	public async Task ResolveAsync_ExplicitMode_Returns_Subset()
	{
		var studentId = Guid.NewGuid();
		SetStudents(studentId);
		SetAssignedStudents(studentId);

		var audience = new ChargeAudience(
			new AcademicScope(_board, _medium, [_standard]),
			new StudentSelection(StudentSelectionMode.Explicit, [studentId]));

		var result = await _resolver.ResolveAsync(audience, _year);

		result.Count.ShouldBe(1);
		result[0].ShouldBe(studentId);
	}

	[Fact]
	public async Task ResolveAsync_ExplicitMode_Throws_When_Student_Out_Of_Scope()
	{
		SetStudents(Guid.NewGuid());
		SetAssignedStudents();

		var audience = new ChargeAudience(
			new AcademicScope(_board, _medium, [_standard]),
			new StudentSelection(StudentSelectionMode.Explicit, [Guid.NewGuid()]));

		await Should.ThrowAsync<BusinessException>(() => _resolver.ResolveAsync(audience, _year));
	}

	[Fact]
	public async Task ResolveAsync_ExplicitMode_Throws_When_Fee_Structure_Is_Not_Assigned()
	{
		var studentId = Guid.NewGuid();
		SetStudents(studentId);
		SetAssignedStudents();

		var audience = new ChargeAudience(
			new AcademicScope(_board, _medium, [_standard]),
			new StudentSelection(StudentSelectionMode.Explicit, [studentId]));

		var exception = await Should.ThrowAsync<BusinessException>(() =>
			_resolver.ResolveAsync(audience, _year));

		exception.Code.ShouldBe(FinanceChargeErrorCodes.StudentFeeStructureNotAssigned);
	}

	[Fact]
	public async Task ResolveAsync_AllInScope_Returns_Only_Students_With_Fee_Structure_Assignment()
	{
		var assignedStudentId = Guid.NewGuid();
		var unassignedStudentId = Guid.NewGuid();
		SetStudents(assignedStudentId, unassignedStudentId);
		SetAssignedStudents(assignedStudentId);

		var audience = new ChargeAudience(
			new AcademicScope(_board, _medium, [_standard]),
			new StudentSelection(StudentSelectionMode.AllInScope));

		var result = await _resolver.ResolveAsync(audience, _year);

		result.ShouldBe([assignedStudentId]);
	}

	private void SetAssignedStudents(params Guid[] studentIds)
	{
		var assignments = studentIds
			.Select(studentId => new StudentFeeStructure(
				Guid.NewGuid(), Guid.NewGuid(), studentId, Guid.NewGuid(), _year));
		_studentFeeStructureRepository.GetQueryableAsync().Returns(assignments.AsQueryable());
	}

	private void SetStudents(params Guid[] studentIds) =>
		_studentRepository.GetQueryableWithoutAutoIncludesAsync().Returns(studentIds.Select(CreateStudent).AsQueryable());

	private Student CreateStudent(Guid id)
	{
		return new Student(
			id,
			Guid.NewGuid(),
			"Test",
			null,
			"Student",
			_year,
			_board,
			_medium,
			Guid.NewGuid(),
			_standard,
			Guid.NewGuid(), status: StudentLifeCycleStatusEnum.Enrolled);
	}
}
