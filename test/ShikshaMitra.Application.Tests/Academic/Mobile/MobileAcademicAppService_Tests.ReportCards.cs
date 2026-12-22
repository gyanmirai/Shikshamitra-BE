using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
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
	public Task Published_report_card_survives_live_marks_and_subject_changes(bool guardian) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, guardian);
		using var identity = SignIn(f.User.Id);
		f.Enrollment.ConfirmAdmissionEffectiveDate(f.Year.StartDate);
		await GetRequiredService<IRepository<StudentEnrollment, Guid>>().UpdateAsync(f.Enrollment, true);
		var divisionId = f.Enrollment.DivisionId!.Value;
		var header = new ExamResultHeader(Guid.NewGuid(), f.Exam.Id, divisionId, f.User.Id, tenantId);
		header.Publish(f.User.Id);
		if (guardian) header.Freeze(f.User.Id);
		await Insert(header);
		var publishedAt = new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
		var detail = new ExamResultDetail(Guid.NewGuid(), header.Id, f.Exam.Id, f.Student.Id, divisionId,
			20, 18, 90, "A", 1, 1, ExamStudentResultStatus.Pass, tenantId);
		var paper = new ReportCardPilotRowDto("Published Mathematics", 17, 20, "B", "Pass", [], f.SubjectId);
		var grouped = new ReportCardPilotRowDto("Composite Subject", 17, 20, "B", "Pass", [paper.Subject], ComponentRows: [paper]);
		var card = new ReportCardPilotCardDto("pilot-v1", "Publication School", "Published Student", "Published Class",
			"Published Division", "Published Term", 20, 17, 85, "B", "Pass", [grouped], "Completed the independent project.");
		detail.PublishReportCard(ReportCardPilotBuilder.Serialize(card), publishedAt, f.User.Id);
		await Insert(detail);
		var mark = new ExamMark(Guid.NewGuid(), f.Exam.Id, f.Student.Id, f.SubjectId, divisionId, 18, false,
			"Teacher feedback", tenantId);
		mark.Publish();
		await Insert(mark);

		var service = GetRequiredService<IMobileResultAppService>();
		var input = new MobileAcademicInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id };
		var listInput = new MobileListInput { StudentId = input.StudentId, AcademicYearId = input.AcademicYearId };
		var supplemented = await service.GetSubjectAsync(header.Id, f.SubjectId, input);
		supplemented.ObtainedMarks.ShouldBe(17);
		supplemented.Grade.ShouldBe("B");
		supplemented.TeacherRemark.ShouldBe("Teacher feedback");
		supplemented.ClassAverage.ShouldBe(90);
		supplemented.HighestPercentage.ShouldBe(90);

		var eligibleSubject = await Insert(new Subject(Guid.NewGuid(), tenantId, "Eligible paper", "#008967", f.Student.AcademicMediumId));
		await Insert(new AssignedSubject(Guid.NewGuid(), tenantId, f.Enrollment.StandardId!.Value,
			eligibleSubject.Id, "OTHER", SubjectStatus.Published));
		var originalPaper = f.Exam.ExamSubjects.Single();
		f.Exam.AddSubject(new ExamSubject(Guid.NewGuid(), f.Exam.Id, eligibleSubject.Id, originalPaper.ExamDate,
			originalPaper.StartTime, originalPaper.EndTime, 20, 7));
		var examRepository = GetRequiredService<IRepository<Exam, Guid>>();
		await examRepository.UpdateAsync(f.Exam, true);

		mark.Update(4, false, "Changed after publication");
		mark.Unpublish();
		await GetRequiredService<IRepository<ExamMark, Guid>>().UpdateAsync(mark, true);
		var assignments = GetRequiredService<IRepository<AssignedSubject, Guid>>();
		var assigned = await assignments.GetAsync(x => x.SubjectId == f.SubjectId);
		assigned.Status = SubjectStatus.Draft;
		await assignments.UpdateAsync(assigned, true);
		var template = new ReportCardTemplate(Guid.NewGuid(), tenantId, f.Exam.StandardId);
		var catalogue = new Dictionary<Guid, string> { [f.SubjectId] = "Mathematics", [eligibleSubject.Id] = eligibleSubject.Name };
		template.SaveDraft([new("Updated Composite", [f.SubjectId, eligibleSubject.Id])], catalogue);
		await Insert(template);
		var revision = template.Activate(Guid.NewGuid(), null, f.User.Id, publishedAt.AddDays(1), catalogue);
		await GetRequiredService<IRepository<ReportCardTemplate, Guid>>().UpdateAsync(template, true);
		await Insert(revision);

		var list = await service.GetListAsync(listInput);
		list.Items.Single().Status.ShouldBe("published");
		var published = await service.GetAsync(header.Id, input);
		published.StudentName.ShouldBe("Published Student");
		published.PublishedDate.ShouldBe(publishedAt);
		published.OverallObtained.ShouldBe(17);
		var subject = await service.GetSubjectAsync(header.Id, f.SubjectId, input);
		subject.SubjectName.ShouldBe("Published Mathematics");
		subject.ObtainedMarks.ShouldBe(17);
		subject.Grade.ShouldBe("B");
		var report = await service.DownloadReportCardAsync(header.Id, input);
		report.Name.ShouldBe($"report-card-{f.Exam.Id:N}.pdf");
		report.ContentType.ShouldBe("application/pdf");
		Encoding.ASCII.GetString(report.Content.Take(5).ToArray()).ShouldBe("%PDF-");
		detail.ReportCardJson.ShouldBe(ReportCardPilotBuilder.Serialize(card));
		await Should.ThrowAsync<AbpAuthorizationException>(() => service.DownloadReportCardAsync(header.Id,
			new() { StudentId = Guid.NewGuid(), AcademicYearId = f.Year.Id }));
		await Should.ThrowAsync<BusinessException>(() => service.DownloadReportCardAsync(header.Id,
			new() { StudentId = f.Student.Id, AcademicYearId = Guid.NewGuid() }));
		f.Exam.ChangeStatus(ExamStatus.Pending);
		await examRepository.UpdateAsync(f.Exam, true);
		(await service.GetListAsync(listInput)).Items.ShouldBeEmpty();
		await Should.ThrowAsync<EntityNotFoundException>(() => service.GetAsync(header.Id, input));
		await Should.ThrowAsync<EntityNotFoundException>(() => service.DownloadReportCardAsync(header.Id, input));
		f.Exam.ChangeStatus(ExamStatus.Completed);
		await examRepository.UpdateAsync(f.Exam, true);

		assigned.Status = SubjectStatus.Published;
		await assignments.UpdateAsync(assigned, true);
		detail.MarkAsWithheld();
		await GetRequiredService<IRepository<ExamResultDetail, Guid>>().UpdateAsync(detail, true);
		(await service.GetAsync(header.Id, input)).Status.ShouldBe("unavailable");
		await Should.ThrowAsync<BusinessException>(() => service.DownloadReportCardAsync(header.Id, input));
	});
}
