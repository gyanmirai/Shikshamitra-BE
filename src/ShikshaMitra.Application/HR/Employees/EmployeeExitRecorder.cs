using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.Timing;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Employees;

/// <summary>Records what follows from an exit. Callers authorize the change and hold the service book and lifecycle locks.</summary>
public class EmployeeExitRecorder(
	EmployeeAccountExit accountExit,
	LeaveEarlyReturnService leaves,
	IEmployeeShiftWriteFence shiftFence,
	FinalSettlementPoster finalSettlements,
	IRepository<StaffServiceBookEntry, Guid> serviceBook,
	IAsyncQueryableExecuter queries,
	IGuidGenerator guids,
	ICurrentUser currentUser,
	IClock clock) : ITransientDependency
{
	private const string Authority = "Staff Status";

	public async Task RecordExitAsync(Employee employee)
	{
		await accountExit.DisableAsync(employee);
		// Keep private status remarks out of the printable service history.
		await InsertAsync(employee, StaffServiceEventType.Exit, employee.StatusEffectiveDate!.Value,
			$"Employment ended ({employee.EmployeeStatusType}).", null, null);
		await CloseLeaveAsync(employee);
	}

	public async Task RecordCorrectionAsync(Employee employee, EmployeeExitCorrection correction)
	{
		var original = await FindCurrentExitAsync(employee.Id);
		await shiftFence.LockAsync(employee.Id);
		await leaves.ReverseExitCreditsUnderFenceAsync(employee.Id);
		await finalSettlements.WithdrawAfterExitChangeAsync(employee);
		if (correction.NewLastDay is not { } lastDay)
		{
			await InsertAsync(employee, StaffServiceEventType.ExitReversed, correction.PreviousLastDay,
				"Exit reversed. Employment continues.", original, correction.Reason);
			return;
		}

		await InsertAsync(employee, StaffServiceEventType.Exit, lastDay,
			$"Employment ended ({employee.EmployeeStatusType}). Last working day corrected.", original, correction.Reason);
		await CloseLeaveAsync(employee);
	}

	private async Task CloseLeaveAsync(Employee employee)
	{
		await shiftFence.LockAsync(employee.Id);
		await leaves.CloseForExitUnderFenceAsync(employee.Id, employee.StatusEffectiveDate!.Value, "Employment ended.");
	}

	private async Task<Guid?> FindCurrentExitAsync(Guid employeeId)
	{
		var entries = (await serviceBook.GetQueryableAsync()).Where(x => x.EmployeeId == employeeId);
		return await queries.FirstOrDefaultAsync(entries
			.Where(x => x.Type == StaffServiceEventType.Exit && !x.Historical && !entries.Any(other => other.CorrectsEntryId == x.Id))
			.OrderByDescending(x => x.RecordedAt).Select(x => (Guid?) x.Id));
	}

	private Task InsertAsync(Employee employee, StaffServiceEventType type, DateOnly effectiveDate, string summary,
		Guid? corrects, string? reason) =>
		serviceBook.InsertAsync(new StaffServiceBookEntry(guids.Create(), employee.TenantId!.Value, employee.Id, type,
			effectiveDate, null, null, null, false, Authority, summary, null, null, corrects,
			corrects is null ? null : reason, currentUser.Id ?? throw new AbpAuthorizationException(), clock.Now,
			new StaffServiceTerms(null, null, null, null)));
}
