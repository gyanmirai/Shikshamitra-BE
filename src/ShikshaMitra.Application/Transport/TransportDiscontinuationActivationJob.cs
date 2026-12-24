using System;
using System.Threading.Tasks;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

public sealed record TransportDiscontinuationActivationArgs(Guid TenantId, Guid AssignmentId, Guid RequestId);

public sealed class TransportDiscontinuationActivationJob(ICurrentTenant tenant, IUnitOfWorkManager units,
	ITransportSettingsDependencyLock dependencyLock, IRepository<TransportMemberRouteAssignment, Guid> assignments,
	TransportDiscontinuationFinalizer finalizer, TransportPricingModelReader pricing, IClock clock) : AsyncBackgroundJob<TransportDiscontinuationActivationArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(TransportDiscontinuationActivationArgs input)
	{
		using var school = tenant.Change(input.TenantId);
		using var work = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		await dependencyLock.AcquireAsync();
		var source = await assignments.FindAsync(input.AssignmentId);
		if (source?.TenantId == input.TenantId && source.GetDiscontinuation() is { } recorded && recorded.RequestId == input.RequestId &&
			source.EffectiveTo is DateTime end && DateOnly.FromDateTime(end) == recorded.LastServiceDate.AddDays(1))
		{
			var today = await pricing.GetSchoolDateAsync(clock.Now);
			if (today <= recorded.LastServiceDate) throw new InvalidOperationException("Transport discontinuation is not effective yet.");
			await finalizer.FinalizeAsync(source, today);
		}
		await work.CompleteAsync();
	}
}

// Callers hold the existing Transport mutation lock. A new request can reconcile a due end even if
// its durable worker has not been dispatched yet; the worker subsequently becomes an idempotent no-op.
public sealed class TransportDiscontinuationFinalizer(IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportMember, Guid> members, TransportMemberSourceFlags flags,
	TransportWorkflowNotificationCapture notifications) : ITransientDependency
{
	internal async Task<TransportMember?> FinalizeAsync(TransportMemberRouteAssignment source, DateOnly today)
	{
		var member = await members.FindAsync(source.MemberId);
		if (source.GetDiscontinuation() is not { } recorded || source.EffectiveTo is not DateTime end ||
			today <= recorded.LastServiceDate || member is not { Status: TransportMemberStatus.Active } ||
			member.TenantId != source.TenantId || member.AcademicYearId != source.AcademicYearId) return member;
		var tomorrow = today.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		if (await assignments.AnyAsync(a => a.TenantId == source.TenantId && a.AcademicYearId == source.AcademicYearId &&
			a.MemberId == member.Id && a.Id != source.Id && a.EffectiveFrom < tomorrow && (a.EffectiveTo == null || a.EffectiveTo >= tomorrow))) return member;
		member.Deactivate(end, recorded.Reason);
		await members.UpdateAsync(member, autoSave: false);
		var hasOtherService = await members.AnyAsync(m => m.TenantId == member.TenantId && m.Id != member.Id &&
			m.MemberType == member.MemberType && m.StudentId == member.StudentId && m.Status == TransportMemberStatus.Active);
		await flags.SetAsync(member.MemberType, member.SourceId, hasOtherService);
		await notifications.CaptureMembershipAsync(member);
		return member;
	}
}
