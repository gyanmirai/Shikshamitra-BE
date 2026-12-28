using System;
using System.Threading.Tasks;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

public sealed record TransportCancellationActivationArgs(Guid TenantId, Guid MemberId, DateTime End, string Remarks);

/// <summary>Close the membership itself on the effective service end, after assignment and seats were already bounded.</summary>
public sealed class TransportCancellationActivationJob(ICurrentTenant tenant, IUnitOfWorkManager units,
	ITransportSettingsDependencyLock dependencyLock, IRepository<TransportMember, Guid> members,
	IRepository<TransportMemberRouteAssignment, Guid> assignments, TransportPricingModelReader pricing,
	TransportMemberSourceFlags flags, TransportWorkflowNotificationCapture notifications, IClock clock)
	: AsyncBackgroundJob<TransportCancellationActivationArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(TransportCancellationActivationArgs input)
	{
		using var school = tenant.Change(input.TenantId);
		using var work = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		await dependencyLock.AcquireAsync();
		var member = await members.FindAsync(row => row.TenantId == input.TenantId && row.Id == input.MemberId);
		var today = await pricing.GetSchoolDateAsync(clock.Now);
		if (DateOnly.FromDateTime(input.End) > today)
			throw new InvalidOperationException("Transport cancellation is scheduled for a later school date.");
		if (member is { Status: TransportMemberStatus.Active } &&
			member.GetProperty<DateTime?>(TransportCancellationAppService.ScheduledEndProperty) is DateTime scheduled &&
			DateOnly.FromDateTime(scheduled) == DateOnly.FromDateTime(input.End) &&
			!await assignments.AnyAsync(row => row.TenantId == input.TenantId && row.MemberId == member.Id &&
				(row.EffectiveTo == null || row.EffectiveTo > input.End)))
		{
			member.Deactivate(input.End, input.Remarks);
			member.RemoveProperty(TransportCancellationAppService.ScheduledEndProperty);
			await members.UpdateAsync(member, autoSave: true);
			var other = await members.AnyAsync(row => row.TenantId == input.TenantId && row.Id != member.Id &&
				row.MemberType == TransportMemberType.Student && row.StudentId == member.StudentId && row.Status == TransportMemberStatus.Active);
			await flags.SetAsync(member.MemberType, member.SourceId, other);
			await notifications.CaptureMembershipAsync(member);
		}
		await work.CompleteAsync();
	}
}
