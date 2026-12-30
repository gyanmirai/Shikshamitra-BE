using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Dashboard;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Common;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.Timetable.Portal;

public partial class PortalTimetableAppService_Tests
{
    [Fact]
    public Task Academic_attention_counts_only_in_scope_marks_waiting_for_review_after_the_exam_ends() =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var fixture = await Seed(tenantId);
            await GrantDailyGridScopeAsync(tenantId, fixture);
            using var actor = SignInForDailyGrid(tenantId, fixture);
            var context = await GetRequiredService<AcademicInsightsContextReader>().ReadAsync(AttentionInput(fixture));
            var sibling = await Insert(await GetRequiredService<DivisionManager>().CreateAsync(fixture.Timetable.StandardId, "B", 30));
            var examType = await Insert(new ExamType(Guid.NewGuid(), tenantId, "Term exam", null, fixture.Medium.Id));
            var divisionId = fixture.Timetable.DivisionId;
            var date = fixture.Date.AddDays(-7);
            var time = EffectiveTimetableDay.At(date, new(13, 0)).UtcDateTime;
            var complete = await SeedReviewExamAsync(tenantId, fixture, examType.Id, date, "Term 1", new(12, 0),
                ExamStatus.Published, [divisionId, sibling.Id], 3);
            var subjects = complete.ExamSubjects.ToArray();
            subjects[1].UpdateSchedule(null, null, null, 100, 35, notes: null);
            var earlier = date.AddDays(-1);
            complete.AddSubject(new ExamSubject(Guid.NewGuid(), complete.Id, subjects[0].SubjectId, earlier.ToDateTime(TimeOnly.MinValue),
                earlier.ToDateTime(new(10, 0)), earlier.ToDateTime(new(12, 0)), 100, 35));
            await GetRequiredService<IRepository<Exam, Guid>>().UpdateAsync(complete, autoSave: true);
            var submitted = await AddReviewStateAsync(tenantId, complete.Id, subjects[0].SubjectId, divisionId, ExamMarksWorkflowStatus.Submitted);
            await AddReviewStateAsync(tenantId, complete.Id, subjects[1].SubjectId, divisionId, ExamMarksWorkflowStatus.UnderVerification);
            await AddReviewStateAsync(tenantId, complete.Id, subjects[2].SubjectId, divisionId, ExamMarksWorkflowStatus.Published);
            await AddReviewStateAsync(tenantId, complete.Id, subjects[0].SubjectId, sibling.Id, ExamMarksWorkflowStatus.Submitted);
            var cancelled = await SeedReviewExamAsync(tenantId, fixture, examType.Id, date, "Cancelled", new(12, 0),
                ExamStatus.Cancelled, [divisionId], 1);
            await AddReviewStateAsync(tenantId, cancelled.Id, cancelled.ExamSubjects.Single().SubjectId, divisionId, ExamMarksWorkflowStatus.Submitted);
            var running = await SeedReviewExamAsync(tenantId, fixture, examType.Id, date, "Still running", new(14, 0),
                ExamStatus.Published, [divisionId], 1);
            await AddReviewStateAsync(tenantId, running.Id, running.ExamSubjects.Single().SubjectId, divisionId, ExamMarksWorkflowStatus.Submitted);

            var reader = GetRequiredService<AcademicInsightsAttentionReader>();
            var result = await reader.ReadAsync(context, time, canReadTimetable: false, canReadLessonLogs: false, canReadMarks: true);
            result.Status.ShouldBe("ready");
            result.Items.ShouldBeEmpty();
            var review = result.MarksReview.ShouldNotBeNull();
            review.Count.ShouldBe(2);
            review.Items.Select(row => row.Status).ShouldBe(["submitted", "underVerification"], ignoreOrder: true);
            review.Items.ShouldAllBe(row => row.DivisionId == divisionId && row.ExamId == complete.Id);
            review.Items.ShouldContain(row => row.SubjectId == submitted.SubjectId && row.Status == "submitted" && row.ExamDate == earlier);
            review.Items.ShouldContain(row => row.SubjectId == subjects[1].SubjectId && row.ExamDate == earlier);
            var counts = await GetRequiredService<AcademicInsightsMarksReviewReader>()
                .ReadCountsByDivisionAsync(context, time, fixture.Year.StartDate, fixture.Year.EndDate);
            counts.Keys.ToArray().ShouldBe([divisionId]);
            counts[divisionId].ShouldBe(2);

