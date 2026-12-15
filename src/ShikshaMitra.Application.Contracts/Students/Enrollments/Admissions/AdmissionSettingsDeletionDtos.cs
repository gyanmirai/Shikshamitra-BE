using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public interface IAdmissionSettingsDeletionAppService : IApplicationService
{
	Task<AdmissionSettingsDeletionReviewDto> GetAsync(string kind, Guid id);
	Task DeleteAsync(string kind, Guid id, string? concurrencyStamp);
}

public sealed record AdmissionSettingsDeletionTargetDto(Guid Id, string Kind, string Name, string Label, string ConcurrencyStamp);

public sealed record AdmissionSettingsDeletionDependencyDto(Guid? Id, string Kind, string Name, string Label,
	bool CanDelete, string? ConcurrencyStamp, string? Reason)
{
	public AdmissionSettingsDeletionContextDto? Context { get; init; }
}

public sealed record AdmissionSettingsDeletionContextDto(string Label, string Value);

public sealed record AdmissionSettingsDeletionRecordDto(string Label, string? Number);

public sealed record AdmissionSettingsDeletionReviewDto(AdmissionSettingsDeletionTargetDto Target, bool CanDelete,
	IReadOnlyList<AdmissionSettingsDeletionDependencyDto> Dependencies, string? BlockedReason,
	IReadOnlyList<AdmissionSettingsDeletionRecordDto> Records);
