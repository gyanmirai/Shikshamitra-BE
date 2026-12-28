using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.Academic.Timetable.Timetables;
using Shouldly;
using Volo.Abp.Content;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;
using TimetableEntity = ShikshaMitra.Academic.Timetable.Timetables.Timetable;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileAcademicAppService_Tests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Submitted_diary_notes_expose_saved_summary_and_all_evidence_in_the_current_division(bool parent) =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var f = await Seed(tenantId, parent);
            using var identity = SignIn(f.User.Id);
            var date = DateTime.UtcNow;
            var teacher = await TeacherEmployeeAsync();
            var plan = new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, teacher.Id, f.Enrollment.StandardId!.Value,
                f.Enrollment.DivisionId!.Value, f.SubjectId, f.ChapterId, date, "Fractions", 50);
            plan.Approve(f.User.Id, null);
            await Insert(plan);
            var diary = new TeacherDiary(Guid.NewGuid(), tenantId, plan.Id, plan.TeacherId, date);
            diary.Update(date, true, "Adding fractions", "Find a common denominator.", 50,
                null, null, null, null, false, null, null, null, null, null, null, null, null, null, false, null, null);
            await Insert(diary);

            var service = GetRequiredService<IMobileLectureNoteAppService>();
            var input = new MobileListInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, PageSize = 1 };
            (await service.GetListAsync(f.SubjectId, input)).TotalCount.ShouldBe(0);
            await Should.ThrowAsync<EntityNotFoundException>(() => service.GetAsync(diary.Id, input));

            var store = GetRequiredService<LectureNoteEvidenceStore>();
            var pdf = "%PDF-1.4\nSynthetic test material"u8.ToArray();
            using var source = new RemoteStreamContent(new MemoryStream(pdf), "worksheet.pdf", "application/pdf");
            using var secondSource = new RemoteStreamContent(new MemoryStream(pdf), "practice.pdf", "application/pdf");
            var worksheet = await store.UploadAsync(tenantId, diary.Id, Guid.NewGuid(), source, "Worksheet", "Worked example");
            var practice = await store.UploadAsync(tenantId, diary.Id, Guid.NewGuid(), secondSource, "Worksheet", null);
            diary.SaveEvidence(LectureNoteEvidenceStore.Serialize([worksheet, practice]));
            diary.Submit();
            var repository = GetRequiredService<IRepository<TeacherDiary, Guid>>();
            await repository.UpdateAsync(diary, true);

            var page = await service.GetListAsync(f.SubjectId, input);
            page.TotalCount.ShouldBe(1);
            page.Items[0].Title.ShouldBe("Adding fractions");
            page.Items[0].Chapter.ShouldBe("Fractions");
            page.Items[0].MaterialCount.ShouldBe(2);
            var detail = await service.GetAsync(diary.Id, input);
            detail.TeacherName.ShouldBe("Meera Teacher");
            detail.Summary.ShouldBe("Find a common denominator.");
            detail.Materials.Select(x => x.Id).ToArray().ShouldBe(new[] { worksheet.Id, practice.Id });
            (await service.GetFileAsync(diary.Id, worksheet.Id, input)).Content.ShouldBe(pdf);
            (await service.GetFileAsync(diary.Id, practice.Id, input)).Content.ShouldBe(pdf);
            await Should.ThrowAsync<EntityNotFoundException>(() => service.GetFileAsync(diary.Id, Guid.NewGuid(), input));

            var otherPlan = new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, plan.TeacherId, plan.StandardId,
                Guid.NewGuid(), f.SubjectId, f.ChapterId, date, "Other division", 50);
            otherPlan.Approve(f.User.Id, null);
            await Insert(otherPlan);
            var otherDiary = new TeacherDiary(Guid.NewGuid(), tenantId, otherPlan.Id, plan.TeacherId, date);
            otherDiary.SaveEvidence(LectureNoteEvidenceStore.Serialize([worksheet]));
            otherDiary.Submit();
            await Insert(otherDiary);
            (await service.GetListAsync(f.SubjectId, input)).TotalCount.ShouldBe(1);
            await Should.ThrowAsync<EntityNotFoundException>(() => service.GetAsync(otherDiary.Id, input));

            await Should.ThrowAsync<EntityNotFoundException>(() => service.GetFileAsync(otherDiary.Id, worksheet.Id, input));
        });

    [Fact]
    public Task Lecture_note_period_teacher_comes_from_timetable_without_diary_content() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var f = await Seed(tenantId, true);
        using var identity = SignIn(f.User.Id);
        var teacher = await TeacherEmployeeAsync();
        var date = DateOnly.FromDateTime(MobileAcademicContextAppService.SchoolToday);
        var schedule = new TimetableEntity(Guid.NewGuid(), tenantId, f.Enrollment.StandardId!.Value, f.Enrollment.DivisionId!.Value);
        var slot = new TimetableSlot(Guid.NewGuid(), schedule.Id, EffectiveTimetableDay.Weekday(date), 1, new(12, 0), new(12, 45), SlotType.Period);
        var subject = new TimetableSlotSubject(Guid.NewGuid(), slot.Id, f.SubjectId, teacher.Id);
        slot.AddSubject(subject);
        schedule.AddSlot(slot);
        schedule.Publish();
        await Insert(schedule);

        var input = new MobileListInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, Date = date };
        var service = GetRequiredService<IMobileLectureNoteAppService>();
        var row = (await service.GetListByDateAsync(input)).Items.Single();
        row.HasContent.ShouldBeFalse();
        row.DiaryId.ShouldBeNull();
        row.TeacherName.ShouldBe("Meera Teacher");

        var duty = new SubstitutionRequest(Guid.NewGuid(), tenantId, date.ToDateTime(TimeOnly.MinValue), "1", slot.StartTime, slot.EndTime,
            "Class 8", "A", "Mathematics", "Meera Teacher", "Room", "Cover", SubstitutionPriority.Normal,
            SubstitutionSource.Manual, true, academicYearId: f.Year.Id, standardId: schedule.StandardId, divisionId: schedule.DivisionId,
            timetableId: schedule.Id, timetableSlotId: slot.Id, timetableSlotSubjectId: subject.Id, subjectId: subject.SubjectId, originalTeacherId: teacher.Id);
        duty.Assign(Guid.NewGuid(), "Substitute Teacher", null, null, null, "Low", SubstitutionConflictStatus.Clear, null, false);
        await Insert(duty);
        (await service.GetListByDateAsync(input)).Items.Single().TeacherName.ShouldBe("Meera Teacher");

        duty.Acknowledge(null);
        var repository = GetRequiredService<IRepository<SubstitutionRequest, Guid>>();
        await repository.UpdateAsync(duty, true);
        row = (await service.GetListByDateAsync(input)).Items.Single();
        row.HasContent.ShouldBeFalse();
        row.DiaryId.ShouldBeNull();
        row.TeacherName.ShouldBe("Substitute Teacher");

        duty.Cancel(null);
        await repository.UpdateAsync(duty, true);
        (await service.GetListByDateAsync(input)).Items.Single().TeacherName.ShouldBe("Meera Teacher");
    });

    [Fact]
    public Task Lecture_note_teacher_uses_only_confirmed_full_period_replacement() => WithUnitOfWorkAsync(async () =>
    {
        var tenantId = Guid.NewGuid();
        using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
        var f = await Seed(tenantId, true);
        using var identity = SignIn(f.User.Id);
        var teacher = await TeacherEmployeeAsync();
        var date = DateTime.UtcNow;
        var localDate = DateOnly.FromDateTime(LessonPlanCalendarDate.FromStoredInstant(date));
        var schedule = new TimetableEntity(Guid.NewGuid(), tenantId, f.Enrollment.StandardId!.Value, f.Enrollment.DivisionId!.Value);
        var slot = new TimetableSlot(Guid.NewGuid(), schedule.Id, EffectiveTimetableDay.Weekday(localDate), 1, new(12, 0), new(12, 45), SlotType.Period);
        var subject = new TimetableSlotSubject(Guid.NewGuid(), slot.Id, f.SubjectId, teacher.Id);
        slot.AddSubject(subject);
        schedule.AddSlot(slot);
        schedule.Publish();
        await Insert(schedule);
        var plan = new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, teacher.Id, schedule.StandardId,
            schedule.DivisionId, f.SubjectId, f.ChapterId, date, "Fractions", 50, slot.Id);
        plan.Approve(f.User.Id, null);
        await Insert(plan);
        var diary = new TeacherDiary(Guid.NewGuid(), tenantId, plan.Id, teacher.Id, date);
        diary.Update(date, true, "Fractions", "Find a common denominator.", 50,
            null, null, null, null, false, null, null, null, null, null, null, null, null, null, false, null, null);
        diary.Submit();
        await Insert(diary);
        var input = new MobileAcademicInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id };
        var service = GetRequiredService<IMobileLectureNoteAppService>();
        (await service.GetAsync(diary.Id, input)).TeacherName.ShouldBe("Meera Teacher");

        var duty = new SubstitutionRequest(Guid.NewGuid(), tenantId, localDate.ToDateTime(TimeOnly.MinValue), "1", slot.StartTime, slot.EndTime,
            "Class 8", "A", "Mathematics", "Meera Teacher", "Room", "Cover", SubstitutionPriority.Normal,
            SubstitutionSource.Manual, true, academicYearId: f.Year.Id, standardId: schedule.StandardId, divisionId: schedule.DivisionId,
            timetableId: schedule.Id, timetableSlotId: slot.Id, timetableSlotSubjectId: subject.Id, subjectId: subject.SubjectId, originalTeacherId: teacher.Id);
        duty.Assign(Guid.NewGuid(), "Substitute Teacher", null, null, null, "Low", SubstitutionConflictStatus.Clear, null, false);
        await Insert(duty);
        (await service.GetAsync(diary.Id, input)).TeacherName.ShouldBe("Meera Teacher");
        duty.Acknowledge(null);
        await GetRequiredService<IRepository<SubstitutionRequest, Guid>>().UpdateAsync(duty, true);
        (await service.GetAsync(diary.Id, input)).TeacherName.ShouldBe("Substitute Teacher");
        duty.Cancel(null);
        await GetRequiredService<IRepository<SubstitutionRequest, Guid>>().UpdateAsync(duty, true);
        (await service.GetAsync(diary.Id, input)).TeacherName.ShouldBe("Meera Teacher");

        var partial = new SubstitutionRequest(Guid.NewGuid(), tenantId, localDate.ToDateTime(TimeOnly.MinValue), "1", slot.StartTime, new TimeOnly(12, 15),
            "Class 8", "A", "Mathematics", "Meera Teacher", "Room", "Cover", SubstitutionPriority.Normal,
            SubstitutionSource.Manual, false, academicYearId: f.Year.Id, standardId: schedule.StandardId, divisionId: schedule.DivisionId,
            timetableId: schedule.Id, timetableSlotId: slot.Id, timetableSlotSubjectId: subject.Id, subjectId: subject.SubjectId, originalTeacherId: teacher.Id);
        partial.Assign(Guid.NewGuid(), "Partial Replacement", null, null, null, "Low", SubstitutionConflictStatus.Clear, null, false);
        await Insert(partial);
        (await service.GetAsync(diary.Id, input)).TeacherName.ShouldBe("Meera Teacher");

        var otherPlan = new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, Guid.NewGuid(), schedule.StandardId,
            schedule.DivisionId, f.SubjectId, f.ChapterId, date, "Other topic", 50);
        otherPlan.Approve(f.User.Id, null);
        await Insert(otherPlan);
        var otherDiary = new TeacherDiary(Guid.NewGuid(), tenantId, otherPlan.Id, otherPlan.TeacherId, date);
        otherDiary.Update(date, true, "Other topic", "Reviewed the topic.", 50,
            null, null, null, null, false, null, null, null, null, null, null, null, null, null, false, null, null);
        otherDiary.Submit();
        await Insert(otherDiary);
        (await service.GetAsync(otherDiary.Id, input)).TeacherName.ShouldBeNull();
    });
}
