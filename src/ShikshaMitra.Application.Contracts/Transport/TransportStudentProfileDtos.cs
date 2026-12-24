using System;

namespace ShikshaMitra.Transport;

public sealed record TransportStudentProfileDto(Guid StudentId, Guid AcademicYearId, DateOnly AsOfDate, string TimeZone,
	DateOnly AcademicYearStart, DateOnly AcademicYearEnd,
	Guid? MemberId, TransportStudentProfileAssignmentDto? Assignment, TransportStudentProfileAssignmentDto? UpcomingAssignment,
	TransportStudentProfileJourneyDto[] Journeys, TransportStudentProfileRequestDto? Request, TransportStudentProfileFeeDto? Fee,
	TransportStudentProfileHistoryDto History, bool CanViewAttendance, bool CanViewFinance, string[] Attention);

public sealed record TransportStudentProfileAssignmentDto(Guid Id, Guid MemberId, Guid? ApplicationId, Guid RouteId,
	string? RouteName, string? RouteCode, string Status, string? Service, DateOnly EffectiveFrom, DateOnly? EffectiveTo,
	Guid? PickupStopId, string? PickupStopName, Guid? DropStopId, string? DropStopName,
	TransportProfileDiscontinuationDto? Discontinuation = null);

public sealed record TransportStudentProfileJourneyDto(string Direction, DateOnly ServiceDate, Guid? ScheduledTripId, string? FromName, string? ToName,
	TimeOnly? FromTime, TimeOnly? ToTime, string? VehicleRegistration, string? SeatLabel, string? DriverName,
	string? ConductorName, string AttendanceStatus, DateTimeOffset? ActualAt, bool AttendanceAvailable);

public sealed record TransportStudentProfileRequestDto(Guid Id, string Status, string ApplicationType, DateTime SubmittedOn,
	DateOnly? EffectiveFrom, string? Service, string? RouteName, string? PickupStopName, string? DropStopName,
	TransportStudentProfileEstimateDto? Estimate);

public sealed record TransportStudentProfileEstimateDto(decimal? Amount, string? Period, string? Model);

public sealed record TransportStudentProfileFeeDto(decimal? Amount, string? Period, string? Model, DateOnly? EffectiveFrom,
	string FinanceSyncStatus);

public sealed record TransportStudentProfileHistoryDto(TransportStudentProfileAssignmentDto[] Assignments,
	TransportStudentProfileRequestHistoryDto[] Requests, TransportStudentProfileAttendanceDto[] Attendance);

public sealed record TransportStudentProfileRequestHistoryDto(Guid Id, string Status, string ApplicationType, DateTime SubmittedOn,
	DateTime? ReviewedAt);

public sealed record TransportStudentProfileAttendanceDto(Guid RunId, Guid MemberId, Guid ScheduledTripId, DateOnly Date, string Direction, string Status,
	DateTimeOffset? BoardedAt, DateTimeOffset? DroppedAt, bool Flagged);
