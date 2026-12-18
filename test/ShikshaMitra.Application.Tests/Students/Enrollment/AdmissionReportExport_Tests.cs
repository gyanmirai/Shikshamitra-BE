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
			var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(fixture.Offering.AdmissionCycleId))).AcademicYearId;
			var proof = await CreateReportReleaseProofAsync();
			var second = await CreateReportReleaseProofAsync();
			foreach (var permission in new[] { P.AdmissionReports.View, P.AdmissionReports.Add, P.AdmissionInquiries.View, P.AdmissionApplications.View, P.StudentOnboarding.View })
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
				ReportType = "Inquiry", AcademicYearId = year, OfferingId = fixture.Offering.Id,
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
			var workbook = await WithUnitOfWorkAsync(() => reports.DownloadAsync(job.Id));
			history.Items.Single().Format.ShouldBe("excel");
			workbook.FileName.ShouldEndWith(".xlsx");
			var xml = ReadReportProofXml(workbook.Content);
			xml.ShouldContain(preview.Rows.Single()["Applicant"]!);
			var rawDate = preview.Rows.Single()["Inquiry date"];
			var displayedDate = ReportDateTimeDisplay.FormatCell("Inquiry date", rawDate);
			displayedDate.ShouldNotBe(rawDate);
			xml.ShouldContain(displayedDate!);
			xml.ShouldNotContain("9876543210");

			var pdfRequest = new AdmissionReportInput
			{
				ReportType = "Inquiry", AcademicYearId = year, OfferingId = fixture.Offering.Id,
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
