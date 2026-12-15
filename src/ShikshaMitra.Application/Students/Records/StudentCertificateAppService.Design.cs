using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.InitialSetup;
using Volo.Abp;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.Students.Records;

public partial class StudentCertificateAppService
{
	private async Task<StudentCertificateTemplateRenderDto> ResolveTemplateAsync(StudentCertificateType type, Guid? revisionId)
	{
		if (!revisionId.HasValue) return await BuildTemplateRenderDtoAsync(type);
		var revisions = LazyServiceProvider.LazyGetRequiredService<StudentCertificateDesignTemplateAppService>();
		var revision = await revisions.ResolveForIssuanceAsync(type, revisionId)
			?? throw new BusinessException("Students:Records:CertificateTemplateUnavailable");
		return new()
		{
			Design = revision.Design,
			TemplateRevisionId = revision.Id,
			TemplateVersion = revision.Version
		};
	}

	private async Task PopulateDesignSchoolDetailsAsync(StudentCertificateTemplateRenderDto template, StudentCertificateOrganizationDto organization)
	{
		var tenant = await LazyServiceProvider.LazyGetRequiredService<ITenantRepository>().FindAsync(CurrentTenant.Id!.Value);
		if (tenant == null) return;
		string Text(string property) => InitialSetupStatusReader.ReadTenantText(tenant, property, string.Empty).Trim();
		var instituteName = Text("InstituteName");
		organization.OrganizationName = instituteName.Length == 0 ? tenant.Name : instituteName;
		var locality = string.Join(", ", new[] { Text("City"), Text("State") }.Where(value => value.Length > 0));
		var localityWithPostalCode = string.Join(" ", new[] { locality, Text("PostalCode") }.Where(value => value.Length > 0));
		organization.Address = string.Join(", ", new[] { Text("Address1"), Text("Address2"), Text("Address3"), localityWithPostalCode, Text("Country") }
			.Where(value => value.Length > 0));
		// The stored certificate's organization is rebuilt from the captured name and address.
		template.SchoolAddress = organization.Address;
	}

	private async Task<byte[]> RenderPdfBytesAsync(StudentCertificateResponseDto certificate, bool useProvisionalNumber = false)
	{
		var assets = await schoolIdentity.LoadAsync(certificate.Template.SchoolIdentity);
		return useProvisionalNumber && certificate.Template.Design != null
			? StudentCertificateDesign.Render(certificate, assets, useProvisionalNumber: true)
			: StudentCertificatePdfRenderer.Render(certificate, assets);
	}

	private static string PreviewFingerprint(StudentCertificateResponseDto certificate)
	{
		// Template revision data is immutable; the number is allocated only on issuance. Compare the
		// printable issue date so a caller that omits IssueDate can still submit on the same day.
		var snapshot = certificate.Template.SchoolIdentity;
		var data = JsonSerializer.SerializeToUtf8Bytes(new
		{
			certificate.Template.TemplateRevisionId,
			certificate.Template.TemplateVersion,
			certificate.Template.OmitSchoolBranding,
			Logo = snapshot?.LogoAssetId,
			Banner = snapshot?.BannerAssetId,
			Signature = snapshot?.SignatureAssetId,
			Principal = snapshot?.PrincipalName,
			Designation = snapshot?.Designation,
			certificate.Organization.OrganizationName,
			certificate.Organization.Address,
			certificate.Student.Gender,
			certificate.TransitionId,
			certificate.Template.Document,
			IssueDate = certificate.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
		}, JsonOptions);
		return Convert.ToHexString(SHA256.HashData(data));
	}
}
