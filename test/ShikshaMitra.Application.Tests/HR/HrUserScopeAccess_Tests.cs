using ShikshaMitra.Security.UserScope;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using Shouldly;
using System;
using System.Collections.Generic;
using Xunit;

namespace ShikshaMitra.HR;

public class HrUserScopeAccess_Tests
{
	[Fact]
	public void Stage_access_uses_the_assigned_stage_board_and_academic_year()
	{
		var stage = new HrMediumStageScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
		var exact = new UserScopeContext { MediumStageIds = [stage.StageId] };
		var board = new UserScopeContext { WildcardMediumBoardIds = [stage.BoardId] };
		var year = new UserScopeContext { WildcardBoardAcademicYearIds = [stage.AcademicYearId] };

		HrUserScopeAccess.CanAccessStage(exact, stage).ShouldBeTrue();
		HrUserScopeAccess.CanAccessStage(exact, stage with { StageId = Guid.NewGuid() }).ShouldBeFalse();
		HrUserScopeAccess.CanAccessStage(board, stage).ShouldBeTrue();
		HrUserScopeAccess.CanAccessStage(board, stage with { BoardId = Guid.NewGuid() }).ShouldBeFalse();
		HrUserScopeAccess.CanAccessStage(year, stage).ShouldBeTrue();
		HrUserScopeAccess.CanAccessStage(year, stage with { AcademicYearId = Guid.NewGuid() }).ShouldBeFalse();
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Leave_Request_Visibility_Should_Use_Resolved_Admin_Scope(bool isAdmin)
	{
		var scope = new UserScopeContext { IsAdmin = isAdmin, HasWildcardAcademicYear = true };
		HrUserScopeAccess.CanReadAllLeaveRequests(scope).ShouldBe(isAdmin);
	}

	[Fact]
	public void CanAccessEmployeeStage_Should_Allow_TenantWide_Scope()
	{
		var scope = new UserScopeContext
		{
			UserId = Guid.NewGuid(),
			HasWildcardAcademicYear = true
		};

		HrUserScopeAccess.CanAccessEmployeeStage(scope, Guid.NewGuid()).ShouldBeTrue();
		HrUserScopeAccess.CanAccessEmployeeStage(scope, null).ShouldBeTrue();
	}

	[Fact]
	public void CanAccessEmployeeStage_Should_Allow_Exact_Stage_Scope()
	{
		var stageId = Guid.NewGuid();
		var scope = new UserScopeContext
		{
			UserId = Guid.NewGuid(),
			MediumStageIds = new List<Guid> { stageId }
		};

		HrUserScopeAccess.CanAccessEmployeeStage(scope, stageId).ShouldBeTrue();
		HrUserScopeAccess.CanAccessEmployeeStage(scope, Guid.NewGuid()).ShouldBeFalse();
		HrUserScopeAccess.CanAccessEmployeeStage(scope, null).ShouldBeFalse();
	}

	[Fact]
	public void CanAccessEmployeeStage_Should_Not_Treat_Board_Or_Medium_Wildcard_As_HrWide_When_Only_Stage_Is_Known()
	{
		var boardId = Guid.NewGuid();
		var mediumId = Guid.NewGuid();
		var scope = new UserScopeContext
		{
			UserId = Guid.NewGuid(),
			HasWildcardMedium = true,
			HasWildcardMediumStage = true,
			WildcardMediumBoardIds = new List<Guid> { boardId },
			WildcardMediumStageMediumIds = new List<Guid> { mediumId }
		};

		HrUserScopeAccess.HasHrWideAccess(scope).ShouldBeFalse();
		HrUserScopeAccess.CanAccessEmployeeStage(scope, Guid.NewGuid()).ShouldBeFalse();
	}

	[Fact]
	public void FilterEmployeeIdsByStage_Should_Not_Return_OutOfScope_Employees_For_Medium_Wildcard()
	{
		var inScopeStageId = Guid.NewGuid();
		var outOfScopeStageId = Guid.NewGuid();
		var inScopeEmployeeId = Guid.NewGuid();
		var outOfScopeEmployeeId = Guid.NewGuid();
		var unknownEmployeeId = Guid.NewGuid();
		var scope = new UserScopeContext
		{
			UserId = Guid.NewGuid(),
			MediumStageIds = new List<Guid> { inScopeStageId },
			HasWildcardMediumStage = true,
			WildcardMediumStageMediumIds = new List<Guid> { Guid.NewGuid() }
		};

		var result = HrUserScopeAccess.FilterEmployeeIdsByStage(
			new[] { inScopeEmployeeId, outOfScopeEmployeeId, unknownEmployeeId },
			new Dictionary<Guid, Guid?>
			{
				[inScopeEmployeeId] = inScopeStageId,
				[outOfScopeEmployeeId] = outOfScopeStageId,
				[unknownEmployeeId] = null
			},
			scope,
			includeUnknownStageEmployees: false);

		result.ShouldBe(new[] { inScopeEmployeeId });
	}

	[Fact]
	public void ResolveAssignedStageForScope_Should_Prefer_Accessible_Assignment()
	{
		var inScopeStageId = Guid.NewGuid();
		var outOfScopeStageId = Guid.NewGuid();
		var scope = new UserScopeContext
		{
			UserId = Guid.NewGuid(),
			MediumStageIds = new List<Guid> { inScopeStageId }
		};

		var result = TakeAttendanceAccessService.ResolveAssignedStageForScope(
			new[] { outOfScopeStageId, inScopeStageId },
			scope,
			new HashSet<Guid> { inScopeStageId });

		result.ShouldBe(inScopeStageId);
	}

	[Fact]
	public void ResolveAssignedStageForScope_Should_Preserve_OutOfScope_Assignment_For_Denial()
	{
		var inScopeStageId = Guid.NewGuid();
		var outOfScopeStageId = Guid.NewGuid();
		var scope = new UserScopeContext
		{
			UserId = Guid.NewGuid(),
			MediumStageIds = new List<Guid> { inScopeStageId }
		};

		var result = TakeAttendanceAccessService.ResolveAssignedStageForScope(
			new[] { outOfScopeStageId },
			scope,
			new HashSet<Guid> { inScopeStageId });

		result.ShouldBe(outOfScopeStageId);
	}
}
