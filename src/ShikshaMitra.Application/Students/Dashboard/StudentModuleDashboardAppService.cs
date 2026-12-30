using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Records;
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
public class StudentModuleDashboardAppService(StudentDashboardAccess access,
	IRepository<AcademicYear, Guid> years) : ApplicationService, IStudentModuleDashboardAppService
{
	private StudentModuleDashboardAdminReader Admin => LazyServiceProvider.LazyGetRequiredService<StudentModuleDashboardAdminReader>();

	public Task<StudentModuleDashboardContextDto> GetContextAsync() => access.ReadAsync(includeProfile: true);

	[Authorize(ShikshaMitraModulePermissions.Students)]
	[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
	public async Task<StudentStaffDashboardDto> GetStaffAsync(Guid academicYearId, Guid? boardId = null, Guid? mediumId = null,
		Guid? standardId = null, Guid? divisionId = null, DateOnly? date = null, bool includeAdmissions = false,
		DateOnly? from = null, DateOnly? to = null)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await access.ReadAsync();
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
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await access.WorkspaceAsync(academicYearId, staff: true);
		return await access.FiltersAsync(context, academicYearId);
	}

	[Authorize(ShikshaMitraModulePermissions.Students)]
	[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
	public async Task<PagedResultDto<StudentModuleDashboardRegisterDto>> GetStaffAttendanceRegistersAsync(Guid academicYearId,
		Guid? boardId = null, Guid? mediumId = null, Guid? standardId = null, Guid? divisionId = null, int skipCount = 0,
		int maxResultCount = 20, string? status = null, DateOnly? date = null)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await access.ReadAsync();
		await access.EnsureYearAsync(academicYearId);
		if (!context.IsCommonStaff || !context.Links.Any(link => link.Id == "attendance")) throw new AbpAuthorizationException();
		return await Admin.RegistersAsync(new(academicYearId, boardId, mediumId, standardId, divisionId), skipCount, maxResultCount, status, date, staff: true);
	}

	public async Task<StudentHodDashboardDto> GetHodAsync(Guid academicYearId, Guid? subjectId = null, Guid? standardId = null,
		Guid? divisionId = null, DateOnly? date = null, DateOnly? from = null, DateOnly? to = null)
	{
		if (StudentModuleDashboardCatalog.ResolveMode((await access.ReadIdentityAsync()).Roles) != "hod")
			throw new AbpAuthorizationException();
		var year = await years.FindAsync(item => item.Id == academicYearId && item.TenantId == CurrentTenant.Id);
		if (year == null) throw new AbpAuthorizationException();
		return await LazyServiceProvider.LazyGetRequiredService<StudentHodDashboardReader>()
			.ReadAsync(year, subjectId, standardId, divisionId, date, from, to);
	}

	public async Task<StudentTeacherDashboardDto> GetTeacherAsync(Guid academicYearId, Guid? divisionId = null,
		DateOnly? date = null)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await ReadTeacherContextAsync(academicYearId);
		var canViewBirthdays = await AuthorizationService.IsGrantedAsync(P.Records_Birthdays.View) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubModulePermissions.Records);
		return await LazyServiceProvider.LazyGetRequiredService<StudentTeacherDashboardReader>()
			.ReadAsync(context, academicYearId, divisionId, date, canViewBirthdays);
	}

	public async Task<StudentTeacherDashboardTrendDto> GetTeacherTrendAsync(Guid academicYearId, Guid? divisionId = null,
		DateOnly? from = null, DateOnly? to = null)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await ReadTeacherContextAsync(academicYearId);
		if (!context.Links.Any(link => link.Id == "attendance-reports")) throw new AbpAuthorizationException();
		return await LazyServiceProvider.LazyGetRequiredService<StudentTeacherDashboardTrendReader>()
			.ReadAsync(academicYearId, divisionId, from, to);
	}

	public async Task<StudentTeacherDashboardFollowUpsDto> GetTeacherFollowUpsAsync(Guid academicYearId, Guid? divisionId = null,
		DateOnly? schoolDate = null, DateOnly? from = null)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await ReadTeacherContextAsync(academicYearId);
		if (!context.Links.Any(link => link.Id == "attendance-reports")) throw new AbpAuthorizationException();
		return await LazyServiceProvider.LazyGetRequiredService<StudentTeacherDashboardFollowUpsReader>()
			.ReadAsync(academicYearId, divisionId, schoolDate, from);
	}

	private async Task<StudentModuleDashboardContextDto> ReadTeacherContextAsync(Guid academicYearId)
	{
		var context = await access.ReadAsync();
		if (context.Mode != "teacher") throw new AbpAuthorizationException();
		await access.EnsureYearAsync(academicYearId);
		return context;
	}

	public async Task<StudentModuleDashboardSectionDto> GetSectionAsync(string section, Guid academicYearId, Guid? boardId = null,
		Guid? mediumId = null, Guid? standardId = null, Guid? divisionId = null, DateOnly? date = null, bool summaryOnly = false)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await access.ReadAsync();
		if (section is not ("records" or "admissions" or "attendance"))
			throw new BusinessException(StudentModuleDashboardErrorCodes.InvalidSection);
		if (!context.Sections.Contains(section)) throw new AbpAuthorizationException();
		await access.EnsureYearAsync(academicYearId);
		var result = new StudentModuleDashboardSectionDto { Key = section, AcademicYearId = academicYearId, GeneratedAt = Clock.Now };
		if (UsesScopedWorkspace(context))
		{
			await Admin.FillAsync(result, context, new(academicYearId, boardId, mediumId, standardId, divisionId), date, summaryOnly);
			return result;
		}
		// One DbContext is used: aggregate queries run sequentially and project only bounded results.
		switch (section)
		{
			case "records": await LazyServiceProvider.LazyGetRequiredService<StudentModuleDashboardRecordsReader>().FillAsync(result); break;
			case "admissions": await LazyServiceProvider.LazyGetRequiredService<StudentModuleDashboardAdmissionsReader>().FillAsync(result, context); break;
			case "attendance": await LazyServiceProvider.LazyGetRequiredService<StudentModuleDashboardAttendanceReader>().FillAsync(result, context); break;
		}
		return result;
	}

	public async Task<StudentModuleDashboardFiltersDto> GetFiltersAsync(Guid academicYearId)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await access.WorkspaceAsync(academicYearId, staff: false);
		return await access.FiltersAsync(context, academicYearId);
	}

	public async Task<PagedResultDto<StudentModuleDashboardRegisterDto>> GetAttendanceRegistersAsync(
		Guid academicYearId, Guid? boardId = null, Guid? mediumId = null, Guid? standardId = null,
		Guid? divisionId = null, int skipCount = 0, int maxResultCount = 20, string? status = null, DateOnly? date = null)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await access.ReadAsync();
		await access.EnsureYearAsync(academicYearId);
		if (!UsesScopedWorkspace(context) || !context.Links.Any(l => l.Id == "attendance")) throw new AbpAuthorizationException();
		return await Admin.RegistersAsync(new(academicYearId, boardId, mediumId, standardId, divisionId), skipCount, maxResultCount, status, date,
			principal: context.Mode == "principal");
	}

	public async Task<PagedResultDto<StudentModuleDashboardClassStrengthDto>> GetClassStrengthAsync(
		Guid academicYearId, Guid? boardId = null, Guid? mediumId = null, Guid? standardId = null,
		Guid? divisionId = null, int skipCount = 0, int maxResultCount = 4)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var context = await access.ReadAsync();
		await access.EnsureYearAsync(academicYearId);
		if (!UsesScopedWorkspace(context) || !context.Links.Any(l => l.Id == "directory")) throw new AbpAuthorizationException();
		return await Admin.ClassStrengthAsync(new(academicYearId, boardId, mediumId, standardId, divisionId), skipCount, maxResultCount);
	}

	private static bool UsesScopedWorkspace(StudentModuleDashboardContextDto context) => context.Mode is "admin" or "principal";
}
