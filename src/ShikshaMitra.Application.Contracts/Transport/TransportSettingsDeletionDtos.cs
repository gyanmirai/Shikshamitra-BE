using System;
using System.Collections.Generic;

namespace ShikshaMitra.Transport;

public sealed record TransportSettingsDeletionTargetDto(Guid Id, string Kind, string Name, string Label, string ConcurrencyStamp);

public sealed record TransportSettingsDeletionDependencyDto(Guid? Id, string Kind, string Name, string Label,
	string? ConcurrencyStamp, bool CanDelete, string? Reason);

public sealed record TransportSettingsDeletionRecordDto(string Label, string? Number);

public sealed record TransportSettingsDeletionReviewDto(TransportSettingsDeletionTargetDto Target, bool CanDelete,
	string? BlockedReason, IReadOnlyList<TransportSettingsDeletionDependencyDto> Dependencies,
	IReadOnlyList<TransportSettingsDeletionRecordDto> Records);
