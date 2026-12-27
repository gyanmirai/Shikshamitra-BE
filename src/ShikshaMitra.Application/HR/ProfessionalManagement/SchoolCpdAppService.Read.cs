using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class SchoolCpdAppService
{
	public async Task<List<SchoolCpdProgress>> GetProgressAsync(Guid periodId)
	{
		var actor = await RequireAsync(Permissions.CpdWorksheetView);
		var period = await GetPeriodAsync(actor, periodId);
		var (population, records) = await GetInspectionRowsAsync(actor, period);
		return SchoolCpdWorkbook.GetProgress(population, records);
	}

	public async Task<PagedResultDto<SchoolCpdRecordDto>> GetRecordsAsync(Guid? periodId, bool own, bool unassigned,
		PagedResultRequestDto input)
	{
		var actor = own ? await RequireAsync(Permissions.CpdSelf, own: true) : unassigned
			? await RequireAsync(Permissions.CpdSetup) : await RequireOperatorAsync();
		if (unassigned && (own || periodId.HasValue)) throw new BusinessException(TeacherPilotErrors.InvalidInput);
		if (periodId.HasValue) _ = await GetPeriodAsync(actor, periodId.Value);
		var data = await BuildRecordsAsync(actor, periodId, own, unassigned);
		return new(await AsyncExecuter.LongCountAsync(data),
			await AsyncExecuter.ToListAsync(data.Skip(input.SkipCount).Take(input.MaxResultCount)));
	}

	public async Task<byte[]> ExportAsync(Guid periodId)
	{
		_ = await RequireAsync(Permissions.CpdWorksheetView);
		using var snapshot = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		var actor = await RequireAsync(Permissions.CpdWorksheetView, writing: true);
		var period = await GetPeriodAsync(actor, periodId);
		var cutoff = new DateTimeOffset(Clock.Now.ToUniversalTime());
		var (population, records) = await GetInspectionRowsAsync(actor, period);
		var unassigned = from claim in await claims.Value.GetQueryableAsync()
			join member in await legacyMembers.Value.GetQueryableAsync() on claim.MemberId equals (Guid?)member.Id
			join cohort in await legacyCohorts.Value.GetQueryableAsync() on member.CohortId equals cohort.Id
			where claim.TenantId == actor.Tenant && member.TenantId == actor.Tenant && cohort.TenantId == actor.Tenant &&
				cohort.AcademicYearId == period.AcademicYearId && claim.PeriodId == null &&
				claim.Status != TeacherCpdStatus.Draft &&
				claim.CompletedOn >= period.StartsOn && claim.CompletedOn <= period.EndsOn
			select claim.Id;
		var unassignedCount = await AsyncExecuter.CountAsync(unassigned);
		await snapshot.CompleteAsync();
		return SchoolCpdWorkbook.Write(period, cutoff, population, records, unassignedCount);
	}

	private async Task<(List<SchoolCpdParticipantDto>, List<SchoolCpdRecordDto>)> GetInspectionRowsAsync(Actor actor, SchoolCpdPeriod period)
	{
		var population = await GetPopulationAsync(actor, period.Id);
		var records = await AsyncExecuter.ToListAsync((await BuildRecordsAsync(actor, period.Id, false, false)).Take(10001));
		if (population.Count > 5000 || records.Count > 10000)
			throw new BusinessException(TeacherPilotErrors.InvalidInput, message: "This period is too large for a direct inspection workbook.");
		return (population, records);
	}

	private async Task<IQueryable<SchoolCpdRecordDto>> BuildRecordsAsync(Actor actor, Guid? periodId, bool own, bool unassigned)
	{
		var canReview = actor.Wide && actor.Has(Permissions.CpdVerify) && !own;
		var canRecord = actor.Wide && actor.Has(Permissions.CpdRecord) && !own;
		var candidateClaims = (await claims.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant &&
			(unassigned ? x.PeriodId == null : x.PeriodId.HasValue));
		if (periodId.HasValue) candidateClaims = candidateClaims.Where(x => x.PeriodId == periodId);
		if (own) candidateClaims = candidateClaims.Where(x => x.EmployeeId == actor.EmployeeId);
		if (!own) candidateClaims = candidateClaims.Where(x => x.Status != TeacherCpdStatus.Draft);
		var staff = (await employees.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant);
		var history = (await decisions.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant);
		var schoolSessions = (await sessions.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant);
		var pilotMembers = (await legacyMembers.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant);
		return from claim in candidateClaims
			join member in pilotMembers on claim.MemberId equals (Guid?)member.Id into legacy
			from member in legacy.DefaultIfEmpty()
			let employeeId = claim.EmployeeId ?? (member == null ? Guid.Empty : member.TeacherEmployeeId)
			join employee in staff on employeeId equals employee.Id into matched
			from employee in matched.DefaultIfEmpty()
			join decision in history on claim.CurrentDecisionId equals (Guid?)decision.Id into current
			from decision in current.DefaultIfEmpty()
			join session in schoolSessions on claim.SessionId equals (Guid?)session.Id into evidence
			from session in evidence.DefaultIfEmpty()
			orderby claim.CompletedOn descending, claim.Id
			select new SchoolCpdRecordDto(claim.Id, claim.Revision, employeeId, claim.PeriodId,
				employee == null ? "Former or unavailable staff member" : (employee.FirstName ?? "") + " " + (employee.LastName ?? ""),
				claim.Activity, claim.Provider, claim.SessionReference, claim.CompletedOn, claim.Kind, claim.Mode,
				claim.ClaimedAttendanceMinutes, claim.Status, decision == null ? null : decision.VerifiedAttendanceMinutes,
				decision != null && claim.Status == TeacherCpdStatus.Verified ? decision.CreditedMinutes : 0,
				decision == null ? null : decision.Channel, decision == null ? null : decision.Domain,
				claim.SubjectSpecific, claim.ClassificationReference,
				own ? session != null && !session.SchoolRun && claim.RecordedBy == actor.User ? session.EvidenceReference : null :
					decision != null && decision.EvidenceReference != "" ? decision.EvidenceReference :
						session != null && (!session.SchoolRun || claim.RosterEvidenceCoversAttendee) ? session.EvidenceReference : null,
				decision == null ? null : decision.Note,
				canReview && employee != null && employee.UserId != actor.User && claim.RecordedBy != actor.User &&
					(claim.Status == TeacherCpdStatus.Submitted || claim.Status == TeacherCpdStatus.Verified ||
					 claim.Status == TeacherCpdStatus.Reversed) && (!unassigned || claim.Status == TeacherCpdStatus.Verified),
				claim.DutyNominee, claim.DutyNominee && session != null ? session.NominationReference : null,
				claim.DutyNominee && session != null ? session.DutyStartsAt : null,
				claim.DutyNominee && session != null ? session.DutyEndsAt : null, claim.CurrentDecisionId,
				claim.Status == TeacherCpdStatus.NeedsCorrection &&
					(own ? (claim.RecordedBy == actor.User || claim.RecordedBy == null) && (session == null || !session.SchoolRun) && !claim.DutyNominee :
						canRecord && claim.RecordedBy == actor.User),
				claim.EntryOrigin, decision != null && claim.RecordedBy == decision.DecidedBy &&
					claim.EntryOrigin == SchoolCpdEntryOrigin.SchoolRoster && claim.Status == TeacherCpdStatus.Verified,
				decision == null ? null : decision.ProfileReference);
	}
}
