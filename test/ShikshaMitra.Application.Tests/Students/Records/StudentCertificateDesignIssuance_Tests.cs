using System;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task StudentCertificateDesign_issuance_validates_preview_and_keeps_the_published_snapshot() => RunCertificationScenarioAsync(async () =>
	{
		using var actor = _principalAccessor.Change(new ClaimsPrincipal(new ClaimsIdentity(
			BuildAdminPrincipal().Claims.Append(new Claim(AbpClaimTypes.TenantId, TestTenantId.ToString())), "Test")));
		const StudentCertificateType type = StudentCertificateType.Bonafide;
		var templates = GetRequiredService<StudentCertificateDesignTemplateAppService>();
		var designs = StudentCertificateDesign.Starter(type);
		designs.Elements.Single(block => block.Kind == "message").Text = "{{StudentName}} attends {{OrganizationName}}.";
		var draft = await templates.SaveDraftAsync(new() { CertificateType = type, Name = "Issued design", Design = designs });
		var published = await templates.PublishAsync(draft.Id, new() { ConcurrencyStamp = draft.ConcurrencyStamp });
		var current = await templates.SetDefaultAsync(draft.Id, new() { ConcurrencyStamp = published.ConcurrencyStamp });
		var revisionId = published.Published.ShouldNotBeNull().Id;

		var offering = await CreateCertificateStudentOfferingAsync();
		var student = await CreateExistingStudentAsync(offering, "Designer", "Sample");
		await GrantCompletedRecordAsync(student);
		var certificates = GetRequiredService<IStudentCertificateAppService>();
		var identity = GetRequiredService<ISchoolIdentityAppService>();
		var logo = await identity.UploadAsync(SchoolIdentityAssetKind.Logo, null, null, "design-logo.png", SchoolIdentityTestImage.Png(32, 32));
		var banner = await identity.UploadAsync(SchoolIdentityAssetKind.Banner, null, null, "design-banner.png", SchoolIdentityTestImage.Png(1400, 300));
		var signature = await identity.UploadAsync(SchoolIdentityAssetKind.Signature, null, null, "design-signature.png", SchoolIdentityTestImage.Png(48, 48));
		var branding = await identity.UpdateAsync(new() { Choices = new()
		{
			Logo = new() { Mode = SchoolIdentityAssetMode.Custom, AssetId = logo.Id },
			Banner = new() { Mode = SchoolIdentityAssetMode.Custom, AssetId = banner.Id },
			Signature = new() { Mode = SchoolIdentityAssetMode.Custom, AssetId = signature.Id, PrincipalName = "Sample Principal", Designation = "Principal" }
		} });

		var request = new CreateStudentCertificateDto
		{
			StudentId = student.Id, CertificateType = type, IdempotencyKey = $"design-{student.Id:N}",
			IncludePdfPreview = true, IncludeBranding = true,
			IssueDate = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero)
		};
		var legacy = await certificates.PreviewAsync(request);
		legacy.Template.Design.ShouldBeNull();
		legacy.PreviewPdfBase64.ShouldBeNull();

		request.TemplateRevisionId = revisionId;
		var preview = await certificates.PreviewAsync(request);
		preview.Template.TemplateRevisionId.ShouldBe(revisionId);
		preview.Branding.ShouldBeNull();
		var previewPdf = Convert.FromBase64String(preview.PreviewPdfBase64.ShouldNotBeNull());
		AssertPdfBranding(previewPdf, true);
		PdfImageSizes(previewPdf).ShouldNotContain((48, 48));
		request.ExpectedPreviewFingerprint = preview.PreviewFingerprint.ShouldNotBeNull();
		var branded = await certificates.GenerateAsync(request);
		var brandedId = branded.CertificateId.ShouldNotBeNull();

		request.IdempotencyKey = $"design-omitted-{student.Id:N}";
		request.OmitSchoolBranding = true;
		(await Should.ThrowAsync<BusinessException>(() => certificates.GenerateAsync(request)))
			.Code.ShouldBe("Students:Records:CertificatePreviewStale");
		var unbrandedPreview = await certificates.PreviewAsync(request);
		AssertPdfBranding(Convert.FromBase64String(unbrandedPreview.PreviewPdfBase64.ShouldNotBeNull()), false);
		request.ExpectedPreviewFingerprint = unbrandedPreview.PreviewFingerprint.ShouldNotBeNull();
		request.IncludePdfPreview = false;
		(await certificates.PreviewAsync(request)).PreviewPdfBase64.ShouldBeNull();
		var issued = await certificates.GenerateAsync(request);
		var certificateId = issued.CertificateId.ShouldNotBeNull();
		issued.PreviewPdfBase64.ShouldBeNull();

		await identity.UpdateAsync(new() { ConcurrencyStamp = branding.ConcurrencyStamp, Choices = new()
		{
			Logo = new() { Mode = SchoolIdentityAssetMode.Hidden },
			Banner = new() { Mode = SchoolIdentityAssetMode.Hidden }
		} });
		(await Should.ThrowAsync<BusinessException>(() => certificates.GenerateAsync(new()
		{
			StudentId = student.Id, CertificateType = type, TemplateRevisionId = revisionId,
			IssueDate = request.IssueDate, IdempotencyKey = $"design-stale-assets-{student.Id:N}",
			ExpectedPreviewFingerprint = preview.PreviewFingerprint
		}))).Code.ShouldBe("Students:Records:CertificatePreviewStale");
		await templates.ArchiveAsync(draft.Id, new() { ConcurrencyStamp = current.ConcurrencyStamp });
		(await certificates.GenerateAsync(request)).CertificateId.ShouldBe(certificateId);
		request.TemplateRevisionId = null;
		(await Should.ThrowAsync<BusinessException>(() => certificates.GenerateAsync(request)))
			.Code.ShouldBe("Students:Records:DocumentIdempotencyConflict");
		AssertPdfBranding((await certificates.GeneratePdfAsync(brandedId)).Content, true);
		var archivedPreview = await certificates.GetAsync(certificateId, includePdfPreview: true);
		archivedPreview.Template.TemplateRevisionId.ShouldBe(revisionId);
		var archivedPdf = Convert.FromBase64String(archivedPreview.PreviewPdfBase64.ShouldNotBeNull());
		AssertPdfBranding(archivedPdf, false);
		PdfImageSizes(archivedPdf).ShouldContain((48, 48));
		var copy = await certificates.DuplicateAsync(certificateId, new() { Reason = "Verify retained layout" });
		copy.Template.TemplateRevisionId.ShouldBe(revisionId);
		AssertPdfBranding((await certificates.GeneratePdfAsync(copy.CertificateId.ShouldNotBeNull())).Content, false);
		AssertPdfBranding((await certificates.ReprintAsync(certificateId, new() { Reason = "Verify retained layout" })).Content, false);
		await certificates.VoidAsync(certificateId, new() { Reason = "Verify voided layout" });
		(await certificates.GetAsync(certificateId, includePdfPreview: true)).PreviewPdfBase64.ShouldBeNull();
	});

	private static void AssertPdfBranding(byte[] content, bool expected)
	{
		var images = PdfImageSizes(content);
		images.Contains((32, 32)).ShouldBe(expected);
		// QuestPDF downsamples the banner for its available space while preserving its proportions.
		images.Any(image => (double)image.Width / image.Height is >= 4.6 and <= 4.7).ShouldBe(expected);
	}

	private static (int Width, int Height)[] PdfImageSizes(byte[] content)
	{
		var pdf = Encoding.ASCII.GetString(content);
		pdf.ShouldStartWith("%PDF");
		return Regex.Matches(pdf, @"<<[^<>]*/Subtype\s*/Image\s*/Width\s+(\d+)\s*/Height\s+(\d+)\b")
			.Select(image => (int.Parse(image.Groups[1].Value), int.Parse(image.Groups[2].Value)))
			.ToArray();
	}
}
