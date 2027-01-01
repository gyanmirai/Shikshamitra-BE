using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;

namespace ShikshaMitra.HostTenants;

public interface ISchoolSupportAppService : IApplicationService
{
	Task<SupportRequestDto> RequestAsync(SupportRequestInput input);
	Task<SupportGrantDto> ApproveAsync(SupportApprovalInput input);
	Task<List<SupportGrantDto>> GetSchoolGrantsAsync();
	Task<List<SupportGrantDto>> GetMineAsync();
	Task RevokeAsync(Guid id);
	Task<SupportDiagnosticsDto> ReadAsync(Guid id);
}

public sealed record SupportRequestInput(Guid SchoolId, Guid CaseId);
public sealed record SupportRequestDto(Guid OperatorId, string Ticket);
public sealed record SupportDiagnosticsDto(bool SetupCompleted, bool AcademicStructureReady, DateTime ExpiresAtUtc);

public sealed class SupportApprovalInput
{
	public Guid CaseId { get; set; }
	public Guid OperatorId { get; set; }
	[Required, StringLength(4096), DisableAuditing]
	public string Ticket { get; set; } = string.Empty;
}

public sealed record SupportGrantDto(Guid Id, Guid SchoolId, Guid CaseId, Guid OperatorId, DateTime ApprovedAtUtc,
	DateTime ExpiresAtUtc, DateTime? RevokedAtUtc, int ReadCount);
