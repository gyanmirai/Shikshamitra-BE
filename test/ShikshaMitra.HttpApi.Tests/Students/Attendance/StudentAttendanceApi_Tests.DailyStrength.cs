using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.Attendance;

public partial class StudentAttendanceApi_Tests
{
    [Theory, TestTier(TestTraits.Tiers.Critical)]
    [InlineData("DailyStrengthAttendanceSummary")]
    [InlineData("DailyStrengthGenderSummary")]
    public async Task Daily_strength_uses_eligible_dated_members_and_paginates_class_and_division_rows(string reportType)
    {
        var context = await ResolveSeededDivisionContextAsync();
        var division = await CreateDivisionAsync(context.StandardId, "DailyStrength");
        await CreateEnrolledStudentAsync(context, "DailyStrengthEligible", division);
        await EnsureWorkingDateAsync(context, context.ReferenceDate);
        var input = new
        {
            ReportType = reportType,
            context.AcademicYearId,
            context.StandardId,
            DivisionId = division,
            StartDate = context.ReferenceDate,
            EndDate = context.ReferenceDate,
            MaxResultCount = 1
        };
        using var response = await Client.PostAsJsonAsync(AttendanceBaseUrl + "/reports/preview", input, JsonOptions);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var preview = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        preview.GetProperty("totalCount").GetInt32().ShouldBe(2);
        var total = preview.GetProperty("rows")[0];
        total.GetProperty("Division").GetString().ShouldBe("Class total");
        total.GetProperty("Strength").GetString().ShouldBe("1");
        total.GetProperty("Unmarked").GetString().ShouldBe("1");
        if (reportType == "DailyStrengthGenderSummary")
        {
            total.GetProperty("Gender").GetString().ShouldBe("Not recorded");
            var export = await QueueExportAsync(new
            {
                input.ReportType, input.AcademicYearId, input.StandardId, input.DivisionId, input.StartDate, input.EndDate,
                ClientKey = Guid.NewGuid(), Format = "pdf"
            });
            export.GetProperty("reportType").GetString().ShouldBe(reportType);
            export.GetProperty("request").GetProperty("reportType").GetString().ShouldBe(reportType);
            var bytes = await RunAndDownloadDailyStrengthAsync(export, "application/pdf");
            System.Text.Encoding.ASCII.GetString(bytes.AsSpan(0, 5)).ShouldBe("%PDF-");
        }
    }

