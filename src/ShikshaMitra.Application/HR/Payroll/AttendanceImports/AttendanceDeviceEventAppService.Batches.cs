using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

public partial class AttendanceDeviceEventAppService
{
	private async Task ProcessDayAsync(DateOnly date, AttendanceDeviceEventDto[] targets)
	{
		if (targets.Length == 1)
		{
			await ProcessAsync(targets[0].Id!.Value, retry: false);
			return;
		}

		try
		{
			if (await TryPostDayAsync(date, targets)) return;
		}
		catch (BusinessException error) when (error.Code is { Length: > 0 and <= 128 })
		{
			// The failed transaction has rolled back. Isolate exceptions without discarding good pairs.
		}
		var middle = targets.Length / 2;
		await ProcessDayAsync(date, targets[..middle]);
		await ProcessDayAsync(date, targets[middle..]);
	}

	private async Task<bool> TryPostDayAsync(DateOnly date, AttendanceDeviceEventDto[] targets)
	{
		var writer = PairWriter;
		using var transaction = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		var school = await RequireSchoolAsync();
		await availability.LockAndEnsureAvailableAsync(forDevicePunch: true);
		var staff = targets.Select(x => x.EmployeeId!.Value).ToArray();
		await access.EnsureIndependentImportAsync(staff);
		// Keep common double taps in this transaction. Never infer a pair from a truncated day.
		var limit = 4 * staff.Length;
		var rows = await AsyncExecuter.ToListAsync((await ledger.GetQueryableAsync()).Where(x =>
			x.TenantId == school && x.AttendanceDate == date && Enumerable.Contains(staff, x.EmployeeId))
			.Take(limit + 1));
		if (rows.Count > limit) return false;

		var pairs = new List<(AttendanceDeviceEvent First, AttendanceDeviceEvent Second)>();
		var changes = new List<AttendanceDeviceEvent>();
		var byEmployee = rows.ToLookup(x => x.EmployeeId);
		foreach (var target in targets)
		{
			var pair = byEmployee[target.EmployeeId!.Value].ToList();
			if (pair.Count < 2 || !pair.Any(x => x.Id == target.Id)) return false;
			if (pair.Count > 2)
			{
				var reason = pair.Any(x => x.Status == AttendanceDeviceEvent.Applied)
					? HRErrorCodes.AttendanceDeviceExistingMark : HRErrorCodes.AttendanceDeviceAmbiguousPair;
				foreach (var row in pair.Where(x => x.Status == AttendanceDeviceEvent.Pending ||
					x.Status == AttendanceDeviceEvent.Failed && x.ErrorCode != reason))
				{
					row.RecordOutcome(CurrentUser.Id!.Value, Clock.Now, null, reason, null);
					changes.Add(row);
				}
				continue;
			}
			// A competing host may already have settled this pair while we waited for the school lock.
			if (pair.All(x => x.Status != AttendanceDeviceEvent.Pending)) continue;
			if (pair.Any(x => x.Status != AttendanceDeviceEvent.Pending)) return false;
			pairs.Add((pair[0], pair[1]));
		}

		if (pairs.Count > 0)
		{
			var batch = await writer.PostAsync(pairs);
			foreach (var (first, second) in pairs)
			{
				first.RecordOutcome(CurrentUser.Id!.Value, Clock.Now, batch, null, second.OccurredAt);
				second.RecordOutcome(CurrentUser.Id!.Value, Clock.Now, batch, null, first.OccurredAt);
			}
			changes.AddRange(pairs.SelectMany(pair => new[] { pair.First, pair.Second }));
		}
		if (changes.Count > 0) await ledger.UpdateManyAsync(changes);
		await transaction.CompleteAsync();
		return true;
	}
}
