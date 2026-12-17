using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Academic.Examination.Results;

public partial class ExamResultAppService_ElectiveSubjects_Tests
{
    [Fact]
    public Task Exam_progress_counts_only_eligible_entries_and_reports_marks_awaiting_review() =>
        WithUnitOfWorkAsync(async () =>
        {
            using var tenant = _currentTenant.Change(TestTenantId);
            var fixture = await CreateElectiveExamAsync(0, null, true);
            var workflow = await _workflowStateRepository.SingleAsync(state =>
                state.ExamId == fixture.Exam.Id && state.SubjectId == fixture.English.Id);
            workflow.TransitionTo(ExamMarksWorkflowStatus.Submitted);
            await _workflowStateRepository.UpdateAsync(workflow, autoSave: true);
            await AddPublishedMarkAsync(fixture.Exam.Id, fixture.Division.Id,
                fixture.ComputerScienceStudent.Id, fixture.English.Id, 30, isAbsent: false);

            var result = await _resultAppService.GetReadinessAsync(fixture.Exam.Id, fixture.Division.Id, includeSubjectProgress: true);
            var rows = result.SubjectProgress.ShouldNotBeNull();
            rows.Count.ShouldBe(2);
            var english = rows.Single(row => row.SubjectId == fixture.English.Id);
            english.SubjectName.ShouldBe(fixture.English.Name);
            english.RequiredEntries.ShouldBe(1);
            english.MarksEntered.ShouldBe(1);
            english.RecordedAbsences.ShouldBe(0);
            english.MissingEntries.ShouldBe(0);
            english.AwaitingReview.ShouldBe(1);
            english.WorkflowStatus.ShouldBe((int)ExamMarksWorkflowStatus.Submitted);
            var computerScience = rows.Single(row => row.SubjectId == fixture.ComputerScience.Id);
            computerScience.RequiredEntries.ShouldBe(1);
            computerScience.MarksEntered.ShouldBe(0);
            computerScience.RecordedAbsences.ShouldBe(1);
            computerScience.MissingEntries.ShouldBe(0);
            computerScience.AwaitingReview.ShouldBe(0);
            result.IsReady.ShouldBeFalse();
        });

    [Fact]
    public Task Exam_progress_and_readiness_treat_an_empty_present_row_as_missing() => WithUnitOfWorkAsync(async () =>
    {
        using var tenant = _currentTenant.Change(TestTenantId);
        var fixture = await CreateElectiveExamAsync(75, null, false);

        var baseline = await _resultAppService.GetReadinessAsync(fixture.Exam.Id, fixture.Division.Id);
        baseline.SubjectProgress.ShouldBeNull();
        baseline.IsReady.ShouldBeFalse();
        baseline.MissingMarks.ShouldBe(1);

        var result = await _resultAppService.GetReadinessAsync(fixture.Exam.Id, fixture.Division.Id, includeSubjectProgress: true);
        var computerScience = result.SubjectProgress!.Single(row => row.SubjectId == fixture.ComputerScience.Id);
        computerScience.RequiredEntries.ShouldBe(1);
        computerScience.MarksEntered.ShouldBe(0);
        computerScience.RecordedAbsences.ShouldBe(0);
        computerScience.MissingEntries.ShouldBe(1);
        result.IsReady.ShouldBeFalse();
        result.MissingMarks.ShouldBe(1);
        await Should.ThrowAsync<UserFriendlyException>(() => _resultAppService.GenerateAsync(new GenerateResultRequestDto
        {
            ExamId = fixture.Exam.Id, DivisionId = fixture.Division.Id
        }));
    });

    [Theory]
    [InlineData(ExamAttendanceStatus.MedicalLeave)]
    [InlineData(ExamAttendanceStatus.Exempted)]
    public Task Exam_progress_keeps_other_attendance_out_of_the_absence_count(ExamAttendanceStatus attendance) =>
        WithUnitOfWorkAsync(async () =>
        {
            using var tenant = _currentTenant.Change(TestTenantId);
            var fixture = await CreateElectiveExamAsync(75, null, true);
            var mark = await _markRepository.SingleAsync(item =>
                item.ExamId == fixture.Exam.Id && item.SubjectId == fixture.ComputerScience.Id);
            mark.UpdateAttendance(attendance);
            await _markRepository.UpdateAsync(mark, autoSave: true);

            var result = await _resultAppService.GetReadinessAsync(fixture.Exam.Id, fixture.Division.Id, includeSubjectProgress: true);
            var computerScience = result.SubjectProgress!.Single(row => row.SubjectId == fixture.ComputerScience.Id);
            computerScience.RecordedAbsences.ShouldBe(0);
            computerScience.OtherAttendance.ShouldBe(1);
            computerScience.MissingEntries.ShouldBe(0);
        });
}