            submitted.TransitionTo(ExamMarksWorkflowStatus.Verified);
            await GetRequiredService<IRepository<ExamMarksWorkflowState, Guid>>().UpdateAsync(submitted, autoSave: true);
            var updated = await reader.ReadAsync(context, time, canReadTimetable: false, canReadLessonLogs: false, canReadMarks: true);
            updated.MarksReview!.Count.ShouldBe(1);
            updated.MarksReview.Items.Single().Status.ShouldBe("underVerification");
            var updatedCounts = await GetRequiredService<AcademicInsightsMarksReviewReader>()
                .ReadCountsByDivisionAsync(context, time, fixture.Year.StartDate, fixture.Year.EndDate);
            updatedCounts[divisionId].ShouldBe(1);
        });

    [Fact]
    public Task Academic_attention_caps_the_marks_review_preview_and_retains_the_count_for_past_years() =>
        WithUnitOfWorkAsync(async () =>
        {
            var tenantId = Guid.NewGuid();
            using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
            var fixture = await Seed(tenantId);
            await GrantDailyGridScopeAsync(tenantId, fixture);
            using var actor = SignInForDailyGrid(tenantId, fixture);
            var context = await GetRequiredService<AcademicInsightsContextReader>().ReadAsync(AttentionInput(fixture));
            var examType = await Insert(new ExamType(Guid.NewGuid(), tenantId, "Review exam", null, fixture.Medium.Id));
            var exam = await SeedReviewExamAsync(tenantId, fixture, examType.Id, fixture.Date, "Term review", new(12, 0),
                ExamStatus.Completed, [fixture.Timetable.DivisionId], 6);
            foreach (var paper in exam.ExamSubjects)
                await AddReviewStateAsync(tenantId, exam.Id, paper.SubjectId, fixture.Timetable.DivisionId, ExamMarksWorkflowStatus.Submitted);

            var reader = GetRequiredService<AcademicInsightsAttentionReader>();
            var expired = EffectiveTimetableDay.At(fixture.Date.AddYears(1), new(13, 0)).UtcDateTime;
            var result = await reader.ReadAsync(context, expired, canReadTimetable: true, canReadLessonLogs: false, canReadMarks: true);

            result.Status.ShouldBe("ready");
            result.Items.ShouldBeEmpty();
            result.MarksReview!.Count.ShouldBe(6);
            result.MarksReview.Items.Count.ShouldBe(5);

            var boardScope = new UserScopeContext
            {
                TenantId = tenantId, AcademicYearIds = [fixture.Year.Id],
                BoardIds = [fixture.Medium.EducationBoardId], WildcardMediumBoardIds = [fixture.Medium.EducationBoardId]
            };
            var withoutDivisionGrant = context with { Scope = boardScope };
            var withoutOwnership = await reader.ReadAsync(withoutDivisionGrant, expired, false, false, canReadMarks: true);
            withoutOwnership.MarksReview!.Count.ShouldBe(0);

            var teacher = await CreateLessonLogEmployeeAsync(tenantId, fixture.User.Id, EmployeeStatusType.Active);
            foreach (var paper in exam.ExamSubjects)
            {
                var assignment = new AssignedSubject(Guid.NewGuid(), tenantId, exam.StandardId, paper.SubjectId,
                    $"REV-{paper.SubjectId:N}"[..12], SubjectStatus.Published);
                assignment.SetPrimaryTeacher(teacher.Id);
                await Insert(assignment);
            }
            var withOwnership = await reader.ReadAsync(withoutDivisionGrant, expired, false, false, canReadMarks: true);
            withOwnership.MarksReview!.Count.ShouldBe(6);
        });

    private async Task<Exam> SeedReviewExamAsync(Guid tenantId, Fixture fixture, Guid examTypeId, DateOnly date,
        string name, TimeOnly end, ExamStatus status, Guid[] divisionIds, int subjectCount)
    {
        var exam = new Exam(Guid.NewGuid(), examTypeId, name, fixture.Timetable.StandardId, tenantId);
        foreach (var divisionId in divisionIds)
            exam.AddDivision(Guid.NewGuid(), divisionId);
        for (var index = 0; index < subjectCount; index++)
        {
            var subject = await Insert(new Subject(Guid.NewGuid(), tenantId, $"{name} Paper {index + 1}", "#008967", fixture.Medium.Id));
            exam.AddSubject(new ExamSubject(Guid.NewGuid(), exam.Id, subject.Id, date.ToDateTime(TimeOnly.MinValue),
                date.ToDateTime(new(10, 0)), date.ToDateTime(end), 100, 35));
        }
        exam.ChangeStatus(status);
        return await Insert(exam);
    }

    private async Task<ExamMarksWorkflowState> AddReviewStateAsync(Guid tenantId, Guid examId, Guid subjectId, Guid divisionId,
        ExamMarksWorkflowStatus status)
    {
        var state = new ExamMarksWorkflowState(Guid.NewGuid(), examId, subjectId, divisionId, tenantId);
        state.TransitionTo(status);
        return await Insert(state);
    }
}
