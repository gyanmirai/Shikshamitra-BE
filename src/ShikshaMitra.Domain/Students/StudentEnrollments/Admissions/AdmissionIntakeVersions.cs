using System;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Data;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public sealed record AdmissionIntakeVersions(Guid OfferingId, Guid? WorkflowId, Guid? InquiryFormId, Guid? RegistrationFormId)
{
	public const string InitialProperty = "AdmissionInitialIntakeVersions";
	public const string PinProperty = "AdmissionPinnedIntakeVersions";

	public static AdmissionIntakeVersions Current(AdmissionOffering offering) =>
		new(offering.Id, offering.WorkflowDefinitionId, offering.InquiryFormDefinitionId, offering.ApplicationFormDefinitionId);

	public static AdmissionIntakeVersions For(AdmissionOffering offering, AdmissionInquiry? inquiry)
	{
		if (inquiry == null) return Current(offering);
		if (inquiry.TenantId != offering.TenantId || inquiry.AdmissionCycleId != offering.AdmissionCycleId ||
			inquiry.AdmissionOfferingId != offering.Id)
			throw new BusinessException(AdmissionApplicationErrorCodes.OfferingNotAvailable);
		var saved = inquiry.GetProperty<string>(PinProperty) ?? offering.GetProperty<string>(InitialProperty);
		if (saved == null) return Current(offering);
		var versions = Parse(saved);
		return versions.OfferingId == offering.Id ? versions :
			throw new BusinessException(AdmissionApplicationErrorCodes.ConfigurationNotPublished);
	}

	internal static AdmissionIntakeVersions Parse(string saved)
	{
		try
		{
			return JsonSerializer.Deserialize<AdmissionIntakeVersions>(saved) ??
				throw new BusinessException(AdmissionApplicationErrorCodes.ConfigurationNotPublished);
		}
		catch (JsonException)
		{
			throw new BusinessException(AdmissionApplicationErrorCodes.ConfigurationNotPublished,
				"The saved admission configuration could not be read. Contact the admission administrator.");
		}
	}
}

public static class AdmissionIntakeVersionExtensions
{
	// Legacy inquiries predate per-inquiry pins. Keep the exact setup in use before the first rollout.
	public static void PreserveInitialIntakeVersions(this AdmissionOffering offering)
	{
		if (!offering.HasProperty(AdmissionIntakeVersions.InitialProperty))
			offering.SetProperty(AdmissionIntakeVersions.InitialProperty, JsonSerializer.Serialize(AdmissionIntakeVersions.Current(offering)));
	}

	public static void PinIntakeVersions(this AdmissionInquiry inquiry, AdmissionOffering offering)
	{
		if (inquiry.AdmissionOfferingId != offering.Id || inquiry.TenantId != offering.TenantId ||
			inquiry.AdmissionCycleId != offering.AdmissionCycleId)
			throw new BusinessException(AdmissionApplicationErrorCodes.OfferingNotAvailable);
		if (inquiry.GetProperty<string>(AdmissionIntakeVersions.PinProperty) is string saved &&
			AdmissionIntakeVersions.Parse(saved).OfferingId == offering.Id) return;
		inquiry.SetProperty(AdmissionIntakeVersions.PinProperty, JsonSerializer.Serialize(AdmissionIntakeVersions.Current(offering)));
	}
}
