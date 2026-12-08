using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using Shouldly;
using Volo.Abp.Content;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileAcademicAppService_Tests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Lecture_notes_only_expose_explicitly_shared_evidence_in_the_current_division(bool parent) =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var f = await Seed(tenantId, parent);
            using var identity = SignIn(f.User.Id);
            var date = DateTime.UtcNow;
            var plan = new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, Guid.NewGuid(), f.Enrollment.StandardId!.Value,
                f.Enrollment.DivisionId!.Value, f.SubjectId, f.ChapterId, date, "Fractions", 50);
            plan.Approve(f.User.Id, null);
            await Insert(plan);
            var diary = new TeacherDiary(Guid.NewGuid(), tenantId, plan.Id, plan.TeacherId, date);
            diary.Submit();
            await Insert(diary);

            var service = GetRequiredService<IMobileLectureNoteAppService>();
            var input = new MobileListInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, PageSize = 1 };
            (await service.GetListAsync(f.SubjectId, input)).TotalCount.ShouldBe(0);
            await Should.ThrowAsync<EntityNotFoundException>(() => service.GetAsync(diary.Id, input));

            var store = GetRequiredService<LectureNoteEvidenceStore>();
            var pdf = "%PDF-1.4\nSynthetic test material"u8.ToArray();
            using var source = new RemoteStreamContent(new MemoryStream(pdf), "worksheet.pdf", "application/pdf");
            var selected = await store.UploadAsync(tenantId, diary.Id, Guid.NewGuid(), source, "Worksheet", "Worked example");
            var unshared = selected with { Id = Guid.NewGuid() };
            diary.SaveEvidence(LectureNoteEvidenceStore.Serialize([selected, unshared]));
            diary.ShareLectureNote("Adding fractions", "Find a common denominator.", LectureNoteEvidenceStore.Serialize([selected]),
                1, f.User.Id, date);
            var repository = GetRequiredService<IRepository<TeacherDiary, Guid>>();
            await repository.UpdateAsync(diary, true);

            var page = await service.GetListAsync(f.SubjectId, input);
            page.TotalCount.ShouldBe(1);
            page.Items[0].Title.ShouldBe("Adding fractions");
            page.Items[0].Chapter.ShouldBe("Fractions");
            var detail = await service.GetAsync(diary.Id, input);
            detail.Summary.ShouldBe("Find a common denominator.");
            detail.Materials.Single().Id.ShouldBe(selected.Id);
            (await service.GetFileAsync(diary.Id, selected.Id, input)).Content.ShouldBe(pdf);
            await Should.ThrowAsync<EntityNotFoundException>(() => service.GetFileAsync(diary.Id, unshared.Id, input));

            var otherPlan = new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, plan.TeacherId, plan.StandardId,
                Guid.NewGuid(), f.SubjectId, f.ChapterId, date, "Other division", 50);
            otherPlan.Approve(f.User.Id, null);
            await Insert(otherPlan);
            var otherDiary = new TeacherDiary(Guid.NewGuid(), tenantId, otherPlan.Id, plan.TeacherId, date);
            otherDiary.ShareLectureNote("Hidden", "Hidden summary", "[]", 0, f.User.Id, date);
            await Insert(otherDiary);
            (await service.GetListAsync(f.SubjectId, input)).TotalCount.ShouldBe(1);
            await Should.ThrowAsync<EntityNotFoundException>(() => service.GetAsync(otherDiary.Id, input));

            diary.WithdrawLectureNote();
            await repository.UpdateAsync(diary, true);
            (await service.GetListAsync(f.SubjectId, input)).TotalCount.ShouldBe(0);
            await Should.ThrowAsync<EntityNotFoundException>(() => service.GetFileAsync(diary.Id, selected.Id, input));
        });
}
