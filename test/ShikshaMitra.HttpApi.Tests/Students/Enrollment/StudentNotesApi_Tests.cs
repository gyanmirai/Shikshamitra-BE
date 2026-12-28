using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students.Enrollment;
using ShikshaMitra.Students.Enrollments.Notes;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.Enrollments;

/// <summary>
/// Covers retained historical Student Notes operations via their internal owner
/// and verifies that the retired enrollment routes are unavailable.
/// </summary>
[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Students)]
public class StudentNotesApi_Tests : ShikshaMitraApiTestBase
{
    private const string BaseUrl = "/api/student/enrollment";
    public StudentNotesApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Retired_Student_Notes_Routes_Are_Unavailable()
    {
        var studentId = await CreateStudentAsync("NoteRetired");
        var noteId = Guid.NewGuid();
        var dto = NewNote("Retired route payload");
        (await Client.GetAsync($"{BaseUrl}/{studentId}/notes")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.PostAsJsonAsync($"{BaseUrl}/{studentId}/notes", dto, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.PutAsJsonAsync($"{BaseUrl}/notes/{noteId}", dto, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.DeleteAsync($"{BaseUrl}/notes/{noteId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Get_Notes_After_Create()
    {
        var studentId = await CreateStudentAsync("NoteGetAfterCreate");
        await CreateNoteAsync(studentId, NewNote("Followup done. Parents want more info."));
        (await ReadNotesAsync(studentId)).ShouldContain(n => n.Note == "Followup done. Parents want more info.");
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Update_Note()
    {
        var studentId = await CreateStudentAsync("NoteUpd");
        await CreateNoteAsync(studentId, NewNote("Original note text."));
        var note = (await ReadNotesAsync(studentId)).ShouldHaveSingleItem();
        var updated = NewNote("Updated note text.", NoteStatusEnum.Interested, 10);
        await WithNotesAsync(async service => { await service.UpdateAsync(note.Id, updated); return true; });
        var result = (await ReadNotesAsync(studentId)).ShouldHaveSingleItem();
        result.Id.ShouldBe(note.Id);
        result.Note.ShouldBe(updated.Note);
        result.Status.ShouldBe(updated.Status);
        result.NextReminderDate.ShouldBe(updated.NextReminderDate, TimeSpan.FromSeconds(1));
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Delete_Note()
    {
        var studentId = await CreateStudentAsync("NoteDel");
        await CreateNoteAsync(studentId, NewNote("Note to be deleted."));
        var note = (await ReadNotesAsync(studentId)).ShouldHaveSingleItem();
        await WithNotesAsync(async service => { await service.DeleteAsync(note.Id); return true; });
        (await ReadNotesAsync(studentId)).ShouldBeEmpty();
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Return_Empty_List_For_Student_With_No_Notes()
    {
        (await ReadNotesAsync(await CreateStudentAsync("NoteEmpty"))).ShouldBeEmpty();
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Persist_Note_Status()
    {
        var studentId = await CreateStudentAsync("NoteStatus");
        await CreateNoteAsync(studentId, NewNote("Checking status persistence.", NoteStatusEnum.NotInterested));
        (await ReadNotesAsync(studentId)).ShouldHaveSingleItem().Status.ShouldBe(NoteStatusEnum.NotInterested);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Extended)]
    public async Task Should_Create_Multiple_Notes_For_Same_Student()
    {
        var studentId = await CreateStudentAsync("NoteMulti");
        for (var i = 1; i <= 3; i++)
            await CreateNoteAsync(studentId, NewNote($"Counselling session {i} completed."));
        (await ReadNotesAsync(studentId)).Count.ShouldBe(3);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Extended)]
    public async Task Should_Isolate_Notes_Between_Students()
    {
        var id1 = await CreateStudentAsync("NoteIso1");
        var id2 = await CreateStudentAsync("NoteIso2");
        await CreateNoteAsync(id1, NewNote("Note for student one only.", NoteStatusEnum.Interested));
        await CreateNoteAsync(id2, NewNote("Note for student two only.", NoteStatusEnum.NotInterested));
        (await ReadNotesAsync(id1)).ShouldHaveSingleItem().Note.ShouldBe("Note for student one only.");
        (await ReadNotesAsync(id2)).ShouldHaveSingleItem().Note.ShouldBe("Note for student two only.");
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Extended)]
    public async Task Should_Reflect_Updated_Note_Text_After_Put()
    {
        var studentId = await CreateStudentAsync("NoteUpdText");
        await CreateNoteAsync(studentId, NewNote("Before update."));
        var note = (await ReadNotesAsync(studentId)).ShouldHaveSingleItem();
        await WithNotesAsync(async service =>
        {
            await service.UpdateAsync(note.Id, NewNote("After update.", NoteStatusEnum.Interested));
            return true;
        });
        var updated = (await ReadNotesAsync(studentId)).ShouldHaveSingleItem();
        updated.Note.ShouldBe("After update.");
        updated.Status.ShouldBe(NoteStatusEnum.Interested);
    }

    private Task<Guid> CreateStudentAsync(string name) =>
        StudentEnrollmentTestHelper.CreateRegisteredStudentAndGetIdAsync(Factory, name);

    private static CreateUpdateStudentNoteDto NewNote(string note, NoteStatusEnum status = NoteStatusEnum.Pending, int days = 3) => new()
    {
        Note = note,
        NextReminderDate = DateTimeOffset.UtcNow.AddDays(days),
        Status = status
    };

    private Task<bool> CreateNoteAsync(Guid studentId, CreateUpdateStudentNoteDto dto) =>
        WithNotesAsync(async service => { await service.CreateAsync(studentId, dto); return true; });

    private Task<List<StudentNoteDto>> ReadNotesAsync(Guid studentId) =>
        WithNotesAsync(service => service.GetAllAsync(studentId));

    private async Task<T> WithNotesAsync<T>(Func<IStudentNotesAppService, Task<T>> action)
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
        using var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AbpClaimTypes.UserId, TestAuthHandler.TestUserId),
             new Claim(AbpClaimTypes.TenantId, TestAuthHandler.TestTenantId),
             new Claim(AbpClaimTypes.Role, "admin")], "Test")));
        using var work = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
        var result = await action(services.GetRequiredService<IStudentNotesAppService>());
        await work.CompleteAsync();
        return result;
    }
}
