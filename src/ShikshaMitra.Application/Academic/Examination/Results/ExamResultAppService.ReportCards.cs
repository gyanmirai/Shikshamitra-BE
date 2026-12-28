using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Academic.Examination.Settings;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation;

namespace ShikshaMitra.Academic.Examination.Results;

public partial class ExamResultAppService
{
    [Authorize(Permission.View)]
    public Task<ReportCardPilotDto> GetReportCardDemoAsync() =>
        Task.FromResult(new ReportCardPilotDto(ReportCardPilotBuilder.Demo(), null, null, false, []));

    [Authorize(Permission.View)]
    public async Task<ReportCardPilotDto> PreviewReportCardAsync(ReportCardPilotInput input)
    {
        var (exam, header, detail) = await ReadReportCardSourceAsync(input);
        if (detail.ReportCardJson is not null) return ReadPublishedCard(detail);

        var (card, blockers) = await BuildReportCardAsync(exam, header, detail, input.Remarks);
        var canPublish = blockers.Count == 0 && await AuthorizationService.IsGrantedAsync(Permission.Publish);
        var token = canPublish ? ReportCardPilotBuilder.PreviewToken(detail.Id, ReportCardPilotBuilder.Serialize(card)) : null;
        return new(card, null, token, canPublish, blockers);
    }

    [Authorize(Permission.View)]
    [Authorize(Permission.Publish)]
    [UnitOfWork(true)]
    public async Task<ReportCardPilotDto> PublishReportCardAsync(PublishReportCardPilotInput input)
    {
        var (exam, header, detail) = await ReadReportCardSourceAsync(input);
        if (detail.ReportCardJson is { } stored)
        {
            RequireMatchingPreview(input.PreviewToken, detail.Id, stored);
            return ReadPublishedCard(detail);
        }

        var (card, blockers) = await BuildReportCardAsync(exam, header, detail, input.Remarks);
        if (blockers.Count > 0) throw new UserFriendlyException(blockers[0]);
        var json = ReportCardPilotBuilder.Serialize(card);
        RequireMatchingPreview(input.PreviewToken, detail.Id, json);

        var publisher = CurrentUser.GetId();
        detail.PublishReportCard(json, Clock.Now.ToUniversalTime(), publisher);
        await resultDetailRepository.UpdateAsync(detail, autoSave: true);
        await resultAuditLogRepository.InsertAsync(new(GuidGenerator.Create(), exam.Id, detail.DivisionId,
            "ReportCardPublished", publisher, null, detail.TenantId), autoSave: true);
        return ReadPublishedCard(detail);
    }

    private async Task<(Exam Exam, ExamResultHeader Header, ExamResultDetail Detail)> ReadReportCardSourceAsync(ReportCardPilotInput input)
    {
        if (CurrentTenant.Id is not { } tenantId) throw new AbpAuthorizationException();
        if (input.ExamId == Guid.Empty || input.DivisionId == Guid.Empty || input.StudentId == Guid.Empty)
            throw new UserFriendlyException("Select an exam, division and student for the report card.");

        var exam = await GetScopedExamAsync(input.ExamId, input.DivisionId);
        if (exam.TenantId != tenantId) throw new AbpAuthorizationException();
        var header = await resultHeaderRepository.FirstOrDefaultAsync(item => item.TenantId == tenantId &&
            item.ExamId == input.ExamId && item.DivisionId == input.DivisionId) ?? throw new EntityNotFoundException(typeof(ExamResultHeader));
        var detail = await resultDetailRepository.FirstOrDefaultAsync(item => item.TenantId == tenantId &&
            item.ResultHeaderId == header.Id && item.ExamId == input.ExamId && item.DivisionId == input.DivisionId &&
            item.StudentId == input.StudentId) ?? throw new EntityNotFoundException(typeof(ExamResultDetail));
        return (exam, header, detail);
    }

