using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public partial class StudentDirectoryQueryService(
	IStudentRepository students,
	StudentRecordsAccessService access,
	IRepository<StudentOnboardingCase, Guid> cases,
	IRepository<StudentEnrollment, Guid> enrollments,
	IRepository<StudentRecordLegacyOverride, Guid> overrides,
	StudentRecordsEnrollmentScopeService enrollmentScope,
	IRepository<ShikshaMitra.TenantSettings.Divisions.Division, Guid> divisions) : ApplicationService, Volo.Abp.DependencyInjection.ITransientDependency
{
	private StudentRecordPendingDetailsService PendingDetails => LazyServiceProvider.LazyGetRequiredService<StudentRecordPendingDetailsService>();
	private StudentRecordsPolicyResolver Policies => LazyServiceProvider.LazyGetRequiredService<StudentRecordsPolicyResolver>();

	public async Task<IQueryable<Student>> GetPopulationAsync(StudentDirectoryRequest input, bool legacyCandidates = false, Guid[]? permittedDivisionIds = null)
	{

		EnsureTenant();
		if (input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100 || input.Population is not ("All" or "Active" or "Former"))
			throw new BusinessException("Students:Records:InvalidDirectoryQuery");
		if (input.ActiveEnrollmentOnly && (!input.AcademicYearId.HasValue || input.Population != "Active" || input.IncludeActiveStudentList || legacyCandidates))
			throw new BusinessException("Students:Records:InvalidDirectoryQuery");
		if (input.RequireEnrollment && (!input.AcademicYearId.HasValue || input.AcademicYearId == Guid.Empty || input.IncludeActiveStudentList || legacyCandidates))
			throw new BusinessException("Students:Records:InvalidDirectoryQuery");
		if (input.BoardIds.Count > 100 || input.MediumIds.Count > 100 || input.StandardIds.Count > 100 || input.DivisionIds.Count > 100 ||
			input.BoardIds.Contains(Guid.Empty) || input.MediumIds.Contains(Guid.Empty) || input.StandardIds.Contains(Guid.Empty) || input.DivisionIds.Contains(Guid.Empty))
			throw new BusinessException("Students:Records:InvalidDirectoryQuery");
		var query = await enrollmentScope.ApplyStudentScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
		if (input.StudentId.HasValue) query = query.Where(s => s.Id == input.StudentId);
		var caseQuery = await cases.GetQueryableAsync();
        var onboardingEligibleIds = await access.GetOnboardingEligibleStudentIdsAsync();
		var overrideQuery = await overrides.GetQueryableAsync();
		query = query.Where(s => s.Status == StudentLifeCycleStatusEnum.Enrolled || s.Status == StudentLifeCycleStatusEnum.InActive || s.Status == StudentLifeCycleStatusEnum.Left);
		if (legacyCandidates)
		{
			var enrollmentQuery = await enrollments.GetQueryableAsync();
			query = query.Where(s => (enrollmentQuery.Any(e => e.TenantId == CurrentTenant.Id && e.StudentId == s.Id) || s.Status == StudentLifeCycleStatusEnum.Left && s.AcademicYearId.HasValue) &&
				!caseQuery.Any(c => c.TenantId == CurrentTenant.Id && c.StudentId == s.Id && (c.Status == StudentOnboardingStatus.Completed || !c.IsHistoricalBackfill)) &&
				!overrideQuery.Any(o => o.TenantId == CurrentTenant.Id && o.StudentId == s.Id && (o.Status == "Pending" || o.Status == "Approved" || o.Status == StudentRecordLegacyOverride.MigrationVerifiedStatus)));
		}
		else
		{
			var grantedOverrides = StudentRecordLegacyOverride.ForRecordAccess(overrideQuery);
			query = query.Where(s => input.IncludeActiveStudentList && s.Status == StudentLifeCycleStatusEnum.Enrolled || onboardingEligibleIds.Contains(s.Id) ||
				grantedOverrides.Any(o => o.TenantId == CurrentTenant.Id && o.StudentId == s.Id));
		}
		if (input.Population == "Active") query = query.Where(s => s.Status == StudentLifeCycleStatusEnum.Enrolled);
		if (input.Population == "Former") query = query.Where(s => s.Status == StudentLifeCycleStatusEnum.InActive || s.Status == StudentLifeCycleStatusEnum.Left);
		if (input.AcademicYearId.HasValue && input.IncludeActiveStudentList && input.Population == "Active")
		{
			query = query.Where(s => s.AcademicYearId == input.AcademicYearId &&
				(!input.BoardId.HasValue || s.AcademicBoardId == input.BoardId) && (!input.MediumId.HasValue || s.AcademicMediumId == input.MediumId) &&
				(!input.AcademicMediumStageId.HasValue || s.AcademicMediumStageId == input.AcademicMediumStageId) &&
				(!input.StandardId.HasValue || s.StandardId == input.StandardId) && (!input.DivisionId.HasValue || s.DivisionId == input.DivisionId));
		}
		else if (input.ActiveEnrollmentOnly)
		{
			var activeEnrollments = await GetScopedActiveEnrollmentsAsync(input);
			query = query.Where(s => activeEnrollments.Any(e => e.StudentId == s.Id));
		}
		else if (input.AcademicYearId.HasValue)
		{
			var enrollmentQuery = await enrollmentScope.FilterHierarchyAsync(await enrollmentScope.GetQueryableAsync(), input.BoardId, input.MediumId, input.AcademicMediumStageId);
			if (input.RequireEnrollment)
				enrollmentQuery = await enrollmentScope.FilterEnrollmentSelectionsAsync(enrollmentQuery,
					[.. input.BoardIds], [.. input.MediumIds], [.. input.StandardIds], [.. input.DivisionIds]);
			var allEnrollmentQuery = await enrollments.GetQueryableAsync();
			query = query.Where(s => enrollmentQuery.Any(e => e.TenantId == CurrentTenant.Id && e.StudentId == s.Id && e.AcademicYearId == input.AcademicYearId &&
				(!input.StandardId.HasValue || e.StandardId == input.StandardId) && (!input.DivisionId.HasValue || e.DivisionId == input.DivisionId)) ||
				!input.RequireEnrollment && ((input.IncludeActiveStudentList && s.Status == StudentLifeCycleStatusEnum.Enrolled) ||
				 !allEnrollmentQuery.Any(e => e.TenantId == CurrentTenant.Id && e.StudentId == s.Id) && s.Status == StudentLifeCycleStatusEnum.Left) && s.AcademicYearId == input.AcademicYearId &&
				(!input.BoardId.HasValue || s.AcademicBoardId == input.BoardId) && (!input.MediumId.HasValue || s.AcademicMediumId == input.MediumId) &&
				(!input.AcademicMediumStageId.HasValue || s.AcademicMediumStageId == input.AcademicMediumStageId) &&
				(!input.StandardId.HasValue || s.StandardId == input.StandardId) && (!input.DivisionId.HasValue || s.DivisionId == input.DivisionId));
		}
		else
		{
			if (input.AcademicMediumStageId.HasValue) query = query.Where(s => s.AcademicMediumStageId == input.AcademicMediumStageId);
			if (input.StandardId.HasValue) query = query.Where(s => s.StandardId == input.StandardId);
			if (input.DivisionId.HasValue) query = query.Where(s => s.DivisionId == input.DivisionId);
		}
		if (!input.AcademicYearId.HasValue)
		{
			if (input.BoardId.HasValue) query = query.Where(s => s.AcademicBoardId == input.BoardId);
			if (input.MediumId.HasValue) query = query.Where(s => s.AcademicMediumId == input.MediumId);
		}
		if (!input.RequireEnrollment || !input.AcademicYearId.HasValue || input.ActiveEnrollmentOnly ||
			input.IncludeActiveStudentList && input.Population == "Active")
		{
			if (input.BoardIds.Count > 0) query = query.Where(s => s.AcademicBoardId.HasValue && input.BoardIds.Contains(s.AcademicBoardId.Value));
			if (input.MediumIds.Count > 0) query = query.Where(s => input.MediumIds.Contains(s.AcademicMediumId));
			if (input.StandardIds.Count > 0) query = query.Where(s => s.StandardId.HasValue && input.StandardIds.Contains(s.StandardId.Value));
			if (input.DivisionIds.Count > 0) query = query.Where(s => s.DivisionId.HasValue && input.DivisionIds.Contains(s.DivisionId.Value));
		}
		if (permittedDivisionIds != null)
		{
			var permittedEnrollments = await enrollmentScope.GetQueryableAsync();
			query = query.Where(s => permittedEnrollments.Any(e => e.StudentId == s.Id && e.AcademicYearId == input.AcademicYearId &&
				e.DivisionId.HasValue && Enumerable.Contains(permittedDivisionIds, e.DivisionId.Value)));
		}
		return query;
	}

	internal async Task<IQueryable<StudentEnrollment>> GetScopedActiveEnrollmentsAsync(StudentDirectoryRequest input)
	{
		var query = await enrollmentScope.FilterHierarchyAsync(
			await enrollmentScope.GetQueryableAsync(), input.BoardId, input.MediumId, input.AcademicMediumStageId);
		return query.Where(e => e.IsActive && e.AcademicYearId == input.AcademicYearId &&
			(!input.StandardId.HasValue || e.StandardId == input.StandardId) &&
			(!input.DivisionId.HasValue || e.DivisionId == input.DivisionId));
	}

	internal async Task<IQueryable<StudentEnrollment>> GetAttendanceEnrollmentsAsync(Guid yearId) =>
		(await enrollmentScope.GetQueryableAsync()).Where(enrollment => enrollment.AcademicYearId == yearId);

	public Task<PagedResultDto<StudentDirectoryItemDto>> GetAsync(StudentDirectoryRequest input, bool legacyCandidates = false, Guid[]? permittedDivisionIds = null,
		bool includeAttendanceIdentifiers = false) => GetCoreAsync(input, legacyCandidates, permittedDivisionIds, includeAttendanceIdentifiers, false);

	internal Task<PagedResultDto<StudentDirectoryItemDto>> GetStudentListAsync(StudentDirectoryRequest input, bool canViewList) =>
		GetCoreAsync(input, false, null, false, false, allowPendingDetails: canViewList);

	internal Task<PagedResultDto<StudentDirectoryItemDto>> GetCompleteAttendanceClassAsync(Guid yearId, Guid standardId, Guid divisionId)
	{
		if (yearId == Guid.Empty || standardId == Guid.Empty || divisionId == Guid.Empty)
			throw new BusinessException("Students:Records:InvalidDirectoryQuery");
		// The daily register already requires the complete class. Keep the canonical
		// scope, eligibility and masking pipeline while avoiding repeated page setup.
		return GetCoreAsync(new() { AcademicYearId = yearId, StandardId = standardId, DivisionId = divisionId,
			Population = "Active", MaxResultCount = 100 }, false, null, false, true);
	}

	private async Task<PagedResultDto<StudentDirectoryItemDto>> GetCoreAsync(StudentDirectoryRequest input, bool legacyCandidates,
		Guid[]? permittedDivisionIds, bool includeAttendanceIdentifiers, bool completeAttendanceClass, bool allowPendingDetails = false)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		StudentDirectoryColumnFilters.Validate(input.ColumnFilters, allowPendingDetails);
		var query = await GetPopulationAsync(input, legacyCandidates, permittedDivisionIds);
		var caseQuery = await cases.GetQueryableAsync();
		var onboardingEligibleIds = await access.GetOnboardingEligibleStudentIdsAsync();
		var overrideQuery = StudentRecordLegacyOverride.ForRecordAccess(await overrides.GetQueryableAsync());
		var roles = await access.GetDatabaseRoleNamesAsync();
		var checkSourceYear = input.RequireEnrollment || !input.AcademicYearId.HasValue;
		List<Guid?> years = checkSourceYear ? await AsyncExecuter.ToListAsync(query.Select(s => s.AcademicYearId).Distinct()) : [];
		if (input.AcademicYearId.HasValue && !years.Contains(input.AcademicYearId)) years.Add(input.AcademicYearId);
		var (defaultPolicy, yearPolicies) = await Policies.ResolvePoliciesAsync(years.Where(year => year.HasValue).Select(year => year!.Value).ToArray());
		var visibleIdentityYears = yearPolicies.Where(p => !p.Value.IsMasked("Identity", roles)).Select(p => p.Key).ToArray();
		var showNullYear = !defaultPolicy.IsMasked("Identity", roles);
		var selectedYearVisible = !input.AcademicYearId.HasValue || !yearPolicies[input.AcademicYearId.Value].IsMasked("Identity", roles);
		var search = input.Search?.Trim();
		if (search?.Length > 150) throw new BusinessException("Students:Records:InvalidDirectoryQuery");
		if (!string.IsNullOrEmpty(search))
		{
			var term = search.ToLower();
			int? numericTerm = includeAttendanceIdentifiers && int.TryParse(search, out var numeric) ? numeric : null;
			var identifierEnrollments = await enrollmentScope.GetQueryableAsync();
			query = query.Where(s => selectedYearVisible && (!checkSourceYear ||
				(s.AcademicYearId.HasValue && Enumerable.Contains(visibleIdentityYears, s.AcademicYearId.Value)) || (!s.AcademicYearId.HasValue && showNullYear)) &&
				((s.FirstName != null && s.FirstName.ToLower().Contains(term)) || (s.LastName != null && s.LastName.ToLower().Contains(term)) ||
				 (s.MiddleName != null && s.MiddleName.ToLower().Contains(term)) || (s.GrNumber != null && s.GrNumber.ToLower().Contains(term)) ||
				 (s.GrNo.HasValue && s.GrNo.Value.ToString().Contains(term)) ||
				 ((input.IncludeActiveStudentList || input.RequireEnrollment) && ((s.FirstName ?? "") +
					(s.MiddleName != null && s.MiddleName != "" ? " " + s.MiddleName : "") + " " + (s.LastName ?? "")).ToLower().Contains(term)) ||
				 (input.IncludeActiveStudentList && s.AdditionalDetail != null && s.AdditionalDetail.RegistrationFormNo != null && s.AdditionalDetail.RegistrationFormNo.ToLower().Contains(term)) ||
				 numericTerm.HasValue && (s.GrNo == numericTerm || identifierEnrollments.Any(e => e.StudentId == s.Id &&
					e.AcademicYearId == input.AcademicYearId && e.RollNumber == numericTerm))));
		}
		var filters = input.ColumnFilters.Where(filter => !StudentDirectoryColumnFilters.IsPendingDetails(filter)).ToArray();
		if (filters.Length > 0)
		{
			if (filters.Any(filter => filter.Column is "name" or "grNumber"))
				query = query.Where(s => selectedYearVisible && (!checkSourceYear ||
					(s.AcademicYearId.HasValue && Enumerable.Contains(visibleIdentityYears, s.AcademicYearId.Value)) || (!s.AcademicYearId.HasValue && showNullYear)));
			var matchingIds = StudentDirectoryColumnFilters.Apply(await GetColumnFilterRowsAsync(query, input), filters).Select(row => row.StudentId);
			query = query.Where(student => matchingIds.Contains(student.Id));
		}
		Dictionary<Guid, int>? pendingCounts = null;
		if (filters.Length < input.ColumnFilters.Count)
		{
			pendingCounts = await PendingDetails.GetCountsAsync(query);
			var matchingIds = pendingCounts.Keys.ToArray();
			query = matchingIds.Length == 0 ? query.Where(_ => false) : query.Where(student => Enumerable.Contains(matchingIds, student.Id));
		}
		var total = completeAttendanceClass ? 0 : await AsyncExecuter.CountAsync(query);
		var sorting = input.Sorting?.Trim().ToLowerInvariant();
		if (!selectedYearVisible || (checkSourceYear && (visibleIdentityYears.Length < yearPolicies.Count || (!showNullYear && years.Any(y => !y.HasValue)))))
		{
			// Sorting on hidden names/register numbers would still disclose their relative order.
			if (sorting is null or "" or "name asc" or "name desc" or "grnumber asc" or "grnumber desc") sorting = "identity masked";
		}
		query = sorting switch
		{
			null or "" or "name asc" => query.OrderBy(s => s.FirstName).ThenBy(s => s.LastName).ThenBy(s => s.Id),
			"name desc" => query.OrderByDescending(s => s.FirstName).ThenByDescending(s => s.LastName).ThenBy(s => s.Id),
			"grnumber asc" => query.OrderBy(s => s.GrNumber).ThenBy(s => s.Id),
			"grnumber desc" => query.OrderByDescending(s => s.GrNumber).ThenBy(s => s.Id),
			"creationtime asc" => query.OrderBy(s => s.CreationTime).ThenBy(s => s.Id),
			"creationtime desc" => query.OrderByDescending(s => s.CreationTime).ThenBy(s => s.Id),
			"identity masked" => query.OrderBy(s => s.Id),
			_ => throw new BusinessException("Students:Records:InvalidDirectorySort")
		};
		var pageQuery = completeAttendanceClass ? query : query.Skip(input.SkipCount).Take(input.MaxResultCount);
		var includeEntrySource = !completeAttendanceClass && !includeAttendanceIdentifiers;
		var rows = await AsyncExecuter.ToListAsync(pageQuery.Select(s => new StudentDirectoryItemDto
		{
			Id = s.Id, StudentId = s.Id, FirstName = s.FirstName, MiddleName = s.MiddleName, LastName = s.LastName,
			GrNumber = s.GrNumber, GrNo = s.GrNo, RollNo = s.RollNo, Status = s.Status, AcademicYearId = s.AcademicYearId,
			IsCurrentAcademicYear = input.IncludeActiveStudentList && input.AcademicYearId.HasValue ? s.AcademicYearId == input.AcademicYearId : null,
			StandardId = s.StandardId, StandardName = s.Standard != null ? s.Standard.Name : null,
			DivisionId = s.DivisionId, DivisionName = s.Division != null ? s.Division.Name : null,
			AcademicMediumId = s.AcademicMediumId, AcademicMediumName = s.AcademicMedium != null ? s.AcademicMedium.Name : null,
			HasPhoto = s.PhotoBlobName != null,
			EntrySource = !includeEntrySource ? "" : caseQuery.Any(c => c.TenantId == CurrentTenant.Id && c.StudentId == s.Id && c.Status == StudentOnboardingStatus.Completed) ? "CompletedOnboarding" :
				onboardingEligibleIds.Contains(s.Id) ? "ActivatedOnboarding" : overrideQuery.Any(o => o.TenantId == CurrentTenant.Id && o.StudentId == s.Id) ?
					"LegacyOverride" : "ActiveStudentList"
		}));
		var profileYears = input.RequireEnrollment ? rows.ToDictionary(row => row.StudentId, row => row.AcademicYearId) : null;
		if (input.AcademicYearId.HasValue && rows.Count > 0 && !(input.IncludeActiveStudentList && input.Population == "Active"))
		{
			var studentIds = rows.Select(r => r.StudentId).ToArray();
			var enrollmentQuery = await enrollmentScope.GetDirectoryProjectionAsync();
			var divisionQuery = await divisions.GetQueryableAsync();
			var placements = await AsyncExecuter.ToListAsync(from p in enrollmentQuery
				where p.Enrollment.AcademicYearId == input.AcademicYearId && Enumerable.Contains(studentIds, p.Enrollment.StudentId)
				join d in divisionQuery.Where(d => d.TenantId == CurrentTenant.Id) on p.Enrollment.DivisionId equals (Guid?)d.Id into divisionRows
				from d in divisionRows.DefaultIfEmpty()
				select new { p.Enrollment.StudentId, p.Enrollment.AcademicYearId, p.Enrollment.StandardId,
					p.Enrollment.DivisionId, p.Enrollment.RollNumber, p.StandardName, p.MediumId, p.MediumName,
					DivisionName = d != null ? d.Name : null });
			foreach (var row in rows)
			{
				var placement = placements.FirstOrDefault(p => p.StudentId == row.StudentId);
				if (placement == null) continue;
				row.AcademicYearId = placement.AcademicYearId;
				row.StandardId = placement.StandardId; row.StandardName = placement.StandardName;
				row.DivisionId = placement.DivisionId; row.DivisionName = placement.DivisionName;
				row.RollNo = placement.RollNumber; row.AcademicMediumId = placement.MediumId; row.AcademicMediumName = placement.MediumName;
			}
		}
		if (allowPendingDetails && input.IncludePendingDetails && rows.Count > 0)
		{
			pendingCounts ??= await PendingDetails.GetCountsAsync(rows);
			foreach (var row in rows)
				if (pendingCounts.TryGetValue(row.StudentId, out var count)) row.PendingDetailsCount = count;
		}
		var missingYears = rows.Where(row => row.AcademicYearId.HasValue && !yearPolicies.ContainsKey(row.AcademicYearId.Value))
			.Select(row => row.AcademicYearId!.Value).Distinct().ToArray();
		var missingPolicies = missingYears.Length == 0 ? null : (await Policies.ResolvePoliciesAsync(missingYears)).Years;
		foreach (var row in rows)
		{
			if (legacyCandidates) row.EntrySource = "LegacyNeedsApproval";
			var policy = row.AcademicYearId.HasValue ? yearPolicies.GetValueOrDefault(row.AcademicYearId.Value) ?? missingPolicies![row.AcademicYearId.Value] : defaultPolicy;
			var sourceMasked = profileYears != null && (profileYears[row.StudentId] is { } sourceYear
				? !Enumerable.Contains(visibleIdentityYears, sourceYear) : !showNullYear);
			if (!sourceMasked && (!input.RequireEnrollment || selectedYearVisible) && !policy.IsMasked("Identity", roles)) continue;
			row.FirstName = row.MiddleName = row.LastName = row.GrNumber = null;
			row.GrNo = null; row.HasPhoto = false; row.MaskedFields.Add("Identity");
		}
		return new(completeAttendanceClass ? rows.Count : total, rows);
	}

	private void EnsureTenant()
	{
		if (!CurrentTenant.Id.HasValue) throw new BusinessException("Students:Records:TenantRequired");
	}
}
