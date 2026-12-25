using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Academic.Examination.Settings;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Academic.Examination.Results;

public partial class ExamResultAppService_ElectiveSubjects_Tests
{
    [Fact]
    public Task Report_card_blocks_a_released_correction_that_changes_the_result_without_changing_the_total() => WithUnitOfWorkAsync(async () =>
    {
        using var tenant = _currentTenant.Change(TestTenantId);
        await EnsureReadQueryActorAsync();
        var fixture = await CreateElectiveExamAsync(englishMarks: 74, computerScienceMarks: 40, computerScienceAbsent: false);
        var maths = await _subjectRepository.InsertAsync(new Subject(Guid.NewGuid(), TestTenantId, "Mathematics", "#123456",
            fixture.ComputerScience.EducationMediumId), autoSave: true);
        fixture.Exam.AddSubject(new ExamSubject(Guid.NewGuid(), fixture.Exam.Id, maths.Id,
            DateTime.Today, DateTime.Today.AddHours(9), DateTime.Today.AddHours(11), 100, 33));
        await _examRepository.UpdateAsync(fixture.Exam, autoSave: true);
        await AddPublishedMarkAsync(fixture.Exam.Id, fixture.Division.Id, fixture.ComputerScienceStudent.Id, maths.Id, 60, isAbsent: false);
        await AddPublishedMarkAsync(fixture.Exam.Id, fixture.Division.Id, fixture.EnglishStudent.Id, maths.Id, 80, isAbsent: false);
        await AddPublishedWorkflowStateAsync(fixture.Exam.Id, fixture.Division.Id, maths.Id);

        var input = new ReportCardPilotInput { ExamId = fixture.Exam.Id, DivisionId = fixture.Division.Id, StudentId = fixture.ComputerScienceStudent.Id };
        var header = await _resultAppService.GenerateAsync(new() { ExamId = input.ExamId, DivisionId = input.DivisionId });
        await _resultAppService.PublishAsync(new() { ResultHeaderId = header.Id });
        (await _resultAppService.PreviewReportCardAsync(input)).CanPublish.ShouldBeTrue();

        var marks = await _markRepository.GetListAsync(mark => mark.ExamId == input.ExamId && mark.StudentId == input.StudentId);
        marks.Single(mark => mark.SubjectId == fixture.ComputerScience.Id).Update(20, false, null);
        marks.Single(mark => mark.SubjectId == maths.Id).Update(80, false, null);
        await _markRepository.UpdateManyAsync(marks, autoSave: true);

        var corrected = await _resultAppService.PreviewReportCardAsync(input);
        corrected.Card.Rows.Sum(row => row.Obtained).ShouldBe(corrected.Card.ObtainedMarks);
        corrected.Card.Rows.Single(row => row.SubjectId == fixture.ComputerScience.Id).Status.ShouldBe("Fail");
        corrected.Blockers.ShouldContain(item => item.Contains("grading rules", StringComparison.Ordinal));
        corrected.CanPublish.ShouldBeFalse();
    });

    [Fact]
    public async Task Report_card_demo_reconciles_composite_papers_and_uses_synthetic_data()
    {
        var demo = await _resultAppService.GetReportCardDemoAsync();
        demo.CanPublish.ShouldBeFalse();
        demo.PreviewToken.ShouldBeNull();
        demo.Card.SchoolName.ShouldBe("ShikshaMitra Demo School");
        var science = demo.Card.Rows.Single(row => row.Subject == "Science");
        science.Components.ShouldBe(["Physics", "Chemistry", "Biology"]);
        science.Obtained.ShouldBe(78);
        science.Maximum.ShouldBe(100);
        demo.Card.Rows.Sum(row => row.Obtained ?? 0).ShouldBe(demo.Card.ObtainedMarks);
        demo.Card.Rows.Sum(row => row.Maximum).ShouldBe(demo.Card.TotalMarks);
        demo.Card.Percentage.ShouldBe(82);
    }

