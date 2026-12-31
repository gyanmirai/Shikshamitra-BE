using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[RemoteService(false)]
public class TakeAttendanceAppService(
	HrSchoolClock schoolClock,
	IStaffAttendanceDayLockRepository staffAttendanceDayLockRepository,
	TakeAttendanceDayReader dayReader,
	Lazy<TakeAttendanceSaveWorkflow> saveWorkflow,
	TakeAttendanceAccessService accessService,
	Lazy<HrAvailabilityWriteGuard> availability)
	: ApplicationService, ITakeAttendanceAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.View)]
	public Task<TakeAttendanceDayResponse> GetDayAsync(GetTakeAttendanceDayInput input) =>
		dayReader.GetDayAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.Add)]
	public Task<TakeAttendanceSaveOutput> SaveDayAsync(TakeAttendanceSaveInput input) =>
		saveWorkflow.Value.SaveDayAsync(input);

	internal async Task<List<PreparedTakeAttendanceEntry>> PrepareImportWritesAsync(
		IReadOnlyCollection<(DateOnly Date, ParsedTakeAttendanceEntry Entry)> entries)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.Add);
		return await saveWorkflow.Value.PrepareWritesAsync(entries);
	}

	internal Task ApplyImportWritesAsync(IReadOnlyList<PreparedTakeAttendanceEntry> prepared) =>
		saveWorkflow.Value.ApplyWritesAsync(prepared);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.Delete)]
	public async Task LockDayAsync(string attendanceDate)
	{
		var date = TakeAttendanceDateParser.ParseNonFutureDate(attendanceDate, await schoolClock.TodayAsync());
		var dateOnly = DateOnly.FromDateTime(date);
		var scope = await accessService.EnsureCanOperateAttendanceAsync();
		TakeAttendanceAccessService.EnsureTenantWideDayLockAllowed(scope);
		await availability.Value.LockAndEnsureAvailableAsync();
		if (await staffAttendanceDayLockRepository.FindAsync(dateOnly) != null)
		{
			return;
		}

		var userId = CurrentUser.Id ?? throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		var entity = new StaffAttendanceDayLock(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			dateOnly,
			userId,
			Clock.Now);
		await staffAttendanceDayLockRepository.InsertAsync(entity, autoSave: true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.Delete)]
	public async Task UnlockDayAsync(string attendanceDate)
	{
		var date = TakeAttendanceDateParser.ParseDate(attendanceDate).Date;
		var dateOnly = DateOnly.FromDateTime(date);
		var scope = await accessService.EnsureCanOperateAttendanceAsync();
		TakeAttendanceAccessService.EnsureTenantWideDayLockAllowed(scope);
		await availability.Value.LockAndEnsureAvailableAsync();
		var existing = await staffAttendanceDayLockRepository.FindAsync(dateOnly);
		if (existing != null)
		{
			await staffAttendanceDayLockRepository.DeleteAsync(existing, autoSave: true);
		}
	}
}
