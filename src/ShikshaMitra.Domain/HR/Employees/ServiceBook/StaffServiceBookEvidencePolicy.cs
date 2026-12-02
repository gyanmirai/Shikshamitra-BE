using System;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Employees;

public sealed class StaffServiceBookEvidencePolicy(IConfiguration configuration) : ITransientDependency
{
	public bool IsAllowed(Guid tenantId, Guid? documentSettingId) =>
		documentSettingId.HasValue && GetAllowedSettings(tenantId).Contains(documentSettingId.Value);

	public Guid[] GetAllowedSettings(Guid tenantId) =>
		configuration.GetSection($"StaffServiceBook:Schools:{tenantId:D}:EvidenceDocumentSettings")
			.GetChildren().Select(x => Guid.TryParse(x.Value, out var id) ? id : Guid.Empty)
			.Where(x => x != Guid.Empty).Distinct().ToArray();
}
