using System;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Students)]
public class AdmissionReportsApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Route = "/api/student/enrollment/admissions/reports";

	[Theory]
	[InlineData("/api/student/enrollment/admissions/reports/exports", P.AdmissionReports.View)]
	[InlineData("/api/students/records/reports", P.Records_Reports.View)]
	[InlineData("/api/students/attendance/reports/exports", P.Attendance_Reports.View)]
	public async Task Report_view_alone_cannot_collect_files(string route, string view)
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, view);
		using var denied = await client.GetAsync($"{route}/{Guid.NewGuid()}/download");
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public void Report_permissions_match_at_both_boundaries()
	{
		typeof(AdmissionReportsController).GetCustomAttribute<RouteAttribute>()!.Template.ShouldBe(Route.TrimStart('/'));
		typeof(AdmissionReportsController).GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(P.AdmissionReports.View);
		typeof(AdmissionReportAppService).GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(P.AdmissionReports.View);
		typeof(AdmissionReportsController).GetMethod(nameof(AdmissionReportsController.Create))!
			.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(P.AdmissionReports.Add);
		typeof(AdmissionReportAppService).GetMethod(nameof(AdmissionReportAppService.CreateAsync))!
			.GetCustomAttribute<AuthorizeAttribute>()!.Policy.ShouldBe(P.AdmissionReports.Add);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Admission_source_access_alone_cannot_open_report_history()
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, P.AdmissionInquiries.View);
		using var response = await client.GetAsync(Route + "/exports");
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Admission_report_view_only_staff_can_preview_an_authorized_source()
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{P.AdmissionReports.View},{P.AdmissionInquiries.View}");
		var year = Factory.SeededAcademicYearId;
		using var options = await client.GetAsync(Route + $"/options?academicYearId={year:D}");
		options.StatusCode.ShouldBe(HttpStatusCode.OK, await options.Content.ReadAsStringAsync());
		using var catalog = JsonDocument.Parse(await options.Content.ReadAsStringAsync());
		var data = catalog.RootElement.GetProperty("data");
		data.GetProperty("canGenerate").GetBoolean().ShouldBeFalse();
		data.GetProperty("reportTypes").GetArrayLength().ShouldBe(1);
		data.GetProperty("reportTypes")[0].GetString().ShouldBe("Inquiry");

		using var preview = await client.PostAsJsonAsync(Route + "/preview",
			new AdmissionReportInput { ReportType = "Inquiry", AcademicYearId = year }, JsonOptions);
		preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
		using var body = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
		var result = body.RootElement.GetProperty("data");
		result.GetProperty("columns").GetArrayLength().ShouldBeGreaterThan(0);
		result.TryGetProperty("subjectIds", out _).ShouldBeFalse();
		result.TryGetProperty("relatedSetupCaseIds", out _).ShouldBeFalse();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Admission_report_view_cannot_generate_named_export_without_add()
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{P.AdmissionReports.View},{P.AdmissionInquiries.View}");
		using var response = await client.PostAsJsonAsync(Route + "/exports", new AdmissionReportInput
		{
			ReportType = "Inquiry", AcademicYearId = Guid.NewGuid(), ClientKey = Guid.NewGuid().ToString()
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
	}
}
