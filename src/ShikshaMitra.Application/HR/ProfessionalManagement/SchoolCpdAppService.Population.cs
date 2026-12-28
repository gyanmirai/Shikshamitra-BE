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

public partial class SchoolCpdAppService
{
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
			await participants.Value.AnyAsync(x => x.TenantId == actor.Tenant && x.PeriodId == periodId &&
				x.EmployeeId == input.EmployeeId && x.StartsOn <= input.EndsOn && input.StartsOn <= x.EndsOn))
			throw new BusinessException(TeacherPilotErrors.InvalidInput, message: "Use dates within the employee's eligible period.");
		await participants.Value.InsertAsync(new SchoolCpdParticipant(GuidGenerator.Create(), actor.Tenant, period,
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
		var assigned = await AsyncExecuter.ToListAsync((await participants.Value.GetQueryableAsync()).Where(x =>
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
			await participants.Value.InsertAsync(new SchoolCpdParticipant(GuidGenerator.Create(), actor.Tenant, period,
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
		var enrollment = await participants.Value.FindAsync(x => x.TenantId == actor.Tenant && x.PeriodId == periodId && x.Id == participantId) ??
			throw new EntityNotFoundException(typeof(SchoolCpdParticipant));
		var employee = await employees.FindAsync(x => x.TenantId == actor.Tenant && x.Id == enrollment.EmployeeId) ??
			throw new EntityNotFoundException(typeof(Employee));
		enrollment.Expect(input.ExpectedRevision);
		if (!CanEnroll(employee, input.StartsOn, input.EndsOn) ||
			await participants.Value.AnyAsync(x => x.TenantId == actor.Tenant && x.PeriodId == periodId &&
				x.EmployeeId == employee.Id && x.Id != participantId && x.StartsOn <= input.EndsOn && input.StartsOn <= x.EndsOn) ||
			await claims.Value.AnyAsync(x => x.TenantId == actor.Tenant && x.PeriodId == periodId && x.EmployeeId == employee.Id &&
				x.CompletedOn >= enrollment.StartsOn && x.CompletedOn <= enrollment.EndsOn &&
				(x.CompletedOn < input.StartsOn || x.CompletedOn > input.EndsOn)))
			throw new BusinessException(TeacherPilotErrors.Conflict, message: "The new dates overlap another assignment or exclude an existing training record.");
		enrollment.UpdateDates(period, input.StartsOn, input.EndsOn, actor.User);
		await participants.Value.UpdateAsync(enrollment);
	}

	private static bool CanEnroll(Employee employee, DateOnly starts, DateOnly ends) =>
		!(employee.DateOfJoining > starts) &&
		(employee.EmployeeStatusType == EmployeeStatusType.Active || employee.StatusEffectiveDate is not { } lastDay || lastDay >= ends);

	private async Task<SchoolCpdPeriod> GetPeriodAsync(Actor actor, Guid id) =>
		await periods.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == id) ??
		throw new EntityNotFoundException(typeof(SchoolCpdPeriod));

	private async Task<List<SchoolCpdParticipantDto>> GetPopulationAsync(Actor actor, Guid periodId)
	{
		var query = from participant in await participants.Value.GetQueryableAsync()
			join employee in await employees.GetQueryableAsync() on participant.EmployeeId equals employee.Id
			where participant.TenantId == actor.Tenant && employee.TenantId == actor.Tenant && participant.PeriodId == periodId
			orderby employee.FirstName, employee.LastName, employee.Id, participant.StartsOn
			select new SchoolCpdParticipantDto(participant.Id, participant.Revision, employee.Id,
				(employee.FirstName ?? "") + " " + (employee.LastName ?? ""),
				employee.EmployeeCode ?? "", participant.StartsOn, participant.EndsOn);
		return await AsyncExecuter.ToListAsync(query.Take(5001));
	}
}
