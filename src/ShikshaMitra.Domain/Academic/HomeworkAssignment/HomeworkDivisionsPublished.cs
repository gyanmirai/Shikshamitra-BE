using System;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public sealed record HomeworkDivisionsPublished(Guid? TenantId, Guid HomeworkId, DateTime PublishedAt, Guid[] DivisionIds);
