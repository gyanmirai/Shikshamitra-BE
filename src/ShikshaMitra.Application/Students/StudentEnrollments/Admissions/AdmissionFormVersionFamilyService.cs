using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionFormVersionFamilyService(IRepository<AdmissionFormDefinition, Guid> forms) : ITransientDependency
{
	internal const string AppliedReview = "AdmissionPublicationReview";
	public async Task<bool> ArePublishedVersionsAsync(Guid configuredId, Guid selectedId) =>
		await AreVersionsAsync(configuredId, selectedId, null);

	internal async Task<bool> AreVersionsAsync(Guid configuredId, Guid selectedId, Guid? previewId)
	{
		var configured = await forms.FindAsync(configuredId);
		var selected = await forms.FindAsync(selectedId);
		return AreSuccessiveVersions(configured, selected, previewId);
	}

	internal static bool AreSuccessiveVersions(AdmissionFormDefinition? configured, AdmissionFormDefinition? selected, Guid? previewId = null) =>
		configured != null && selected != null && configured.TenantId == selected.TenantId &&
			configured.Purpose == selected.Purpose && configured.Code == selected.Code &&
			configured.Status != AdmissionFormStatus.Draft && (selected.Status != AdmissionFormStatus.Draft || selected.Id == previewId) &&
			selected.Version >= configured.Version && (selected.Id == configured.Id || selected.Id == previewId ||
			!string.IsNullOrEmpty(selected.GetProperty<string>(AppliedReview)));

	// Existing explicit v1 references are upgraded only by a reviewed publication.
	public async Task<Guid?> ResolveAppliedAsync(Guid? id)
	{
		if (id is not Guid configuredId) return null;
		var configured = await forms.FindAsync(configuredId);
		if (configured == null) return id;
		var candidates = await forms.GetListAsync(item => item.TenantId == configured.TenantId &&
			item.Code == configured.Code && item.Purpose == configured.Purpose && item.Version > configured.Version &&
			item.Status == AdmissionFormStatus.Published);
		return candidates.Where(item => !string.IsNullOrEmpty(item.GetProperty<string>(AppliedReview)))
			.OrderByDescending(item => item.Version).Select(item => (Guid?)item.Id).FirstOrDefault() ?? id;
	}
}
