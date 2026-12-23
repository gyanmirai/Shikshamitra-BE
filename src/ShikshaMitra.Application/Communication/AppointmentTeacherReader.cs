using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

public class AppointmentTeacherReader(MobileAcademicContextAppService academicContext,
	MobileDashboardClassTeacherReader classTeachers, IRepository<AssignedSubject, Guid> subjects,
	IRepository<Employee, Guid> employees, IRepository<IdentityUser, Guid> users,
	ICurrentTenant tenant, IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task<List<AppointmentTeacherDto>> ReadAsync(MobilePlacement placement)
	{
		var classTeacher = await classTeachers.ReadAsync(placement);
		var allowed = (await academicContext.GetSubjectsAsync(placement)).Select(x => x.Id).Distinct().ToArray();
		var rows = await queries.ToListAsync(
			from subject in await subjects.GetQueryableAsync()
			from assignment in subject.Teachers
			join employee in await employees.GetQueryableAsync() on assignment.TeacherId equals employee.Id
			where subject.TenantId == tenant.Id && assignment.TenantId == tenant.Id &&
				employee.TenantId == tenant.Id && Enumerable.Contains(allowed, subject.Id) &&
				employee.EmployeeStatusType == EmployeeStatusType.Active &&
				employee.EmployeeGroup == EmployeeGroupType.Teaching
			select new { employee.Id, Subject = subject.Subject.Name });
		var ids = rows.Select(x => x.Id).Concat(classTeacher == null ? [] : new[] { classTeacher.TeacherId }).Distinct().ToArray();
		var active = await queries.ToListAsync(
			from employee in await employees.GetQueryableAsync()
			join user in await users.GetQueryableAsync() on employee.UserId equals (Guid?)user.Id
			where employee.TenantId == tenant.Id && user.TenantId == tenant.Id && user.IsActive &&
				(employee.EmployeeStatusType == EmployeeStatusType.Active) && employee.EmployeeGroup == EmployeeGroupType.Teaching &&
				Enumerable.Contains(ids, employee.Id)
			select new { employee.Id, employee.FirstName, employee.LastName });
		return active.Select(x => new AppointmentTeacherDto(x.Id,
				string.Join(" ", new[] { x.FirstName, x.LastName }.Where(name => !string.IsNullOrWhiteSpace(name))),
				classTeacher?.TeacherId == x.Id ? "ClassTeacher" : "SubjectTeacher",
				rows.Where(row => row.Id == x.Id).Select(row => row.Subject).Distinct().OrderBy(name => name).ToList()))
			.Where(x => !string.IsNullOrWhiteSpace(x.Name)).OrderBy(x => x.Role).ThenBy(x => x.Name).ToList();
	}
}

