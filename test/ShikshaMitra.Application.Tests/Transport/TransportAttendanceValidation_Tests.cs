using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportAttendanceValidation_Tests
{
	[Fact]
	public void Mark_requires_a_stop_and_accepts_an_explicit_school_gate()
	{
		var validator = new MarkTransportAttendanceDtoValidator();
		var mark = new MarkTransportAttendanceDto
		{
			Version = "version",
			MemberId = Guid.NewGuid(),
			Action = TransportAttendanceActions.DropOff
		};
		validator.Validate(mark).Errors.Select(error => error.PropertyName).ShouldContain(nameof(mark.StopId));

		mark.StopId = Guid.Empty;
		validator.Validate(mark).IsValid.ShouldBeTrue();
	}

	[Theory]
	[InlineData(TransportAttendanceActions.DidNotRide)]
	[InlineData(TransportAttendanceActions.UndoDidNotRide)]
	[InlineData(TransportAttendanceActions.UndoBoarding)]
	[InlineData(TransportAttendanceActions.UndoDropOff)]
	public void Exceptions_and_corrections_require_a_meaningful_reason(string action)
	{
		var validator = new MarkTransportAttendanceDtoValidator();
		var mark = new MarkTransportAttendanceDto
		{
			Version = "version",
			MemberId = Guid.NewGuid(),
			StopId = Guid.NewGuid(),
			Action = action,
			Reason = "  "
		};
		validator.Validate(mark).Errors.Select(error => error.PropertyName).ShouldContain(nameof(mark.Reason));

		mark.Reason = "Confirmed with the transport coordinator.";
		validator.Validate(mark).IsValid.ShouldBeTrue();
	}

	[Fact]
	public void Scope_requires_the_academic_year_and_allows_an_optional_legacy_medium()
	{
		var validator = new TransportAttendanceScopeValidator();
		var scope = new TransportAttendanceScope();
		validator.Validate(scope).Errors.Select(error => error.PropertyName)
			.ShouldBe([nameof(scope.AcademicYearId)]);

		scope.AcademicYearId = Guid.NewGuid();
		validator.Validate(scope).IsValid.ShouldBeTrue();

		scope.AcademicMediumId = Guid.NewGuid();
		validator.Validate(scope).IsValid.ShouldBeTrue();

		scope.AcademicYearId = Guid.Empty;
		validator.Validate(scope).IsValid.ShouldBeFalse();
	}

	[Theory]
	[InlineData("Unknown")]
	[InlineData("Flag")]
	[InlineData("ClearFlag")]
	public void Rejects_unsupported_actions_and_unconfirmed_closure(string action)
	{
		var mark = new MarkTransportAttendanceDto
		{
			Version = "version",
			MemberId = Guid.NewGuid(),
			StopId = Guid.NewGuid(),
			Action = action,
			Reason = "Review"
		};
		new MarkTransportAttendanceDtoValidator().Validate(mark).Errors
			.Select(error => error.PropertyName).ShouldContain(nameof(mark.Action));

		var close = new CloseTransportAttendanceDto { Version = "version" };
		new CloseTransportAttendanceDtoValidator().Validate(close).Errors
			.Select(error => error.PropertyName).ShouldContain(nameof(close.BusChecked));
	}
}
