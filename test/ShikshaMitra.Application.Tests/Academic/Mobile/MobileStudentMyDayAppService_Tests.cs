using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Portal;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Validation;
using Xunit;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileAcademicAppService_Tests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task My_day_notes_are_student_scoped_and_shared_with_parent(bool parent) => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId, parent);
        using var identity = SignIn(fixture.User.Id);
        var service = GetRequiredService<IMobileStudentMyDayAppService>();
        var today = DateOnly.FromDateTime(MobileAcademicContextAppService.SchoolToday);
        var past = today.AddDays(-1);
        var future = today.AddDays(1);

        var pastNote = await service.CreateNoteAsync(fixture.Student.Id, new()
        {
            PreparationDate = past,
            Text = "Bring drawing paper",
        });
        var futureNote = await service.CreateNoteAsync(fixture.Student.Id, new()
        {
            PreparationDate = future,
            Text = "Bring colors",
        });

        pastNote.CreatorId.ShouldBe(fixture.User.Id);
        pastNote.CreatorName.ShouldBe(fixture.User.UserName);
        pastNote.PreparationDate.ShouldBe(past);
        (await service.GetAsync(fixture.Student.Id, past)).Notes.Single().Text.ShouldBe("Bring drawing paper");
        var edited = await service.UpdateNoteAsync(fixture.Student.Id, futureNote.Id, new()
        {
            Text = "Bring colors and brushes",
        });
        edited.Text.ShouldBe("Bring colors and brushes");
        await service.DeleteNoteAsync(fixture.Student.Id, pastNote.Id);
        (await service.GetAsync(fixture.Student.Id, past)).Notes.ShouldBeEmpty();
        (await service.GetAsync(fixture.Student.Id, future)).Notes.Single().Id.ShouldBe(futureNote.Id);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task My_day_acknowledgements_are_today_only_and_upsert_by_task(bool parent) => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId, parent);
        using var identity = SignIn(fixture.User.Id);
        var service = GetRequiredService<IMobileStudentMyDayAppService>();
        var today = DateOnly.FromDateTime(MobileAcademicContextAppService.SchoolToday);

        (await service.GetAsync(fixture.Student.Id, today)).CanAcknowledge.ShouldBeTrue();
        var first = await service.SetAcknowledgementAsync(fixture.Student.Id, new()
        {
            PreparationDate = today,
            TaskType = "event",
            TaskId = "event-123",
            IsAcknowledged = true,
        });
        first.IsAcknowledged.ShouldBeTrue();
        (await service.SetAcknowledgementAsync(fixture.Student.Id, new()
        {
            PreparationDate = today,
            TaskType = "event",
            TaskId = "event-123",
            IsAcknowledged = false,
        })).IsAcknowledged.ShouldBeFalse();

        var snapshot = await service.GetAsync(fixture.Student.Id, today);
        snapshot.Acknowledgements.Count.ShouldBe(1);
        snapshot.Acknowledgements.Single().IsAcknowledged.ShouldBeFalse();
        (await service.GetAsync(fixture.Student.Id, today.AddDays(-1))).CanAcknowledge.ShouldBeFalse();
        (await service.GetAsync(fixture.Student.Id, today.AddDays(1))).CanAcknowledge.ShouldBeFalse();
    });

    [Fact]
    public Task My_day_acknowledgements_reject_non_today_dates_and_unknown_task_types() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId, parent: false);
        using var identity = SignIn(fixture.User.Id);
        var service = GetRequiredService<IMobileStudentMyDayAppService>();
        var today = DateOnly.FromDateTime(MobileAcademicContextAppService.SchoolToday);

        foreach (var date in new[] { today.AddDays(-1), today.AddDays(1) })
            await Should.ThrowAsync<BusinessException>(() => service.SetAcknowledgementAsync(fixture.Student.Id, new()
            {
                PreparationDate = date,
                TaskType = "exam",
                TaskId = "exam-123",
                IsAcknowledged = true,
            }));

        await Should.ThrowAsync<BusinessException>(() => service.SetAcknowledgementAsync(fixture.Student.Id, new()
        {
            PreparationDate = today,
            TaskType = "homework",
            TaskId = "homework-123",
            IsAcknowledged = true,
        }));
    });

    [Fact]
    public Task My_day_rejects_unlinked_students_and_invalid_note_text() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var fixture = await Seed(tenantId, parent: false);
        using var identity = SignIn(fixture.User.Id);
        var service = GetRequiredService<IMobileStudentMyDayAppService>();
        var today = DateOnly.FromDateTime(MobileAcademicContextAppService.SchoolToday);

        await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetAsync(Guid.NewGuid(), today));
        await Should.ThrowAsync<AbpValidationException>(() => service.CreateNoteAsync(fixture.Student.Id, new()
        {
            PreparationDate = today.AddDays(2),
            Text = "   ",
        }));
        await Should.ThrowAsync<AbpValidationException>(() => service.CreateNoteAsync(fixture.Student.Id, new()
        {
            PreparationDate = today.AddDays(2),
            Text = new string('x', 501),
        }));
    });
}
