using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Records;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public class TransportRequestLifecycleAccess(StudentPortalAccessService portalAccess, StudentScopeAccessService studentScope,
	StudentRecordsEnrollmentScopeService enrollments, IStudentRepository students, TransportAcademicScope yearScope,
	IRepository<TransportApplication, Guid> applications,
	IRepository<TransportCancellationRequest, Guid> cancellations) : ApplicationService, ITransientDependency
{
	internal const string ViewPermission = ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.View;
	internal const string WritePermission = ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add;

	internal async Task<string> RequireFamilyAsync(Guid studentId)
	{
		var associations = await portalAccess.GetMyStudentsAsync();
		var own = associations.Where(row => row.StudentId == studentId).ToArray();
		if (own.Length == 0) throw new AbpAuthorizationException();
		return own.Any(row => row.AccountType == "guardian") ? "Parent" : "Student";
	}

	internal async Task RequireStaffYearAsync(Guid yearId, bool write)
	{
		await AuthorizationService.CheckAsync(ViewPermission);
		if (write) await AuthorizationService.CheckAsync(WritePermission);
		await yearScope.EnsureAsync(yearId, "Transport request review");
	}

	internal async Task<IQueryable<TransportCancellationRequest>> StaffCancellationsAsync(Guid yearId)
	{
		var query = (await cancellations.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId);
		if (await studentScope.CurrentUserHasAcademicYearWideScopeAsync(yearId)) return query;
		var ids = await StaffStudentsAsync(yearId);
		return query.Where(row => ids.Contains(row.StudentId));
	}

	internal async Task RequireStaffStudentAsync(Guid studentId, Guid yearId)
	{
		if (await studentScope.CurrentUserHasAcademicYearWideScopeAsync(yearId)) return;
		if (!await AsyncExecuter.AnyAsync((await StaffStudentsAsync(yearId)).Where(id => id == studentId)))
			throw new AbpAuthorizationException();
	}

	internal async Task<IQueryable<TransportRequestMessage>> VisibleStaffMessagesAsync(IQueryable<TransportRequestMessage> messages)
	{
		if (!await AuthorizationService.IsGrantedAsync(ViewPermission)) return messages.Where(_ => false);
		var scopedStudents = await studentScope.ApplyCurrentUserScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
		var scopedEnrollments = await enrollments.GetQueryableAsync();
		return messages.Where(message => scopedStudents.Any(student => student.Id == message.StudentId &&
			student.AcademicYearId == message.AcademicYearId) || scopedEnrollments.Any(enrollment =>
			enrollment.StudentId == message.StudentId && enrollment.AcademicYearId == message.AcademicYearId));
	}

	internal async Task<RequestSubject> RequireRequestAsync(Guid requestId, Guid? studentId, bool staff, bool write)
	{
		if (!CurrentTenant.Id.HasValue || !CurrentUser.Id.HasValue) throw new AbpAuthorizationException();
		if (!staff)
		{
			if (!studentId.HasValue) throw new AbpAuthorizationException();
			await RequireFamilyAsync(studentId.Value);
		}
		else
		{
			await AuthorizationService.CheckAsync(ViewPermission);
			if (write) await AuthorizationService.CheckAsync(WritePermission);
		}
		var application = await applications.FindAsync(row => row.TenantId == CurrentTenant.Id && row.Id == requestId &&
			row.MemberType == TransportMemberType.Student && row.StudentId.HasValue && row.AcademicYearId.HasValue &&
			(staff || row.StudentId == studentId));
		RequestSubject? subject = application == null ? null : new(requestId, application.StudentId!.Value,
			application.AcademicYearId!.Value, application.AcademicMediumId, false, application.ReviewedById);
		if (subject == null)
		{
			var cancellation = await cancellations.FindAsync(row => row.TenantId == CurrentTenant.Id && row.Id == requestId &&
				(staff || row.StudentId == studentId));
			if (cancellation != null) subject = new(requestId, cancellation.StudentId, cancellation.AcademicYearId,
				cancellation.AcademicMediumId, true, cancellation.ReviewedById);
		}
		if (subject == null) throw new EntityNotFoundException(typeof(TransportApplication), requestId);
		if (staff)
		{
			await RequireStaffYearAsync(subject.AcademicYearId, write);
			await RequireStaffStudentAsync(subject.StudentId, subject.AcademicYearId);
		}
		return subject;
	}

	private async Task<IQueryable<Guid>> StaffStudentsAsync(Guid yearId)
	{
		var scopedStudents = await studentScope.ApplyCurrentUserScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
		var scopedEnrollments = await enrollments.GetQueryableAsync();
		return scopedStudents.Where(row => row.AcademicYearId == yearId).Select(row => row.Id)
			.Union(scopedEnrollments.Where(row => row.AcademicYearId == yearId).Select(row => row.StudentId));
	}
}

internal sealed record RequestSubject(Guid Id, Guid StudentId, Guid AcademicYearId, Guid AcademicMediumId,
	bool IsCancellation, Guid? ReviewedById);
