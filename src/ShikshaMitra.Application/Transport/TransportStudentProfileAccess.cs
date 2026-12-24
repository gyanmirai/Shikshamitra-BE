using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public class TransportStudentProfileAccess(StudentRecordsAccessService records, StudentRecordsEnrollmentScopeService enrollmentScope,
	TransportAcademicScope academicScope) : ApplicationService, ITransientDependency
{
	internal async Task<AcademicYear> EnsureAsync(Guid studentId, Guid academicYearId, string operation)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.View);
		using var profileRead = records.BeginProfileRead(studentId);
		var record = await records.EnsureReadableAsync(studentId);
		var year = await academicScope.EnsureAsync(academicYearId, operation);
		var selectedPolicy = (await records.ReadPolicyAsync(studentId, academicYearId)).Policy;
		var roles = await records.GetDatabaseRoleNamesAsync();
		if (record.Access != "Full" || record.Policy.IsMasked("Identity", roles) || selectedPolicy.IsMasked("Identity", roles))
			throw new AbpAuthorizationException();
		if (record.Student.AcademicYearId != academicYearId && !await AsyncExecuter.AnyAsync(
			(await enrollmentScope.GetQueryableAsync()).Where(enrollment => enrollment.AcademicYearId == academicYearId && enrollment.StudentId == studentId)))
			throw new AbpAuthorizationException();
		return year;
	}
}
