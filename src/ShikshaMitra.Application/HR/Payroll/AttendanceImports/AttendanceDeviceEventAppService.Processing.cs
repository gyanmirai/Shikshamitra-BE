using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

public partial class AttendanceDeviceEventAppService
{
	private async Task<AttendanceDeviceEventDto> ProcessAsync(Guid id, bool retry)
	{
		var writer = PairWriter;
		// The integration workflow may have started writing a batch when it detects an exception.
		// Dispose its entire transaction before recording the reason under a new lock.
		string? error = null;
		while (true)
		{
			using var transaction = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
			var school = await RequireSchoolAsync();
			await availability.LockAndEnsureAvailableAsync();
			var item = await ledger.FindAsync(x => x.Id == id && x.TenantId == school)
				?? throw new EntityNotFoundException(typeof(AttendanceDeviceEvent), id);
			await access.EnsureIndependentImportAsync([item.EmployeeId]);
			if (item.Status == AttendanceDeviceEvent.Pending || (retry && CanRetry(item)))
			{
				var day = (await ledger.GetQueryableAsync()).Where(x => x.TenantId == school &&
					x.EmployeeId == item.EmployeeId && x.AttendanceDate == item.AttendanceDate);
				var peers = await AsyncExecuter.ToListAsync(day.Take(3));
				if (peers.Count > 2)
				{
					var applied = await AsyncExecuter.AnyAsync(day.Where(x => x.Status == AttendanceDeviceEvent.Applied));
					var reason = applied ? HRErrorCodes.AttendanceDeviceExistingMark : HRErrorCodes.AttendanceDeviceAmbiguousPair;
					var unresolved = await AsyncExecuter.ToListAsync(day.Where(x =>
						x.Status == AttendanceDeviceEvent.Pending ||
						(x.Status == AttendanceDeviceEvent.Failed && x.ErrorCode != reason))
						.OrderByDescending(x => x.Id == id).Take(102));
					foreach (var entry in unresolved)
						entry.RecordOutcome(CurrentUser.Id!.Value, Clock.Now, null, reason, null);
					await ledger.UpdateManyAsync(unresolved);
				}
				else if (peers.Count == 2)
				{
					Guid? batch = null;
					if (error == null)
					{
						try
						{
							batch = await writer.PostAsync([(peers[0], peers[1])]);
						}
						catch (BusinessException failure) when (failure.Code is { Length: > 0 and <= 128 })
						{
							error = failure.Code;
							continue;
						}
					}
					var ambiguous = error == HRErrorCodes.AttendanceDeviceAmbiguousPair;
					peers[0].RecordOutcome(CurrentUser.Id!.Value, Clock.Now, batch, error, ambiguous ? null : peers[1].OccurredAt);
					peers[1].RecordOutcome(CurrentUser.Id!.Value, Clock.Now, batch, error, ambiguous ? null : peers[0].OccurredAt);
					await ledger.UpdateManyAsync(peers);
				}
			}

			await transaction.CompleteAsync();
			return ToDto(item);
		}
	}
}
