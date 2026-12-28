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
			await availability.LockAndEnsureAvailableAsync(forDevicePunch: true);
			var events = (await ledger.GetQueryableAsync()).Where(x => x.TenantId == school);
			var operatorIds = await access.OperatorEmployeeIdsAsync();
			// Anchor on the requested ID even when a noisy day has more than three punches.
			// The join includes the event itself, so a third row always rules out auto-posting.
			var rows = await AsyncExecuter.ToListAsync((
				from target in events
				where target.Id == id
				join peer in events on new { target.EmployeeId, target.AttendanceDate }
					equals new { peer.EmployeeId, peer.AttendanceDate }
				select new { Target = target, Peer = peer, IsSelf = operatorIds.Contains(target.EmployeeId) }).Take(3));
			if (rows.Count == 0) throw new EntityNotFoundException(typeof(AttendanceDeviceEvent), id);
			if (rows[0].IsSelf) throw new BusinessException(HRErrorCodes.AttendanceSelfActionForbidden);
			var item = rows[0].Target;
			if (item.Status == AttendanceDeviceEvent.Pending || (retry && CanRetry(item)))
			{
				if (rows.Count > 2)
				{
					var day = events.Where(x => x.EmployeeId == item.EmployeeId && x.AttendanceDate == item.AttendanceDate);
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
				else if (rows.Count == 2)
				{
					var other = rows.Single(row => row.Peer.Id != id).Peer;
					Guid? batch = null;
					if (error == null)
					{
						try
						{
							batch = await writer.PostAsync([(item, other)]);
						}
						catch (BusinessException failure) when (failure.Code is { Length: > 0 and <= 128 })
						{
							error = failure.Code;
							continue;
						}
					}
					var ambiguous = error == HRErrorCodes.AttendanceDeviceAmbiguousPair;
					item.RecordOutcome(CurrentUser.Id!.Value, Clock.Now, batch, error, ambiguous ? null : other.OccurredAt);
					other.RecordOutcome(CurrentUser.Id!.Value, Clock.Now, batch, error, ambiguous ? null : item.OccurredAt);
					await ledger.UpdateManyAsync([item, other]);
				}
			}

			await transaction.CompleteAsync();
			return ToDto(item);
		}
	}
}
