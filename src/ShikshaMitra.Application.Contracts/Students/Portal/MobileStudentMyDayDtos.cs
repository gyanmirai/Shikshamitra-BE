using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Portal;

public class MobileStudentMyDayDto
{
    public Guid StudentId { get; set; }
    public DateOnly PreparationDate { get; set; }
    public bool CanAcknowledge { get; set; }
    public List<MobileStudentMyDayNoteDto> Notes { get; set; } = [];
    public List<MobileStudentMyDayAcknowledgementDto> Acknowledgements { get; set; } = [];
}

public class MobileStudentMyDayNoteDto
{
    public Guid Id { get; set; }
    public DateOnly PreparationDate { get; set; }
    public string Text { get; set; } = "";
    public Guid? CreatorId { get; set; }
    public string? CreatorName { get; set; }
    public bool IsAcknowledged { get; set; }
    public DateTime CreationTime { get; set; }
    public DateTime LastModificationTime { get; set; }
}

public record MobileStudentMyDayAcknowledgementDto(string TaskType, string TaskId, bool IsAcknowledged);

public class CreateMobileStudentMyDayNoteInput
{
    public DateOnly PreparationDate { get; set; }
    [Required, StringLength(500, MinimumLength = 1)] public string Text { get; set; } = "";
}

public class UpdateMobileStudentMyDayNoteInput
{
    [Required, StringLength(500, MinimumLength = 1)] public string Text { get; set; } = "";
}

public class SetMobileStudentMyDayAcknowledgementInput
{
    public DateOnly PreparationDate { get; set; }
    [Required, StringLength(24)] public string TaskType { get; set; } = "";
    [Required, StringLength(64)] public string TaskId { get; set; } = "";
    public bool IsAcknowledged { get; set; }
}

public interface IMobileStudentMyDayAppService : IApplicationService
{
    Task<MobileStudentMyDayDto> GetAsync(Guid studentId, DateOnly preparationDate);
    Task<MobileStudentMyDayNoteDto> CreateNoteAsync(Guid studentId, CreateMobileStudentMyDayNoteInput input);
    Task<MobileStudentMyDayNoteDto> UpdateNoteAsync(Guid studentId, Guid noteId, UpdateMobileStudentMyDayNoteInput input);
    Task DeleteNoteAsync(Guid studentId, Guid noteId);
    Task<MobileStudentMyDayAcknowledgementDto> SetAcknowledgementAsync(Guid studentId, SetMobileStudentMyDayAcknowledgementInput input);
}
