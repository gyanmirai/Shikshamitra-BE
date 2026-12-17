using System;

namespace ShikshaMitra.Transport;

public static class TransportAttendanceActions
{
	public const string Board = "Board";
	public const string DropOff = "DropOff";
	public const string UndoBoarding = "UndoBoarding";
	public const string UndoDropOff = "UndoDropOff";
	public const string DidNotRide = "DidNotRide";
	public const string UndoDidNotRide = "UndoDidNotRide";
	public const string Flag = "Flag";
	public const string ClearFlag = "ClearFlag";

	public static bool IsSupported(string? action) =>
		action is Board or DropOff or UndoBoarding or UndoDropOff or DidNotRide or UndoDidNotRide or Flag or ClearFlag;

	public static bool RequiresReason(string? action) => IsSupported(action) && action is not (Board or DropOff);
}

public sealed record TransportAttendanceStop(Guid Id, string Name, TimeOnly? Time, bool IsBoarding);

public sealed record TransportAttendanceRider(
	Guid MemberId, string Name, string? ClassName, string? DivisionName, Guid BoardingStopId, Guid DropStopId,
	DateTimeOffset? BoardedAt = null, DateTimeOffset? DroppedAt = null, string? DidNotRideReason = null,
	string? FlagReason = null, DateTimeOffset? LastMarkedAt = null);

public sealed record TransportAttendanceEvent(
	Guid UserId, DateTimeOffset RecordedAt, string Action, Guid? MemberId = null, Guid? StopId = null, string? Reason = null);
