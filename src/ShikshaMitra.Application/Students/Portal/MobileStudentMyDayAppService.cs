using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.Portal;

[Authorize]
[RemoteService(false)]
public class MobileStudentMyDayAppService(
    StudentPortalAccessService portalAccess,
    IRepository<StudentMyDayNote, Guid> notes,
    IRepository<StudentMyDayAcknowledgement, Guid> acknowledgements,
    IIdentityUserRepository users) : ApplicationService, IMobileStudentMyDayAppService
{
    private static readonly HashSet<string> SupportedTaskTypes = ["exam", "event", "timetable"];

    public async Task<MobileStudentMyDayDto> GetAsync(Guid studentId, DateOnly preparationDate)
    {
        var student = await portalAccess.ResolveStudentAsync(studentId);
        var dayNotes = await notes.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == student.Id && x.PreparationDate == preparationDate);
        var dayAcknowledgements = await acknowledgements.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == student.Id && x.PreparationDate == preparationDate);
        return new MobileStudentMyDayDto
        {
            StudentId = student.Id,
            PreparationDate = preparationDate,
            CanAcknowledge = preparationDate == DateOnly.FromDateTime(MobileAcademicContextAppService.SchoolToday),
            Notes = await MapNotesAsync(dayNotes),
            Acknowledgements = dayAcknowledgements.Select(x => new MobileStudentMyDayAcknowledgementDto(x.TaskType, x.TaskId, x.IsAcknowledged)).ToList()
        };
    }

    public async Task<MobileStudentMyDayNoteDto> CreateNoteAsync(Guid studentId, CreateMobileStudentMyDayNoteInput input)
    {
        var student = await portalAccess.ResolveStudentAsync(studentId);
        var text = NormalizeNote(input.Text);
        var note = new StudentMyDayNote(GuidGenerator.Create(), CurrentTenant.Id, student.Id, input.PreparationDate, text, CurrentUser.Id);
        await notes.InsertAsync(note, autoSave: true);
        return (await MapNotesAsync([note])).Single();
    }

    public async Task<MobileStudentMyDayNoteDto> UpdateNoteAsync(Guid studentId, Guid noteId, UpdateMobileStudentMyDayNoteInput input)
    {
        var student = await portalAccess.ResolveStudentAsync(studentId);
        var note = await notes.FindAsync(x => x.TenantId == CurrentTenant.Id && x.Id == noteId && x.StudentId == student.Id)
            ?? throw new EntityNotFoundException(typeof(StudentMyDayNote), noteId);
        note.Update(NormalizeNote(input.Text));
        await notes.UpdateAsync(note, autoSave: true);
        return (await MapNotesAsync([note])).Single();
    }

    public async Task DeleteNoteAsync(Guid studentId, Guid noteId)
    {
        var student = await portalAccess.ResolveStudentAsync(studentId);
        var note = await notes.FindAsync(x => x.TenantId == CurrentTenant.Id && x.Id == noteId && x.StudentId == student.Id)
            ?? throw new EntityNotFoundException(typeof(StudentMyDayNote), noteId);
        await notes.DeleteAsync(note, autoSave: true);
    }

    public async Task<MobileStudentMyDayAcknowledgementDto> SetAcknowledgementAsync(Guid studentId, SetMobileStudentMyDayAcknowledgementInput input)
    {
        var student = await portalAccess.ResolveStudentAsync(studentId);
        var today = DateOnly.FromDateTime(MobileAcademicContextAppService.SchoolToday);
        if (input.PreparationDate != today)
            throw MobileAcademicContextAppService.Invalid("Acknowledgements are available only for the current school date.");
        var taskType = input.TaskType.Trim().ToLowerInvariant();
        var taskId = input.TaskId.Trim();
        if (!SupportedTaskTypes.Contains(taskType) || taskId.Length == 0)
            throw MobileAcademicContextAppService.Invalid("Choose a valid My Day task.");

        var saved = await acknowledgements.FindAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == student.Id &&
            x.PreparationDate == input.PreparationDate && x.TaskType == taskType && x.TaskId == taskId);
        if (saved == null)
        {
            saved = new StudentMyDayAcknowledgement(GuidGenerator.Create(), CurrentTenant.Id, student.Id,
                input.PreparationDate, taskType, taskId, input.IsAcknowledged);
            await acknowledgements.InsertAsync(saved, autoSave: true);
        }
        else
        {
            saved.SetAcknowledged(input.IsAcknowledged);
            await acknowledgements.UpdateAsync(saved, autoSave: true);
        }
        return new(taskType, taskId, saved.IsAcknowledged);
    }

    private async Task<List<MobileStudentMyDayNoteDto>> MapNotesAsync(IReadOnlyCollection<StudentMyDayNote> source)
    {
        var creatorIds = source.Where(x => x.CreatorId.HasValue).Select(x => x.CreatorId!.Value).Distinct().ToArray();
        var userNames = creatorIds.Length == 0 ? new Dictionary<Guid, string>() :
            (await users.GetListByIdsAsync(creatorIds)).ToDictionary(x => x.Id, x =>
                string.IsNullOrWhiteSpace(x.Name) && string.IsNullOrWhiteSpace(x.Surname)
                    ? x.UserName ?? ""
                    : $"{x.Name} {x.Surname}".Trim());
        return source.OrderBy(x => x.CreationTime).Select(x => new MobileStudentMyDayNoteDto
        {
            Id = x.Id,
            PreparationDate = x.PreparationDate,
            Text = x.Text,
            CreatorId = x.CreatorId,
            CreatorName = x.CreatorId.HasValue ? userNames.GetValueOrDefault(x.CreatorId.Value) : null,
            CreationTime = x.CreationTime,
            LastModificationTime = x.LastModificationTime ?? x.CreationTime
        }).ToList();
    }

    private static string NormalizeNote(string value)
    {
        var text = value.Trim();
        if (text.Length is < 1 or > 500)
            throw MobileAcademicContextAppService.Invalid("A note must contain between 1 and 500 characters.");
        return text;
    }
}
