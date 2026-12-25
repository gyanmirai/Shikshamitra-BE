using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Biometric = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

[RemoteService(false)]
public partial class AttendanceDeviceEventAppService(
	IRepository<AttendanceDeviceEvent, Guid> ledger,
	IRepository<Employee, Guid> employees,
	HrAvailabilityWriteGuard availability,
	TakeAttendanceAccessService access,
	HrAttendanceTimeZoneStore zones) : ApplicationService, IAttendanceDeviceEventAppService
{
	// Listing events and receiving single punches need no payroll or attendance write services.
	private AttendanceDevicePairWriter PairWriter => LazyServiceProvider.LazyGetRequiredService<AttendanceDevicePairWriter>();

	[Authorize(Biometric.Add)]
	[UnitOfWork(IsDisabled = true)]
	public virtual async Task<List<AttendanceDeviceEventDto>> SubmitAsync(AttendanceDeviceSubmissionDto input)
	{
		// Commit the input first. A policy failure for one employee must not lose the other events.
		List<AttendanceDeviceEventDto> result;
		AttendanceDeviceEventDto[] targets;
		Guid school;
		using (var receive = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true))
		{
			school = await RequireSchoolAsync();
			await availability.LockAndEnsureAvailableAsync(forDevicePunch: true);
			(result, targets) = await ReceiveAsync(input, school);
			await receive.CompleteAsync();
		}

		if (targets.Length == 0) return result;
		AttendanceDeviceEventDto? single = null;
		if (result.Count == 1)
			single = await ProcessAsync(targets.Single().Id!.Value, retry: false);
		else
		{
			// Later punches may depend on prior late arrivals. Preserve input order in the receipts only.
			foreach (var day in targets.GroupBy(x => x.AttendanceDate!.Value).OrderBy(group => group.Key))
				await ProcessDayAsync(day.Key, day.ToArray());
		}

		using var read = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: false);
		var tenant = await RequireSchoolAsync();
		// Applied is terminal. Only reuse the committed result after rechecking the caller's school.
		if (tenant != school) throw new AbpAuthorizationException();
		if (single?.Status == AttendanceDeviceEvent.Applied)
		{
			await read.CompleteAsync();
			return [single];
		}
		var ids = result.Where(x => x.Id.HasValue).Select(x => x.Id!.Value).Distinct().ToArray();
		var receipts = await AsyncExecuter.ToListAsync((await ledger.GetQueryableAsync())
			.Where(x => x.TenantId == tenant && Enumerable.Contains(ids, x.Id)));
		var byId = receipts.ToDictionary(x => x.Id);
		await read.CompleteAsync();
		return result.Select(x => x.Id is Guid id ? ToDto(byId[id]) : x).ToList();
	}

	[Authorize(Biometric.View)]
	public async Task<PagedResultDto<AttendanceDeviceEventDto>> GetListAsync(AttendanceDeviceListDto input)
	{
		var school = await RequireSchoolAsync();
		var all = (await ledger.GetQueryableAsync()).Where(x => x.TenantId == school);
		var query = all;
		if (!string.IsNullOrEmpty(input.Status)) query = query.Where(x => x.Status == input.Status);
		var count = await AsyncExecuter.LongCountAsync(query);
		var page = query.OrderByDescending(x => x.CreationTime).ThenByDescending(x => x.Id)
			.Skip(input.SkipCount).Take(Math.Min(input.MaxResultCount, 100));
		var staff = (await employees.GetQueryableAsync()).Where(x => x.TenantId == school);
		var records = await AsyncExecuter.ToListAsync(page.Select(x => new
		{
			Event = x,
			Interrupted = x.Status == AttendanceDeviceEvent.Pending &&
				all.Any(peer => peer.EmployeeId == x.EmployeeId && peer.AttendanceDate == x.AttendanceDate && peer.Id != x.Id),
			Code = staff.Where(e => e.Id == x.EmployeeId).Select(e => e.EmployeeCode).FirstOrDefault()
		}));
		return new(count, records.Select(x => ToDto(x.Event, x.Code, x.Interrupted)).ToList());
	}

	[Authorize(Biometric.View)]
	[Authorize(Biometric.Add)]
	[UnitOfWork(IsDisabled = true)]
	public virtual Task<AttendanceDeviceEventDto> RetryAsync(Guid id) => ProcessAsync(id, retry: true);

	private async Task<Guid> RequireSchoolAsync()
	{
		if (CurrentTenant.Id is not Guid school || CurrentUser.Id == null || CurrentUser.TenantId != school ||
		    !await access.HasSchoolWideAccessAsync())
			throw new AbpAuthorizationException();
		return school;
	}

	private static AttendanceDeviceEventDto ToDto(AttendanceDeviceEvent item, string? code = null, bool interrupted = false) => new()
	{
		Id = item.Id, EmployeeId = item.EmployeeId, EmployeeCode = code, AttendanceDate = item.AttendanceDate,
		ExternalEventId = item.ExternalEventId, IntegrationProvider = item.IntegrationProvider,
		Direction = item.Direction, OccurredAt = item.OccurredAt, PairedOccurredAt = item.PairedOccurredAt,
		Status = item.Status, BatchId = item.BatchId, ErrorCode = item.ErrorCode, CanRetry = interrupted || CanRetry(item)
	};

	private static bool CanRetry(AttendanceDeviceEvent item) => item.Status == AttendanceDeviceEvent.Failed &&
		item.ErrorCode is not (HRErrorCodes.AttendanceDeviceExistingMark or HRErrorCodes.AttendanceDeviceAmbiguousPair);

	private static AttendanceDeviceEventDto Rejected(string code) => new() { Status = "rejected", ErrorCode = code };
}
