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
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.Records;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Students)]
public class StudentBirthdaysPostgres_Tests(StudentRecordsApplicationPostgresTestFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<StudentRecordsApplicationPostgresTestFactory>
{
	[StudentRecordsApplicationPostgresFact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Birthday_pages_include_leap_observance_and_can_repeat_a_student_across_years()
	{
		var leapStudent = await SeedEnrolledStudentAsync("BirthdayOccurrenceLeap", new DateTimeOffset(2012, 2, 28, 18, 30, 0, TimeSpan.Zero));
		var regularStudent = await SeedEnrolledStudentAsync("BirthdayOccurrenceUsual", new DateTimeOffset(2012, 2, 28, 0, 0, 0, TimeSpan.Zero));
		await SeedEnrolledStudentAsync("BirthdayOccurrenceInvalidOld", DateTimeOffset.MinValue);
		await SeedEnrolledStudentAsync("BirthdayOccurrenceInvalidFuture", DateTimeOffset.MaxValue);
		var range = $"/api/students/records/birthdays?academicYearId={Factory.SeededAcademicYearId}&period=custom&search=BirthdayOccurrence";

		var first = await ReadAsync($"{range}&startDate=2023-02-28&endDate=2024-02-28&maxResultCount=2");
		first.GetProperty("totalCount").GetInt64().ShouldBe(3);
		var firstItems = first.GetProperty("items");
		firstItems.GetArrayLength().ShouldBe(2);
		firstItems[0].GetProperty("occurrenceDate").GetString().ShouldBe("2023-02-28");
		firstItems[1].GetProperty("occurrenceDate").GetString().ShouldBe("2023-02-28");
		firstItems[0].GetProperty("studentId").GetGuid().ShouldBe(leapStudent);
		firstItems[1].GetProperty("studentId").GetGuid().ShouldBe(regularStudent);
		firstItems[0].GetProperty("canOpenProfile").GetBoolean().ShouldBeFalse();
		firstItems[0].TryGetProperty("dateOfBirth", out _).ShouldBeFalse();

		var second = await ReadAsync($"{range}&startDate=2023-02-28&endDate=2024-02-28&maxResultCount=2&skipCount=2");
		second.GetProperty("totalCount").GetInt64().ShouldBe(3);
		var secondItems = second.GetProperty("items");
		secondItems.GetArrayLength().ShouldBe(1);
		secondItems[0].GetProperty("studentId").GetGuid().ShouldBe(regularStudent);
		secondItems[0].GetProperty("occurrenceDate").GetString().ShouldBe("2024-02-28");

		var leapYear = await ReadAsync($"{range}&startDate=2024-02-29&endDate=2024-02-29");
		leapYear.GetProperty("totalCount").GetInt64().ShouldBe(1);
		leapYear.GetProperty("items")[0].GetProperty("studentId").GetGuid().ShouldBe(leapStudent);

		var beforeBirth = await ReadAsync($"{range}&startDate=2010-02-28&endDate=2010-03-01");
		beforeBirth.GetProperty("totalCount").GetInt64().ShouldBe(0);

		await VerifyBirthdayReportAsync(regularStudent);
	}

	private async Task VerifyBirthdayReportAsync(Guid regularStudent)
	{
		const string reportsUrl = "/api/students/records/reports";
		var birthdayFrom = new DateOnly(2023, 2, 28);
		var birthdayTo = new DateOnly(2024, 2, 28);
		var reportScope = $"academicYearId={Factory.SeededAcademicYearId}&divisionId={Factory.SeededDivisionId}&maxResultCount=100";
		var roster = await ReadAsync($"/api/students/records/birthdays?{reportScope}&period=custom&startDate=2023-02-28&endDate=2024-02-28");
		using var reportResponse = await Client.GetAsync($"{reportsUrl}/preview?{reportScope}&reportType=BirthdayWishList&birthdayFrom=2023-02-28&birthdayTo=2024-02-28");
		reportResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await reportResponse.Content.ReadAsStringAsync());
		var report = await reportResponse.Content.ReadFromJsonAsync<JsonElement>();
		report.GetProperty("columns").EnumerateArray().Select(column => column.GetString()).ShouldBe(["Student", "Class", "Division", "Birthday"]);
		report.GetProperty("totalCount").GetInt64().ShouldBe(roster.GetProperty("totalCount").GetInt64());
		var expected = roster.GetProperty("items").EnumerateArray().Select(row => (
			Student: row.GetProperty("studentName").GetString(), Class: row.GetProperty("standardName").GetString(),
			Division: row.GetProperty("divisionName").GetString(),
			Birthday: DateOnly.Parse(row.GetProperty("occurrenceDate").GetString()!, CultureInfo.InvariantCulture).ToString("dd MMM", CultureInfo.InvariantCulture)));
		var actual = report.GetProperty("rows").EnumerateArray().Select(row => (
			row.GetProperty("Student").GetString(), row.GetProperty("Class").GetString(), row.GetProperty("Division").GetString(),
			row.GetProperty("Birthday").GetString() ?? throw new InvalidOperationException("A birthday occurrence must have a display date.")));
		actual.ShouldBe(expected);
		report.TryGetProperty("exportSubjects", out _).ShouldBeFalse();

		using var create = await Client.PostAsJsonAsync(reportsUrl, new StudentRecordReportInput
		{
			ReportType = "BirthdayWishList", AcademicYearId = Factory.SeededAcademicYearId, DivisionId = Factory.SeededDivisionId,
			BirthdayFrom = birthdayFrom, BirthdayTo = birthdayTo, ClientKey = Guid.NewGuid().ToString("N")
		});
		create.StatusCode.ShouldBe(HttpStatusCode.OK, await create.Content.ReadAsStringAsync());
		var job = (await create.Content.ReadFromJsonAsync<StudentRecordReportJobDto>())!;
		job.Request.BirthdayFrom.ShouldBe(birthdayFrom);
		job.Request.BirthdayTo.ShouldBe(birthdayTo);
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		await services.ServiceProvider.GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);

		var downloadUrl = $"{reportsUrl}/{job.Id}/download";
		using var download = await Client.GetAsync(downloadUrl);
		download.StatusCode.ShouldBe(HttpStatusCode.OK, await download.Content.ReadAsStringAsync());
		using var workbook = new XLWorkbook(new MemoryStream(await download.Content.ReadAsByteArrayAsync()));
		var worksheet = workbook.Worksheet("BirthdayWishList");
		worksheet.LastColumnUsed()!.ColumnNumber().ShouldBe(4);
		worksheet.Cell(1, 4).GetString().ShouldBe("Birthday");
		worksheet.RowsUsed().Skip(1).Select(row => (row.Cell(1).GetString(), row.Cell(2).GetString(), row.Cell(3).GetString(), row.Cell(4).GetString()))
			.ShouldBe(expected.Select(row => (row.Student ?? "", row.Class ?? "", row.Division ?? "", row.Birthday)));

		// Grant profile eligibility for one fixture while retaining Birthday-only visibility for the others.
		using (var uow = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var repository = services.ServiceProvider.GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>();
			var approved = new StudentRecordLegacyOverride(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId), regularStudent, Guid.NewGuid(), "Verified fixture enrollment", null);
			approved.Decide(Guid.NewGuid(), true, null, DateTime.UtcNow);
			await repository.InsertAsync(approved);
			await uow.CompleteAsync();
		}
		var enhancedInput = new StudentRecordReportInput
		{
			ReportType = "BirthdayWishList", AcademicYearId = Factory.SeededAcademicYearId,
			ListFilters = new() { DivisionIds = [Factory.SeededDivisionId], BoardIds = [Factory.SeededBoardId] },
			BirthdayFrom = birthdayFrom, BirthdayTo = birthdayTo, AgeAsOf = new DateOnly(2023, 3, 2)
		};
		var enhanced = await Client.GetFromJsonAsync<StudentRecordReportPreviewDto>($"{reportsUrl}/preview?academicYearId={Factory.SeededAcademicYearId}&reportType=BirthdayWishList&birthdayFrom=2023-02-28&birthdayTo=2024-02-28&ageAsOf=2023-03-02&maxResultCount=100&listFilters.enhanced=true&listFilters.divisionIds[0]={Factory.SeededDivisionId}&listFilters.boardIds[0]={Factory.SeededBoardId}");
		enhanced!.Columns.ShouldBe(["Student", "Class", "Division", "Birthday Date", "Day", "Age"]);
		enhanced.TotalCount.ShouldBe(report.GetProperty("totalCount").GetInt64());
		enhanced.Rows.Where(row => row["Student"] == "BirthdayOccurrenceUsual Fixture").ShouldAllBe(row => row["Age"] == "11y 0m 2d");
		enhanced.Rows.Where(row => row["Student"] == "BirthdayOccurrenceLeap Fixture").ShouldAllBe(row => row["Age"] == null);
		enhanced.Summary!["Total Birthdays"].ShouldBe((int)enhanced.TotalCount);
		StudentBirthdayReportQueryService.FormatAge(new DateOnly(2016, 2, 29), new DateOnly(2025, 2, 28)).ShouldBe("9y 0m 0d");
		StudentBirthdayReportQueryService.FormatAge(new DateOnly(2015, 3, 1), new DateOnly(2025, 2, 28)).ShouldBe("9y 11m 27d");
		foreach (var format in new[] { "excel", "pdf" })
		{
			enhancedInput.Format = format;
			enhancedInput.ClientKey = Guid.NewGuid().ToString("N");
			using var response = await Client.PostAsJsonAsync(reportsUrl, enhancedInput);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			var enhancedJob = (await response.Content.ReadFromJsonAsync<StudentRecordReportJobDto>())!;
			await services.ServiceProvider.GetRequiredService<StudentRecordReportRunner>().RunAsync(enhancedJob.Id);
			using var file = await Client.GetAsync($"{reportsUrl}/{enhancedJob.Id}/download");
			file.StatusCode.ShouldBe(HttpStatusCode.OK, await file.Content.ReadAsStringAsync());
			if (format == "pdf") file.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
			else
			{
				using var enhancedWorkbook = new XLWorkbook(new MemoryStream(await file.Content.ReadAsByteArrayAsync()));
				var enhancedSheet = enhancedWorkbook.Worksheet(1);
				enhancedSheet.Row(1).Cells(1, enhanced.Columns.Count).Select(cell => cell.GetString()).ShouldBe(enhanced.Columns);
				enhancedSheet.RowsUsed().Count().ShouldBe((int)enhanced.TotalCount + 1);
				enhancedSheet.RowsUsed().Skip(1).Where(row => row.Cell(1).GetString() == "BirthdayOccurrenceUsual Fixture").ShouldAllBe(row => row.Cell(6).GetString() == "11y 0m 2d");
			}
		}

		using (var uow = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var repository = services.ServiceProvider.GetRequiredService<IStudentRepository>();
			var student = await repository.GetRegistrationAggregateAsync(regularStudent);
			var details = student!.AdditionalDetail!;
			details.UpdateDetails(new DateTimeOffset(2012, 3, 1, 0, 0, 0, TimeSpan.Zero), details.Gender,
				details.DateOfInquiry, details.InquiryPreferenceId, details.PreviousSchool);
			await repository.UpdateAsync(student);
			await uow.CompleteAsync();
		}

		using var stale = await Client.GetAsync(downloadUrl);
		stale.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await stale.Content.ReadAsStringAsync());
		var staleError = await stale.Content.ReadFromJsonAsync<JsonElement>();
		staleError.GetProperty("errorCode").GetString().ShouldBe("Students:Records:ReportAuthorityChanged");
	}

	private async Task<JsonElement> ReadAsync(string url)
	{
		using var response = await Client.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
	}

	private async Task<Guid> SeedEnrolledStudentAsync(string name, DateTimeOffset dateOfBirth)
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var studentId = Guid.NewGuid();
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
		var repository = services.ServiceProvider.GetRequiredService<IStudentRepository>();
		var student = Student.CreateDirectRegistration(studentId, tenantId, name, null, "Fixture",
			Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId,
			Factory.SeededMediumStageId, Factory.SeededStandardId, Factory.SeededDivisionId, dateOfBirth,
			GenderEnum.Female, "9999999999");
		student.MoveToAdmission();
		student.AssignDivision(Factory.SeededDivisionId);
		student.ApproveAdmission();
		await repository.InsertAsync(student);
		await uow.CompleteAsync();
		return studentId;
	}
}
