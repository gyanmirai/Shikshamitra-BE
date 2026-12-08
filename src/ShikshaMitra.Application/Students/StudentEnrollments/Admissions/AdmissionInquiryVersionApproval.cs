using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp.Data;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal static class AdmissionInquiryVersionApproval
{
	private const string Ancestors = "AdmissionReviewedInquiryPredecessors";

	internal static void CopyLineage(AdmissionFormDefinition source, AdmissionFormDefinition draft)
	{
		if (source.Purpose == AdmissionFormPurpose.Inquiry)
			draft.SetProperty(Ancestors, JsonSerializer.Serialize(Read(source).Prepend(source.Id).Distinct()));
	}

	internal static Guid[] Read(AdmissionFormDefinition form)
	{
		if (form.Purpose != AdmissionFormPurpose.Inquiry || !form.ParentVersionId.HasValue ||
			(form.Status != AdmissionFormStatus.Draft && !form.HasProperty(AdmissionFormVersionFamilyService.AppliedReview))) return [];
		return form.GetProperty<string>(Ancestors) is string saved ?
			JsonSerializer.Deserialize<Guid[]>(saved) ?? [] : [form.ParentVersionId.Value];
	}

	internal static Guid? ApprovedSource(AdmissionFormInheritancePolicyDto policy, Guid selected, IReadOnlyList<Guid> predecessors)
	{
		var approved = policy.Sources.Select(item => item.InquiryFormDefinitionId).ToHashSet();
		if (approved.Contains(selected)) return selected;
		return predecessors.Where(approved.Contains).Select(id => (Guid?)id).FirstOrDefault();
	}
}
