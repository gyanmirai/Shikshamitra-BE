using System;

namespace ShikshaMitra.Transport;

public sealed record TransportStudentFeeRequestedV1(
    Guid? TenantId,
    Guid AcademicYearId,
    Guid StudentId,
    Guid ApplicationId,
    Guid AssignmentId,
    DateOnly EffectiveStartDate,
    Guid? PriorAssignmentId,
    decimal? Amount,
    string? FeePeriod);

public sealed record TransportStudentFeeSyncStatus(string State, string? Reason = null);
