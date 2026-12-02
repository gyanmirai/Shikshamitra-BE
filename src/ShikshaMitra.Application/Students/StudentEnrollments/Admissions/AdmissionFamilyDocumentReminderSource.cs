using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal sealed record AdmissionFamilyDocumentReminder(Guid RegistrationId, AdmissionParentRecipientDto Recipient, string? PrivateLink);

[RemoteService(false)]
public class AdmissionFamilyDocumentReminderSource(IRepository<AdmissionParentRegistration, Guid> grants,
	AdmissionParentRegistrationAccess access, AdmissionParentRegistrationDocuments documents,
	IDataProtectionProvider protection, IConfiguration configuration) : ApplicationService, ITransientDependency
{
	internal async Task<AdmissionFamilyDocumentReminder?> ReadAsync(AdmissionApplication application, bool includeLink = false)
	{
		if (CurrentTenant.Id is not Guid tenantId || application.TenantId != tenantId ||
			!AdmissionParentRegistrationData.IsOpen(application)) return null;

		var grant = await AsyncExecuter.FirstOrDefaultAsync((await grants.GetQueryableAsync())
			.Where(row => row.ApplicationId == application.Id && row.TenantId == tenantId)
			.OrderByDescending(row => row.CreationTime).ThenByDescending(row => row.Id));
		if (grant == null || !grant.AllowsDocuments || !grant.CanWrite(Clock.Now)) return null;

		var previouslyDelivered = grant.DeliveryStatus == "Sent";
		if (!previouslyDelivered && string.IsNullOrWhiteSpace(grant.ProtectedToken)) return null;
		try
		{
			var recipient = JsonSerializer.Deserialize<AdmissionParentRecipientDto>(grant.RecipientJson);
			if (recipient == null || string.IsNullOrWhiteSpace(recipient.Email)) return null;
			var authorizedApplication = await access.AuthorizeAsync(grant);
			var requirements = await documents.ReadAsync(authorizedApplication, grant);
			if (!requirements.Any(item => item.Dto.IsRequired && item.Dto.CanUpload && item.Evaluation.Status != "waived" &&
				(item.Dto.Status is "missing" or "rejected" || !AdmissionParentRegistrationDocuments.HasParentEvidence(item.Evaluation)))) return null;

			if (!includeLink) return new(grant.Id, recipient, PrivateLink: null);
			var link = TryReadPrivateLink(grant);
			return link != null || previouslyDelivered ? new(grant.Id, recipient, link) : null;
		}
		catch (BusinessException error) when (error.Code is AdmissionParentRegistrationErrors.Unavailable or
			AdmissionDocumentErrorCodes.InvalidPolicy or AdmissionDocumentErrorCodes.InvalidState)
		{
			return null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private string? TryReadPrivateLink(AdmissionParentRegistration grant)
	{
		var prefix = AdmissionParentRegistrationData.LinkPrefix(configuration);
		if (prefix == null || string.IsNullOrWhiteSpace(grant.ProtectedToken)) return null;
		try
		{
			var token = protection.CreateProtector("AdmissionParentRegistration.v1").Unprotect(grant.ProtectedToken);
			return AdmissionParentRegistration.Hash(token) == grant.TokenHash ? prefix + token : null;
		}
		catch (CryptographicException)
		{
			return null;
		}
	}
}