    [Fact]
    public Task Report_card_publication_uses_the_reviewed_preview_and_stays_frozen() => WithUnitOfWorkAsync(async () =>
    {
        using var tenant = _currentTenant.Change(TestTenantId);
        await EnsureReadQueryActorAsync();
        var fixture = await CreateElectiveExamAsync(englishMarks: 74, computerScienceMarks: 88, computerScienceAbsent: false);
        var input = new ReportCardPilotInput
        {
            ExamId = fixture.Exam.Id,
            DivisionId = fixture.Division.Id,
            StudentId = fixture.ComputerScienceStudent.Id,
            Remarks = "Keep practising problem solving."
        };
        var result = await _resultAppService.GenerateAsync(new() { ExamId = input.ExamId, DivisionId = input.DivisionId });
        (await _resultAppService.PreviewReportCardAsync(input)).CanPublish.ShouldBeFalse();
        await _resultAppService.PublishAsync(new() { ResultHeaderId = result.Id });
        var preview = await _resultAppService.PreviewReportCardAsync(input);
        preview.CanPublish.ShouldBeTrue();
        var publish = new PublishReportCardPilotInput
        {
            ExamId = input.ExamId, DivisionId = input.DivisionId, StudentId = input.StudentId,
            Remarks = "Unreviewed remarks", PreviewToken = preview.PreviewToken!
        };
        await Should.ThrowAsync<AbpDbConcurrencyException>(() => _resultAppService.PublishReportCardAsync(publish));
        publish.Remarks = input.Remarks;
        var published = await _resultAppService.PublishReportCardAsync(publish);
        published.PublishedAt.ShouldNotBeNull();
        published.Card.Remarks.ShouldBe(input.Remarks);
        published.CanPublish.ShouldBeFalse();
        (await _resultAppService.PublishReportCardAsync(publish)).PublishedAt.ShouldBe(published.PublishedAt);

        var template = new ReportCardTemplate(Guid.NewGuid(), TestTenantId, fixture.Exam.StandardId);
        var catalogue = new Dictionary<Guid, string>();
        template.SaveDraft([], catalogue);
        await GetRequiredService<IRepository<ReportCardTemplate, Guid>>().InsertAsync(template, autoSave: true);
        await ActivateCardTemplateAsync(template, null, catalogue);

        fixture.ComputerScience.SetName("Renamed after publication");
        await _subjectRepository.UpdateAsync(fixture.ComputerScience, autoSave: true);
        input.Remarks = "Edited after publication";
        var stored = await _resultAppService.PreviewReportCardAsync(input);
        stored.Card.Rows.Single().Subject.ShouldBe(published.Card.Rows.Single().Subject);
        stored.Card.Remarks.ShouldBe(published.Card.Remarks);
        stored.Card.TemplateRevisionId.ShouldBeNull();
        ReportCardPilotBuilder.Serialize(stored.Card).ShouldBe(ReportCardPilotBuilder.Serialize(published.Card));
        stored.PreviewToken.ShouldBeNull();

        var otherMark = await _markRepository.GetAsync(mark => mark.ExamId == input.ExamId && mark.StudentId == fixture.EnglishStudent.Id);
        input.StudentId = fixture.EnglishStudent.Id;
        otherMark.UpdateAttendance(ExamAttendanceStatus.MedicalLeave);
        await _markRepository.UpdateAsync(otherMark, autoSave: true);
        var medical = await _resultAppService.PreviewReportCardAsync(input);
        medical.Card.Rows.Single().Status.ShouldBe("Medical leave");
        medical.CanPublish.ShouldBeFalse();
        otherMark.UpdateAttendance(ExamAttendanceStatus.Exempted);
        await _markRepository.UpdateAsync(otherMark, autoSave: true);
        (await _resultAppService.PreviewReportCardAsync(input)).Card.Rows.Single().Status.ShouldBe("Exempted");
    });
}
