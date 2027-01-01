using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentRecordsEnrollmentScopeService(IUserScopeAccessService scopes,
	IRepository<StudentEnrollment, Guid> enrollments, IRepository<Standard, Guid> standards,
	IRepository<EducationMediumStage, Guid> stages, IRepository<EducationMedium, Guid> mediums,
	IRepository<EducationBoard, Guid> boards, IRepository<Division, Guid> divisions, StudentScopeAccessService studentScope) : ApplicationService, ITransientDependency
{
	public async Task<IQueryable<StudentEnrollment>> GetQueryableAsync()
	{
		await LazyServiceProvider.LazyGetRequiredService<StudentRecordsActorService>().EnsureActiveAsync();
		var query = await enrollments.GetQueryableAsync();
		if (!CurrentTenant.Id.HasValue) return query.Where(_ => false);
		var scope = await scopes.GetCurrentUserScopeAsync();
		return ApplyEnrollmentScope(CurrentTenant.Id.Value, scope, query, await standards.GetQueryableAsync(),
			await stages.GetQueryableAsync(), await mediums.GetQueryableAsync(), await boards.GetQueryableAsync());
	}

	internal static IQueryable<StudentEnrollment> ApplyEnrollmentScope(Guid tenantId, UserScopeContext scope,
		IQueryable<StudentEnrollment> enrollments, IQueryable<Standard> standardQuery, IQueryable<EducationMediumStage> stageQuery,
		IQueryable<EducationMedium> mediumQuery, IQueryable<EducationBoard> boardQuery)
	{
		var query = enrollments.Where(e => e.TenantId == tenantId);
		if (scope.IsAdmin || scope.HasTenantWideScope()) return query;
		if (!scope.HasAnyAccess) return query.Where(_ => false);
		return from e in query
			join s in standardQuery.Where(s => s.TenantId == tenantId) on e.StandardId equals (Guid?)s.Id
			join stage in stageQuery.Where(s => s.TenantId == tenantId) on s.EducationMediumStageId equals stage.Id
			join medium in mediumQuery.Where(m => m.TenantId == tenantId) on stage.EducationMediumId equals medium.Id
			join board in boardQuery.Where(b => b.TenantId == tenantId) on medium.EducationBoardId equals board.Id
			where scope.AcademicYearIds.Contains(e.AcademicYearId) &&
				(scope.WildcardBoardAcademicYearIds.Contains(e.AcademicYearId) || scope.WildcardMediumBoardIds.Contains(board.Id) ||
				 scope.WildcardMediumStageMediumIds.Contains(medium.Id) || scope.WildcardStandardMediumStageIds.Contains(stage.Id) ||
				 scope.WildcardDivisionStandardIds.Contains(s.Id) || (e.DivisionId.HasValue && scope.DivisionIds.Contains(e.DivisionId!.Value)))
			select e;
	}

	public async Task<IQueryable<Student>> ApplyStudentScopeAsync(IQueryable<Student> query)
	{
		await LazyServiceProvider.LazyGetRequiredService<StudentRecordsActorService>().EnsureActiveAsync();
		query = query.Where(s => s.TenantId == CurrentTenant.Id);
		if (!CurrentTenant.Id.HasValue) return query.Where(_ => false);
		var scope = await scopes.GetCurrentUserScopeAsync();
		return scope.IsAdmin || scope.HasTenantWideScope() ? query : StudentScopeAccessService.ApplyScope(query, scope);
	}

	public async Task<IQueryable<StudentEnrollment>> FilterHierarchyAsync(IQueryable<StudentEnrollment> query, Guid? boardId, Guid? mediumId, Guid? stageId = null)
	{
		await LazyServiceProvider.LazyGetRequiredService<StudentRecordsActorService>().EnsureActiveAsync();
		if (!boardId.HasValue && !mediumId.HasValue && !stageId.HasValue) return query;
		var standardQuery = await standards.GetQueryableAsync();
		var stageQuery = await stages.GetQueryableAsync();
		var mediumQuery = await mediums.GetQueryableAsync();
		return query.Where(e => standardQuery.Any(s => s.TenantId == CurrentTenant.Id && s.Id == e.StandardId &&
			stageQuery.Any(stage => stage.TenantId == CurrentTenant.Id && stage.Id == s.EducationMediumStageId && (!stageId.HasValue || stage.Id == stageId) &&
				mediumQuery.Any(medium => medium.TenantId == CurrentTenant.Id && medium.Id == stage.EducationMediumId &&
					(!mediumId.HasValue || medium.Id == mediumId) && (!boardId.HasValue || medium.EducationBoardId == boardId)))));
	}

	internal Task<IQueryable<StudentEnrollment>> FilterReportScopeAsync(IQueryable<StudentEnrollment> query, StudentRecordReportInput input)
	{
		var filters = input.ListFilters;
		return FilterEnrollmentSelectionsAsync(query,
			StudentListReportCriteria.Selected(filters?.BoardIds, input.BoardId),
			StudentListReportCriteria.Selected(filters?.MediumIds, input.MediumId),
			StudentListReportCriteria.Selected(filters?.StandardIds, input.StandardId),
			StudentListReportCriteria.Selected(filters?.DivisionIds, input.DivisionId));
	}

	internal async Task<IQueryable<StudentEnrollment>> FilterEnrollmentSelectionsAsync(IQueryable<StudentEnrollment> query,
		Guid[] boardIds, Guid[] mediumIds, Guid[] standardIds, Guid[] divisionIds)
	{
		if (boardIds.Length > 0 || mediumIds.Length > 0)
		{
			var standardQuery = await standards.GetQueryableAsync();
			var stageQuery = await stages.GetQueryableAsync();
			var mediumQuery = await mediums.GetQueryableAsync();
			query = query.Where(e => standardQuery.Any(s => s.TenantId == CurrentTenant.Id && s.Id == e.StandardId &&
				stageQuery.Any(stage => stage.TenantId == CurrentTenant.Id && stage.Id == s.EducationMediumStageId &&
					mediumQuery.Any(medium => medium.TenantId == CurrentTenant.Id && medium.Id == stage.EducationMediumId &&
						(mediumIds.Length == 0 || Enumerable.Contains(mediumIds, medium.Id)) &&
						(boardIds.Length == 0 || Enumerable.Contains(boardIds, medium.EducationBoardId))))));
		}
		if (standardIds.Length > 0) query = query.Where(e => e.StandardId.HasValue && Enumerable.Contains(standardIds, e.StandardId.Value));
		if (divisionIds.Length > 0) query = query.Where(e => e.DivisionId.HasValue && Enumerable.Contains(divisionIds, e.DivisionId.Value));
		return query;
	}

	public async Task EnsureTargetPlacementAsync(Guid yearId, Guid standardId, Guid divisionId)
	{
		var authorized = await GetTargetDivisionsAsync(yearId, standardId);
		if (!await AsyncExecuter.AnyAsync(authorized.Where(d => d.Id == divisionId)))
			throw new BusinessException(UserScopeErrorCodes.AccessDenied);
	}

	internal async Task<IQueryable<Division>> GetTargetDivisionsAsync(Guid yearId, Guid standardId)
	{
		await LazyServiceProvider.LazyGetRequiredService<StudentRecordsActorService>().EnsureActiveAsync();
		var targetStandards = (await standards.GetQueryableAsync()).Where(s => s.Id == standardId && s.TenantId == CurrentTenant.Id &&
			s.EducationMediumStage.TenantId == CurrentTenant.Id && s.EducationMediumStage.EducationMedium.TenantId == CurrentTenant.Id &&
			s.EducationMediumStage.EducationMedium.EducationBoard.TenantId == CurrentTenant.Id &&
			s.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == yearId);
		var targetDivisions = (await divisions.GetQueryableAsync()).Where(d => d.TenantId == CurrentTenant.Id &&
			d.StandardId == standardId && targetStandards.Any(s => s.Id == d.StandardId));
		// Ancestors of a narrow class assignment do not grant access to other classes in that board.
		return await studentScope.ApplyCurrentUserDivisionScopeAsync(targetDivisions, yearId);
	}

	public async Task<IQueryable<StudentDirectoryEnrollmentProjection>> GetDirectoryProjectionAsync() =>
		await GetDirectoryProjectionAsync(await GetQueryableAsync());

	internal async Task<IQueryable<StudentDirectoryEnrollmentProjection>> GetDirectoryProjectionAsync(IQueryable<StudentEnrollment> scopedEnrollments)
	{
		var standardQuery = await standards.GetQueryableAsync();
		var stageQuery = await stages.GetQueryableAsync();
		var mediumQuery = await mediums.GetQueryableAsync();
		return from e in scopedEnrollments
			join s in standardQuery.Where(s => s.TenantId == CurrentTenant.Id) on e.StandardId equals (Guid?)s.Id
			join stage in stageQuery.Where(s => s.TenantId == CurrentTenant.Id) on s.EducationMediumStageId equals stage.Id
			join medium in mediumQuery.Where(m => m.TenantId == CurrentTenant.Id) on stage.EducationMediumId equals medium.Id
			select new StudentDirectoryEnrollmentProjection { Enrollment = e, StandardName = s.Name, MediumId = medium.Id, MediumName = medium.Name };
	}
}

public class StudentDirectoryEnrollmentProjection
{
	public StudentEnrollment Enrollment { get; set; } = null!;
	public string StandardName { get; set; } = "";
	public Guid MediumId { get; set; }
	public string MediumName { get; set; } = "";
}
