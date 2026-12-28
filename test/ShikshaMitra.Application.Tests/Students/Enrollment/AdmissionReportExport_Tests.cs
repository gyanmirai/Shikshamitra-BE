using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Common.Excel;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Records;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Admission_report_export_matches_preview_and_keeps_requesters_and_report_families_separate() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateAcademicFilterFixtureAsync();
			var document = new AdmissionDocumentRequirement { Code = "REPORTDOC", Name = "Report certificate" };
			var documentFixture = await CreateReportDocumentFixtureAsync(HandoffPolicy(document));
			await AddReportEvidenceAsync(documentFixture, document, version: 1, decision: "rejected");
			var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(fixture.Offering.AdmissionCycleId))).AcademicYearId;
			var proof = await CreateReportReleaseProofAsync();
			var second = await CreateReportReleaseProofAsync();
			foreach (var permission in new[] { P.AdmissionReports.View, P.AdmissionReports.Add, P.AdmissionInquiries.View, P.AdmissionApplications.View, P.StudentOnboarding.View, P.AdmissionDocuments.View })
			{
				await SetReportProofGrantAsync(proof.ActorId, permission, true);
				await SetReportProofGrantAsync(second.ActorId, permission, true);
			}

			var lazy = new AbpLazyServiceProvider(ServiceProvider);
			var authority = new AdmissionReportAuthority(proof.Checker, GetRequiredService<IUserScopeAccessService>(),
				GetRequiredService<StudentRecordsActorService>(), GetRequiredService<StudentRecordsAccessService>()) { LazyServiceProvider = lazy };
			var reports = new AdmissionReportAppService(GetRequiredService<IRepository<StudentRecordReportJob, Guid>>(),
				authority, GetRequiredService<AdmissionReportOptionsReader>(), GetRequiredService<AdmissionReportReader>(),
				GetRequiredService<IBlobContainer>(), GetRequiredService<IAdmissionReportExportLock>()) { LazyServiceProvider = lazy };
			var request = new AdmissionReportInput
			{
				ReportType = "Inquiry", AcademicYearId = year,
				InquiryFilters = new() { OfferingIds = [fixture.Offering.Id], FollowUps = ["scheduled", "none"] },
				Search = "AcademicFilter", MaxResultCount = 1, ClientKey = Guid.NewGuid().ToString()
			};
			using var actor = _principalAccessor.Change(ProfilePrincipal(proof.ActorId));
			var preview = await WithUnitOfWorkAsync(() => reports.PreviewAsync(request));
			preview.TotalCount.ShouldBe(1);
			var clientKey = request.ClientKey;
			var job = await WithUnitOfWorkAsync(() => reports.CreateAsync(request));
			request.ClientKey = clientKey;
			(await WithUnitOfWorkAsync(() => reports.CreateAsync(request))).Id.ShouldBe(job.Id);
			request.ClientKey = clientKey;
			request.Search = "Changed request";
			(await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => reports.CreateAsync(request))))
				.Code.ShouldBe("Students:Admissions:ReportRequestConflict");
			var recordsJob = await WithUnitOfWorkAsync(() => proof.Reports.CreateAsync(ReportProofInput(proof.StudentId)));

			(await GetReportProofListAsync(proof)).Items.Single().Id.ShouldBe(recordsJob.Id);
			(await WithUnitOfWorkAsync(() => reports.GetListAsync(new()))).Items.Single().Id.ShouldBe(job.Id);
			await Should.ThrowAsync<EntityNotFoundException>(() => WithUnitOfWorkAsync(() => reports.DownloadAsync(recordsJob.Id)));
			using (_principalAccessor.Change(ProfilePrincipal(second.ActorId)))
			{
				(await WithUnitOfWorkAsync(() => reports.GetListAsync(new()))).Items.ShouldBeEmpty();
				await Should.ThrowAsync<EntityNotFoundException>(() => WithUnitOfWorkAsync(() => reports.DownloadAsync(job.Id)));
			}

			var runner = CreateReportProofRunner(proof.Generator, proof.Authority, proof.Checker, GetRequiredService<IExcelService>());
			await runner.RunAsync(job.Id);
			var history = await WithUnitOfWorkAsync(() => reports.GetListAsync(new()));
			history.Items.Single().Status.ShouldBe("Completed");
			history.Items.Single().RowCount.ShouldBe(preview.TotalCount);
			history.Items.Single().Request.Search.ShouldBe("AcademicFilter");
			history.Items.Single().Request.InquiryFilters!.OfferingIds.ShouldBe([fixture.Offering.Id]);
			var workbook = await WithUnitOfWorkAsync(() => reports.DownloadAsync(job.Id));
			history.Items.Single().Format.ShouldBe("excel");
			workbook.FileName.ShouldEndWith(".xlsx");
			var xml = ReadReportProofXml(workbook.Content);
			xml.ShouldContain(preview.Rows.Single()["Student"]!);
			foreach (var column in preview.Columns) xml.ShouldContain(column);
			var rawDate = preview.Rows.Single()["Inquiry date"];
			var displayedDate = ReportDateTimeDisplay.FormatCell("Inquiry date", rawDate);
			displayedDate.ShouldNotBe(rawDate);
			xml.ShouldContain(displayedDate!);
			xml.ShouldNotContain("9876543210");

			var pdfRequest = new AdmissionReportInput
			{
				ReportType = "Inquiry", AcademicYearId = year, InquiryFilters = request.InquiryFilters,
				Search = "AcademicFilter", ClientKey = Guid.NewGuid().ToString(), Format = "pdf"
			};
			var pdfJob = await WithUnitOfWorkAsync(() => reports.CreateAsync(pdfRequest));
			pdfJob.Format.ShouldBe("pdf");
			QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
			await runner.RunAsync(pdfJob.Id);
			var pdf = await WithUnitOfWorkAsync(() => reports.DownloadAsync(pdfJob.Id));
			pdf.ContentType.ShouldBe("application/pdf");
			pdf.FileName.ShouldEndWith(".pdf");
			System.Text.Encoding.ASCII.GetString(pdf.Content.AsSpan(0, 5)).ShouldBe("%PDF-");

			await WithUnitOfWorkAsync(async () =>
			{
				var application = await _applicationRepository.GetAsync(fixture.ApplicationId);
				application.Submit();
				application.Approve(proof.ActorId, null);
				await _applicationRepository.UpdateAsync(application, true);
			});
			var decisionRequest = new AdmissionReportInput
			{
				ReportType = "Decisions", AcademicYearId = year,
				DecisionFilters = new() { OfferingIds = [fixture.Offering.Id], Queue = "finalization" },
				ClientKey = Guid.NewGuid().ToString()
			};
			var decisions = await WithUnitOfWorkAsync(() => reports.PreviewAsync(decisionRequest));
			decisions.TotalCount.ShouldBe(1);
			decisions.DecisionQueues.ShouldBe(new AdmissionDecisionReportQueueCounts(0, 1, 0));
			decisions.Columns.ShouldBe(["Student Number", "Student", "Class", "Decision", "Days Waiting", "Decision By", "Finalized By"]);
			var decisionWorkbook = await WithUnitOfWorkAsync(() => reports.CreateAsync(decisionRequest));
			await runner.RunAsync(decisionWorkbook.Id);
			var decisionWorkbookXml = ReadReportProofXml((await WithUnitOfWorkAsync(() => reports.DownloadAsync(decisionWorkbook.Id))).Content);
			foreach (var column in decisions.Columns) decisionWorkbookXml.ShouldContain(column);
			decisionWorkbookXml.ShouldContain(decisions.Rows.Single()["Student Number"]!);
			decisionRequest.Format = "pdf";
			decisionRequest.ClientKey = Guid.NewGuid().ToString();
			var decisionPdf = await WithUnitOfWorkAsync(() => reports.CreateAsync(decisionRequest));
			await runner.RunAsync(decisionPdf.Id);
			(await WithUnitOfWorkAsync(() => reports.DownloadAsync(decisionPdf.Id))).ContentType.ShouldBe("application/pdf");

			var documentRequest = new AdmissionReportInput
			{
				ReportType = "Documents", AcademicYearId = documentFixture.YearId, DocumentSection = "admissions",
				DocumentFilters = new() { OfferingIds = [documentFixture.OfferingId], DocumentTypes = ["Report certificate"] },
				ClientKey = Guid.NewGuid().ToString()
			};
			var documentPreview = await WithUnitOfWorkAsync(() => reports.PreviewAsync(documentRequest));
			documentPreview.Columns.ShouldBe(["Student Number", "Student", "Document", "Verification Status", "Next Step"]);
			documentPreview.TotalCount.ShouldBe(1);
			(await WithUnitOfWorkAsync(() => reports.GetDocumentTypesAsync(documentFixture.YearId, "admissions"))).ShouldContain("Report certificate");
			var documentWorkbook = await WithUnitOfWorkAsync(() => reports.CreateAsync(documentRequest));
			await runner.RunAsync(documentWorkbook.Id);
			var documentXml = ReadReportProofXml((await WithUnitOfWorkAsync(() => reports.DownloadAsync(documentWorkbook.Id))).Content);
			foreach (var column in documentPreview.Columns) documentXml.ShouldContain(column);
			documentXml.ShouldContain("Review Replacement");
			documentRequest.Format = "pdf";
			documentRequest.ClientKey = Guid.NewGuid().ToString();
			var documentPdf = await WithUnitOfWorkAsync(() => reports.CreateAsync(documentRequest));
			await runner.RunAsync(documentPdf.Id);
			(await WithUnitOfWorkAsync(() => reports.DownloadAsync(documentPdf.Id))).ContentType.ShouldBe("application/pdf");

			var overviewRequest = new AdmissionReportInput
			{
				ReportType = "Overview", AcademicYearId = year, OfferingId = fixture.Offering.Id,
				From = new DateOnly(2090, 12, 7), To = new DateOnly(2090, 12, 7), ClientKey = Guid.NewGuid().ToString()
			};
			var overview = await WithUnitOfWorkAsync(() => reports.PreviewAsync(overviewRequest));
			overview.TotalCount.ShouldBe(0);
			overview.Summary!["Currently awaiting finalization"].ShouldBe(1);
			var overviewJob = await WithUnitOfWorkAsync(() => reports.CreateAsync(overviewRequest));
			await runner.RunAsync(overviewJob.Id);
			var overviewXml = ReadReportProofXml((await WithUnitOfWorkAsync(() => reports.DownloadAsync(overviewJob.Id))).Content);
			overviewXml.ShouldContain("Current queue");
			overviewXml.ShouldContain("Currently awaiting finalization");

			var groupedOverview = new AdmissionReportInput
			{
				ReportType = "Overview", AcademicYearId = year, GroupBy = "week",
				OverviewFilters = new() { OfferingIds = [fixture.Offering.Id] },
				ClientKey = Guid.NewGuid().ToString()
			};
			var groupedPreview = await WithUnitOfWorkAsync(() => reports.PreviewAsync(groupedOverview));
			groupedPreview.Columns.ShouldBe(["Week Starting", "Class", "Inquiries", "Applications Submitted", "Decisions Recorded", "Students Activated"]);
			groupedPreview.TotalCount.ShouldBeGreaterThan(0);
			var groupedWorkbook = await WithUnitOfWorkAsync(() => reports.CreateAsync(groupedOverview));
			await runner.RunAsync(groupedWorkbook.Id);
			var groupedXml = ReadReportProofXml((await WithUnitOfWorkAsync(() => reports.DownloadAsync(groupedWorkbook.Id))).Content);
			foreach (var column in groupedPreview.Columns) groupedXml.ShouldContain(column);
			groupedXml.ShouldContain(ShikshaMitra.Common.ReportDateTimeDisplay.FormatCell("Week Starting", groupedPreview.Rows[0]["Week Starting"])!);
			groupedOverview.Format = "pdf";
			groupedOverview.ClientKey = Guid.NewGuid().ToString();
			var groupedPdf = await WithUnitOfWorkAsync(() => reports.CreateAsync(groupedOverview));
			await runner.RunAsync(groupedPdf.Id);
			(await WithUnitOfWorkAsync(() => reports.DownloadAsync(groupedPdf.Id))).ContentType.ShouldBe("application/pdf");

			await WithUnitOfWorkAsync(async () =>
			{
				var application = await _applicationRepository.GetAsync(fixture.ApplicationId);
				await GetRequiredService<IRepository<AdmissionInquiry, Guid>>().DeleteAsync(application.InquiryId!.Value, true);
			});
			(await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => reports.DownloadAsync(job.Id))))
				.Code.ShouldBe("Students:Admissions:ReportAuthorityChanged");

			(await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => reports.DownloadAsync(pdfJob.Id))))
				.Code.ShouldBe("Students:Admissions:ReportAuthorityChanged");

			await SetReportProofGrantAsync(proof.ActorId, P.AdmissionInquiries.View, false);
			await Should.ThrowAsync<AbpAuthorizationException>(() => WithUnitOfWorkAsync(() => reports.DownloadAsync(job.Id)));
			(await WithUnitOfWorkAsync(() => reports.GetListAsync(new()))).Items.Single(item => item.Id == job.Id).CanDownload.ShouldBeFalse();
		});
}
