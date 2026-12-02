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
public partial class SchoolCpdAppService(
	TeacherPerformancePilotAccess rollout, ITeacherPilotWriteLock writeLock, HrReportingAccess identities,
	IPermissionChecker permissionChecker, IUserScopeService scopes,
	IRepository<Employee, Guid> employees, IRepository<EducationBoard, Guid> boards,
	IRepository<AcademicYear, Guid> years, IRepository<SchoolCpdPeriod, Guid> periods,
	IRepository<SchoolCpdParticipant, Guid> participants, IRepository<SchoolCpdSession, Guid> sessions,
	IRepository<TeacherCpdClaim, Guid> claims, IRepository<TeacherCpdVerification, Guid> decisions,
	IRepository<TeacherPilotMember, Guid> legacyMembers, IRepository<TeacherPilotCohort, Guid> legacyCohorts,
	IRepository<TeacherPilotCommandReceipt, Guid> receipts) : ApplicationService, ISchoolCpdAppService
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
		var query = from board in await boards.GetQueryableAsync()
			join year in await years.GetQueryableAsync() on board.AcademicYearId equals year.Id
			where board.TenantId == actor.Tenant && year.TenantId == actor.Tenant
			orderby year.StartDate descending, board.Type, board.Id
			select new { board.Id, board.AcademicYearId, board.Type, year.Name };
		var rows = await AsyncExecuter.ToListAsync(query);
		return rows.Select(x => new SchoolCpdBoard(x.Id, x.AcademicYearId, x.Name + " / " + x.Type, x.Type == EducationBoardType.CBSE)).ToList();
	}

	public async Task<List<SchoolCpdPeriodDto>> GetPeriodsAsync(bool own)
	{
		var actor = own ? await RequireAsync(Permissions.CpdSelf, own: true) : await RequireOperatorAsync();
		var query = (await periods.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant);
		if (own)
		{
			var population = (await participants.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant &&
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
		var board = await boards.FindAsync(x => x.TenantId == actor.Tenant && x.Id == input.BoardId) ??
			throw new EntityNotFoundException(typeof(EducationBoard));
		var year = await years.FindAsync(x => x.TenantId == actor.Tenant && x.Id == board.AcademicYearId) ??
			throw new EntityNotFoundException(typeof(AcademicYear));
		if (input.StartsOn < DateOnly.FromDateTime(year.StartDate) || input.EndsOn > DateOnly.FromDateTime(year.EndDate) ||
			await periods.AnyAsync(x => x.TenantId == actor.Tenant && x.BoardId == board.Id &&
				x.StartsOn <= input.EndsOn && input.StartsOn <= x.EndsOn))
			throw new BusinessException(TeacherPilotErrors.InvalidInput, message: "Choose a non-overlapping period within the board's academic year.");
		var period = new SchoolCpdPeriod(GuidGenerator.Create(), actor.Tenant, board.AcademicYearId, board.Id,
			board.Type == EducationBoardType.CBSE, input.StartsOn, input.EndsOn, input.PolicyReference,
			input.AcceptSignedRoster, input.AllowOwnClaims);
		await periods.InsertAsync(period);
		return ToDto(period);
	}

	public async Task<List<SchoolCpdEmployee>> FindEmployeesAsync(string? search)
	{
		var actor = await RequireAsync(Permissions.CpdSetup);
		var term = search?.Trim().ToLowerInvariant() ?? "";
		if (term.Length is < 2 or > 100) return [];
		return await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant &&
			(((x.FirstName ?? "") + " " + (x.LastName ?? "")).ToLower().Contains(term) ||
				(x.EmployeeCode ?? "").ToLower().Contains(term)))
			.OrderBy(x => x.FirstName).ThenBy(x => x.LastName).ThenBy(x => x.Id).Take(30)
			.Select(x => new SchoolCpdEmployee(x.Id, (x.FirstName ?? "") + " " + (x.LastName ?? ""), x.EmployeeCode ?? "")));
	}

	public async Task<List<SchoolCpdParticipantDto>> GetParticipantsAsync(Guid periodId)
	{
		var actor = await RequireOperatorAsync();
		var period = await GetPeriodAsync(actor, periodId);
		return await GetPopulationAsync(actor, period.Id);
	}

	[UnitOfWork(true)]
	public async Task AddParticipantAsync(Guid periodId, SchoolCpdParticipantInput input)
	{
		var actor = await RequireAsync(Permissions.CpdSetup, writing: true);
		var period = await GetPeriodAsync(actor, periodId);
		var employee = await employees.FindAsync(x => x.TenantId == actor.Tenant && x.Id == input.EmployeeId) ??
			throw new EntityNotFoundException(typeof(Employee));
		if (!CanEnroll(employee, input.StartsOn, input.EndsOn) ||
			await participants.AnyAsync(x => x.TenantId == actor.Tenant && x.PeriodId == periodId &&
				x.EmployeeId == input.EmployeeId && x.StartsOn <= input.EndsOn && input.StartsOn <= x.EndsOn))
			throw new BusinessException(TeacherPilotErrors.InvalidInput, message: "Use dates within the employee's eligible period.");
		await participants.InsertAsync(new SchoolCpdParticipant(GuidGenerator.Create(), actor.Tenant, period,
			employee.Id, input.StartsOn, input.EndsOn, actor.User));
	}

	[UnitOfWork(true)]
	public async Task<List<SchoolCpdPopulationOutcome>> AddPopulationAsync(Guid periodId, SchoolCpdPopulationInput input)
	{
		var actor = await RequireAsync(Permissions.CpdSetup, writing: true);
		var period = await GetPeriodAsync(actor, periodId);
		if (input.Codes is null || input.Codes.Count is < 1 or > 250 || input.StartsOn > input.EndsOn ||
			!period.Contains(input.StartsOn) || !period.Contains(input.EndsOn) ||
			input.Codes.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 100))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		var codes = input.Codes.Select(x => x.Trim().ToUpperInvariant()).Distinct().ToArray();
		var staff = await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant &&
			x.EmployeeCode != null && Enumerable.Contains(codes, x.EmployeeCode.ToUpper())));
		var employeeIds = staff.Select(x => x.Id).ToArray();
		var assigned = await AsyncExecuter.ToListAsync((await participants.GetQueryableAsync()).Where(x =>
			x.TenantId == actor.Tenant && x.PeriodId == periodId && Enumerable.Contains(employeeIds, x.EmployeeId) &&
			x.StartsOn <= input.EndsOn && input.StartsOn <= x.EndsOn).Select(x => x.EmployeeId));
		var byCode = staff.ToLookup(x => x.EmployeeCode!.ToUpperInvariant());
		var result = new List<SchoolCpdPopulationOutcome>();
		foreach (var code in codes)
		{
			var matches = byCode[code].Take(2).ToArray();
			if (matches.Length != 1 || !CanEnroll(matches[0], input.StartsOn, input.EndsOn))
			{
				result.Add(new(code, "CheckStaffCodeOrDates"));
				continue;
			}
			if (assigned.Contains(matches[0].Id))
			{
				result.Add(new(code, "AlreadyAssigned"));
				continue;
			}
			await participants.InsertAsync(new SchoolCpdParticipant(GuidGenerator.Create(), actor.Tenant, period,
				matches[0].Id, input.StartsOn, input.EndsOn, actor.User));
			result.Add(new(code, "Assigned"));
		}
		return result;
	}

	[UnitOfWork(true)]
	public async Task UpdateParticipantDatesAsync(Guid periodId, Guid participantId, SchoolCpdParticipantDatesInput input)
	{
		var actor = await RequireAsync(Permissions.CpdSetup, writing: true);
		var period = await GetPeriodAsync(actor, periodId);
		var enrollment = await participants.FindAsync(x => x.TenantId == actor.Tenant && x.PeriodId == periodId && x.Id == participantId) ??
			throw new EntityNotFoundException(typeof(SchoolCpdParticipant));
		var employee = await employees.FindAsync(x => x.TenantId == actor.Tenant && x.Id == enrollment.EmployeeId) ??
			throw new EntityNotFoundException(typeof(Employee));
		enrollment.Expect(input.ExpectedRevision);
		if (!CanEnroll(employee, input.StartsOn, input.EndsOn) ||
			await participants.AnyAsync(x => x.TenantId == actor.Tenant && x.PeriodId == periodId &&
				x.EmployeeId == employee.Id && x.Id != participantId && x.StartsOn <= input.EndsOn && input.StartsOn <= x.EndsOn) ||
			await claims.AnyAsync(x => x.TenantId == actor.Tenant && x.PeriodId == periodId && x.EmployeeId == employee.Id &&
				x.CompletedOn >= enrollment.StartsOn && x.CompletedOn <= enrollment.EndsOn &&
				(x.CompletedOn < input.StartsOn || x.CompletedOn > input.EndsOn)))
			throw new BusinessException(TeacherPilotErrors.Conflict, message: "The new dates overlap another assignment or exclude an existing training record.");
		enrollment.UpdateDates(period, input.StartsOn, input.EndsOn, actor.User);
		await participants.UpdateAsync(enrollment);
	}

	private static bool CanEnroll(Employee employee, DateOnly starts, DateOnly ends) =>
		!(employee.DateOfJoining > starts) &&
		(employee.EmployeeStatusType == EmployeeStatusType.Active || employee.StatusEffectiveDate is not { } lastDay || lastDay >= ends);

	private async Task<SchoolCpdPeriod> GetPeriodAsync(Actor actor, Guid id) =>
		await periods.FindAsync(x => x.TenantId == actor.Tenant && x.Id == id) ??
		throw new EntityNotFoundException(typeof(SchoolCpdPeriod));

	private async Task<List<SchoolCpdParticipantDto>> GetPopulationAsync(Actor actor, Guid periodId)
	{
		var query = from participant in await participants.GetQueryableAsync()
			join employee in await employees.GetQueryableAsync() on participant.EmployeeId equals employee.Id
			where participant.TenantId == actor.Tenant && employee.TenantId == actor.Tenant && participant.PeriodId == periodId
			orderby employee.FirstName, employee.LastName, employee.Id, participant.StartsOn
			select new SchoolCpdParticipantDto(participant.Id, participant.Revision, employee.Id,
				(employee.FirstName ?? "") + " " + (employee.LastName ?? ""),
				employee.EmployeeCode ?? "", participant.StartsOn, participant.EndsOn);
		return await AsyncExecuter.ToListAsync(query.Take(5001));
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
