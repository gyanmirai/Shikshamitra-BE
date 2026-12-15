using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.Settings;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportStaffDocumentPolicy(
	IDocumentSettingRepository documentSettings,
	ICurrentTenant currentTenant,
	IConfiguration configuration,
	IDataFilter dataFilter,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	private static readonly string[] DriverDefaults =
		["driving licence", "driving licence copy", "driving license", "driving license copy", "driver licence", "driver license"];

	internal async Task<TransportStaffDocumentDefinitions> GetDefinitionsAsync()
	{
		if (currentTenant.Id is not { } tenantId)
			return new([], [], null, false);

		var driverSection = configuration.GetSection($"Transport:StaffDocuments:{tenantId:D}:Driver");
		var conductorSection = configuration.GetSection($"Transport:StaffDocuments:{tenantId:D}:Conductor");
		var driverIds = ReadIds(driverSection);
		var conductorIds = ReadIds(conductorSection);
		var defaultDriverId = driverSection.Exists() ? (Guid?)null : DefaultDriverId(tenantId);
		var allIds = driverIds.Concat(conductorIds)
			.Concat(defaultDriverId.HasValue ? [defaultDriverId.Value] : Array.Empty<Guid>()).Distinct().ToArray();
		var driverNames = driverSection.Exists() ? [] : DriverDefaults;
		var query = await documentSettings.GetQueryableAsync();
		var settings = await queries.ToListAsync(query.Where(setting => setting.TenantId == tenantId &&
				(Enumerable.Contains(allIds, setting.Id) ||
				 Enumerable.Contains(driverNames, setting.DocumentName.ToLower().Trim())))
			.OrderBy(setting => setting.DocumentName).ThenBy(setting => setting.Id));
		var persistedDefault = settings.FirstOrDefault(setting => setting.Id == defaultDriverId);
		var driver = persistedDefault is not null ? [persistedDefault] : Resolve(settings, driverIds, driverNames);
		var needsDriverDefault = driver.Count == 0 && defaultDriverId.HasValue;
		if (needsDriverDefault && defaultDriverId is { } settingId)
		{
			using (dataFilter.Disable<ISoftDelete>())
			{
				// Respect HR's explicit deletion. Another configured type can replace it.
				needsDriverDefault = !await queries.AnyAsync((await documentSettings.GetQueryableAsync()).Where(setting =>
					setting.TenantId == tenantId && setting.Id == settingId && setting.IsDeleted));
			}
		}
		if (needsDriverDefault && defaultDriverId is { } plannedSettingId)
			driver = [new DocumentSetting(plannedSettingId, tenantId, "Driving Licence", 5, false,
				[DocumentType.Pdf, DocumentType.Jpg, DocumentType.Jpeg, DocumentType.Png])];
		var drivingLicenceId = defaultDriverId.HasValue ? driver.SingleOrDefault()?.Id : null;
		return new(driver, Resolve(settings, conductorIds, []), drivingLicenceId, needsDriverDefault);
	}

	internal Task ProvisionDriverDefaultAsync(DocumentSetting document) => documentSettings.InsertAsync(document);

	private static Guid DefaultDriverId(Guid tenantId)
	{
		var key = Encoding.UTF8.GetBytes($"ShikshaMitra:Transport:DrivingLicence:{tenantId:D}");
		return new Guid(SHA256.HashData(key).AsSpan(0, 16));
	}

	private static Guid[] ReadIds(IConfiguration section) => section.GetChildren()
		.Select(item => Guid.TryParse(item.Value, out var id) ? id : Guid.Empty)
		.Where(id => id != Guid.Empty).Distinct().ToArray();

	private static IReadOnlyList<DocumentSetting> Resolve(
		IReadOnlyList<DocumentSetting> settings, Guid[] ids, string[] defaultNames)
	{
		if (defaultNames.Length == 0)
			return settings.Where(item => ids.Contains(item.Id)).ToArray();

		// Locale aliases refer to the same evidence. Prefer the first configured alias
		// rather than asking the employee for duplicate copies under several names.
		foreach (var name in defaultNames)
		{
			var match = settings.FirstOrDefault(item =>
				string.Equals(item.DocumentName.Trim(), name, StringComparison.OrdinalIgnoreCase));
			if (match is not null)
				return [match];
		}

		return [];
	}
}

internal record TransportStaffDocumentDefinitions(
	IReadOnlyList<DocumentSetting> Driver,
	IReadOnlyList<DocumentSetting> Conductor,
	Guid? DefaultDriverSettingId,
	bool IsDriverDefaultPending)
{
	public IReadOnlyList<DocumentSetting> ForRole(TransportStaffRole role) =>
		role == TransportStaffRole.Driver ? Driver : Conductor;

	public bool Requires(DocumentSetting document) =>
		document.Id == DefaultDriverSettingId || document.IsRequired;
}