    private async Task<(ReportCardPilotCardDto Card, List<string> Blockers)> BuildReportCardAsync(Exam exam,
        ExamResultHeader header, ExamResultDetail detail, string? remarks)
    {
        var student = await studentRepository.GetAsync(detail.StudentId);
        if (student.TenantId != detail.TenantId) throw new AbpAuthorizationException();
        var (view, gradeRanges, scaleTotal) = await ReadStudentResultDetailsAsync(exam, student, detail, includeReportCardPapers: true);
        var papers = view.Subjects.Select(subject => subject.ReportCardPaper!).OrderBy(row => row.Subject, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.SubjectId).ToList();
        var maxMarks = RoundMarks((decimal)detail.TotalMaxMarks);
        var marks = RoundMarks((decimal)detail.TotalObtainedMarks);
        var blockers = new List<string>();
        if (header.Status is not (ExamResultStatus.Published or ExamResultStatus.Frozen))
            blockers.Add("Publish the exam result before publishing its report card.");
        if (detail.ResultStatus == ExamStudentResultStatus.Withheld)
            blockers.Add("This result is withheld.");
        if (papers.Count == 0 || papers.Any(row => row.Status == "Missing" || row.Maximum <= 0) || view.Subjects.Any(subject => !subject.IsMarkReleased))
            blockers.Add("All applicable papers need released marks or a recorded attendance status.");
        var assessedPapers = papers.Where(row => row.Status is not ("Medical leave" or "Exempted")).ToList();
        if (RoundMarks(assessedPapers.Sum(row => row.Maximum)) != maxMarks || RoundMarks(assessedPapers.Sum(row => row.Obtained ?? 0)) != marks)
            blockers.Add("The paper totals differ from the stored result. Review the result before publishing this card.");
        if (detail.ResultStatus != ExamStudentResultStatus.Withheld &&
            (view.CurrentReportCardStatus != detail.ResultStatus ||
                (gradeRanges is { Count: > 0 } && !string.Equals(view.CurrentReportCardGrade, detail.Grade, StringComparison.Ordinal))))
            blockers.Add("The current paper marks or grading rules differ from the stored result. Review the result before publishing this card.");

        var revision = await ReadActiveReportCardTemplateAsync(exam);
        string GradeComposite(decimal obtained, decimal maximum) => ComputeGrade((double)obtained, (double)maximum, gradeRanges, scaleTotal);
        var rows = revision == null
            ? ReportCardPilotBuilder.Compose(papers, GradeComposite)
            : ReportCardPilotBuilder.ComposeTemplate(papers, revision.ReadGroups(), GradeComposite);
        var card = new ReportCardPilotCardDto(ReportCardPilotBuilder.Template, CurrentTenant.Name ?? "School", view.StudentName,
            view.ClassName, view.DivisionName, view.ExamName, maxMarks, marks, RoundMarks((decimal)detail.Percentage), detail.Grade,
            detail.ResultStatus.ToString(), rows, string.IsNullOrWhiteSpace(remarks) ? null : remarks.Trim(), revision?.Id);
        return (card, blockers);
    }

    private async Task<ReportCardTemplateRevision?> ReadActiveReportCardTemplateAsync(Exam exam)
    {
        var templates = await reportCardTemplateRepository.GetQueryableAsync();
        var revisions = await reportCardTemplateRevisionRepository.GetQueryableAsync();
        return await AsyncExecuter.SingleOrDefaultAsync(
            from template in templates
            join revision in revisions on template.ActiveRevisionId equals (Guid?)revision.Id
            where template.TenantId == exam.TenantId && template.StandardId == exam.StandardId &&
                revision.TenantId == exam.TenantId && revision.TemplateId == template.Id
            select revision);
    }

    private static ReportCardPilotRowDto CreateReportCardPaper(ExamSubject paper, ExamMark? mark, string name, string grade, bool? passed)
    {
        var status = mark?.AttendanceStatus switch
        {
            ExamAttendanceStatus.Absent => "Absent",
            ExamAttendanceStatus.MedicalLeave or ExamAttendanceStatus.Exempted => ExcusedPaperLabel(mark!),
            _ when mark is { IsAbsent: true } => "Absent",
            _ when mark?.MarksObtained is null => "Missing",
            _ => passed == true ? "Pass" : passed == false ? "Fail" : "Graded"
        };
        var hasMarks = status is "Pass" or "Fail" or "Graded";
        return new(name, hasMarks ? RoundMarks((decimal)mark!.MarksObtained!.Value) : null, RoundMarks((decimal)(paper.TotalMarks ?? 0)),
            hasMarks ? grade : null, status, [], paper.SubjectId);
    }

    private static decimal RoundMarks(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static ReportCardPilotDto ReadPublishedCard(ExamResultDetail detail) => new(
        ReportCardPilotBuilder.Read(detail.ReportCardJson!), detail.ReportCardPublishedAt, null, false, []);

    private static void RequireMatchingPreview(string token, Guid detailId, string json)
    {
        if (!string.Equals(token, ReportCardPilotBuilder.PreviewToken(detailId, json), StringComparison.Ordinal))
            throw new AbpDbConcurrencyException("The report card changed. Refresh the preview before publishing.");
    }
}
