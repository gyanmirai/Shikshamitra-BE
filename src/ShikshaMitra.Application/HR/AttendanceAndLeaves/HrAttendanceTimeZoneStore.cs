using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Settings;
using static ShikshaMitra.Settings.ShikshaMitraSettingDefinitionProvider;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class HrAttendanceTimeZoneStore(ISettingRepository repository, ICurrentTenant tenant) : ITransientDependency
{
	public async Task<AttendanceSchoolTimeZoneSetting> ReadAsync()
	{
		var stored = await repository.GetListAsync(TenantSettingValueProvider.ProviderName, tenant.GetId().ToString());
		var row = stored.SingleOrDefault(setting => setting.Name == HrReportingTimeZone);
		var key = row is null ? DefaultHrReportingTimeZone : row.Value;
		return new AttendanceSchoolTimeZoneSetting(key, TryResolve(key));
	}

	public async Task<AttendanceSchoolTimeZoneSetting> ResolveAsync(
		EmployeeAttendance? attendance, ApprovedAttendanceLeaveRow? approvedLeave)
	{
		var attendanceClaimsZone = AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(attendance);
		var leaveClaimsZone = approvedLeave?.HasShiftRelativeEvidence == true;
		if (!attendanceClaimsZone && !leaveClaimsZone)
		{
			var setting = await ReadAsync();
			return setting.Zone is null ? throw Unavailable() : setting;
		}

		var attendanceKey = attendance?.AcceptedSchoolTimeZoneId;
		var leaveKey = approvedLeave?.ApprovedSchoolTimeZoneId;
		var attendanceZone = attendanceClaimsZone ? TryResolve(attendanceKey) ?? throw Unavailable() : null;
		var leaveZone = leaveClaimsZone ? TryResolve(leaveKey) ?? throw Unavailable() : null;
		if (attendanceClaimsZone && leaveClaimsZone && !string.Equals(attendanceKey, leaveKey, StringComparison.Ordinal))
			throw new BusinessException(HRErrorCodes.AttendanceTimeZoneConflict);

		return attendanceClaimsZone
			? new AttendanceSchoolTimeZoneSetting(attendanceKey, attendanceZone)
			: new AttendanceSchoolTimeZoneSetting(leaveKey, leaveZone);
	}

	internal static TimeZoneInfo? TryResolve(string? key)
	{
		if (string.IsNullOrWhiteSpace(key))
			return null;

		return TimeZoneInfo.TryFindSystemTimeZoneById(key, out var zone) ? zone : null;
	}

	private static BusinessException Unavailable() => new(HRErrorCodes.AttendanceTimeZoneUnavailable);
}

public readonly record struct AttendanceSchoolTimeZoneSetting(string? Key, TimeZoneInfo? Zone);
