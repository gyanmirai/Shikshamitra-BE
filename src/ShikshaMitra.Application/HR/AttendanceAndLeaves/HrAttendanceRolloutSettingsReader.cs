using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Settings;
using static ShikshaMitra.Settings.ShikshaMitraSettingDefinitionProvider;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class HrAttendanceRolloutSettingsReader(ISettingRepository repository, ICurrentTenant tenant)
	: ITransientDependency
{
	public async Task<AttendanceRolloutSettings> ReadAsync()
	{
		var stored = await repository.GetListAsync(TenantSettingValueProvider.ProviderName, tenant.GetId().ToString());
		return new AttendanceRolloutSettings(
			IsEnabled(stored.SingleOrDefault(setting => setting.Name == CanonicalPunchWritesEnabled)?.Value),
			IsEnabled(stored.SingleOrDefault(setting => setting.Name == ShiftRelativeHalfDayWritesEnabled)?.Value));
	}

	private static bool IsEnabled(string? value) => bool.TryParse(value, out var enabled) && enabled;
}

public readonly record struct AttendanceRolloutSettings(bool CanonicalPunchWritesEnabled, bool ShiftRelativeHalfDayWritesEnabled)
{
	public bool CanWriteShiftRelativeHalfDays => CanonicalPunchWritesEnabled && ShiftRelativeHalfDayWritesEnabled;
}
