using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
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
	public Task Report_card_templates_apply_to_unpublished_cards_and_freeze_the_reviewed_revision() => WithUnitOfWorkAsync(async () =>
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		var fixture = await CreateElectiveExamAsync(74, 88, false);
		var physics = await AddCommonCardPaperAsync(fixture, "Physics", 24, 30);
		var chemistry = await AddCommonCardPaperAsync(fixture, "Chemistry", 28, 35);
		var biology = await AddCommonCardPaperAsync(fixture, "Biology", 26, 35);
		var mathematics = await AddCommonCardPaperAsync(fixture, "Mathematics", 80, 100);
		var history = await AddCommonCardPaperAsync(fixture, "History", 77, 100);
		var scale = new GradingScale(Guid.NewGuid(), TestTenantId, "Term scale", "1e3", physics.EducationMediumId);
		scale.AddGradeRange(Guid.NewGuid(), 0, 329, "Below pass", 0, null, GradeResultStatus.Fail);
		scale.AddGradeRange(Guid.NewGuid(), 330, 780, "Merit", 3, null, GradeResultStatus.Pass);
		scale.AddGradeRange(Guid.NewGuid(), 781, 1000, "Distinction", 4, null, GradeResultStatus.Pass);
		await GetRequiredService<IRepository<GradingScale, Guid>>().InsertAsync(scale, autoSave: true);
		fixture.Exam.UpdateExamDetails(fixture.Exam.ExamName, fixture.Exam.ExamTypeId, fixture.Exam.StandardId, scale.Id);
		await _examRepository.UpdateAsync(fixture.Exam, autoSave: true);
		var header = await _resultAppService.GenerateAsync(new() { ExamId = fixture.Exam.Id, DivisionId = fixture.Division.Id });
		await _resultAppService.PublishAsync(new() { ResultHeaderId = header.Id });
		var unpublished = new ReportCardPilotInput
		{
			ExamId = fixture.Exam.Id, DivisionId = fixture.Division.Id, StudentId = fixture.ComputerScienceStudent.Id,
			Remarks = "Review the lab notes."
		};
		var previewBeforeSettings = await _resultAppService.PreviewReportCardAsync(unpublished);
		previewBeforeSettings.Card.Rows.ShouldContain(row => row.Subject == "Science");

		var groups = new ReportCardSubjectGroup[]
		{
			new("Lab Sciences", [physics.Id, chemistry.Id, biology.Id]),
			new("Quantitative Studies", [fixture.ComputerScience.Id, mathematics.Id])
		};
		var catalogue = new[] { physics, chemistry, biology, mathematics, history, fixture.ComputerScience, fixture.English }
			.ToDictionary(subject => subject.Id, subject => subject.Name);
		var repository = GetRequiredService<IRepository<ReportCardTemplate, Guid>>();
		var template = new ReportCardTemplate(Guid.NewGuid(), TestTenantId, fixture.Exam.StandardId);
		template.SaveDraft(groups, catalogue);
		await repository.InsertAsync(template, autoSave: true);
		(await _resultAppService.PreviewReportCardAsync(unpublished)).PreviewToken.ShouldBe(previewBeforeSettings.PreviewToken);

		var first = await ActivateCardTemplateAsync(template, null, catalogue);
		var firstPreview = await _resultAppService.PreviewReportCardAsync(unpublished);
		firstPreview.Card.TemplateRevisionId.ShouldBe(first.Id);
		var composite = firstPreview.Card.Rows.First();
		composite.Subject.ShouldBe("Lab Sciences");
		composite.ComponentRows!.Select(row => row.SubjectId).ShouldBe(new Guid?[] { physics.Id, chemistry.Id, biology.Id });
		composite.Obtained.ShouldBe(78);
		composite.Maximum.ShouldBe(100);
		composite.Grade.ShouldBe("Merit");
		firstPreview.Card.Rows.Sum(row => row.Obtained ?? 0m).ShouldBe(firstPreview.Card.ObtainedMarks);
		firstPreview.Card.Rows.ShouldContain(row => row.Subject == "Quantitative Studies");

		template.SaveDraft(groups, catalogue);
		await repository.UpdateAsync(template, autoSave: true);
		var second = await ActivateCardTemplateAsync(template, first, catalogue);
		var publish = new PublishReportCardPilotInput
		{
			ExamId = unpublished.ExamId, DivisionId = unpublished.DivisionId, StudentId = unpublished.StudentId,
			Remarks = unpublished.Remarks, PreviewToken = firstPreview.PreviewToken!
		};
		await Should.ThrowAsync<AbpDbConcurrencyException>(() => _resultAppService.PublishReportCardAsync(publish));
		var refreshed = await _resultAppService.PreviewReportCardAsync(unpublished);
		refreshed.Card.TemplateRevisionId.ShouldBe(second.Id);
		publish.PreviewToken = refreshed.PreviewToken!;
		var issued = await _resultAppService.PublishReportCardAsync(publish);
		var saved = (await _resultDetailRepository.GetAsync(row => row.ResultHeaderId == header.Id && row.StudentId == publish.StudentId)).ReportCardJson;

		template.SaveDraft([groups[0] with { Label = "Integrated Science" }, groups[1]], catalogue);
		await repository.UpdateAsync(template, autoSave: true);
		var third = await ActivateCardTemplateAsync(template, second, catalogue);
		chemistry.SetName("Chemical Studies");
		await _subjectRepository.UpdateAsync(chemistry, autoSave: true);
		var publishedPreview = await _resultAppService.PreviewReportCardAsync(unpublished);
		ReportCardPilotBuilder.Serialize(publishedPreview.Card).ShouldBe(saved);
		publishedPreview.Card.TemplateRevisionId.ShouldBe(issued.Card.TemplateRevisionId);
		(await _resultAppService.PublishReportCardAsync(publish)).PublishedAt.ShouldBe(issued.PublishedAt);

		var newPreview = await _resultAppService.PreviewReportCardAsync(new()
		{
			ExamId = unpublished.ExamId, DivisionId = unpublished.DivisionId, StudentId = fixture.EnglishStudent.Id
		});
		newPreview.Card.TemplateRevisionId.ShouldBe(third.Id);
		newPreview.Card.Rows.Single(row => row.Subject == "Integrated Science").Components
			.ShouldBe(["Physics", "Chemical Studies", "Biology"]);
		newPreview.Card.Rows.ShouldNotContain(row => row.Subject == "Quantitative Studies");
		newPreview.Card.Rows.ShouldContain(row => row.Subject == "Mathematics");

		template.SaveDraft([], catalogue);
		await repository.UpdateAsync(template, autoSave: true);
		var noGroups = await ActivateCardTemplateAsync(template, third, catalogue);
		var ungrouped = await _resultAppService.PreviewReportCardAsync(new()
		{
			ExamId = unpublished.ExamId, DivisionId = unpublished.DivisionId, StudentId = fixture.EnglishStudent.Id
		});
		ungrouped.Card.TemplateRevisionId.ShouldBe(noGroups.Id);
		ungrouped.Card.Rows.ShouldAllBe(row => row.SubjectId.HasValue);
	});

	[Fact]
	public static void Report_card_templates_preserve_absent_papers_and_remove_colliding_groups()
	{
		static ReportCardPilotRowDto Paper(string name, decimal? marks, string status = "Pass") =>
			new(name, marks, 50, null, status, [], Guid.NewGuid());

		var rows = new[] { Paper("Physics", 30), Paper("Chemistry", 35), Paper("Science", 40),
			Paper("Art", 25), Paper("History", null, "Absent"), Paper("Business", 35), Paper("Economics", 10, "Fail") };
		var composed = ReportCardPilotBuilder.ComposeTemplate(rows, [
			new("Science", [rows[0].SubjectId!.Value, rows[1].SubjectId!.Value]),
			new("Arts", [rows[2].SubjectId!.Value, rows[4].SubjectId!.Value]),
			new("Business Studies", [rows[6].SubjectId!.Value, rows[5].SubjectId!.Value])], (_, _) => "C");
		composed.Take(5).ShouldBe(rows.Take(5));
		composed.Last().Status.ShouldBe("Fail");
		composed.Last().Components.ShouldBe(["Economics", "Business"]);
	}

	[Fact]
	public static void Report_card_templates_keep_repeated_subject_rows_and_group_unambiguous_papers()
	{
		static ReportCardPilotRowDto Paper(string name) => new(name, 30, 50, null, "Pass", [], Guid.NewGuid());
		var physics = Paper("Physics");
		var chemistry = Paper("Chemistry");
		var history = Paper("History");
		var geography = Paper("Geography");
		var repeatedPhysics = physics with { Obtained = 35 };
		var composed = ReportCardPilotBuilder.ComposeTemplate([physics, repeatedPhysics, chemistry, history, geography], [
			new("Science", [physics.SubjectId!.Value, chemistry.SubjectId!.Value]),
			new("Social Studies", [history.SubjectId!.Value, geography.SubjectId!.Value])], (_, _) => "C");
		composed.Take(3).ShouldBe([physics, repeatedPhysics, chemistry]);
		composed.Last().Subject.ShouldBe("Social Studies");
	}

	private async Task<Subject> AddCommonCardPaperAsync(ElectiveExamFixture fixture, string name, int obtained, int maximum)
	{
		var subject = await _subjectRepository.InsertAsync(new Subject(Guid.NewGuid(), TestTenantId, name, "#123456",
			fixture.ComputerScience.EducationMediumId), autoSave: true);
		await _assignedSubjectRepository.InsertAsync(new AssignedSubject(Guid.NewGuid(), TestTenantId, fixture.Exam.StandardId,
			subject.Id, name, SubjectStatus.Published), autoSave: true);
		fixture.Exam.AddSubject(new ExamSubject(Guid.NewGuid(), fixture.Exam.Id, subject.Id, DateTime.Today,
			DateTime.Today.AddHours(9), DateTime.Today.AddHours(11), maximum, maximum * 0.33));
		await _examRepository.UpdateAsync(fixture.Exam, autoSave: true);
		await AddPublishedMarkAsync(fixture.Exam.Id, fixture.Division.Id, fixture.ComputerScienceStudent.Id, subject.Id, obtained, false);
		await AddPublishedMarkAsync(fixture.Exam.Id, fixture.Division.Id, fixture.EnglishStudent.Id, subject.Id, obtained, false);
		await AddPublishedWorkflowStateAsync(fixture.Exam.Id, fixture.Division.Id, subject.Id);
		return subject;
	}

	private async Task<ReportCardTemplateRevision> ActivateCardTemplateAsync(ReportCardTemplate template, ReportCardTemplateRevision? previous,
		IReadOnlyDictionary<Guid, string> subjects)
	{
		var revision = template.Activate(Guid.NewGuid(), previous, FakeAdminUserId, DateTime.UtcNow, subjects);
		await GetRequiredService<IRepository<ReportCardTemplate, Guid>>().UpdateAsync(template, autoSave: true);
		return await GetRequiredService<IRepository<ReportCardTemplateRevision, Guid>>().InsertAsync(revision, autoSave: true);
	}
}
