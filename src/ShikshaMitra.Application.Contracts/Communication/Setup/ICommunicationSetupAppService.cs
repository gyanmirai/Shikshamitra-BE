using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Application.Contracts.Communication.Setup;

public interface ICommunicationSetupAppService : IApplicationService
{
    Task<CommunicationSetupStateDto> GetAsync(Guid academicYearId);
    Task<CommunicationSetupStateDto> SaveAsync(Guid academicYearId, CommunicationSetupProgressInput input);
}

public class CommunicationSetupProgressInput
{
    [Required, StringLength(64)] public string ConcurrencyStamp { get; set; } = "";
    [Required, StringLength(32)] public string CurrentKey { get; set; } = "";
    [Required, MaxLength(5)] public string[] DeferredKeys { get; set; } = [];
    public bool FinishReview { get; set; }
}

public record CommunicationSetupCheckDto(string Key, bool Configured);

public class CommunicationSetupStateDto
{
    public Guid AcademicYearId { get; set; }
    public string ConcurrencyStamp { get; set; } = "";
    public string? CurrentKey { get; set; }
    public string[] DeferredKeys { get; set; } = [];
    public DateTime? ReviewedAt { get; set; }
    public CommunicationSetupCheckDto[] Checks { get; set; } = [];
}
