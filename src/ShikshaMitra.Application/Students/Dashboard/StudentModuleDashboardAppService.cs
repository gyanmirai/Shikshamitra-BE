using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
[Authorize(P.Dashboard.View)]
public class StudentModuleDashboardAppService(StudentRecordsActorService actors, StudentRecordsAccessService access,
	IUserScopeAccessService scopes, IRepository<AcademicYear, Guid> years, StudentPortalAccessService portal,
	StudentModuleDashboardRecordsReader records, StudentModuleDashboardAdmissionsReader admissions,
	StudentModuleDashboardAttendanceReader attendance, StudentModuleDashboardAdminReader admin, StudentDirectoryOptionsService options)
	: ApplicationService, IStudentModuleDashboardAppService
{
	public async Task<StudentModuleDashboardContextDto> GetContextAsync()
	{
		var user = await actors.EnsureActiveAsync();
		var roles = await access.GetDatabaseRoleNamesAsync();
		var context = new StudentModuleDashboardContextDto
		{ Mode = StudentModuleDashboardCatalog.ResolveMode(roles), DisplayName = user.Name ?? user.UserName };
		// Portal identities use persisted, verified associations, never broad staff scope.
		if (roles.Count > 0 && roles.All(role => role.Equals("student", StringComparison.OrdinalIgnoreCase) || role.Equals("parent", StringComparison.OrdinalIgnoreCase)))
		{
			context.Mode = "common";
			context.ScopeLabel = "Your linked student accounts";
			context.MyStudents = (await portal.GetMyStudentsAsync()).GroupBy(s => s.StudentId)
				.Select(group => new StudentModuleDashboardPersonalStudentDto
				{ StudentId = group.Key, Name = group.First().StudentName, Relationship = group.First().Relationship }).ToList();
			return context;
		}
		context.IsCommonStaff = roles.Count > 0 && context.Mode is ("common" or "leadership");
		var scope = await scopes.GetCurrentUserScopeAsync();
		context.ScopeLabel = !scope.HasAnyAccess ? "No academic scope is assigned" : scope.HasTenantWideScope() ? "School-wide access · permissions apply" : "Your assigned academic scope";
		foreach (var link in StudentModuleDashboardCatalog.Links)
			if ((link.Id != "birthdays" || context.Mode is "admin" or "principal") &&
				await AuthorizationService.IsGrantedAsync(link.Permission) && await AuthorizationService.IsGrantedAsync(link.VisibilityPermission))
				context.Links.Add(link);
		if (!scope.HasAnyAccess) return context;
		if (context.Links.Any(link => link.Id is "directory" or "birthdays")) context.Sections.Add("records");
		if (context.Links.Any(link => link.Id is "inquiries" or "applications" or "onboarding")) context.Sections.Add("admissions");
		if (context.Links.Any(link => link.Id is "attendance" or "leave")) context.Sections.Add("attendance");
		return context;
	}

	[Authorize(ShikshaMitraModulePermissions.Students)]
	[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
	public async Task<StudentStaffDashboardDto> GetStaffAsync(Guid academicYearId, Guid? boardId = null, Guid? mediumId = null,
		Guid? standardId = null, Guid? divisionId = null, DateOnly? date = null, bool includeAdmissions = false,
		DateOnly? from = null, DateOnly? to = null)
	{
		var context = await GetContextAsync();
		if (!context.IsCommonStaff || !CurrentTenant.Id.HasValue) throw new AbpAuthorizationException();
		var year = await years.FindAsync(item => item.Id == academicYearId && item.TenantId == CurrentTenant.Id);
		if (year == null) throw new AbpAuthorizationException();
		return await LazyServiceProvider.LazyGetRequiredService<StudentStaffDashboardReader>()
			.ReadAsync(context, year, new(academicYearId, boardId, mediumId, standardId, divisionId), date, includeAdmissions, from, to);
	}

	[Authorize(ShikshaMitraModulePermissions.Students)]
	[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
	public async Task<StudentModuleDashboardFiltersDto> GetStaffFiltersAsync(Guid academicYearId)
	{
		var context = await GetContextAsync();
		if (!context.IsCommonStaff || !CurrentTenant.Id.HasValue || context.Links.Count == 0) throw new AbpAuthorizationException();
		await EnsureYearAsync(academicYearId);
		return await LazyServiceProvider.LazyGetRequiredService<StudentStaffDashboardReader>().ReadFiltersAsync(context, academicYearId);
	}

	[Authorize(ShikshaMitraModulePermissions.Students)]
	[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
	public async Task<PagedResultDto<StudentModuleDashboardRegisterDto>> GetStaffAttendanceRegistersAsync(Guid academicYearId,
		Guid? boardId = null, Guid? mediumId = null, Guid? standardId = null, Guid? divisionId = null, int skipCount = 0,
		int maxResultCount = 20, string? status = null, DateOnly? date = null)
	{
		await EnsureYearAsync(academicYearId);
		var context = await GetContextAsync();
		if (!context.IsCommonStaff || !context.Links.Any(link => link.Id == "attendance")) throw new AbpAuthorizationException();
		return await admin.RegistersAsync(new(academicYearId, boardId, mediumId, standardId, divisionId), skipCount, maxResultCount, status, date, staff: true);
	}

	public async Task<StudentHodDashboardDto> GetHodAsync(Guid academicYearId, Guid? subjectId = null, Guid? standardId = null,
		Guid? divisionId = null, DateOnly? date = null, DateOnly? from = null, DateOnly? to = null)
	{
		await actors.EnsureActiveAsync();
		if (StudentModuleDashboardCatalog.ResolveMode(await access.GetDatabaseRoleNamesAsync()) != "hod")
			throw new AbpAuthorizationException();
		var year = await years.FindAsync(item => item.Id == academicYearId && item.TenantId == CurrentTenant.Id);
		if (year == null) throw new AbpAuthorizationException();
		return await LazyServiceProvider.LazyGetRequiredService<StudentHodDashboardReader>()
			.ReadAsync(year, subjectId, standardId, divisionId, date, from, to);
	}

	public async Task<StudentTeacherDashboardDto> GetTeacherAsync(Guid academicYearId, Guid? divisionId = null,
		DateOnly? date = null)
	{
		var context = await ReadTeacherContextAsync(academicYearId);
		var canViewBirthdays = await AuthorizationService.IsGrantedAsync(P.Records_Birthdays.View) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubModulePermissions.Records);
		return await LazyServiceProvider.LazyGetRequiredService<StudentTeacherDashboardReader>()
			.ReadAsync(context, academicYearId, divisionId, date, canViewBirthdays);
	}

	public async Task<StudentTeacherDashboardTrendDto> GetTeacherTrendAsync(Guid academicYearId, Guid? divisionId = null,
		DateOnly? from = null, DateOnly? to = null)
	{
		var context = await ReadTeacherContextAsync(academicYearId);
		if (!context.Links.Any(link => link.Id == "attendance-reports")) throw new AbpAuthorizationException();
		return await LazyServiceProvider.LazyGetRequiredService<StudentTeacherDashboardTrendReader>()
			.ReadAsync(academicYearId, divisionId, from, to);
	}

	public async Task<StudentTeacherDashboardFollowUpsDto> GetTeacherFollowUpsAsync(Guid academicYearId, Guid? divisionId = null,
		DateOnly? schoolDate = null, DateOnly? from = null)
	{
		var context = await ReadTeacherContextAsync(academicYearId);
		if (!context.Links.Any(link => link.Id == "attendance-reports")) throw new AbpAuthorizationException();
		return await LazyServiceProvider.LazyGetRequiredService<StudentTeacherDashboardFollowUpsReader>()
			.ReadAsync(academicYearId, divisionId, schoolDate, from);
	}

	private async Task<StudentModuleDashboardContextDto> ReadTeacherContextAsync(Guid academicYearId)
	{
		var context = await GetContextAsync();
		if (context.Mode != "teacher") throw new AbpAuthorizationException();
		await EnsureYearAsync(academicYearId);
		return context;
	}

	public async Task<StudentModuleDashboardSectionDto> GetSectionAsync(string section, Guid academicYearId, Guid? boardId = null,
		Guid? mediumId = null, Guid? standardId = null, Guid? divisionId = null, DateOnly? date = null)
	{
		var context = await GetContextAsync();
		if (section is not ("records" or "admissions" or "attendance"))
			throw new BusinessException(StudentModuleDashboardErrorCodes.InvalidSection);
		if (!context.Sections.Contains(section)) throw new AbpAuthorizationException();
		var year = await years.FindAsync(year => year.Id == academicYearId && year.TenantId == CurrentTenant.Id);
		if (year == null) throw new AbpAuthorizationException();
		var scope = await scopes.GetCurrentUserScopeAsync();
		if (!scope.HasAnyAccess || (!scope.HasTenantWideScope() && !scope.AcademicYearIds.Contains(academicYearId)))
			throw new AbpAuthorizationException();
		var result = new StudentModuleDashboardSectionDto { Key = section, AcademicYearId = academicYearId, GeneratedAt = Clock.Now };
		if (UsesScopedWorkspace(context))
		{
			await admin.FillAsync(result, context, new(academicYearId, boardId, mediumId, standardId, divisionId), date);
			return result;
		}
		// One DbContext is used: aggregate queries run sequentially and project only bounded results.
		switch (section)
		{
			case "records": await records.FillAsync(result); break;
			case "admissions": await admissions.FillAsync(result, context); break;
			case "attendance": await attendance.FillAsync(result, context); break;
		}
		return result;
	}

	public async Task<StudentModuleDashboardFiltersDto> GetFiltersAsync(Guid academicYearId)
	{
		await EnsureYearAsync(academicYearId);
		var context = await GetContextAsync();
		if (!UsesScopedWorkspace(context) || context.Sections.Count == 0) throw new AbpAuthorizationException();
		var available = await options.GetAsync(academicYearId);
		return new() { Boards = available.Boards, Mediums = available.Mediums, Standards = available.Standards, Divisions = available.Divisions };
	}

	public async Task<PagedResultDto<StudentModuleDashboardRegisterDto>> GetAttendanceRegistersAsync(
		Guid academicYearId, Guid? boardId = null, Guid? mediumId = null, Guid? standardId = null,
		Guid? divisionId = null, int skipCount = 0, int maxResultCount = 20, string? status = null, DateOnly? date = null)
	{
		await EnsureYearAsync(academicYearId);
		var context = await GetContextAsync();
		if (!UsesScopedWorkspace(context) || !context.Links.Any(l => l.Id == "attendance")) throw new AbpAuthorizationException();
		return await admin.RegistersAsync(new(academicYearId, boardId, mediumId, standardId, divisionId), skipCount, maxResultCount, status, date,
			principal: context.Mode == "principal");
	}

	public async Task<PagedResultDto<StudentModuleDashboardClassStrengthDto>> GetClassStrengthAsync(
		Guid academicYearId, Guid? boardId = null, Guid? mediumId = null, Guid? standardId = null,
		Guid? divisionId = null, int skipCount = 0, int maxResultCount = 4)
	{
		await EnsureYearAsync(academicYearId);
		var context = await GetContextAsync();
		if (!UsesScopedWorkspace(context) || !context.Links.Any(l => l.Id == "directory")) throw new AbpAuthorizationException();
		return await admin.ClassStrengthAsync(new(academicYearId, boardId, mediumId, standardId, divisionId), skipCount, maxResultCount);
	}

	private static bool UsesScopedWorkspace(StudentModuleDashboardContextDto context) => context.Mode is "admin" or "principal";

	private async Task EnsureYearAsync(Guid academicYearId)
	{
		await actors.EnsureActiveAsync();
		var scope = await scopes.GetCurrentUserScopeAsync();
		if (!scope.HasAnyAccess || !scope.HasTenantWideScope() && !scope.AcademicYearIds.Contains(academicYearId) ||
			!await years.AnyAsync(y => y.Id == academicYearId && y.TenantId == CurrentTenant.Id)) throw new AbpAuthorizationException();
	}
}
