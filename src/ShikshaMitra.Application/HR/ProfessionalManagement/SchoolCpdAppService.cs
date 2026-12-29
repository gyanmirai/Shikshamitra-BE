using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

[Authorize, RemoteService(false), DisableAuditing]
public partial class SchoolCpdAppService(HrSchoolClock schoolClock,
	TeacherPerformancePilotAccess rollout, ITeacherPilotWriteLock writeLock, HrReportingAccess identities,
	IPermissionChecker permissionChecker, HrUserScopeAccessService scopes,
	IRepository<Employee, Guid> employees, Lazy<IRepository<EducationBoard, Guid>> boards,
	Lazy<IRepository<AcademicYear, Guid>> years, Lazy<IRepository<SchoolCpdPeriod, Guid>> periods,
	Lazy<IRepository<SchoolCpdParticipant, Guid>> participants, Lazy<IRepository<SchoolCpdSession, Guid>> sessions,
	Lazy<IRepository<TeacherCpdClaim, Guid>> claims, Lazy<IRepository<TeacherCpdVerification, Guid>> decisions,
	Lazy<IRepository<TeacherPilotMember, Guid>> legacyMembers, Lazy<IRepository<TeacherPilotCohort, Guid>> legacyCohorts,
	Lazy<IRepository<TeacherPilotCommandReceipt, Guid>> receipts) : ApplicationService, ISchoolCpdAppService
{
	public async Task<SchoolCpdAccess> GetAccessAsync()
	{
		if (CurrentTenant.Id is not Guid tenant || !rollout.UsesSchoolCpdWorkspace(tenant))
			return new(false, false, false, false, false);
		var actor = await GetActorAsync();
		return new(actor.EmployeeId.HasValue && actor.Has(Permissions.CpdSelf),
			actor.Wide && actor.Has(Permissions.CpdSetup), actor.Wide && actor.Has(Permissions.CpdRecord),
			actor.Wide && actor.Has(Permissions.CpdVerify), actor.Wide && actor.Has(Permissions.CpdWorksheetView));
	}

	public async Task<List<SchoolCpdBoard>> GetBoardsAsync()
	{
		var actor = await RequireAsync(Permissions.CpdSetup);
		var query = from board in await boards.Value.GetQueryableAsync()
			join year in await years.Value.GetQueryableAsync() on board.AcademicYearId equals year.Id
			where board.TenantId == actor.Tenant && year.TenantId == actor.Tenant
			orderby year.StartDate descending, board.Type, board.Id
			select new { board.Id, board.AcademicYearId, board.Type, year.Name };
		var rows = await AsyncExecuter.ToListAsync(query);
		return rows.Select(x => new SchoolCpdBoard(x.Id, x.AcademicYearId, x.Name + " / " + x.Type, x.Type == EducationBoardType.CBSE)).ToList();
	}

	public async Task<List<SchoolCpdPeriodDto>> GetPeriodsAsync(bool own)
	{
		var actor = own ? await RequireAsync(Permissions.CpdSelf, own: true) : await RequireOperatorAsync();
		var query = (await periods.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant);
		if (own)
		{
			var population = (await participants.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant &&
				x.EmployeeId == actor.EmployeeId);
			query = query.Where(x => population.Any(member => member.PeriodId == x.Id));
		}
		var rows = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.StartsOn).ThenBy(x => x.BoardId));
		return rows.Select(ToDto).ToList();
	}

	[UnitOfWork(true)]
	public async Task<SchoolCpdPeriodDto> CreatePeriodAsync(SchoolCpdPeriodInput input)
	{
		var actor = await RequireAsync(Permissions.CpdSetup, writing: true);
		var board = await boards.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == input.BoardId) ??
			throw new EntityNotFoundException(typeof(EducationBoard));
		var year = await years.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == board.AcademicYearId) ??
			throw new EntityNotFoundException(typeof(AcademicYear));
		if (input.StartsOn < DateOnly.FromDateTime(year.StartDate) || input.EndsOn > DateOnly.FromDateTime(year.EndDate) ||
			await periods.Value.AnyAsync(x => x.TenantId == actor.Tenant && x.BoardId == board.Id &&
				x.StartsOn <= input.EndsOn && input.StartsOn <= x.EndsOn))
			throw new BusinessException(TeacherPilotErrors.InvalidInput, message: "Choose a non-overlapping period within the board's academic year.");
		var period = new SchoolCpdPeriod(GuidGenerator.Create(), actor.Tenant, board.AcademicYearId, board.Id,
			board.Type == EducationBoardType.CBSE, input.StartsOn, input.EndsOn, input.PolicyReference,
			input.AcceptSignedRoster, input.AllowOwnClaims);
		await periods.Value.InsertAsync(period);
		return ToDto(period);
	}

	private async Task<Actor> RequireAsync(string action, bool own = false, bool writing = false)
	{
		var actor = await GetActorAsync(writing);
		if (!actor.Has(action) || (own ? !actor.EmployeeId.HasValue : !actor.Wide)) throw new AbpAuthorizationException();
		return actor;
	}

	private async Task<Actor> RequireOperatorAsync()
	{
		var actor = await GetActorAsync();
		if (!actor.Wide || !actor.Grants.Any(x => x is Permissions.CpdSetup or Permissions.CpdRecord or
			Permissions.CpdVerify or Permissions.CpdWorksheetView)) throw new AbpAuthorizationException();
		return actor;
	}

	private async Task<Actor> GetActorAsync(bool writing = false)
	{
		if (CurrentTenant.Id is not Guid tenant || CurrentUser.Id is not Guid user ||
			!rollout.UsesSchoolCpdWorkspace(tenant)) throw new AbpAuthorizationException();
		if (writing)
		{
			await writeLock.AcquireAsync(tenant);
			if (!rollout.UsesSchoolCpdWorkspace(tenant)) throw new AbpAuthorizationException();
		}
		var principal = await identities.PrincipalAsync(user);
		var grants = new HashSet<string>(StringComparer.Ordinal);
		foreach (var action in new[] { Permissions.CpdSetup, Permissions.CpdRecord, Permissions.CpdSelf,
			Permissions.CpdVerify, Permissions.CpdWorksheetView })
			if (await permissionChecker.IsGrantedAsync(principal, action)) grants.Add(action);
		var scope = await scopes.GetUserScopeAsync(user);
		var links = await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync())
			.Where(x => x.TenantId == tenant && x.UserId == user).Select(x => new { x.Id, x.EmployeeStatusType }).Take(2));
		return new(tenant, user, links.Count == 1 && links[0].EmployeeStatusType == EmployeeStatusType.Active ? links[0].Id : null,
			HrUserScopeAccess.HasHrWideAccess(scope), grants);
	}

	private static SchoolCpdPeriodDto ToDto(SchoolCpdPeriod x) => new(x.Id, x.BoardId, x.IsCbse ? "CBSE" : "GSEB",
		x.StartsOn, x.EndsOn, x.PolicyReference, x.IsCbse, x.AcceptSignedRoster, x.AllowOwnClaims);

	private sealed record Actor(Guid Tenant, Guid User, Guid? EmployeeId, bool Wide, HashSet<string> Grants)
	{
		public bool Has(string action) => Grants.Contains(action);
	}
}
