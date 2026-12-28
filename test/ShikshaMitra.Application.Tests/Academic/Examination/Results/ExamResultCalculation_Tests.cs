using System;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Settings;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Examination.Results;

public class ExamResultCalculation_Tests
{
    [Theory]
    [InlineData(ExamAttendanceStatus.Exempted, 100, ExamStudentResultStatus.Pass)]
    [InlineData(ExamAttendanceStatus.MedicalLeave, 100, ExamStudentResultStatus.Pass)]
    [InlineData(ExamAttendanceStatus.Absent, 200, ExamStudentResultStatus.Fail)]
    public void Excused_Papers_Do_Not_Change_The_Assessed_Result(ExamAttendanceStatus attendance,
        double expectedTotal, ExamStudentResultStatus expectedStatus)
    {
        var examId = Guid.NewGuid();
        var studentId = Guid.NewGuid();
        var divisionId = Guid.NewGuid();
        var first = new ExamSubject(Guid.NewGuid(), examId, Guid.NewGuid());
        var second = new ExamSubject(Guid.NewGuid(), examId, Guid.NewGuid());
        first.UpdateSchedule(null, null, null, 100, 33, null);
        second.UpdateSchedule(null, null, null, 100, 33, null);
        var assessed = new ExamMark(Guid.NewGuid(), examId, studentId, first.SubjectId, divisionId, 90, false);
        var missed = new ExamMark(Guid.NewGuid(), examId, studentId, second.SubjectId, divisionId, null, true);
        missed.UpdateAttendance(attendance);

        var result = ExamResultAppService.CalculateStudentOutcome([first, second], [assessed, missed]);

        result.Total.ShouldBe(expectedTotal);
        result.Obtained.ShouldBe(90);
        result.Status.ShouldBe(expectedStatus);
    }

    [Fact]
    public void Decimal_Scores_Use_The_Schools_Grade_Thresholds()
    {
        var scaleId = Guid.NewGuid();
        GradeRange[] ranges =
        [
            new(Guid.NewGuid(), scaleId, 81, 90, "A2"),
            new(Guid.NewGuid(), scaleId, 91, 100, "A1")
        ];

        ExamResultAppService.ComputeGrade(90.5, 100, ranges).ShouldBe("A2");
        ExamResultAppService.ComputeGrade(91, 100, ranges).ShouldBe("A1");
        ExamResultAppService.ComputeGrade(80.5, 100, ranges).ShouldBe("—");
        ExamResultAppService.ComputeGrade(90.5, 100).ShouldBe("—");
    }
}
