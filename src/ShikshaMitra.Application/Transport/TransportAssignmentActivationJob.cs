using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

public sealed record TransportAssignmentActivationArgs(Guid? TenantId, Guid AssignmentId);

public sealed class TransportAssignmentActivationJob(
	ICurrentTenant tenant,
	IUnitOfWorkManager units,
	ITransportSettingsDependencyLock dependencyLock,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportMember, Guid> members,
	TransportMemberSourceFlags sourceFlags,
	TransportPricingModelReader pricingModel,
	IClock clock, TransportWorkflowNotificationCapture notifications) : AsyncBackgroundJob<TransportAssignmentActivationArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(TransportAssignmentActivationArgs input)
	{
		using var school = tenant.Change(input.TenantId);
		using var work = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		await dependencyLock.AcquireAsync();
		var assignment = await assignments.FindAsync(input.AssignmentId);
		var today = await pricingModel.GetSchoolDateAsync(clock.Now);
		if (assignment != null && DateOnly.FromDateTime(assignment.EffectiveFrom) <= today &&
			(!assignment.EffectiveTo.HasValue || DateOnly.FromDateTime(assignment.EffectiveTo.Value) > today))
		{
			var member = await members.FindAsync(assignment.MemberId);
			if (member != null && (member.Status == TransportMemberStatus.Active ||
				member.Status == TransportMemberStatus.Inactive && member.EffectiveTo.HasValue && assignment.EffectiveFrom >= member.EffectiveTo.Value && assignment.ApplicationId.HasValue) &&
				member.TenantId == assignment.TenantId &&
				member.AcademicYearId == assignment.AcademicYearId &&
				(member.AcademicYearId.HasValue || member.AcademicMediumId == assignment.AcademicMediumId) &&
				(!member.EffectiveFrom.HasValue || member.EffectiveFrom <= assignment.EffectiveFrom))
			{
				var reactivating = member.Status == TransportMemberStatus.Inactive;
				member.Activate(assignment.RouteId, assignment.StopId, assignment.EffectiveFrom, assignment.Remarks);
				await members.UpdateAsync(member, autoSave: false);
				await sourceFlags.SetAsync(member.MemberType, member.SourceId, true);
				if (reactivating) await notifications.CaptureMembershipAsync(member);
			}
		}

		await work.CompleteAsync();
	}
}

public sealed class TransportMemberSourceFlags(
	IRepository<StudentAdditionalDetail, Guid> studentDetails,
	IRepository<EmployeeAdditionalDetails, Guid> employeeDetails,
	IAsyncQueryableExecuter executor,
	IGuidGenerator ids,
	ICurrentTenant tenant) : ITransientDependency
{
	public async Task SetAsync(TransportMemberType memberType, Guid sourceId, bool isTransportMember)
	{
		if (memberType == TransportMemberType.Student)
		{
			var detail = await studentDetails.FindAsync(sourceId);
			if (detail != null)
			{
				detail.IsTransportMember = isTransportMember;
				await studentDetails.UpdateAsync(detail, autoSave: false);
			}
			return;
		}

		var query = await employeeDetails.GetQueryableAsync();
		var employee = await executor.FirstOrDefaultAsync(query.Where(row => row.EmployeeId == sourceId));
		if (employee == null)
		{
			await employeeDetails.InsertAsync(new EmployeeAdditionalDetails(ids.Create(), tenant.Id, sourceId,
				null, false, null, false, isTransportMember), autoSave: false);
			return;
		}

		employee.Patch(null, null, null, null, isTransportMember);
		await employeeDetails.UpdateAsync(employee, autoSave: false);
	}
}
