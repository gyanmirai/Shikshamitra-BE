using System;
using System.IO;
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
