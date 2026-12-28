using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students.Records;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Students.Attendance;

public partial class StudentAttendanceApi_Tests
{
    private const string AttendanceExportsUrl = AttendanceBaseUrl + "/reports/exports";

    [Fact, TestTier(TestTraits.Tiers.Critical)]
    public async Task Enhanced_attendance_reports_share_filtered_preview_and_export_columns()
    {
        var context = await ResolveSeededDivisionContextAsync();
        var date = context.ReferenceDate;
        var first = await CreateDivisionAsync(context.StandardId, "EnhancedAttendanceFirst");
        var second = await CreateDivisionAsync(context.StandardId, "EnhancedAttendanceSecond");
        var present = await CreateEnrolledStudentAsync(context, "EnhancedAttendancePresent", first);
        var absent = await CreateEnrolledStudentAsync(context, "EnhancedAttendanceAbsent", second);
        await EnsureWorkingDateAsync(context, date);
        await SaveDailyStrengthMarksAsync(context, first, date, true, new StrengthMark(present.StudentId, AttendanceStatus.Present, .5, 1, HalfDay: true));
        await SaveDailyStrengthMarksAsync(context, second, date, true, new StrengthMark(absent.StudentId, AttendanceStatus.Absent, 0, 1));
        var criteria = new AttendanceReportCriteria
        {
            BoardIds = [context.AcademicBoardId], MediumIds = [context.AcademicMediumId], ClassIds = [context.StandardId], DivisionIds = [first, second],
            Genders = ["NotRecorded"]
        };
        foreach (var type in new[] { "EligibleRegister", "DailyStrengthAttendanceSummary", "DailyStrengthGenderSummary", "MonthlyStrengthAttendanceSummary", "MonthlyStrengthSummary", "MonthlyStrengthSummaryDateRange" })
        {
            var monthly = type is "MonthlyStrengthAttendanceSummary" or "MonthlyStrengthSummary";
            var start = monthly ? new DateTime(date.Year, date.Month, 1) : date;
            var end = monthly ? start.AddMonths(1).AddDays(-1) : date;
            var request = new AttendanceRegisterExportInput { AcademicYearId = context.AcademicYearId, ReportType = type, StartDate = start, EndDate = end,
                Criteria = criteria, MaxResultCount = 100, Format = "excel", ClientKey = Guid.NewGuid().ToString() };
            using var response = await Client.PostAsJsonAsync(AttendanceBaseUrl + "/reports/preview", request, JsonOptions);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var preview = (await response.Content.ReadFromJsonAsync<AttendanceReportPreviewDto>(JsonOptions))!;
            preview.TotalCount.ShouldBeGreaterThan(0);
            preview.Columns.ShouldContain("Board");
            preview.Columns.ShouldContain("Medium");
            preview.Columns.ShouldContain("Class");
            preview.Columns.ShouldContain("Division");
            preview.Summary.ShouldNotBeNull();
            if (type == "EligibleRegister")
            {
                preview.Columns.ShouldContain("GR Number");
                preview.Columns.ShouldContain("Student");
                preview.Summary["Total Students"].ShouldBe("2");
                preview.Summary["Attendance %"].ShouldBe("25.00%");
            }
            else if (type.StartsWith("Daily", StringComparison.Ordinal))
            {
                preview.Summary["Total Students"].ShouldBe("2");
                preview.Summary["Attendance %"].ShouldBe("25.00%");
                preview.Rows.ShouldContain(row => row["Division"] == "Class total");
            }
            else preview.Columns.ShouldContain("Net Change");

            var excel = await RunAndDownloadDailyStrengthAsync(await QueueExportAsync(request), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            using var workbook = new XLWorkbook(new MemoryStream(excel));
            var sheet = workbook.Worksheet(1);
            for (var column = 0; column < preview.Columns.Length; column++) sheet.Cell(1, column + 1).GetString().ShouldBe(preview.Columns[column]);
            request.Format = "pdf";
            request.ClientKey = Guid.NewGuid().ToString();
            var pdf = await RunAndDownloadDailyStrengthAsync(await QueueExportAsync(request), "application/pdf");
            System.Text.Encoding.ASCII.GetString(pdf.AsSpan(0, 5)).ShouldBe("%PDF-");
        }
        var low = new AttendanceReportRequest { AcademicYearId = context.AcademicYearId, ReportType = "EligibleRegister", StartDate = date, EndDate = date,
            Criteria = new() { DivisionIds = [first, second], AttendanceStatuses = ["BelowTarget"], RecordingStatuses = ["Complete"] } };
        using var filtered = await Client.PostAsJsonAsync(AttendanceBaseUrl + "/reports/preview", low, JsonOptions);
        filtered.StatusCode.ShouldBe(HttpStatusCode.OK, await filtered.Content.ReadAsStringAsync());
        (await filtered.Content.ReadFromJsonAsync<AttendanceReportPreviewDto>(JsonOptions))!.TotalCount.ShouldBe(2);
        low.Criteria.DivisionIds = [Guid.NewGuid()];
        using var outside = await Client.PostAsJsonAsync(AttendanceBaseUrl + "/reports/preview", low, JsonOptions);
        outside.StatusCode.ShouldBe(HttpStatusCode.OK, await outside.Content.ReadAsStringAsync());
        (await outside.Content.ReadFromJsonAsync<AttendanceReportPreviewDto>(JsonOptions))!.TotalCount.ShouldBe(0);
    }

    [Fact, TestTier(TestTraits.Tiers.Critical)]
    public async Task View_only_attendance_staff_cannot_queue_exports()
    {
        using var client = CreateClientAs(Guid.NewGuid());
        client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.View);
        using var response = await client.PostAsJsonAsync(AttendanceExportsUrl, new { clientKey = Guid.NewGuid() }, JsonOptions);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    [Fact, TestTier(TestTraits.Tiers.Critical)]
    public async Task Attendance_exports_are_idempotent_and_excluded_from_record_history()
    {
        var context = await ResolveSeededDivisionContextAsync();
        var division = await CreateDivisionAsync(context.StandardId, "AttendanceExport");
        await CreateEnrolledStudentAsync(context, "AttendanceExportHistory", division);
        var request = ExportRequest(context, division, "pdf");
        var job = await QueueExportAsync(request);
        (await QueueExportAsync(request)).GetProperty("id").GetGuid().ShouldBe(job.GetProperty("id").GetGuid());
        job.GetProperty("canCancel").GetBoolean().ShouldBeTrue();

        var id = job.GetProperty("id").GetGuid();
        var attendanceHistory = await Client.GetFromJsonAsync<JsonElement>($"{AttendanceExportsUrl}?reportType=EligibleRegister&search=eligible", JsonOptions);
        attendanceHistory.GetProperty("items").EnumerateArray().ShouldContain(row => row.GetProperty("id").GetGuid() == id);
        var fileName = job.GetProperty("fileName").GetString()!;
        var nameSearch = await Client.GetFromJsonAsync<JsonElement>($"{AttendanceExportsUrl}?search={fileName}", JsonOptions);
        nameSearch.GetProperty("items").EnumerateArray().ShouldContain(row => row.GetProperty("id").GetGuid() == id);
        var recordsHistory = await Client.GetFromJsonAsync<JsonElement>("/api/students/records/reports", JsonOptions);
        recordsHistory.GetProperty("items").EnumerateArray().ShouldNotContain(row => row.GetProperty("id").GetGuid() == id);

        using var cancel = await Client.PostAsync($"{AttendanceExportsUrl}/{id}/cancel", null);
        cancel.StatusCode.ShouldBe(HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        (await cancel.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("status").GetString().ShouldBe("Cancelled");
    }

    [Theory, TestTier(TestTraits.Tiers.Critical)]
    [InlineData("pdf", "application/pdf")]
    [InlineData("excel", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    public async Task Queued_attendance_export_generates_downloadable_file(string format, string contentType)
    {
        var context = await ResolveSeededDivisionContextAsync();
        var division = await CreateDivisionAsync(context.StandardId, "EligibleExport");
        await CreateEnrolledStudentAsync(context, "EligibleExportRow", division);
        await CreateEnrolledStudentAsync(context, "EligibleExportSecondRow", division);
        var job = await QueueExportAsync(ExportRequest(context, division, format));
        var id = job.GetProperty("id").GetGuid();

        using (var scope = Factory.Services.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
            await scope.ServiceProvider.GetRequiredService<StudentRecordReportRunner>().RunAsync(id);

        var ready = await Client.GetFromJsonAsync<JsonElement>($"{AttendanceExportsUrl}?search=report%20ready", JsonOptions);
        ready.GetProperty("items").EnumerateArray().ShouldContain(row =>
            row.GetProperty("id").GetGuid() == id && row.GetProperty("rowCount").GetInt32() == 2, ready.ToString());
        using var response = await Client.GetAsync($"{AttendanceExportsUrl}/{id}/download");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Headers.CacheControl.ShouldNotBeNull();
        response.Headers.CacheControl.NoStore.ShouldBeTrue();
        response.Content.Headers.ContentType!.MediaType.ShouldBe(contentType);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        if (format == "pdf")
            System.Text.Encoding.ASCII.GetString(bytes.AsSpan(0, 5)).ShouldBe("%PDF-");
        else
        {
            using var workbook = new XLWorkbook(new MemoryStream(bytes));
            var sheet = workbook.Worksheet("Eligible Attendance Register");
            sheet.Cell(1, 2).GetString().ShouldBe("Student");
            var names = new[] { sheet.Cell(2, 2).GetString(), sheet.Cell(3, 2).GetString() };
            names.ShouldContain(name => name.Contains("EligibleExportRow", StringComparison.Ordinal));
            names.ShouldContain(name => name.Contains("EligibleExportSecondRow", StringComparison.Ordinal));
        }
    }

    private static object ExportRequest(SeededDivisionContext context, Guid division, string format) => new
    {
        context.AcademicYearId,
        BoardId = context.AcademicBoardId,
        EducationMediumId = context.AcademicMediumId,
        context.StandardId,
        DivisionId = division,
        StartDate = context.ReferenceDate,
        EndDate = context.ReferenceDate,
        ClientKey = Guid.NewGuid(),
        Format = format,
    };

    private async Task<JsonElement> QueueExportAsync(object request)
    {
        using var response = await Client.PostAsJsonAsync(AttendanceExportsUrl, request, JsonOptions);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
    }
}
