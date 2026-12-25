using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Finance.Accounts.Reconciliation;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
public class CommunicationReportApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Url = "/api/app/communication-report";
	private static readonly Guid Tenant = Guid.Parse(TestAuthHandler.TestTenantId);
	private static readonly Guid Owner = Guid.Parse(TestAuthHandler.TestUserId);

	[Fact]
	public async Task PreviewAndPdfUseTheSelectedYearAndTheConfirmedSchoolDateRange()
	{
		var (year, otherYear) = await SeedAnnouncementsAsync();
		var options = await Client.GetFromJsonAsync<CommunicationReportOptions>($"{Url}/options?academicYearId={year}", JsonOptions);
		options!.AcademicYearId.ShouldBe(year);
		options.Reports.Select(report => report.Id).ShouldContain("Communication.ANN-01");

		var request = new CommunicationReportRequest
		{
			ReportType = "Communication.ANN-01", Format = "pdf", PageSize = 1,
			Filters = new() { AcademicYearId = year, FromDate = new(2095, 4, 1), ToDate = new(2095, 4, 1) }
		};
		using var previewResponse = await Client.PostAsJsonAsync($"{Url}/preview", request);
		previewResponse.EnsureSuccessStatusCode();
		var report = await previewResponse.Content.ReadFromJsonAsync<CommunicationReportPreview>(JsonOptions);
		report!.TotalCount.ShouldBe(1);
		report.Rows.Single()["Title"].ShouldBe("REPORT-IN-RANGE");
		report.NormalizedFilters.DateBasis.ShouldBe("published");
		AssertNoInternalIdentifiers(report);

		using var wrongDates = await Client.PostAsJsonAsync($"{Url}/preview",
			request with { Filters = request.Filters with { FromDate = new(2095, 3, 31) } });
		wrongDates.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var unavailable = await Client.GetAsync($"{Url}/options?academicYearId={Guid.NewGuid()}");
		unavailable.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var queuedResponse = await Client.PostAsJsonAsync($"{Url}/exports", request);
		queuedResponse.EnsureSuccessStatusCode();
		var queued = (await queuedResponse.Content.ReadFromJsonAsync<CommunicationReportQueued>(JsonOptions))!;
		var otherHistory = await Client.GetFromJsonAsync<CommunicationReportExport[]>($"{Url}/exports?academicYearId={otherYear}", JsonOptions);
		otherHistory!.ShouldNotContain(job => job.JobId == queued.JobId);

		using (var scope = Factory.Services.CreateScope())
		{
			var job = scope.ServiceProvider.GetRequiredService<CommunicationReportExportJob>();
			await job.ExecuteAsync(new(queued.JobId, Tenant, Owner));
		}
		using var wrongYear = await Client.GetAsync($"{Url}/exports/{queued.JobId}/download?academicYearId={otherYear}");
		wrongYear.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var pdf = await Client.GetAsync($"{Url}/exports/{queued.JobId}/download?academicYearId={year}");
		pdf.EnsureSuccessStatusCode();
		pdf.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
		var printed = ReceiptPdfTextReader.Read(await pdf.Content.ReadAsByteArrayAsync());
		printed.ShouldContain("Announcement register");
		printed.ShouldContain("Academic year");
		printed.ShouldContain("Published date");
		printed.ShouldContain("REPORT-IN-RANGE");
		printed.ShouldNotContain("REPORT-OTHER-YEAR");
		printed.ShouldNotContain("REPORT-NEXT-DAY");
		printed.ShouldNotContain("Announcement ID");
		printed.ShouldContain("Page 1 of 1");
	}

	[Fact]
	public async Task RegistersShowManagedOccurrencesAndCurrentGroupsForTheSelectedYear()
	{
		Guid yearId;
		Guid meetingId;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Tenant);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var year = await services.GetRequiredService<AcademicYearManager>()
				.CreateAsync("Report calendar " + Guid.NewGuid().ToString("N")[..8], new(2097, 4, 1), new(2098, 3, 31));
			yearId = (await services.GetRequiredService<IAcademicYearRepository>().InsertAsync(year, true)).Id;
			var schedules = services.GetRequiredService<IRepository<SchoolSchedule, Guid>>();
			meetingId = (await schedules.InsertAsync(MakeSchedule(yearId, Owner, "Meeting", "Owned meeting"), true)).Id;
			await schedules.InsertAsync(MakeSchedule(yearId, Guid.NewGuid(), "Meeting", "Unmanaged meeting"), true);
			await schedules.InsertAsync(MakeSchedule(yearId, Owner, "Event", "Owned event"), true);
			await services.GetRequiredService<IRepository<Group, Guid>>()
				.InsertAsync(Group.Create(Guid.NewGuid(), Tenant, yearId, "School committee", "<p>Staff &amp; students</p><p>Review meetings</p>"), true);
			await uow.CompleteAsync();
		}

		var request = new CommunicationReportRequest
		{
			ReportType = "Communication.MTG-01",
			Filters = new() { AcademicYearId = yearId, FromDate = new(2097, 4, 1), ToDate = new(2097, 4, 2) }
		};
		var meetings = await ReadPreviewAsync(request);
		meetings.TotalCount.ShouldBe(2);
		meetings.Rows.Select(row => row["Title"]).Distinct().ShouldBe(["Owned meeting"]);
		meetings.Rows.Select(row => row["Start"]).ShouldBe(["01 Apr 2097 09:00", "02 Apr 2097 09:00"]);

		var events = await ReadPreviewAsync(request with { ReportType = "Communication.EVT-01" });
		events.TotalCount.ShouldBe(1);
		events.Rows.Single()["Title"].ShouldBe("Owned event");

		var groups = await ReadPreviewAsync(request with
		{
			ReportType = "Communication.GRP-01", Filters = new() { AcademicYearId = yearId, Search = "committee" }
		});
		groups.Rows.Single()["GroupName"].ShouldBe("School committee");
		groups.Rows.Single()["Total"].ShouldBe("0");
		foreach (var format in new[] { "pdf", "excel" })
		{
			using var groupResponse = await Client.PostAsJsonAsync($"{Url}/exports", request with
			{
				ReportType = "Communication.GRP-01", Format = format,
				Filters = new() { AcademicYearId = yearId, Search = "committee" }
			});
			groupResponse.EnsureSuccessStatusCode();
			var groupJob = (await groupResponse.Content.ReadFromJsonAsync<CommunicationReportQueued>(JsonOptions))!;
			using (var scope = Factory.Services.CreateScope())
				await scope.ServiceProvider.GetRequiredService<CommunicationReportExportJob>().ExecuteAsync(new(groupJob.JobId, Tenant, Owner));
			using var download = await Client.GetAsync($"{Url}/exports/{groupJob.JobId}/download?academicYearId={yearId}");
			download.EnsureSuccessStatusCode();
			var bytes = await download.Content.ReadAsByteArrayAsync();
			if (format == "pdf")
			{
				var printed = ReceiptPdfTextReader.Read(bytes);
				printed.ShouldContain("Staff & students");
				printed.ShouldContain("Review meetings");
				printed.ShouldNotContain("<p>");
				printed.ShouldNotContain("&amp;");
			}
			else
			{
				using var groupWorkbook = new XLWorkbook(new MemoryStream(bytes));
				groupWorkbook.Worksheet(1).Cell(2, 2).GetString().ShouldBe("Staff & students\nReview meetings");
			}
		}

		using var queuedResponse = await Client.PostAsJsonAsync($"{Url}/exports", request);
		queuedResponse.EnsureSuccessStatusCode();
		var queued = (await queuedResponse.Content.ReadFromJsonAsync<CommunicationReportQueued>(JsonOptions))!;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var job = services.GetRequiredService<CommunicationReportExportJob>();
			await job.ExecuteAsync(new(queued.JobId, Tenant, Owner));
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Tenant);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var export = await services.GetRequiredService<IHrReportExportJobRepository>().GetAsync(queued.JobId);
			var scheduleIds = JsonSerializer.Deserialize<Guid[]>(export.ExtraProperties[CommunicationReportExportFile.ScheduleIds].ToString()!);
			scheduleIds.ShouldBe([meetingId]);
			await uow.CompleteAsync();
		}
		using var excel = await Client.GetAsync($"{Url}/exports/{queued.JobId}/download?academicYearId={yearId}");
		excel.EnsureSuccessStatusCode();
		using var content = new MemoryStream(await excel.Content.ReadAsByteArrayAsync());
		using var workbook = new XLWorkbook(content);
		var sheet = workbook.Worksheet(1);
		sheet.Row(1).CellsUsed().Select(cell => cell.GetString())
			.ShouldBe(meetings.Columns.Select(column => column.Label));
		sheet.CellsUsed().Select(cell => cell.GetString()).ShouldNotContain(meetingId.ToString());
	}

	private async Task<CommunicationReportPreview> ReadPreviewAsync(CommunicationReportRequest request)
	{
		using var response = await Client.PostAsJsonAsync($"{Url}/preview", request);
		response.EnsureSuccessStatusCode();
		var report = (await response.Content.ReadFromJsonAsync<CommunicationReportPreview>(JsonOptions))!;
		AssertNoInternalIdentifiers(report);
		return report;
	}

	private static void AssertNoInternalIdentifiers(CommunicationReportPreview report)
	{
		report.Columns.ShouldNotContain(column => column.Label.EndsWith(" ID", StringComparison.OrdinalIgnoreCase));
		foreach (var row in report.Rows)
		{
			row.ContainsKey("Id").ShouldBeFalse();
			row.ContainsKey("Occurrence").ShouldBeFalse();
			row.Keys.ShouldBe(report.Columns.Select(column => column.Id), ignoreOrder: true);
		}
	}

	private static SchoolSchedule MakeSchedule(Guid yearId, Guid organizer, string kind, string title)
	{
		var entry = new SchoolSchedule(Guid.NewGuid(), Tenant, yearId, organizer, DateTimeOffset.UtcNow);
		var state = new SchoolScheduleState
		{
			Form = new()
			{
				Id = entry.Id, AcademicYearId = yearId, Title = title, Kind = kind,
				StartLocal = new(2097, 4, 1, 9, 0, 0), EndLocal = new(2097, 4, 1, 10, 0, 0),
				Repeat = kind == "Meeting" ? new() { Frequency = "Daily", EndMode = "After", Count = 2 } : null
			}
		};
		state.Save(entry);
		return entry;
	}

	private async Task<(Guid Year, Guid OtherYear)> SeedAnnouncementsAsync()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Tenant);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var repository = services.GetRequiredService<IAcademicYearRepository>();
		var manager = services.GetRequiredService<AcademicYearManager>();
		var marker = Guid.NewGuid().ToString("N")[..10];
		var year = await repository.InsertAsync(await manager.CreateAsync("Comm " + marker, new(2095, 4, 1), new(2096, 3, 31)), true);
		var other = await repository.InsertAsync(await manager.CreateAsync("Other " + marker, new(2096, 4, 1), new(2097, 3, 31)), true);
		var campaigns = services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
		await InsertAsync(year.Id, "REPORT-IN-RANGE", new(2095, 3, 31, 18, 30, 0, TimeSpan.Zero));
		await InsertAsync(year.Id, "REPORT-NEXT-DAY", new(2095, 4, 1, 18, 30, 0, TimeSpan.Zero));
		await InsertAsync(other.Id, "REPORT-OTHER-YEAR", new(2095, 3, 31, 18, 30, 0, TimeSpan.Zero));
		await uow.CompleteAsync();
		return (year.Id, other.Id);

		Task<CommunicationCampaign> InsertAsync(Guid yearId, string title, DateTimeOffset time) =>
			campaigns.InsertAsync(new CommunicationCampaign(Guid.NewGuid(), Tenant)
			{
				AcademicYearId = yearId, Title = title, CampaignType = "Announcement",
				Status = CommunicationCampaignStatus.Sent, PublishedAt = time,
			}, autoSave: true);
	}
}
