using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

/// <summary>Releases an application's seat holds in the caller's lifecycle transaction.</summary>
public class AdmissionSeatReleaseService(IRepository<AdmissionSeatReservation, Guid> reservations,
	IRepository<AdmissionSeatPool, Guid> pools, ICurrentTenant tenant) : ITransientDependency
{
	public async Task ReleaseAsync(Guid applicationId, Guid actor, string reason, DateTime now)
	{
		var held = await reservations.GetListAsync(item => item.TenantId == tenant.Id && item.ApplicationId == applicationId &&
			(item.Status == AdmissionSeatReservationStatus.Reserved || item.Status == AdmissionSeatReservationStatus.Confirmed ||
			 item.Status == AdmissionSeatReservationStatus.Waitlisted));
		if (held.Count == 0) return;
		var poolIds = held.Select(item => item.PoolId).Distinct().ToArray();
		var seatPools = (await pools.GetListAsync(item => item.TenantId == tenant.Id && Enumerable.Contains(poolIds, item.Id)))
			.ToDictionary(item => item.Id);
		foreach (var reservation in held)
		{
			seatPools[reservation.PoolId].Release(reservation.Status);
			reservation.Release(now, actor, reason);
			await reservations.UpdateAsync(reservation, false);
		}
		foreach (var pool in seatPools.Values) await pools.UpdateAsync(pool, false);
	}
}