    [Fact, TestTier(TestTraits.Tiers.Critical)]
    public async Task Daily_strength_preserves_submitted_policy_credits_and_uses_the_same_rows_in_Excel()
    {
        var context = await ResolveSeededDivisionContextAsync();
        var date = context.ReferenceDate.AddDays(-2);
        var original = await CreateDivisionAsync(context.StandardId, "StrengthOriginal");
        var draft = await CreateDivisionAsync(context.StandardId, "StrengthDraft");
        await EnsureWorkingDateAsync(context, date);

        var present = await CreateEnrolledStudentAsync(context, "StrengthPresent", original);
        var absent = await CreateEnrolledStudentAsync(context, "StrengthAbsent", original);
        var approvedLeave = await CreateEnrolledStudentAsync(context, "StrengthApprovedLeave", original);
        await CreateEnrolledStudentAsync(context, "StrengthUnmarked", original);
        var draftPresent = await CreateEnrolledStudentAsync(context, "StrengthDraftPresent", draft);
        await CreateEnrolledStudentAsync(context, "StrengthFutureActivation", original, attendanceStartDate: date.AddDays(1));

        await SaveDailyStrengthMarksAsync(context, original, date, submitted: true,
            new StrengthMark(present.StudentId, AttendanceStatus.Present, .5, 1, HalfDay: true),
            new StrengthMark(absent.StudentId, AttendanceStatus.Absent, 0, 1),
            new StrengthMark(approvedLeave.StudentId, AttendanceStatus.Absent, 0, 0, LeaveId: Guid.NewGuid()));
        await SaveDailyStrengthMarksAsync(context, draft, date, submitted: false,
            new StrengthMark(draftPresent.StudentId, AttendanceStatus.Present, 1, 1));
        await MoveStudentToDivisionAsync(present.StudentId, draft, date.AddDays(1));

        var input = new
        {
            ReportType = "DailyStrengthAttendanceSummary", context.AcademicYearId, context.StandardId,
            StartDate = date, EndDate = date, MaxResultCount = 100, ClientKey = Guid.NewGuid(), Format = "excel"
        };
        using var response = await Client.PostAsJsonAsync(AttendanceBaseUrl + "/reports/preview", input, JsonOptions);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var preview = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var rows = preview.GetProperty("rows").EnumerateArray().ToList();
        var total = rows.Single(row => row.GetProperty("Division").GetString() == "Class total");
        // Other fixtures can share the seeded class. Verify the two specific divisions and their individual contributions.
        var originalRow = rows.Single(row => row.GetProperty("Division").GetString()!.StartsWith("StrengthOriginal", StringComparison.Ordinal));
        var draftRow = rows.Single(row => row.GetProperty("Division").GetString()!.StartsWith("StrengthDraft", StringComparison.Ordinal));
        originalRow.GetProperty("Strength").GetString().ShouldBe("4");
        originalRow.GetProperty("Present").GetString().ShouldBe("1");
        originalRow.GetProperty("Absent").GetString().ShouldBe("1");
        originalRow.GetProperty("Approved leave").GetString().ShouldBe("1");
        originalRow.GetProperty("Unmarked").GetString().ShouldBe("1");
        originalRow.GetProperty("Present credit").GetString().ShouldBe("0.5");
        originalRow.GetProperty("Denominator credit").GetString().ShouldBe("2");
        originalRow.GetProperty("Attendance %").GetString().ShouldBe("25.00%");
        draftRow.GetProperty("Present").GetString().ShouldBe("0");
        draftRow.GetProperty("Unmarked").GetString().ShouldBe("1");
        draftRow.GetProperty("Denominator credit").GetString().ShouldBe("0");
        total.GetProperty("Strength").GetString().ShouldNotBeNull();

        var export = await QueueExportAsync(input);
        var data = await RunAndDownloadDailyStrengthAsync(export, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        using var workbook = new XLWorkbook(new MemoryStream(data));
        var sheet = workbook.Worksheet("Daily Strength Attendance");
        var columns = preview.GetProperty("columns").EnumerateArray().Select(column => column.GetString()!).ToArray();
        for (var column = 0; column < columns.Length; column++)
        {
            sheet.Cell(1, column + 1).GetString().ShouldBe(columns[column]);
            for (var row = 0; row < rows.Count; row++)
            {
                var expected = rows[row].GetProperty(columns[column]).GetString() ?? "";
                if (columns[column] == "Date" && expected.Length > 0)
                    expected = DateOnly.ParseExact(expected, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                        .ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
                sheet.Cell(row + 2, column + 1).GetString().ShouldBe(expected);
            }
        }
    }

    private async Task<byte[]> RunAndDownloadDailyStrengthAsync(JsonElement export, string contentType)
    {
        var id = export.GetProperty("id").GetGuid();
        using (var scope = Factory.Services.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
            await scope.ServiceProvider.GetRequiredService<StudentRecordReportRunner>().RunAsync(id);
        using var response = await Client.GetAsync($"{AttendanceExportsUrl}/{id}/download");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType!.MediaType.ShouldBe(contentType);
        return await response.Content.ReadAsByteArrayAsync();
    }

    private async Task SaveDailyStrengthMarksAsync(SeededDivisionContext context, Guid division, DateTime date, bool submitted, params StrengthMark[] marks)
    {
        var user = Guid.Parse(TestAuthHandler.TestUserId);
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
        using var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(AbpClaimTypes.UserId, user.ToString()) }, "DailyStrengthFixture")));
        using var work = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var manager = services.GetRequiredService<AttendanceManager>();
        var day = await manager.GetOrCreateAttendanceDayAsync(context.AcademicYearId, context.StandardId, division, date);
        var enrollment = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
        var policy = JsonSerializer.Serialize(new AttendancePolicyOptions(), JsonOptions);
        var entries = new System.Collections.Generic.List<AttendanceManager.AttendanceEntryInput>();
        foreach (var mark in marks)
        {
            var enrolled = await enrollment.GetAsync(item => item.StudentId == mark.StudentId && item.AcademicYearId == context.AcademicYearId);
            entries.Add(new()
            {
                StudentId = mark.StudentId, EnrollmentId = enrolled.Id, Status = mark.Status, Date = date, HalfDay = mark.HalfDay,
                PresentCredit = mark.Credit, DenominatorCredit = mark.Denominator, PolicyJson = policy,
                ApprovedLeaveId = mark.LeaveId, ExcludedFromPercentage = mark.LeaveId.HasValue
            });
        }
        await manager.MarkAttendanceAsync(day.Id, entries);
        day.SaveRevision(Guid.NewGuid(), "strength-test", submitted, "test-roster", policy);
        await services.GetRequiredService<IAttendanceDayRepository>().UpdateAsync(day);
        await work.CompleteAsync();
    }

    private sealed record StrengthMark(Guid StudentId, AttendanceStatus Status, double Credit, double Denominator, bool HalfDay = false, Guid? LeaveId = null);
}
