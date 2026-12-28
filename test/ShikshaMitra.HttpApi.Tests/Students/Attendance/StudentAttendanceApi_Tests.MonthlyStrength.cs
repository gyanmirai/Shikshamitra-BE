using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.Attendance;

public partial class StudentAttendanceApi_Tests
{
    [Theory, TestTier(TestTraits.Tiers.Critical)]
    [InlineData("MonthlyStrengthAttendanceSummary", true)]
    [InlineData("MonthlyStrengthSummary", false)]
    [InlineData("MonthlyStrengthSummaryDateRange", false)]
    public async Task Monthly_strength_uses_first_and_last_applicable_school_day(string reportType, bool attendance)
    {
        var context = await ResolveSeededDivisionContextAsync();
        var division = await CreateDivisionAsync(context.StandardId, "MonthlyStrength");
        var reference = context.ReferenceDate.AddMonths(-1);
        var month = new DateTime(reference.Year, reference.Month, 1);
        var opening = month.AddDays(1);
        var closing = month.AddDays(2);
        await EnsureWorkingDateAsync(context, opening);
        await EnsureWorkingDateAsync(context, closing);
        var existing = await CreateEnrolledStudentAsync(context, "MonthlyExisting", division, attendanceStartDate: month);
        var joined = await CreateEnrolledStudentAsync(context, "MonthlyJoin", division, attendanceStartDate: closing);
        if (attendance)
        {
            await SaveDailyStrengthMarksAsync(context, division, opening, submitted: true,
                new StrengthMark(existing.StudentId, AttendanceStatus.Present, .5, 1, HalfDay: true));
            await SaveDailyStrengthMarksAsync(context, division, closing, submitted: true,
                new StrengthMark(joined.StudentId, AttendanceStatus.Absent, 0, 0, LeaveId: Guid.NewGuid()));
        }
        var input = new
        {
            ReportType = reportType, context.AcademicYearId, context.StandardId, DivisionId = division,
            StartDate = month, EndDate = month.AddMonths(1).AddDays(-1), Gender = "NotRecorded",
            Format = attendance ? "excel" : "pdf", ClientKey = Guid.NewGuid()
        };
        var preview = await PreviewMonthlyStrengthAsync(input);
        preview.GetProperty("totalCount").GetInt32().ShouldBe(2);
        var row = preview.GetProperty("rows")[0];
        row.GetProperty("Division").GetString().ShouldBe("Class total");
        row.GetProperty("Opening strength").GetString().ShouldBe("1");
        row.GetProperty("Closing strength").GetString().ShouldBe("2");
        row.TryGetProperty("Present", out _).ShouldBe(attendance);
        if (attendance)
        {
            row.GetProperty("Present").GetString().ShouldBe("1");
            row.GetProperty("Approved leave").GetString().ShouldBe("1");
            row.GetProperty("Denominator credit").GetString().ShouldBe("1");
            row.GetProperty("Attendance %").GetString().ShouldBe("50.00%");
        }
        var export = await QueueExportAsync(input);
        export.GetProperty("reportType").GetString().ShouldBe(reportType);
        export.GetProperty("request").GetProperty("gender").GetString().ShouldBe("NotRecorded");
        var fileName = export.GetProperty("fileName").GetString()!;
        var id = export.GetProperty("id").GetGuid();
        var history = await Client.GetFromJsonAsync<JsonElement>($"{AttendanceExportsUrl}?reportType={reportType}&search={fileName}", JsonOptions);
        history.GetProperty("items").EnumerateArray().ShouldContain(item => item.GetProperty("id").GetGuid() == id);
        if (attendance)
        {
            var data = await RunAndDownloadDailyStrengthAsync(export, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            using var book = new XLWorkbook(new MemoryStream(data));
            var sheet = book.Worksheet("Monthly Strength Attendance");
            var headings = preview.GetProperty("columns").EnumerateArray().Select(column => column.GetString()!).ToArray();
            for (var index = 0; index < headings.Length; index++)
            {
                sheet.Cell(1, index + 1).GetString().ShouldBe(headings[index]);
                for (var rowIndex = 0; rowIndex < preview.GetProperty("rows").GetArrayLength(); rowIndex++)
                {
                    var expected = preview.GetProperty("rows")[rowIndex].GetProperty(headings[index]).GetString() ?? "";
                    if ((headings[index] is "Opening date" or "Closing date") && DateTime.TryParseExact(expected,
                        "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                        expected = date.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
                    sheet.Cell(rowIndex + 2, index + 1).GetString().ShouldBe(expected);
                }
            }
        }
        else
        {
            var data = await RunAndDownloadDailyStrengthAsync(export, "application/pdf");
            System.Text.Encoding.ASCII.GetString(data.AsSpan(0, 5)).ShouldBe("%PDF-");
        }
    }

    [Fact, TestTier(TestTraits.Tiers.Critical)]
    public async Task Monthly_strength_date_range_groups_months_and_sums_divisions_at_their_independent_endpoints()
    {
        var seed = await ResolveSeededDivisionContextAsync();
        var context = seed with { StandardId = await CreateMonthlyStrengthClassAsync(seed) };
        var divisionA = await CreateDivisionAsync(context.StandardId, "MonthlyEarlier");
        var divisionB = await CreateDivisionAsync(context.StandardId, "MonthlyLater");
        var reference = context.ReferenceDate.AddMonths(-1);
        var month = new DateTime(reference.Year, reference.Month, 1);
        var from = month.AddDays(-1);
        var until = month.AddDays(2);
        for (var date = from; date <= until; date = date.AddDays(1)) await EnsureWorkingDateAsync(context, date);
        await CloseMonthlyDivisionOnAsync(context, divisionB, month);
        await CloseMonthlyDivisionOnAsync(context, divisionA, until);
        await CreateEnrolledStudentAsync(context, "MonthlyEarlyMember", divisionA, attendanceStartDate: from);
        var transfer = await CreateEnrolledStudentAsync(context, "MonthlyTransfer", divisionA, attendanceStartDate: from);
        await MoveStudentToDivisionAsync(transfer.StudentId, divisionB, until);
        await CreateEnrolledStudentAsync(context, "MonthlyLateMember", divisionB, attendanceStartDate: until);

        var preview = await PreviewMonthlyStrengthAsync(new
        {
            ReportType = "MonthlyStrengthSummaryDateRange", context.AcademicYearId, context.StandardId, StartDate = from, EndDate = until
        });
        var rows = preview.GetProperty("rows").EnumerateArray().ToArray();
        rows.Select(row => row.GetProperty("Month").GetString()).Distinct().ShouldBe(new[] { $"{from:yyyy-MM}", $"{month:yyyy-MM}" });
        var thisMonth = rows.Where(row => row.GetProperty("Month").GetString() == $"{month:yyyy-MM}").ToArray();
        var total = thisMonth.Single(row => row.GetProperty("Division").GetString() == "Class total");
        total.GetProperty("Opening date").GetString().ShouldBe($"{month:yyyy-MM-dd} to {month.AddDays(1):yyyy-MM-dd}");
        total.GetProperty("Closing date").GetString().ShouldBe($"{month.AddDays(1):yyyy-MM-dd} to {until:yyyy-MM-dd}");
        total.GetProperty("Opening strength").GetString().ShouldBe("2");
        total.GetProperty("Closing strength").GetString().ShouldBe("3");
        var late = thisMonth.Single(row => row.GetProperty("Division").GetString()!.StartsWith("MonthlyLater", StringComparison.Ordinal));
        late.GetProperty("Opening strength").GetString().ShouldBe("0");
        late.GetProperty("Closing strength").GetString().ShouldBe("2");
    }

    [Fact, TestTier(TestTraits.Tiers.Critical)]
    public async Task Monthly_strength_returns_no_rows_for_empty_gender_or_unscheduled_scope()
    {
        var context = await ResolveSeededDivisionContextAsync();
        var division = await CreateDivisionAsync(context.StandardId, "MonthlyGender");
        var date = context.ReferenceDate.AddDays(-6);
        await EnsureWorkingDateAsync(context, date);
        await CreateEnrolledStudentAsync(context, "MonthlyGenderNotRecorded", division);
        var preview = await PreviewMonthlyStrengthAsync(new
        {
            ReportType = "MonthlyStrengthSummaryDateRange", context.AcademicYearId, context.StandardId, DivisionId = division,
            StartDate = date, EndDate = date, Gender = "Male"
        });
        preview.GetProperty("totalCount").GetInt32().ShouldBe(0);
        await CloseMonthlyDivisionOnAsync(context, division, date);
        var closed = await PreviewMonthlyStrengthAsync(new
        {
            ReportType = "MonthlyStrengthSummaryDateRange", context.AcademicYearId, context.StandardId, DivisionId = division,
            StartDate = date, EndDate = date
        });
        closed.GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact, TestTier(TestTraits.Tiers.Critical)]
    public async Task Monthly_strength_rejects_partial_month_requests_cross_year_ranges_and_unsupported_gender_filters()
    {
        var context = await ResolveSeededDivisionContextAsync();
        var date = context.ReferenceDate.AddDays(-6);
        var invalidInputs = new[]
        {
            new { ReportType = "MonthlyStrengthSummary", context.AcademicYearId, StartDate = date, EndDate = date, Gender = (string?)null },
            new { ReportType = "MonthlyStrengthSummaryDateRange", context.AcademicYearId,
                StartDate = context.YearStartDate.AddDays(-1), EndDate = context.YearStartDate, Gender = (string?)null },
            new { ReportType = "DailyStrengthAttendanceSummary", context.AcademicYearId, StartDate = date, EndDate = date, Gender = (string?)"Male" },
            new { ReportType = "MonthlyStrengthSummaryDateRange", context.AcademicYearId, StartDate = date, EndDate = date, Gender = (string?)"Unknown" }
        };
        foreach (var input in invalidInputs)
        {
            using var response = await Client.PostAsJsonAsync(AttendanceBaseUrl + "/reports/preview", input, JsonOptions);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        }
    }

    private async Task<JsonElement> PreviewMonthlyStrengthAsync(object input)
    {
        using var response = await Client.PostAsJsonAsync(AttendanceBaseUrl + "/reports/preview", input, JsonOptions);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
    }

    private async Task<Guid> CreateMonthlyStrengthClassAsync(SeededDivisionContext context)
    {
        using var serviceScope = Factory.Services.CreateScope();
        var services = serviceScope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
        using var work = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var standard = await services.GetRequiredService<StandardManager>().CreateAsync(context.AcademicMediumStageId,
            $"Month-{Guid.NewGuid():N}", 8, null);
        await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(standard);
        await work.CompleteAsync();
        return standard.Id;
    }

    private async Task CloseMonthlyDivisionOnAsync(SeededDivisionContext context, Guid divisionId, DateTime date)
    {
        using var serviceScope = Factory.Services.CreateScope();
        var services = serviceScope.ServiceProvider;
        var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
        using var work = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var calendar = await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().GetAsync(item =>
            item.AcademicMediumId == context.AcademicMediumId && item.AcademicYearId == context.AcademicYearId && item.Status == CalendarStatus.Published);
        await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(new(Guid.NewGuid(), tenantId,
            calendar.Id, date, DayType.EmergencyClosure, "Monthly test division closure", appliesToAll: false,
            standardId: context.StandardId, divisionId: divisionId));
        await work.CompleteAsync();
    }
}
