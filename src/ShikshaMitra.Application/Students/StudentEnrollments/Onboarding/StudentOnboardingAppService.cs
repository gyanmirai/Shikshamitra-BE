using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus.Distributed;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

[Authorize]
public partial class StudentOnboardingAppService
	: ApplicationService, IStudentOnboardingAppService
{
	private readonly IRepository<StudentOnboardingCase, Guid> caseRepository;
	private readonly IRepository<StudentOnboardingStep, Guid> stepRepository;
	private readonly OnboardingConfigurationManager configurationManager;
	private readonly ShikshaMitra.Security.UserScope.IUserScopeService userScopeService;
	private readonly IRepository<StudentIdentifierAllocation, Guid> allocationRepository;
	private readonly IRepository<StudentOnboardingServiceHandoff, Guid> handoffRepository;
	private readonly IRepository<AdmissionApplication, Guid> applicationRepository;
	private readonly IRepository<AdmissionOffering, Guid> offeringRepository;
	private readonly IRepository<AcademicYear, Guid> academicYearRepository;
	private readonly IRepository<ShikshaMitra.TenantSettings.EducationBoards.EducationBoard, Guid> boardRepository;
	private readonly IRepository<ShikshaMitra.TenantSettings.EducationMediums.EducationMedium, Guid> mediumRepository;
	private readonly IRepository<Standard, Guid> standardRepository;
	private readonly IRepository<Division, Guid> divisionRepository;
	private readonly IStudentRepository studentRepository;
	private readonly IIdentityUserRepository identityUserRepository;
	private readonly IDistributedEventBus distributedEventBus;
	private readonly IUnitOfWorkManager unitOfWorkManager;

	// Dashboard previews use the scoped list. Resolve provisioning and detail dependencies only when their owner needs them.
	private IRepository<StudentOnboardingEvent, Guid> eventRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<StudentOnboardingEvent, Guid>>();
	private IRepository<StudentOnboardingPolicy, Guid> policyRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<StudentOnboardingPolicy, Guid>>();
	private IRepository<StudentOnboardingSettings, Guid> settingsRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<StudentOnboardingSettings, Guid>>();
	private AdmissionFeeSelectionOnboardingReader admissionFeeSelectionReader => LazyServiceProvider.LazyGetRequiredService<AdmissionFeeSelectionOnboardingReader>();
	private IRepository<StudentSeatReservation, Guid> reservationRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<StudentSeatReservation, Guid>>();
	private IRepository<StudentIdentifierSeries, Guid> seriesRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<StudentIdentifierSeries, Guid>>();
	private IRepository<AdmissionCampus, Guid> campusRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionCampus, Guid>>();
	private IRepository<AdmissionCycle, Guid> cycleRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionCycle, Guid>>();
	private IRepository<EducationMediumStage, Guid> mediumStageRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<EducationMediumStage, Guid>>();
	private IRepository<StudentEnrollment, Guid> enrollmentRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<StudentEnrollment, Guid>>();
	private StudentDocumentManager studentDocumentManager => LazyServiceProvider.LazyGetRequiredService<StudentDocumentManager>();
	private AdmissionStudentEvidenceReader admissionEvidenceReader => LazyServiceProvider.LazyGetRequiredService<AdmissionStudentEvidenceReader>();
	private IdentityUserManager portalUserManager => LazyServiceProvider.LazyGetRequiredService<IdentityUserManager>();
	private IdentityRoleManager portalRoleManager => LazyServiceProvider.LazyGetRequiredService<IdentityRoleManager>();
	private IRepository<StudentPortalAccountLink, Guid> portalLinkRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<StudentPortalAccountLink, Guid>>();
	private StudentPortalAccessService portalAccess => LazyServiceProvider.LazyGetRequiredService<StudentPortalAccessService>();

	public StudentOnboardingAppService(
		IRepository<StudentOnboardingCase, Guid> caseRepository,
		IRepository<StudentOnboardingStep, Guid> stepRepository,
		OnboardingConfigurationManager configurationManager,
		ShikshaMitra.Security.UserScope.IUserScopeService userScopeService,
		IRepository<StudentIdentifierAllocation, Guid> allocationRepository,
		IRepository<StudentOnboardingServiceHandoff, Guid> handoffRepository,
		IRepository<AdmissionApplication, Guid> applicationRepository,
		IRepository<AdmissionOffering, Guid> offeringRepository,
		IRepository<AcademicYear, Guid> academicYearRepository,
		IRepository<ShikshaMitra.TenantSettings.EducationBoards.EducationBoard, Guid> boardRepository,
		IRepository<ShikshaMitra.TenantSettings.EducationMediums.EducationMedium, Guid> mediumRepository,
		IRepository<Standard, Guid> standardRepository,
		IRepository<Division, Guid> divisionRepository,
		IStudentRepository studentRepository,
		IIdentityUserRepository identityUserRepository,
		IDistributedEventBus distributedEventBus,
		IUnitOfWorkManager unitOfWorkManager
	)
	{
		this.caseRepository = caseRepository;
		this.stepRepository = stepRepository;
		this.configurationManager = configurationManager;
		this.userScopeService = userScopeService;
		this.allocationRepository = allocationRepository;
		this.handoffRepository = handoffRepository;
		this.applicationRepository = applicationRepository;
		this.offeringRepository = offeringRepository;
		this.academicYearRepository = academicYearRepository;
		this.boardRepository = boardRepository;
		this.mediumRepository = mediumRepository;
		this.standardRepository = standardRepository;
		this.divisionRepository = divisionRepository;
		this.studentRepository = studentRepository;
		this.identityUserRepository = identityUserRepository;
		this.distributedEventBus = distributedEventBus;
		this.unitOfWorkManager = unitOfWorkManager;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<PagedResultDto<StudentOnboardingCaseDto>> GetListAsync(StudentOnboardingListInput input)
	{
		var query = await GetScopedCasesAsync();
		if (input.DashboardActivity != null)
		{
			if (input.DashboardActivity != "setupCompleted" || !input.AcademicYearId.HasValue)
				throw new BusinessException("Students:Admissions:InvalidReport");
			var ids = await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Dashboard.StudentAdminDashboardActivityAppService>()
				.GetMetricIdsAsync(input.DashboardActivity, new ShikshaMitra.Students.Dashboard.StudentAdminDashboardActivityInput
				{
					AcademicYearId = input.AcademicYearId.Value, BoardId = input.BoardId, MediumId = input.MediumId,
					StandardId = input.StandardId, DivisionId = input.DivisionId, From = input.ActivityFrom, To = input.ActivityTo
				});
			query = query.Where(row => ids.Contains(row.Id));
		}
		if (input.EnteredToday == true)
		{
			var fromUtc = DateTime.SpecifyKind(
				AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now).Date.AddHours(-5.5), DateTimeKind.Utc);
			// Creation auditing follows the ABP clock's storage convention.
			var from = Clock.Kind == DateTimeKind.Utc ? fromUtc : fromUtc.ToLocalTime();
			var untilUtc = fromUtc.AddDays(1);
			var until = Clock.Kind == DateTimeKind.Utc ? untilUtc : untilUtc.ToLocalTime();
			query = query.Where(item => item.CreationTime >= from && item.CreationTime < until);
		}
		if (input.Status.HasValue) query = query.Where(item => item.Status == input.Status.Value);
		if (input.Statuses.Count > 0) query = query.Where(item => Enumerable.Contains(input.Statuses, item.Status));
		if (input.AcademicYearId.HasValue) query = query.Where(item => item.AcademicYearId == input.AcademicYearId.Value);
		if (input.BoardId.HasValue) query = query.Where(item => item.IntendedBoardId == input.BoardId.Value);
		if (input.MediumId.HasValue) query = query.Where(item => item.IntendedMediumId == input.MediumId.Value);
		if (input.StandardId.HasValue) query = query.Where(item => item.IntendedStandardId == input.StandardId.Value);
		if (input.StandardIds.Count > 0) query = query.Where(item => Enumerable.Contains(input.StandardIds, item.IntendedStandardId));
		if (input.OverdueOnly == true)
			query = query.Where(item => item.Status != StudentOnboardingStatus.Completed &&
				item.Status != StudentOnboardingStatus.Cancelled && item.DueAt < DateTime.UtcNow);

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLower();
			var applications = await applicationRepository.GetQueryableAsync();
			var students = await studentRepository.GetQueryableWithoutAutoIncludesAsync();
			query = from onboarding in query
				join application in applications on onboarding.ApplicationId equals application.Id
				join student in students on onboarding.StudentId equals student.Id
				where application.ApplicationNumber.ToLower().Contains(search) ||
				      (input.DashboardActivity == null
					      ? (student.FirstName != null && student.FirstName.ToLower().Contains(search)) ||
					        (student.LastName != null && student.LastName.ToLower().Contains(search))
					      : ((student.FirstName ?? "") + " " + (student.LastName ?? "")).Trim().ToLower().Contains(search))
				select onboarding;
		}

		query = await FilterDashboardQueueAsync(query, input.DashboardQueue, academicYearId: input.AcademicYearId);
		query = await FilterPendingTaskAsync(query, input.PendingTask);
		var worklist = await GetWorklistQueryAsync(query, input);
		var originals = LazyServiceProvider.LazyGetRequiredService<StudentOnboardingPhysicalOriginals>();
		Dictionary<Guid, int>? originalCounts = null;
		if (input.PhysicalOriginalsPending == true)
		{
			var candidates = await AsyncExecuter.ToListAsync(worklist.Select(row => row.Case));
			originalCounts = await originals.GetPendingCountsAsync(candidates);
			var pendingIds = originalCounts.Where(row => row.Value > 0).Select(row => row.Key).ToArray();
			worklist = worklist.Where(row => Enumerable.Contains(pendingIds, row.Case.Id));
		}
		var totalCount = await AsyncExecuter.CountAsync(worklist);
		var cases = await AsyncExecuter.ToListAsync(SortWorklist(worklist, input.Sorting)
			.Skip(input.SkipCount).Take(input.MaxResultCount).Select(row => row.Case));
		var rows = new List<StudentOnboardingCaseDto>(cases.Count);
		if (cases.Count == 0) return new PagedResultDto<StudentOnboardingCaseDto>(totalCount, rows);
		var configurations = new Dictionary<Guid, OnboardingRuleConfiguration?>();
		foreach (var year in cases.Select(item => item.AcademicYearId).Distinct())
			configurations[year] = await configurationManager.GetAsync(year);
		var listReadContext = await LoadListReadContextAsync(cases, configurations);
		originalCounts ??= await originals.GetPendingCountsAsync(cases);
		foreach (var onboardingCase in cases)
		{
			var row = await MapCaseAsync(onboardingCase, includeEvents: false, configurations: configurations, listReadContext: listReadContext);
			row.PhysicalOriginalsPendingCount = originalCounts.GetValueOrDefault(onboardingCase.Id);
			rows.Add(row);
		}
		return new PagedResultDto<StudentOnboardingCaseDto>(totalCount, rows);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<StudentOnboardingFilterOptionsDto> GetFilterOptionsAsync(Guid? academicYearId = null)
	{
		var query = await GetScopedCasesAsync();
		if (academicYearId.HasValue) query = query.Where(item => item.AcademicYearId == academicYearId.Value);
		var classYears = await AsyncExecuter.ToListAsync(query
			.Select(item => new { item.AcademicYearId, item.IntendedStandardId }).Distinct());
		var academicYearIds = classYears.Select(item => item.AcademicYearId).Distinct().ToList();
		var standardIds = classYears.Select(item => item.IntendedStandardId).Distinct().ToList();
		var boardIds = await AsyncExecuter.ToListAsync(query.Select(item => item.IntendedBoardId).Distinct());
		var mediumIds = await AsyncExecuter.ToListAsync(query.Select(item => item.IntendedMediumId).Distinct());
		// Dropdown labels must not materialize the recursively auto-included academic graph.
		var boards = await AsyncExecuter.ToListAsync((await boardRepository.GetQueryableAsync())
			.Where(item => boardIds.Contains(item.Id)).Select(item => new { item.Id, item.Type }));
		var mediums = await AsyncExecuter.ToListAsync((await mediumRepository.GetQueryableAsync())
			.Where(item => mediumIds.Contains(item.Id)).Select(item => new { item.Id, item.Name, item.EducationBoardId }));
		var divisions = new List<StudentOnboardingDivisionFilterOptionDto>();
		var divisionAccess = LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>();
		var divisionQuery = await divisionRepository.GetQueryableAsync();
		foreach (var year in classYears.GroupBy(item => item.AcademicYearId))
		{
			var yearStandardIds = year.Select(item => item.IntendedStandardId).ToArray();
			var allowed = await divisionAccess.ApplyCurrentUserDivisionScopeAsync(
				divisionQuery.Where(item => Enumerable.Contains(yearStandardIds, item.StandardId)), year.Key);
			var options = await AsyncExecuter.ToListAsync(allowed
				.Select(item => new { item.Id, item.Name, item.StandardId, item.SortOrder, item.ExtraProperties }));
			divisions.AddRange(options.OrderBy(item => item.SortOrder).ThenBy(item => item.Name).ThenBy(item => item.Id)
				.Select(item => new StudentOnboardingDivisionFilterOptionDto
				{
					Id = item.Id,
					Name = item.Name,
					ParentId = item.StandardId,
					GrNumberLocked = IsIdentifierGroupLocked(item.ExtraProperties, year.Key, "gr"),
					RollNumberLocked = IsIdentifierGroupLocked(item.ExtraProperties, year.Key, "roll")
				}));
		}
		var standards = standardIds.Count == 0
			? []
			: await AsyncExecuter.ToListAsync((await standardRepository.GetQueryableAsync())
				.Where(item => standardIds.Contains(item.Id)).Select(item => new { item.Id, item.Name, item.EducationMediumStageId, item.SortOrder,
					MediumId = item.EducationMediumStage.EducationMediumId, StageSortOrder = item.EducationMediumStage.SortOrder, StageName = item.EducationMediumStage.Name }));
		var stageIds = standards.Select(item => item.EducationMediumStageId).Distinct().ToList();
		var mediumByStage = (await AsyncExecuter.ToListAsync((await mediumStageRepository.GetQueryableAsync())
			.Where(item => stageIds.Contains(item.Id)).Select(item => new { item.Id, item.EducationMediumId })))
			.ToDictionary(item => item.Id, item => item.EducationMediumId);
		var academicYears = academicYearIds.Count == 0
			? []
			: await AsyncExecuter.ToListAsync((await academicYearRepository.GetQueryableAsync())
				.Where(item => academicYearIds.Contains(item.Id)).Select(item => new { item.Id, item.Name }));
		return new StudentOnboardingFilterOptionsDto
		{
            CanUnlockIdentifiers = CurrentUser.Id.HasValue && (await userScopeService.GetUserScopeAsync(CurrentUser.Id.Value)).IsAdmin &&
                await LazyServiceProvider.LazyGetRequiredService<Volo.Abp.Authorization.Permissions.IPermissionChecker>().IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Repair),
			AcademicYears = academicYears.OrderByDescending(item => item.Name)
				.Select(item => new StudentOnboardingFilterOptionDto { Id = item.Id, Name = item.Name }).ToList(),
			Boards = boards.OrderBy(item => item.Type)
				.Select(item => new StudentOnboardingFilterOptionDto { Id = item.Id, Name = item.Type.ToString() }).ToList(),
			Mediums = mediums.OrderBy(item => item.Name)
				.Select(item => new StudentOnboardingFilterOptionDto { Id = item.Id, Name = item.Name,
					ParentId = item.EducationBoardId }).ToList(),
			Standards = standards.OrderBy(item => item.MediumId).ThenBy(item => item.StageSortOrder).ThenBy(item => item.StageName).ThenBy(item => item.EducationMediumStageId).ThenBy(item => item.SortOrder).ThenBy(item => item.Name).ThenBy(item => item.Id)
				.Select(item => new StudentOnboardingFilterOptionDto { Id = item.Id, Name = item.Name,
					ParentId = mediumByStage.GetValueOrDefault(item.EducationMediumStageId) }).ToList(),
			Divisions = divisions.OrderBy(item => item.ParentId).ToList()
		};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<StudentOnboardingAnalyticsDto> GetAnalyticsAsync()
	{
		var query = await GetScopedCasesAsync();
		var now = DateTime.UtcNow;
		return await AsyncExecuter.FirstOrDefaultAsync(query.GroupBy(_ => 1).Select(group => new StudentOnboardingAnalyticsDto
		{
			ActiveCases = group.Count(item => item.Status != StudentOnboardingStatus.Completed && item.Status != StudentOnboardingStatus.Cancelled),
			Pending = group.Count(item => item.Status == StudentOnboardingStatus.Pending),
			InProgress = group.Count(item => item.Status == StudentOnboardingStatus.InProgress),
			ReadyForActivation = group.Count(item => item.Status == StudentOnboardingStatus.ReadyForActivation),
			NeedsAttention = group.Count(item => item.Status == StudentOnboardingStatus.NeedsAttention),
			Overdue = group.Count(item => item.Status != StudentOnboardingStatus.Completed && item.Status != StudentOnboardingStatus.Cancelled && item.DueAt < now),
			Completed = group.Count(item => item.Status == StudentOnboardingStatus.Completed),
			Cancelled = group.Count(item => item.Status == StudentOnboardingStatus.Cancelled)
		})) ?? new StudentOnboardingAnalyticsDto();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<StudentOnboardingCaseDto> GetAsync(Guid id) =>
		await MapCaseAsync(await GetCaseAsync(id), includeEvents: true, useDetailReadContext: true);

	[RemoteService(false)]
	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task EnsureCaseAccessAsync(Guid id)
	{
		var item = await GetCaseAsync(id);
		await EnsureCaseRequirementsAsync(item);
	}

	private async Task EnsureCaseRequirementsAsync(StudentOnboardingCase item)
	{
		if (await CaptureAutomaticRequirementsAsync(item))
		{
			await RefreshProfileReadinessAsync(item, await stepRepository.GetListAsync(step => step.OnboardingCaseId == item.Id),
				Clock.Now, requirementsCaptured: true);
			await CurrentUnitOfWork!.SaveChangesAsync();
		}
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<IReadOnlyList<StudentOnboardingPlacementOptionDto>> GetPlacementOptionsAsync(Guid id)
	{
		var onboardingCase = await GetCaseAsync(id);
		var divisionQuery = await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>()
			.ApplyCurrentUserDivisionScopeAsync(await divisionRepository.GetQueryableAsync(), onboardingCase.AcademicYearId);
		var divisions = await AsyncExecuter.ToListAsync(divisionQuery.Where(item => item.StandardId == onboardingCase.IntendedStandardId)
			.Select(item => new { item.Id, item.Name, item.Strength, item.SortOrder }));
		if (divisions.Count == 0) return [];
		var divisionIds = divisions.Select(item => item.Id).ToArray();
		var now = DateTime.UtcNow;
		var numberingConfiguration = !onboardingCase.StudentEnrollmentId.HasValue &&
			onboardingCase.Status is not (StudentOnboardingStatus.Completed or StudentOnboardingStatus.Cancelled)
			? await configurationManager.GetAsync(onboardingCase.AcademicYearId) : null;
		var enrollmentCounts = (await AsyncExecuter.ToListAsync((await enrollmentRepository.GetQueryableAsync())
			.Where(item => item.AcademicYearId == onboardingCase.AcademicYearId && item.DivisionId.HasValue &&
				Enumerable.Contains(divisionIds, item.DivisionId.Value) && item.IsActive)
			.GroupBy(item => item.DivisionId!.Value).Select(group => new { DivisionId = group.Key, Count = group.Count() })))
			.ToDictionary(item => item.DivisionId, item => item.Count);
		var options = new List<StudentOnboardingPlacementOptionDto>(divisions.Count);
		foreach (var division in divisions.OrderBy(item => item.SortOrder).ThenBy(item => item.Name).ThenBy(item => item.Id))
		{
			var activeEnrollments = enrollmentCounts.GetValueOrDefault(division.Id);
			var grRule = ResolvePlacementNumberingRule("grNumber", numberingConfiguration, onboardingCase, now, division.Id);
			options.Add(new StudentOnboardingPlacementOptionDto
			{
				Id = division.Id,
				Name = division.Name,
				GrNumberSeriesName = grRule.HasValue
					? OnboardingRuleConfiguration.Text(grRule.Value, "name", "GR numbering rule").Trim() : null,
				RollNumberRuleName = !onboardingCase.RollNumber.HasValue ||
					(division.Id != onboardingCase.DivisionId && !onboardingCase.IsIdentifierLocked("roll"))
					? StudentOnboardingRollRuleReader.RuleName(ResolvePlacementNumberingRule(
						"rollNumber", numberingConfiguration, onboardingCase, now, division.Id)) : null,
				Capacity = division.Strength,
				ActiveEnrollments = activeEnrollments,
				AvailableSeats = Math.Max(0, division.Strength - activeEnrollments)
			});
		}
		return options;
	}

	private static JsonElement? ResolvePlacementNumberingRule(string section, OnboardingRuleConfiguration? configuration,
		StudentOnboardingCase onboardingCase, DateTime now, Guid divisionId)
	{
		try
		{
			return section == "rollNumber"
				? StudentOnboardingRollRuleReader.ResolveCaseRule(configuration, onboardingCase, now, divisionId)
				: configuration?.ResolveRule(section, onboardingCase, now, divisionId);
		}
		catch (BusinessException exception) when (exception.Code == StudentOnboardingErrorCodes.PolicyScopeInvalid)
		{
			return null;
		}
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<IReadOnlyList<StudentIdentifierSeriesDto>> GetAvailableIdentifierSeriesAsync(Guid id, Guid? divisionId = null)
	{
		var onboardingCase = await GetCaseAsync(id);
		if (divisionId.HasValue && divisionId != onboardingCase.DivisionId)
		{
			var division = await divisionRepository.FindAsync(d => d.Id == divisionId.Value && d.TenantId == CurrentTenant.Id);
			if (division == null || division.StandardId != onboardingCase.IntendedStandardId)
				throw new BusinessException(StudentOnboardingErrorCodes.PlacementInvalid);
			await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>()
				.EnsureCanAccessPlacementAsync(onboardingCase.AcademicYearId, onboardingCase.IntendedStandardId, divisionId,
					nameof(GetAvailableIdentifierSeriesAsync));
		}
		var now = DateTime.UtcNow;
		var configuration = await configurationManager.GetAsync(onboardingCase.AcademicYearId);
		if (configuration != null)
		{
			var configured = await GetConfiguredSeriesAsync(configuration, onboardingCase, persist: false, divisionId: divisionId);
			if (configured == null) return [];
			var student = await studentRepository.GetAsync(onboardingCase.StudentId);
			var read = await GrNumbers.CreateReadAsync(student);
			var preview = await GrNumbers.NextAvailableAsync(configured, student.Id, onboardingCase.IdentifierAllocationId, read, now);
			var result = MapSeries(configured);
			result.NextSequence = preview.Sequence;
			result.NextPreview = preview.Value;
			return [result];
		}
		return (await seriesRepository.GetListAsync(item =>
			item.AcademicYearId == onboardingCase.AcademicYearId &&
			(item.IdentifierType == StudentIdentifierType.GrNumber ||
			 item.IdentifierType == StudentIdentifierType.AdmissionNumber) && item.IsActive &&
			(!item.StandardId.HasValue || item.StandardId == onboardingCase.IntendedStandardId) &&
			item.EffectiveFrom <= now && (!item.EffectiveUntil.HasValue || item.EffectiveUntil >= now) &&
			(!item.MaximumSequence.HasValue || item.NextSequence <= item.MaximumSequence.Value)))
			.OrderByDescending(item => item.StandardId == onboardingCase.IntendedStandardId)
			.ThenBy(item => item.Code)
			.Select(MapSeries)
			.ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Edit)]
	public async Task<StudentOnboardingCaseDto> RefreshReadinessAsync(Guid id, string? concurrencyStamp)
	{
		var (onboardingCase, steps) = await RefreshReadinessCoreAsync(id, concurrencyStamp);
		return await MapCaseAsync(onboardingCase, true, steps);
	}

	[RemoteService(false)]
	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Edit)]
	public async Task RefreshReadinessStateAsync(Guid id, string? concurrencyStamp)
	{
		await RefreshReadinessCoreAsync(id, concurrencyStamp);
	}

	private async Task<(StudentOnboardingCase Case, List<StudentOnboardingStep>? Steps)> RefreshReadinessCoreAsync(Guid id, string? concurrencyStamp)
	{
		var onboardingCase = await GetCaseAsync(id);
		EnsureConcurrency(onboardingCase, concurrencyStamp);
		if (onboardingCase.StudentEnrollmentId.HasValue)
		{
			await LinkSiblingParentAsync(onboardingCase);
			await PrepareAutomaticPortalAccountsAsync(onboardingCase);
			await RefreshProvisioningAsync(onboardingCase);
			return (onboardingCase, null);
		}
		var steps = await stepRepository.GetListAsync(item => item.OnboardingCaseId == id);
		var now = DateTime.UtcNow;
		await RefreshProfileReadinessAsync(onboardingCase, steps, now);
		onboardingCase.RecordProgress(now);
		await caseRepository.UpdateAsync(onboardingCase, false);
		await AddEventAsync(id, "ReadinessRefreshed", "Profile, family, communication, document, and medical readiness were recalculated from Student records.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		return (onboardingCase, steps);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Edit)]
	[RemoteService(false)]
	public Task<StudentOnboardingCaseDto> AssignOwnerAsync(Guid id, AssignStudentOnboardingOwnerDto input)
	{
		throw new Volo.Abp.BusinessException("Admissions.StaffAssignmentRetired", "Staff handling is recorded automatically in the activity history.");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Edit)]
	public async Task<StudentOnboardingCaseDto> SetAdmissionRouteAsync(Guid id, SetStudentOnboardingRouteDto input)
	{
		var item = await GetCaseAsync(id);
		EnsureConcurrency(item, input.ConcurrencyStamp);
		var requestedRoute = input.AdmissionRoute?.Trim();
		var configuration = await configurationManager.GetAsync(item.AcademicYearId);
		var configuredRoute = configuration?.FindAdmissionRoute(requestedRoute);
		var builtInRoute = OnboardingRuleConfiguration.FindBuiltInAdmissionRoute(requestedRoute);
		if (configuredRoute == null && builtInRoute == null)
			throw OnboardingRuleConfiguration.Invalid("Choose an admission route configured for this academic year.");
		item.SetAdmissionRoute(configuredRoute ?? builtInRoute!);
		var steps = await stepRepository.GetListAsync(s => s.OnboardingCaseId == id);
		steps.SingleOrDefault(s => s.Key == StudentOnboardingStepKeys.ApprovalReview)?.Reset("Admission route changed; review the applicable requirements again.");
		await RefreshProfileReadinessAsync(item, steps, DateTime.UtcNow);
		await caseRepository.UpdateAsync(item, false);
		await AddEventAsync(id, "AdmissionRouteChanged", $"Onboarding route changed to {item.GetAdmissionRoute()}.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await MapCaseAsync(item, true, steps);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Edit)]
	public async Task<StudentOnboardingCaseDto> UpdateStepAsync(
		Guid id, string stepKey, UpdateStudentOnboardingStepDto input)
	{
		var onboardingCase = await GetCaseAsync(id);
		EnsureConcurrency(onboardingCase, input.ConcurrencyStamp);
		var step = await stepRepository.FindAsync(item => item.OnboardingCaseId == id && item.Key == stepKey) ??
			throw new BusinessException(StudentOnboardingErrorCodes.InvalidStep);
		var now = DateTime.UtcNow;
		switch (input.Status)
		{
			case StudentOnboardingStepStatus.Pending:
			case StudentOnboardingStepStatus.NotRequired:
				step.Reset(input.Detail);
				break;
			case StudentOnboardingStepStatus.InProgress:
				step.Begin(input.Detail);
				break;
			case StudentOnboardingStepStatus.Completed:
				if (step.Key == StudentOnboardingStepKeys.FinalReadiness || IsProfileReadinessStep(step.Key) ||
				    step.Key is StudentOnboardingStepKeys.PlacementAndSeat or StudentOnboardingStepKeys.IdentifiersAndRoll)
					throw new BusinessException(StudentOnboardingErrorCodes.InvalidStep);
				if (step.Key == StudentOnboardingStepKeys.ApprovalReview)
				{
					await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Activate);
					if (string.IsNullOrWhiteSpace(input.Detail)) throw new BusinessException(StudentOnboardingErrorCodes.WaiverReasonRequired);
					var approvedRules = await ReadSavedRulesAsync(onboardingCase);
                    onboardingCase.ExtraProperties["ApprovalConfigurationHash"] = approvedRules.HasValue
                        ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(approvedRules.Value.GetRawText()))) : "legacy";
				}
				step.Complete(CurrentUser.Id, now, input.Detail);
				break;
			case StudentOnboardingStepStatus.Blocked:
				step.Block(input.Detail ?? "Action is required before this step can continue.");
				break;
			case StudentOnboardingStepStatus.Waived:
				if (step.Required) throw new BusinessException(StudentOnboardingErrorCodes.InvalidStep);
				await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Waive);
				if (!CurrentUser.Id.HasValue || string.IsNullOrWhiteSpace(input.WaiverReason))
					throw new BusinessException(StudentOnboardingErrorCodes.WaiverReasonRequired);
				step.Waive(CurrentUser.Id.Value, now, input.WaiverReason);
				break;
			default:
				throw new BusinessException(StudentOnboardingErrorCodes.InvalidStep);
		}

		onboardingCase.RecordProgress(now);
		await stepRepository.UpdateAsync(step, false);
		await caseRepository.UpdateAsync(onboardingCase, false);
		await AddEventAsync(id, "StepChanged", $"{step.Label} changed to {step.Status}.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await MapCaseAsync(onboardingCase, true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.AllocateSeat)]
	public async Task<StudentOnboardingCaseDto> SetPlacementAsync(Guid id, SetStudentOnboardingPlacementDto input)
	{
		try { return await SetPlacementCoreAsync(id, input); }
		catch (Exception exception) when (StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
		{
			throw new BusinessException("Students:Records:RollProposalChanged");
		}
	}

	private async Task<StudentOnboardingCaseDto> SetPlacementCoreAsync(Guid id, SetStudentOnboardingPlacementDto input)
	{
		using var placementWork = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		var onboardingCase = await GetCaseAsync(id);
		EnsureConcurrency(onboardingCase, input.ConcurrencyStamp);
		var division = await divisionRepository.FindAsync(input.DivisionId);
		if (division == null || division.StandardId != onboardingCase.IntendedStandardId)
			throw new BusinessException(StudentOnboardingErrorCodes.PlacementInvalid);
		if (onboardingCase.StudentEnrollmentId.HasValue ||
			onboardingCase.Status is StudentOnboardingStatus.Completed or StudentOnboardingStatus.Cancelled)
			throw new BusinessException(StudentOnboardingErrorCodes.CaseNotEditable);
		if (onboardingCase.DivisionId == division.Id)
		{
			var existing = await MapCaseAsync(onboardingCase, true);
			await placementWork.CompleteAsync();
			return existing;
		}
		if (await CountActiveDivisionEnrollmentsAsync(onboardingCase.AcademicYearId, division.Id) >= division.Strength)
			throw DivisionFull(division.Name);

		var now = DateTime.UtcNow;
		var placementChanged = onboardingCase.DivisionId.HasValue;
		if (placementChanged)
		{
			onboardingCase.ExtraProperties["PlacementChanged"] = true;
			onboardingCase.ExtraProperties["PlacementChangeReason"] = input.Reason?.Trim();
		}
		await ReleaseLegacySeatHoldAsync(onboardingCase, "Placement changed", now);
		if (placementChanged && onboardingCase.RollNumber.HasValue)
			await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>().RecordIssuedAsync(
				onboardingCase.AcademicYearId, onboardingCase.IntendedStandardId, onboardingCase.DivisionId!.Value, onboardingCase.RollNumber.Value);
		onboardingCase.RecordPlacement(division.Id, null, now);
        if (placementChanged && onboardingCase.RollNumber.HasValue && onboardingCase.IsIdentifierLocked("roll"))
        {
            var rollReader = LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>();
            await rollReader.ValidateAsync(onboardingCase.StudentId, onboardingCase.AcademicYearId, onboardingCase.IntendedStandardId,
                division.Id, onboardingCase.RollNumber, input.Reason ?? "", await rollReader.CaptureForCaseAsync(onboardingCase));
        }
		await InvalidateApprovalAsync(id, "Placement changed; review onboarding again.");
		if (placementChanged && onboardingCase.RollNumber.HasValue && !onboardingCase.IsIdentifierLocked("roll"))
		{
			onboardingCase.ClearRollNumberForPlacementChange(now);
			await ResetSystemStepAsync(id, StudentOnboardingStepKeys.IdentifiersAndRoll,
				"Division changed; select a roll number that is available in the new division.");
		}
		await PrepareForLockedGroupAsync(onboardingCase);
		await RefreshIdentifierStepAsync(onboardingCase);
		await CompleteSystemStepAsync(id, StudentOnboardingStepKeys.PlacementAndSeat,
			$"Division {division.Name} selected.", now);
		await caseRepository.UpdateAsync(onboardingCase, false);
		await AddEventAsync(id, "DivisionSelected", $"Division {division.Name} selected.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		var result = await MapCaseAsync(onboardingCase, true);
		await placementWork.CompleteAsync();
		return result;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.AllocateIdentifier)]
	public async Task<StudentOnboardingCaseDto> AllocateIdentifierAsync(
		Guid id, AllocateStudentOnboardingIdentifierDto input)
	{
		try { return await AllocateIdentifierCoreAsync(id, input); }
		catch (Exception exception) when (StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
		{
			throw new BusinessException("Students:Records:RollProposalChanged");
		}
	}
	private async Task<StudentOnboardingCaseDto> AllocateIdentifierCoreAsync(Guid id, AllocateStudentOnboardingIdentifierDto input)
	{
		using var rollWork = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		var onboardingCase = await GetCaseAsync(id);
		EnsureConcurrency(onboardingCase, input.ConcurrencyStamp);
		if (!onboardingCase.DivisionId.HasValue)
			throw new BusinessException(StudentOnboardingErrorCodes.PlacementInvalid);
		if (onboardingCase.RollNumber.HasValue && onboardingCase.RollNumber != input.RollNumber && onboardingCase.IsIdentifierLocked("roll")) throw new BusinessException("Students:Onboarding:IdentifierLocked");
		var frozenRollRule = await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>().CaptureForCaseAsync(onboardingCase);
		var rollMode = StudentOnboardingRollNumberAllocator.ResolveMode(frozenRollRule, input.RollAssignmentMode);
		if (rollMode == "automatic")
		{
			var proposal = await ProposeCaseRollAsync(onboardingCase, input.RollNumber, input.RollAssignmentMode, input.OverrideReason, frozenRollRule);
			if (input.RollNumber != proposal.RollNumber) throw new BusinessException("Students:Records:RollProposalChanged").WithData("ProposedRollNumber", proposal.RollNumber);
		}
		else await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>().ValidateAsync(onboardingCase.StudentId, onboardingCase.AcademicYearId, onboardingCase.IntendedStandardId, onboardingCase.DivisionId.Value, input.RollNumber, input.OverrideReason ?? "", frozenRollRule);
		if (input.RollNumber <= 0) throw new BusinessException(StudentOnboardingErrorCodes.RollNumberInvalid);
		if (await enrollmentRepository.AnyAsync(item => item.AcademicYearId == onboardingCase.AcademicYearId &&
			item.DivisionId == onboardingCase.DivisionId && item.RollNumber == input.RollNumber && item.IsActive))
			throw new BusinessException(StudentOnboardingErrorCodes.RollNumberDuplicate);
		if (await caseRepository.AnyAsync(item => item.Id != id &&
			item.AcademicYearId == onboardingCase.AcademicYearId && item.DivisionId == onboardingCase.DivisionId &&
			item.RollNumber == input.RollNumber && item.Status != StudentOnboardingStatus.Completed &&
			item.Status != StudentOnboardingStatus.Cancelled))
			throw new BusinessException(StudentOnboardingErrorCodes.RollNumberDuplicate);

		var now = DateTime.UtcNow;
		var student = await studentRepository.FindAsync(onboardingCase.StudentId) ??
			throw new EntityNotFoundException(typeof(Student), onboardingCase.StudentId);
		var configuration = await configurationManager.GetAsync(onboardingCase.AcademicYearId);
		var rollRule = configuration?.ResolveRule("rollNumber", onboardingCase, now);
		if (onboardingCase.RollNumber.HasValue && onboardingCase.RollNumber != input.RollNumber && rollRule.HasValue &&
			OnboardingRuleConfiguration.Boolean(rollRule.Value, "requireChangeReason") && string.IsNullOrWhiteSpace(input.OverrideReason))
			throw new BusinessException(StudentOnboardingErrorCodes.WaiverReasonRequired);
		if (rollRule.HasValue && input.RollNumber < OnboardingRuleConfiguration.Number(rollRule.Value, "startingNumber", 1))
			throw new BusinessException(StudentOnboardingErrorCodes.RollNumberInvalid);
		if (rollRule.HasValue && OnboardingRuleConfiguration.Text(rollRule.Value, "numberingScope") == "class" &&
		    (await enrollmentRepository.AnyAsync(item => item.AcademicYearId == onboardingCase.AcademicYearId &&
			 item.StandardId == onboardingCase.IntendedStandardId && item.RollNumber == input.RollNumber && item.IsActive) ||
		     await caseRepository.AnyAsync(item => item.Id != id && item.AcademicYearId == onboardingCase.AcademicYearId &&
			 item.IntendedStandardId == onboardingCase.IntendedStandardId && item.RollNumber == input.RollNumber &&
			 item.Status != StudentOnboardingStatus.Completed && item.Status != StudentOnboardingStatus.Cancelled)))
			throw new BusinessException(StudentOnboardingErrorCodes.RollNumberDuplicate);
		Guid? allocationId = onboardingCase.IdentifierAllocationId;
		if (string.IsNullOrWhiteSpace(student.GrNumber) && !student.GrNo.HasValue)
		{
			if (ShikshaMitra.Students.Records.StudentRecordAdmissionReturnService.ReturnTransitionId(onboardingCase).HasValue)
				throw new BusinessException("Students:Records:InvalidReturnApplication").WithData("Reason", "This Student Return journey has been retired.");
			var existing = await allocationRepository.FindAsync(item => item.OnboardingCaseId == id &&
				item.Status == StudentIdentifierAllocationStatus.Reserved);
			if (existing != null)
			{
				allocationId = existing.Id;
			}
			else
			{
				await GrNumbers.LockAsync();
				var grRule = configuration?.ResolveRule("grNumber", onboardingCase, now);
				var series = (configuration == null ? await seriesRepository.FindAsync(input.NumberSeriesId) :
					await GrNumbers.GetSeriesAsync(configuration, grRule, onboardingCase.AcademicYearId, persist: true)) ??
					throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesUnavailable);
				if (series.Id != input.NumberSeriesId || !series.IsActive ||
				    configuration == null && series.AcademicYearId != onboardingCase.AcademicYearId ||
				    series.IdentifierType is not (StudentIdentifierType.GrNumber or StudentIdentifierType.AdmissionNumber) ||
				    series.StandardId.HasValue && series.StandardId != onboardingCase.IntendedStandardId)
					throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesUnavailable);
				series.EnsureAvailable(now);
				long sequence;
				string value;
				var collisionRead = series.IdentifierType == StudentIdentifierType.GrNumber
					? await GrNumbers.CreateReadAsync(student) : new GrCollisionReadContext();
				var isManual = !string.IsNullOrWhiteSpace(input.ManualValue);
				if (isManual)
				{
					if (configuration?.AllowsManualGrAssignment(onboardingCase, now) == false)
						throw OnboardingRuleConfiguration.Invalid("Manual GR entry is not allowed by the applicable numbering rule.");

					value = input.ManualValue!.Trim();
					sequence = series.ValidateManualGrNumber(value, input.ManualSequence,
						grRule.HasValue ? OnboardingRuleConfiguration.Number(grRule.Value, "startingNumber", 1) : 1);
					if (await GrNumbers.IsInUseAsync(value, student.Id, null, collisionRead))
						throw new BusinessException(StudentOnboardingErrorCodes.IdentifierAlreadyAllocated);
					series.AdvancePastManualSequence(sequence);
					await seriesRepository.UpdateAsync(series, false);
				}
				else
				{
					if (configuration != null && OnboardingRuleConfiguration.Text(configuration.Root.GetProperty("grNumber"), "assignmentMode") == "manual")
						throw OnboardingRuleConfiguration.Invalid("Enter a GR number and reason under the manual assignment rule.");
					(sequence, value) = await GrNumbers.NextAvailableAsync(series, student.Id, null, collisionRead, now);
					await seriesRepository.UpdateAsync(series, false);
				}
				var allocation = new StudentIdentifierAllocation(GuidGenerator.Create(), CurrentTenant.Id, id,
					student.Id, series.Id, series.IdentifierType, sequence, value, now, isManual, input.OverrideReason);
				await allocationRepository.InsertAsync(allocation, false);
				allocationId = allocation.Id;
			}
		}

		onboardingCase.RecordIdentifier(allocationId, input.RollNumber, now);
		await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>().RecordIssuedAsync(onboardingCase.AcademicYearId, onboardingCase.IntendedStandardId, onboardingCase.DivisionId!.Value, input.RollNumber);
		await InvalidateApprovalAsync(id, "Identifiers changed; review onboarding again.");
		await CompleteSystemStepAsync(id, StudentOnboardingStepKeys.IdentifiersAndRoll,
			$"Identifiers prepared; roll number {input.RollNumber} reserved for activation.", now);
		await caseRepository.UpdateAsync(onboardingCase, false);
		await AddEventAsync(id, "IdentifiersPrepared", $"Identifier and roll number {input.RollNumber} prepared.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		var result = await MapCaseAsync(onboardingCase, true); await rollWork.CompleteAsync(); return result;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.AllocateIdentifier)]
	public async Task<StudentOnboardingRollPreviewDto> PreviewRollAsync(Guid id, StudentOnboardingRollPreviewInput input)
	{
		var item = await GetCaseAsync(id);
		var divisionId = input.DivisionId ?? item.DivisionId;
		if (!divisionId.HasValue) throw new BusinessException(StudentOnboardingErrorCodes.PlacementInvalid);
		if (input.DivisionId.HasValue)
		{
			var division = await divisionRepository.FindAsync(d => d.Id == divisionId.Value && d.TenantId == CurrentTenant.Id);
			if (division == null || division.StandardId != item.IntendedStandardId)
				throw new BusinessException(StudentOnboardingErrorCodes.PlacementInvalid);
			await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.StudentScopeAccessService>()
				.EnsureCanAccessPlacementAsync(item.AcademicYearId, item.IntendedStandardId, divisionId, nameof(PreviewRollAsync));
		}
		var reader = LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>();
		var rule = await reader.CaptureForCaseAsync(item, input.DivisionId);
		var proposal = await ProposeCaseRollAsync(item, input.RollNumber, input.RollAssignmentMode, input.Reason, rule, input.DivisionId);
		var existingRoll = divisionId == item.DivisionId || item.IsIdentifierLocked("roll") ? item.RollNumber : null;
		return new()
		{
			DivisionId = divisionId,
			RollNumberRuleName = existingRoll.HasValue ? null : StudentOnboardingRollRuleReader.RuleName(StudentOnboardingRollRuleReader.Parse(rule)),
			SchoolAssignmentMode = (item.IsIdentifierLocked("roll") || await IsDivisionIdentifierGroupLockedAsync(divisionId, item.AcademicYearId, "roll")) && !existingRoll.HasValue ? "automatic" : await reader.GetAssignmentModeAsync(item.AcademicYearId),
			RollAssignmentMode = proposal.AssignmentMode, ProposedRollNumber = proposal.RollNumber, ConcurrencyStamp = item.ConcurrencyStamp
		};
	}
	private async Task<StudentOnboardingRollProposal> ProposeCaseRollAsync(StudentOnboardingCase item, int? roll, string? mode, string? reason, string rule, Guid? selectedDivisionId = null)
	{
		var divisionId = selectedDivisionId ?? item.DivisionId ?? throw new BusinessException(StudentOnboardingErrorCodes.PlacementInvalid);
		// Placement save clears an unlocked roll in another division, but preserves a locked identifier.
		var existingRoll = divisionId == item.DivisionId || item.IsIdentifierLocked("roll") ? item.RollNumber : null;
		if (selectedDivisionId.HasValue && selectedDivisionId != item.DivisionId && item.IsIdentifierLocked("roll") &&
			existingRoll.HasValue && roll.HasValue && roll != existingRoll)
			throw new BusinessException("Students:Onboarding:IdentifierLocked");
        if (!existingRoll.HasValue && (item.IsIdentifierLocked("roll") || await IsDivisionIdentifierGroupLockedAsync(divisionId, item.AcademicYearId, "roll")))
        {
            var automaticRule = System.Text.Json.Nodes.JsonNode.Parse(rule) as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
            automaticRule["assignmentMode"] = "automatic"; automaticRule["startingNumber"] = 1; automaticRule["numberingScope"] = "class-division";
            rule = automaticRule.ToJsonString(); mode = "automatic"; roll = null;
        }
		var selected = StudentOnboardingRollNumberAllocator.ResolveMode(rule, mode);
		if (selected == "automatic" && existingRoll.HasValue)
		{
			await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>().ValidateAsync(item.StudentId, item.AcademicYearId, item.IntendedStandardId, divisionId, existingRoll, reason ?? "", rule);
			return new(selected, existingRoll.Value);
		}
		return await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollNumberAllocator>().ProposeAsync(item.StudentId, item.AcademicYearId, item.IntendedStandardId, divisionId, roll, mode, rule, reason ?? "");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<StudentOnboardingCaseDto> PreviewActivationAsync(Guid id)
	{
		var onboardingCase = await GetCaseAsync(id);
		var steps = await stepRepository.GetListAsync(item => item.OnboardingCaseId == id);
		if (await CaptureAutomaticRequirementsAsync(onboardingCase))
		{
			await RefreshProfileReadinessAsync(onboardingCase, steps, Clock.Now, requirementsCaptured: true);
			await CurrentUnitOfWork!.SaveChangesAsync();
		}
		var blockers = await GetActivationBlockersAsync(onboardingCase, steps);
		var dto = await MapCaseAsync(onboardingCase, true, steps);
		if (!onboardingCase.StudentEnrollmentId.HasValue &&
		    onboardingCase.Status is not StudentOnboardingStatus.Completed and not StudentOnboardingStatus.Cancelled)
		{
			var placement = await GetActivationPlacementBlockerAsync(onboardingCase);
			if (placement.Message != null) blockers.Add(placement.Message);
			if (placement.FullDivision != null) dto.ActivationBlockerCode = StudentOnboardingErrorCodes.DivisionFull;
			if (blockers.Count == 0) dto.Status = StudentOnboardingStatus.ReadyForActivation;
			else if (dto.Status == StudentOnboardingStatus.ReadyForActivation) dto.Status = StudentOnboardingStatus.InProgress;
		}
		dto.LastError = blockers.Count == 0 ? null : string.Join("; ", blockers);
		return dto;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Activate)]
	public async Task<StudentOnboardingCaseDto> ActivateAsync(Guid id, ActivateStudentOnboardingDto input)
	{
        StudentOnboardingCaseDto? activated = null;
		try
		{
			using var activation = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
			var item = await ActivateCoreAsync(id, input);
			if (!item.StudentEnrollmentId.HasValue || item.Status is StudentOnboardingStatus.Completed or StudentOnboardingStatus.Cancelled)
				activated = await MapCaseAsync(item, true);
            await activation.CompleteAsync();
		}
		catch (Exception exception) when (exception is Volo.Abp.Data.AbpDbConcurrencyException ||
			StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
		{
			// A competing command owns the committed state; do not mark its case as failed.
			if (StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
			{
				using var capacityRead = unitOfWorkManager.Begin(requiresNew: true, isTransactional: false);
				var current = await GetCaseAsync(id);
				if (!current.StudentEnrollmentId.HasValue && current.Status != StudentOnboardingStatus.Cancelled)
				{
					var placement = await GetActivationPlacementBlockerAsync(current);
					if (placement.FullDivision != null) throw DivisionFull(placement.FullDivision);
				}
				await capacityRead.CompleteAsync();
			}
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
		}
		catch (Exception exception)
		{
			try
			{
				await RecordActivationFailureAsync(id, exception);
			}
			catch (Exception trackingException)
			{
				Logger.LogWarning(trackingException,
					"Could not persist activation failure state for onboarding case {OnboardingCaseId}.", id);
			}
			throw;
		}
        return activated ?? await PrepareActivatedAccessAsync(id);
	}

    private async Task<StudentOnboardingCaseDto> PrepareActivatedAccessAsync(Guid id)
    {
        try
        {
            using var preparation = unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            var item = await GetCaseAsync(id);
            await LinkSiblingParentAsync(item);
            await PrepareAutomaticPortalAccountsAsync(item);
            await QueueAutomaticCredentialEmailsAsync(item);
            await RefreshProvisioningAsync(item);
            await CurrentUnitOfWork!.SaveChangesAsync();
            var result = await MapCaseAsync(item, true);
            await preparation.CompleteAsync();
            return result;
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "App access preparation remains pending for activated case {CaseId}.", id);
            // An aborted account transaction must not undo the committed enrollment or poison this repair transaction.
            using var repair = unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            var item = await GetCaseAsync(id);
            if (item.StudentEnrollmentId.HasValue && item.Status is not (StudentOnboardingStatus.Completed or StudentOnboardingStatus.Cancelled))
            {
                item.RequireAttention("Enrollment is active. Retry app access preparation in the Credentials tab.");
                await caseRepository.UpdateAsync(item, false);
                await AddEventAsync(id, "AccessPending", "Enrollment is active; retry app access preparation.");
            }
            await CurrentUnitOfWork!.SaveChangesAsync();
            var result = await MapCaseAsync(item, true);
            await repair.CompleteAsync();
            return result;
        }
    }

	private async Task<StudentOnboardingCase> ActivateCoreAsync(Guid id, ActivateStudentOnboardingDto input)
	{
		var onboardingCase = await GetCaseAsync(id);
		if (onboardingCase.StudentEnrollmentId.HasValue)
		{
			if (input.GuardianAccessSelection != null) EnsureConcurrency(onboardingCase, input.ConcurrencyStamp);
			await PrepareSiblingParentSelectionAsync(onboardingCase, input.SiblingParentSelection, input.GuardianAccessSelection);
			await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Fees.Collections.IAdmissionFinanceIntegration>()
				.BindActivatedStudentAsync(onboardingCase.ApplicationId, onboardingCase.StudentId, onboardingCase.StudentEnrollmentId.Value);
			await CurrentUnitOfWork!.SaveChangesAsync();
			return onboardingCase;
		}
		if (ShikshaMitra.Students.Records.StudentRecordAdmissionReturnService.ReturnTransitionId(onboardingCase).HasValue)
			throw new BusinessException("Students:Records:InvalidReturnApplication");
		EnsureConcurrency(onboardingCase, input.ConcurrencyStamp);
		var placement = await GetActivationPlacementBlockerAsync(onboardingCase);
		if (placement.FullDivision != null) throw DivisionFull(placement.FullDivision);
		await PrepareSiblingParentSelectionAsync(onboardingCase, input.SiblingParentSelection, input.GuardianAccessSelection);
		onboardingCase.BeginActivation(input.IdempotencyKey);
		var now = DateTime.UtcNow;
		var steps = await stepRepository.GetListAsync(item => item.OnboardingCaseId == id);
		await RefreshProfileReadinessAsync(onboardingCase, steps, now);
		var blockers = await GetActivationBlockersAsync(onboardingCase, steps);
		if (placement.Message != null) blockers.Add(placement.Message);
		if (blockers.Count > 0)
			throw new BusinessException(StudentOnboardingErrorCodes.RequiredStepsIncomplete)
				.WithData("Blockers", string.Join("; ", blockers));

		var finalStep = steps.Single(item => item.Key == StudentOnboardingStepKeys.FinalReadiness);
		if (!IsSatisfied(finalStep.Status))
		{
			finalStep.Complete(CurrentUser.Id, now, "All mandatory onboarding gates passed.");
			await stepRepository.UpdateAsync(finalStep, false);
		}
		onboardingCase.MarkReady(now);

		var allocation = onboardingCase.IdentifierAllocationId.HasValue
			? await allocationRepository.FindAsync(onboardingCase.IdentifierAllocationId.Value)
			: null;
		if (allocation != null) allocation.Commit(now);
		var student = await studentRepository.FindAsync(onboardingCase.StudentId) ??
			throw new EntityNotFoundException(typeof(Student), onboardingCase.StudentId);
		if (string.IsNullOrWhiteSpace(student.GrNumber) && !student.GrNo.HasValue && allocation == null)
			throw new BusinessException(StudentOnboardingErrorCodes.IdentifierAlreadyAllocated);
		if (await enrollmentRepository.AnyAsync(item => item.StudentId == student.Id &&
			item.AcademicYearId == onboardingCase.AcademicYearId && item.IsActive))
			throw new BusinessException(StudentOnboardingErrorCodes.EnrollmentAlreadyExists);
		if (await enrollmentRepository.AnyAsync(item => item.AcademicYearId == onboardingCase.AcademicYearId &&
			item.DivisionId == onboardingCase.DivisionId && item.RollNumber == onboardingCase.RollNumber && item.IsActive))
			throw new BusinessException(StudentOnboardingErrorCodes.RollNumberDuplicate);

		var application = await applicationRepository.GetAsync(onboardingCase.ApplicationId);
		var admissionEffectiveDate = application == null ? (DateTime?)null :
			application.GetJoiningDate() ?? ShikshaMitra.Students.StudentEnrollments.Admissions.AdmissionCycleWindowEvaluator.GetInstitutionDate(now);
		var prepareDeferredSelection = application != null && application.GetFeeCollectionDeferral() != null &&
			application.GetFeeSelection() is { } feeSelection && feeSelection.OwnerStageId != onboardingCase.Id;
		var enrollment = StudentEnrollment.Create(GuidGenerator.Create(), CurrentTenant.Id, student.Id, onboardingCase.AcademicYearId,
				onboardingCase.IntendedStandardId, onboardingCase.DivisionId, onboardingCase.RollNumber, onboardingCase.Id, admissionEffectiveDate);
		await enrollmentRepository.InsertAsync(enrollment, false);
		if (allocation != null)
		{
			var legacyGrNo = int.TryParse(allocation.Value, out var parsed) ? parsed : (int?)null;
			student.AssignGrNumber(allocation.Value, legacyGrNo);
			await allocationRepository.UpdateAsync(allocation, false);
		}
		student.UpdateAcademicPlacementAndRoll(onboardingCase.AcademicYearId, onboardingCase.IntendedBoardId,
			onboardingCase.IntendedMediumId, onboardingCase.IntendedStageId, onboardingCase.IntendedStandardId,
			onboardingCase.DivisionId, onboardingCase.RollNumber,
			onboardingCase.IsIdentifierLocked("roll") || await IsDivisionIdentifierGroupLockedAsync(onboardingCase.DivisionId, onboardingCase.AcademicYearId, "roll"));
		student.ChangeStatus(StudentLifeCycleStatusEnum.Enrolled);
		await studentRepository.UpdateAsync(student, false);
		await ReleaseLegacySeatHoldAsync(onboardingCase, "Enrollment activated", now);
		onboardingCase.BeginProvisioning(enrollment.Id);
		await caseRepository.UpdateAsync(onboardingCase, false);
		await EnsureServiceHandoffsAsync(onboardingCase);
		await AddEventAsync(id, "Activated", "Enrollment activated. Complete the requested app access setup.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Fees.Collections.IAdmissionFinanceIntegration>()
			.BindActivatedStudentAsync(onboardingCase.ApplicationId, onboardingCase.StudentId, enrollment.Id, prepareDeferredSelection);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return onboardingCase;
	}

	private async Task RecordActivationFailureAsync(Guid id, Exception exception)
	{
		await CurrentUnitOfWork!.RollbackAsync();
		if (exception is BusinessException businessException &&
		    businessException.Code is StudentOnboardingErrorCodes.ConcurrencyConflict or StudentOnboardingErrorCodes.DivisionFull)
			return;

		using var repairUnitOfWork = unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		var onboardingCase = await caseRepository.FindAsync(id);
		if (onboardingCase != null && onboardingCase.Status is not StudentOnboardingStatus.Completed and not StudentOnboardingStatus.Cancelled)
		{
			var reason = GetSafeActivationFailureReason(exception);
			onboardingCase.RequireAttention(reason);
			await caseRepository.UpdateAsync(onboardingCase, false);
			await eventRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.StudentEnrollments.Admissions.StudentJourneyAuditWriter>().CreateOnboardingEvent(id, "ActivationFailed", reason), false);
		}
		await repairUnitOfWork.CompleteAsync();
	}

	private static string GetSafeActivationFailureReason(Exception exception)
	{
		if (exception is BusinessException businessException)
		{
			if (businessException.Data["Blockers"] is string blockers && !string.IsNullOrWhiteSpace(blockers))
				return $"Activation blocked: {blockers}"[..Math.Min(2000, $"Activation blocked: {blockers}".Length)];
			var message = string.IsNullOrWhiteSpace(businessException.Message)
				? businessException.Code ?? "Activation validation failed."
				: businessException.Message;
			return message[..Math.Min(2000, message.Length)];
		}
		return "Activation failed due to an internal error. No operational enrollment changes were committed; use the repair action after the cause is resolved.";
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Cancel)]
	public async Task<StudentOnboardingCaseDto> CancelAsync(Guid id, CancelStudentOnboardingDto input)
	{
		var onboardingCase = await GetCaseAsync(id);
		EnsureConcurrency(onboardingCase, input.ConcurrencyStamp);
		var now = DateTime.UtcNow;
		await ReleaseLegacySeatHoldAsync(onboardingCase, "Onboarding cancelled", now);
		if (onboardingCase.IdentifierAllocationId.HasValue)
		{
			var allocation = await allocationRepository.FindAsync(onboardingCase.IdentifierAllocationId.Value);
			if (allocation != null)
			{
				allocation.Release();
				await allocationRepository.UpdateAsync(allocation, false);
			}
		}
		onboardingCase.Cancel(input.Reason, now);
		await LazyServiceProvider.LazyGetRequiredService<AdmissionSeatReleaseService>()
			.ReleaseAsync(onboardingCase.ApplicationId, CurrentUser.Id ?? throw new Volo.Abp.Authorization.AbpAuthorizationException(), "Onboarding cancelled", now);
		await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Records.StudentRecordAdmissionReturnClosureService>()
			.CloseCancelledOnboardingAsync(onboardingCase);
		await caseRepository.UpdateAsync(onboardingCase, false);
		await AddEventAsync(id, "Cancelled", $"Onboarding cancelled: {input.Reason.Trim()}");
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await MapCaseAsync(onboardingCase, true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<IReadOnlyList<StudentOnboardingServiceHandoffDto>> GetServiceHandoffsAsync(Guid id)
	{
		var onboardingCase = await GetCaseAsync(id);
		return (await handoffRepository.GetListAsync(item => item.OnboardingCaseId == id))
			.Where(handoff => IsApplicableServiceHandoff(onboardingCase, handoff))
			.OrderBy(item => item.ServiceKey).Select(MapHandoff).ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Repair)]
	public async Task<StudentOnboardingServiceHandoffDto> RetryServiceHandoffAsync(Guid id, Guid handoffId)
	{
		var item = await GetCaseAsync(id);
		var handoff = await handoffRepository.FindAsync(item => item.Id == handoffId && item.OnboardingCaseId == id) ??
			throw new EntityNotFoundException(typeof(StudentOnboardingServiceHandoff), handoffId);
		if (!IsApplicableServiceHandoff(item, handoff) || handoff.ServiceKey is not ("student-account" or "guardian-account") ||
			!item.StudentEnrollmentId.HasValue || item.Status is StudentOnboardingStatus.Completed or StudentOnboardingStatus.Cancelled)
			throw new BusinessException(StudentOnboardingErrorCodes.CaseNotEditable);
		await RefreshProvisioningAsync(item);
		return MapHandoff(handoff);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<IReadOnlyList<StudentOnboardingPolicyDto>> GetPoliciesAsync(Guid academicYearId)
	{
		var standardIds = await GetReadableSettingsStandardIdsAsync(academicYearId, nameof(GetPoliciesAsync));
		var query = (await policyRepository.GetQueryableAsync()).Where(item => item.AcademicYearId == academicYearId);
		if (standardIds != null)
			query = query.Where(item => !item.StandardId.HasValue || Enumerable.Contains(standardIds, item.StandardId.Value));
		var policies = await AsyncExecuter.ToListAsync(query);
		return policies.OrderByDescending(item => item.OfferingId.HasValue).ThenByDescending(item => item.StandardId.HasValue)
			.Select(MapPolicy).ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Configure)]
	public async Task<StudentOnboardingPolicyDto> CreatePolicyAsync(UpsertStudentOnboardingPolicyDto input)
	{
		await ValidatePolicyScopeAsync(input);
		if (await policyRepository.AnyAsync(item => item.AcademicYearId == input.AcademicYearId &&
			item.OfferingId == input.OfferingId && item.StandardId == input.StandardId))
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
		var policy = new StudentOnboardingPolicy(GuidGenerator.Create(), CurrentTenant.Id, input.AcademicYearId,
			input.OfferingId, input.StandardId, input.Name, input.RequireDocuments, input.RequireFamilyDetails,
			input.RequireCommunicationDetails, input.RequireMedicalDetails, input.RequireFeeClearance,
			input.RequireStudentAccount, input.RequireGuardianAccount, input.RequireServiceConsent,
			input.SeatReservationMinutes, input.SlaHours);
		await policyRepository.InsertAsync(policy, true);
		return MapPolicy(policy);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Configure)]
	public async Task<StudentOnboardingPolicyDto> UpdatePolicyAsync(Guid id, UpsertStudentOnboardingPolicyDto input)
	{
		var policy = await policyRepository.FindAsync(id) ??
			throw new EntityNotFoundException(typeof(StudentOnboardingPolicy), id);
		await EnsureSettingsTargetScopeAsync(policy.AcademicYearId, policy.StandardId, nameof(UpdatePolicyAsync));
		EnsureConcurrency(policy, input.ConcurrencyStamp);
		await ValidatePolicyScopeAsync(input);
		if (policy.AcademicYearId != input.AcademicYearId || policy.OfferingId != input.OfferingId ||
		    policy.StandardId != input.StandardId)
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict)
				.WithData("Reason", "Policy scope is immutable; create a new override instead.");
		policy.Update(input.Name, input.RequireDocuments, input.RequireFamilyDetails,
			input.RequireCommunicationDetails, input.RequireMedicalDetails, input.RequireFeeClearance,
			input.RequireStudentAccount, input.RequireGuardianAccount, input.RequireServiceConsent,
			input.SeatReservationMinutes, input.SlaHours, input.IsActive);
		await policyRepository.UpdateAsync(policy, true);
		return MapPolicy(policy);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<IReadOnlyList<StudentOnboardingSettingsDto>> GetSettingsAsync(Guid? academicYearId)
	{
		// School defaults are inherited by every scoped workspace; a selected year's override is scoped data.
		if (academicYearId.HasValue)
			await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>()
				.EnsureCanAccessAcademicYearAsync(academicYearId.Value, nameof(GetSettingsAsync));
		var settings = await settingsRepository.GetListAsync(item =>
			!item.AcademicYearId.HasValue || academicYearId.HasValue && item.AcademicYearId == academicYearId);
		return await MapSettingsWithDeleteCapabilitiesAsync(settings.OrderBy(item => item.AcademicYearId.HasValue).ToArray());
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Configure)]
	public async Task<StudentOnboardingSettingsDto> SaveSettingsAsync(SaveStudentOnboardingSettingsDto input)
	{
		await EnsureSettingsScopeAsync(input.AcademicYearId);
		if (input.AcademicYearId.HasValue &&
		    !await academicYearRepository.AnyAsync(item => item.Id == input.AcademicYearId.Value))
			throw new BusinessException(StudentOnboardingErrorCodes.PolicyScopeInvalid);

		var settings = await settingsRepository.FindAsync(item => item.AcademicYearId == input.AcademicYearId);
		var inherited = settings == null && input.AcademicYearId.HasValue
			? await settingsRepository.FindAsync(item => !item.AcademicYearId.HasValue) : null;
		var previousConfiguration = settings?.ConfigurationJson ?? inherited?.ConfigurationJson;
		await configurationManager.ValidateAsync(input.ConfigurationJson, input.AcademicYearId, previousConfiguration);
		var grUniqueness = LazyServiceProvider.LazyGetRequiredService<StudentGrUniquenessService>();
		if (settings == null)
		{
			if (!string.IsNullOrWhiteSpace(input.ConcurrencyStamp))
				throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
            if (inherited != null)
                settings = StudentOnboardingSettings.CreateAcademicYearOverride(GuidGenerator.Create(), inherited,
                    input.AcademicYearId!.Value, input.SchemaVersion, input.ConfigurationJson);
            else
            {
                settings = new StudentOnboardingSettings(GuidGenerator.Create(), CurrentTenant.Id,
                    input.AcademicYearId, input.SchemaVersion, "{}");
                settings.Update(input.SchemaVersion, input.ConfigurationJson);
            }
			var scopeChanges = await grUniqueness.PreparePublishedScopesAsync(input.ConfigurationJson, previousConfiguration);
			await grUniqueness.StorePublishedScopesAsync(scopeChanges);
			await settingsRepository.InsertAsync(settings, true);
		}
		else
		{
			// PUT is idempotent: a retried/duplicate request may carry the previous stamp after
			// an identical request has already committed. Returning the current representation is
			// safe, while a stale request that changes configuration must still be rejected below.
			if (!string.Equals(input.ConcurrencyStamp, settings.ConcurrencyStamp, StringComparison.Ordinal) &&
			    settings.MatchesConfiguration(input.SchemaVersion, input.ConfigurationJson))
				return (await MapSettingsWithDeleteCapabilitiesAsync([settings]))[0];
			EnsureConcurrency(settings, input.ConcurrencyStamp);
			var scopeChanges = await grUniqueness.PreparePublishedScopesAsync(input.ConfigurationJson, previousConfiguration);
			settings.Update(input.SchemaVersion, input.ConfigurationJson);
			await grUniqueness.StorePublishedScopesAsync(scopeChanges);
			await settingsRepository.UpdateAsync(settings, true);
		}

		return (await MapSettingsWithDeleteCapabilitiesAsync([settings]))[0];
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Delete)]
	public async Task DeleteSettingsAsync(Guid id, string? concurrencyStamp)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Delete);
		var settings = await settingsRepository.FindAsync(id) ??
			throw new EntityNotFoundException(typeof(StudentOnboardingSettings), id);
		await EnsureSettingsScopeAsync(settings.AcademicYearId);
		EnsureConcurrency(settings, concurrencyStamp);
		await settingsRepository.DeleteAsync(settings, true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<IReadOnlyList<StudentIdentifierSeriesDto>> GetIdentifierSeriesAsync(Guid academicYearId)
	{
		var standardIds = await GetReadableSettingsStandardIdsAsync(academicYearId, nameof(GetIdentifierSeriesAsync));
		var query = (await seriesRepository.GetQueryableAsync()).Where(item => item.AcademicYearId == academicYearId);
		if (standardIds != null)
			query = query.Where(item => !item.StandardId.HasValue || Enumerable.Contains(standardIds, item.StandardId.Value));
		var series = await AsyncExecuter.ToListAsync(query);
		return series.OrderBy(item => item.Code).Select(MapSeries).ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Configure)]
	public async Task<StudentIdentifierSeriesDto> CreateIdentifierSeriesAsync(CreateStudentIdentifierSeriesDto input)
	{
		if (!await academicYearRepository.AnyAsync(item => item.Id == input.AcademicYearId) ||
		    input.StandardId.HasValue && !await standardRepository.AnyAsync(item => item.Id == input.StandardId.Value))
			throw new BusinessException(StudentOnboardingErrorCodes.PolicyScopeInvalid);
		await EnsureSettingsTargetScopeAsync(input.AcademicYearId, input.StandardId, nameof(CreateIdentifierSeriesAsync));
		var normalizedCode = input.Code.Trim().ToUpperInvariant();
		if (await seriesRepository.AnyAsync(item => item.Code == normalizedCode))
			throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesAlreadyExists);
		var series = new StudentIdentifierSeries(GuidGenerator.Create(), CurrentTenant.Id, input.AcademicYearId,
			input.StandardId, input.IdentifierType, input.Code, input.Name, input.Prefix, input.Suffix,
			input.Padding, input.StartingSequence, input.MaximumSequence, input.EffectiveFrom, input.EffectiveUntil);
		await seriesRepository.InsertAsync(series, true);
		return MapSeries(series);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Configure)]
	public async Task<StudentIdentifierSeriesDto> DeactivateIdentifierSeriesAsync(Guid id, string? concurrencyStamp)
	{
		var series = await seriesRepository.FindAsync(id) ??
			throw new EntityNotFoundException(typeof(StudentIdentifierSeries), id);
		await EnsureSettingsTargetScopeAsync(series.AcademicYearId, series.StandardId, nameof(DeactivateIdentifierSeriesAsync));
		if (string.IsNullOrWhiteSpace(concurrencyStamp) ||
		    !string.Equals(concurrencyStamp, series.ConcurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
		series.Deactivate();
		await seriesRepository.UpdateAsync(series, true);
		return MapSeries(series);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public Task<HistoricalAdmissionReconciliationDto> GetHistoricalReconciliationAsync() =>
		ReconcileHistoricalAdmissionsAsync(apply: false);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Repair)]
	public Task<HistoricalAdmissionReconciliationDto> BackfillHistoricalAdmissionsAsync() =>
		ReconcileHistoricalAdmissionsAsync(apply: true);

	private async Task<HistoricalAdmissionReconciliationDto> ReconcileHistoricalAdmissionsAsync(bool apply)
	{
		var applicationQuery = await LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationScopeAccessService>()
			.GetScopedApplicationsAsync();
		var applications = await AsyncExecuter.ToListAsync(applicationQuery.Where(item => item.Status == AdmissionApplicationStatus.Enrolled));
		var result = new HistoricalAdmissionReconciliationDto
		{
			TotalHistoricalApplications = applications.Count
		};

		foreach (var application in applications.OrderBy(item => item.CreationTime))
		{
			var existingCase = await caseRepository.FindAsync(item => item.ApplicationId == application.Id);
			if (existingCase != null && application.OnboardingCaseId == existingCase.Id)
			{
				result.AlreadyLinked++;
				continue;
			}

			var studentId = application.StudentId ?? application.EnrolledStudentId;
			if (!studentId.HasValue || !application.StudentEnrollmentId.HasValue)
			{
				AddReconciliationIssue(result, application, "Missing Student or StudentEnrollment link.");
				continue;
			}
			var student = await studentRepository.FindAsync(studentId.Value);
			var enrollment = await enrollmentRepository.FindAsync(application.StudentEnrollmentId.Value);
			if (student == null || enrollment == null || enrollment.StudentId != student.Id)
			{
				AddReconciliationIssue(result, application, "Student and StudentEnrollment links are inconsistent.");
				continue;
			}
			if (existingCase != null || application.OnboardingCaseId.HasValue ||
			    enrollment.OnboardingCaseId.HasValue)
			{
				AddReconciliationIssue(result, application, "A partial or conflicting onboarding link already exists.");
				continue;
			}

			var offering = await offeringRepository.FindAsync(application.AdmissionOfferingId);
			var cycle = offering == null ? null : await cycleRepository.FindAsync(offering.AdmissionCycleId);
			if (offering == null || cycle == null || enrollment.AcademicYearId != cycle.AcademicYearId ||
			    enrollment.StandardId.HasValue && enrollment.StandardId != offering.StandardId)
			{
				AddReconciliationIssue(result, application, "Offering, academic year, or standard does not match the enrollment.");
				continue;
			}

			result.ReadyToBackfill++;
			if (!apply) continue;
			var completedAt = application.DecisionAt ?? enrollment.CreationTime;
			var onboardingCase = new StudentOnboardingCase(GuidGenerator.Create(), CurrentTenant.Id,
				application.Id, application.ApplicantId, student.Id, offering.Id, cycle.AcademicYearId,
				offering.BoardId, offering.MediumId, offering.StageId, offering.StandardId,
				$"historical:{application.Id:N}", null, completedAt);
			onboardingCase.SetCampusId(offering.CampusId);
			onboardingCase.CompleteHistoricalImport(enrollment.Id, enrollment.DivisionId,
				enrollment.RollNumber ?? student.RollNo, completedAt);
			await caseRepository.InsertAsync(onboardingCase, false);
			for (var index = 0; index < StudentOnboardingStepKeys.Defaults.Length; index++)
			{
				var definition = StudentOnboardingStepKeys.Defaults[index];
				await stepRepository.InsertAsync(new StudentOnboardingStep(GuidGenerator.Create(), CurrentTenant.Id,
					onboardingCase.Id, definition.Key, definition.Label, index + 1, false,
					StudentOnboardingStepStatus.NotRequired), false);
			}
			application.LinkHistoricalOnboarding(student.Id, onboardingCase.Id);
			enrollment.LinkOnboardingCase(onboardingCase.Id);
			await applicationRepository.UpdateAsync(application, false);
			await enrollmentRepository.UpdateAsync(enrollment, false);
			await eventRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.StudentEnrollments.Admissions.StudentJourneyAuditWriter>().CreateOnboardingEvent(onboardingCase.Id, "HistoricalBackfill",
				"Imported from a verified legacy application and StudentEnrollment link; historical checklist evidence was not fabricated."), false);
			result.Backfilled++;
		}

		result.Invalid = result.Issues.Count;
		if (apply && result.Backfilled > 0) await CurrentUnitOfWork!.SaveChangesAsync();
		return result;
	}

	private static void AddReconciliationIssue(HistoricalAdmissionReconciliationDto result,
		AdmissionApplication application, string reason) =>
		result.Issues.Add(new HistoricalAdmissionReconciliationIssueDto
		{
			ApplicationId = application.Id,
			ApplicationNumber = application.ApplicationNumber,
			Reason = reason
		});

	private async Task ValidatePolicyScopeAsync(UpsertStudentOnboardingPolicyDto input)
	{
		if (!await academicYearRepository.AnyAsync(item => item.Id == input.AcademicYearId))
			throw new BusinessException(StudentOnboardingErrorCodes.PolicyScopeInvalid);
		if (input.OfferingId.HasValue != input.StandardId.HasValue)
			throw new BusinessException(StudentOnboardingErrorCodes.PolicyScopeInvalid)
				.WithData("Reason", "An override must identify both an offering and its standard.");
		if (!input.OfferingId.HasValue)
		{
			await EnsureSettingsTargetScopeAsync(input.AcademicYearId, null, nameof(ValidatePolicyScopeAsync));
			return;
		}
		var offering = await offeringRepository.FindAsync(input.OfferingId.Value);
		if (offering == null || offering.StandardId != input.StandardId)
			throw new BusinessException(StudentOnboardingErrorCodes.PolicyScopeInvalid);
		var cycle = await cycleRepository.FindAsync(offering.AdmissionCycleId);
		if (cycle == null || cycle.AcademicYearId != input.AcademicYearId)
			throw new BusinessException(StudentOnboardingErrorCodes.PolicyScopeInvalid);
		await EnsureSettingsTargetScopeAsync(input.AcademicYearId, input.StandardId, nameof(ValidatePolicyScopeAsync));
	}

	private Task<int> CountActiveDivisionEnrollmentsAsync(Guid academicYearId, Guid divisionId) =>
		enrollmentRepository.CountAsync(item => item.AcademicYearId == academicYearId &&
			item.DivisionId == divisionId && item.IsActive);

	private static string DivisionFullMessage(string divisionName) =>
		$"Division {divisionName} is full. Select another division and try again.";

	private static BusinessException DivisionFull(string divisionName) =>
		new BusinessException(StudentOnboardingErrorCodes.DivisionFull, DivisionFullMessage(divisionName))
			.WithData("DivisionName", divisionName);

	private async Task<(string? Message, string? FullDivision)> GetActivationPlacementBlockerAsync(StudentOnboardingCase onboardingCase)
	{
		if (!onboardingCase.DivisionId.HasValue) return ("Select a division before activating the student.", null);
		var division = await divisionRepository.FindAsync(onboardingCase.DivisionId.Value);
		if (division == null || division.StandardId != onboardingCase.IntendedStandardId)
			return ("Select a valid division for this class.", null);
		if (await CountActiveDivisionEnrollmentsAsync(onboardingCase.AcademicYearId, division.Id) >= division.Strength)
			return (DivisionFullMessage(division.Name), division.Name);
		return default;
	}

	private async Task ReleaseLegacySeatHoldAsync(StudentOnboardingCase onboardingCase, string reason, DateTime now)
	{
		if (!onboardingCase.SeatReservationId.HasValue) return;
		var reservation = await reservationRepository.FindAsync(onboardingCase.SeatReservationId.Value);
		if (reservation is not { Status: StudentSeatReservationStatus.Reserved }) return;
		reservation.Release(reason, now);
		await reservationRepository.UpdateAsync(reservation, false);
	}

	private async Task<List<string>> GetActivationBlockersAsync(
		StudentOnboardingCase onboardingCase, IReadOnlyCollection<StudentOnboardingStep> steps)
	{
		var blockers = steps.Where(step => step.Key != StudentOnboardingStepKeys.FinalReadiness &&
			step.Key != StudentOnboardingStepKeys.FinanceAccountsServices &&
			step.Required && step.Status != StudentOnboardingStepStatus.Completed).Select(step => step.Label).ToList();
		if (!onboardingCase.RollNumber.HasValue) blockers.Add("A roll number is required.");
		var student = await studentRepository.FindAsync(onboardingCase.StudentId);
		if (student != null && string.IsNullOrWhiteSpace(student.GrNumber) && !student.GrNo.HasValue &&
		    !onboardingCase.IdentifierAllocationId.HasValue)
			blockers.Add("A GR/admission identifier is required.");
		return blockers;
	}

	private async Task CompleteSystemStepAsync(Guid caseId, string stepKey, string detail, DateTime at)
	{
		var step = await stepRepository.FindAsync(item => item.OnboardingCaseId == caseId && item.Key == stepKey) ??
			throw new BusinessException(StudentOnboardingErrorCodes.InvalidStep);
		step.Complete(CurrentUser.Id, at, detail);
		await stepRepository.UpdateAsync(step, false);
	}

	private async Task ResetSystemStepAsync(Guid caseId, string stepKey, string detail)
	{
		var step = await stepRepository.FindAsync(item => item.OnboardingCaseId == caseId && item.Key == stepKey) ??
			throw new BusinessException(StudentOnboardingErrorCodes.InvalidStep);
		step.Reset(detail);
		await stepRepository.UpdateAsync(step, false);
	}

	private async Task RefreshProfileReadinessAsync(StudentOnboardingCase onboardingCase,
		List<StudentOnboardingStep> steps, DateTime at, bool requirementsCaptured = false)
	{
		if (!requirementsCaptured)
			await CaptureAutomaticRequirementsAsync(onboardingCase);
		var reviewedReturn = ShikshaMitra.Students.Records.StudentRecordAdmissionReturnService.ReturnTransitionId(onboardingCase).HasValue;
		if (reviewedReturn) await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Records.StudentRecordAdmissionReturnService>().ValidateOnboardingAsync(onboardingCase, !onboardingCase.StudentEnrollmentId.HasValue);
		var student = await studentRepository.GetWithDetailsAsync(onboardingCase.StudentId) ??
			throw new EntityNotFoundException(typeof(Student), onboardingCase.StudentId);
		await RefreshIdentifierStepAsync(onboardingCase, student, steps);
		var application = await applicationRepository.GetAsync(onboardingCase.ApplicationId);
		bool documentsReady;
		if (onboardingCase.ExtraProperties.ContainsKey("DocumentPoliciesSnapshot"))
			documentsReady = await LazyServiceProvider.LazyGetRequiredService<OnboardingRequirementSnapshotService>()
				.DocumentsReadyAsync(onboardingCase, application);
		else
		{
			var documentStatus = await studentDocumentManager.GetRequiredDocumentsStatusAsync(student.Id);
			var acceptedAdmissionDocumentTypes = await admissionEvidenceReader.GetAcceptedUploadDocumentTypeIdsAsync(student.Id);
			documentsReady = documentStatus.Where(item => item.documentType.IsRequired)
				.All(item => item.uploadedDocument?.ValidatedAt.HasValue == true ||
					acceptedAdmissionDocumentTypes.Contains(item.documentType.Id));
		}
		if (onboardingCase.ExtraProperties.ContainsKey("ReadinessRulesSnapshot"))
			foreach (var step in steps.Where(s => s.Key is StudentOnboardingStepKeys.Identity or StudentOnboardingStepKeys.Family or StudentOnboardingStepKeys.Communication or StudentOnboardingStepKeys.MedicalAndPreviousSchool)) step.SetRequired(false);
		// Admission verifies the applicant, but a returning/reused Student may still have
		// incomplete operational identity. Keep that automatic check mandatory for pending cases.
		if (AutomaticOnboardingReadinessRules.CanAdopt(onboardingCase))
			steps.Single(s => s.Key == StudentOnboardingStepKeys.Identity).SetRequired(true);
        var savedRules = await ReadSavedRulesAsync(onboardingCase);
		if (savedRules.HasValue)
		{
			var rules = savedRules.Value;
			var documentRule = (rules.TryGetProperty("checks", out var checks) && checks.ValueKind == System.Text.Json.JsonValueKind.Array
				? checks.EnumerateArray().AsEnumerable() : [])
				.FirstOrDefault(check => OnboardingRuleConfiguration.Text(check, "key") == "documents");
			var requireDocuments = OnboardingRuleConfiguration.Boolean(rules, "requireDocuments", true) &&
				(documentRule.ValueKind == System.Text.Json.JsonValueKind.Undefined || OnboardingRuleConfiguration.Boolean(documentRule, "required", true));
			steps.Single(s => s.Key == StudentOnboardingStepKeys.Documents).SetRequired(true);
			var allocation = onboardingCase.IdentifierAllocationId.HasValue
				? await allocationRepository.FindAsync(onboardingCase.IdentifierAllocationId.Value) : null;
			var needsApproval = OnboardingRuleConfiguration.Text(rules, "approvalMode") == "always" ||
				OnboardingRuleConfiguration.Text(rules, "approvalMode") == "conditional" && allocation?.IsManual == true &&
				OnboardingRuleConfiguration.Strings(rules, "approvalTriggers").Contains("manual-identifier");
			needsApproval |= OnboardingRuleConfiguration.Text(rules, "approvalMode") == "conditional" &&
				onboardingCase.GetAdmissionRoute() == "Mid-year admission" &&
				OnboardingRuleConfiguration.Strings(rules, "approvalTriggers").Contains("mid-year-admission");
			needsApproval |= OnboardingRuleConfiguration.Text(rules, "approvalMode") == "conditional" &&
				OnboardingRuleConfiguration.Strings(rules, "approvalTriggers").Contains("incomplete-optional-check") &&
				!requireDocuments && !documentsReady;
			var placementChanged = onboardingCase.ExtraProperties.TryGetValue("PlacementChanged", out var changed) &&
				string.Equals(changed?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
			needsApproval |= placementChanged && (OnboardingRuleConfiguration.Text(rules, "approvalMode") == "conditional" && OnboardingRuleConfiguration.Strings(rules, "approvalTriggers").Contains("division-change"));
			var approval = steps.SingleOrDefault(s => s.Key == StudentOnboardingStepKeys.ApprovalReview);
			if (reviewedReturn) needsApproval = false;
			if (approval == null && needsApproval)
			{
				approval = new StudentOnboardingStep(GuidGenerator.Create(), CurrentTenant.Id, onboardingCase.Id,
					StudentOnboardingStepKeys.ApprovalReview, "Onboarding approval", 85, true);
				await stepRepository.InsertAsync(approval, false);
				steps.Add(approval);
			}
			if (approval != null)
			{
				approval.SetRequired(needsApproval);
				if (needsApproval && IsSatisfied(approval.Status) &&
				    (!onboardingCase.ExtraProperties.TryGetValue("ApprovalConfigurationHash", out var hash) || hash?.ToString() != Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(rules.GetRawText())))))
					approval.Reset("Settings changed since approval. Review the current requirements.");
				await stepRepository.UpdateAsync(approval, false);
			}
		}
		// Applies to legacy policies as well: these dependencies require an enrollment first.
		if (reviewedReturn && steps.SingleOrDefault(s => s.Key == StudentOnboardingStepKeys.ApprovalReview) is { } returnApproval)
		{
			returnApproval.SetRequired(false); await stepRepository.UpdateAsync(returnApproval, false);
		}
		var serviceStep = steps.Single(s => s.Key == StudentOnboardingStepKeys.FinanceAccountsServices);
		// Fees remain visible in their own section but do not gate academic activation.
		// Required account/service handoffs are checked independently after enrollment.
		serviceStep.SetRequired(false);
		if (await admissionFeeSelectionReader.IsConfirmedAsync(application)) serviceStep.Complete(null, at,
            application.GetFeeSelection()?.OnboardingConfirmedAt == null ? "Confirmed and fully paid during Admissions." : "Fee structure confirmed. Payment is handled separately by Finance.");
		else serviceStep.Reset("Fees pending. Fee assignment and payment do not block activation.");
		await stepRepository.UpdateAsync(serviceStep, false);
		SetComputedStep(steps, StudentOnboardingStepKeys.Identity,
			AutomaticOnboardingReadinessRules.HasCompleteIdentity(student),
			"Student name, date of birth, and gender are complete.",
			"Complete the Student name, date of birth, and gender.", at);
		SetComputedStep(steps, StudentOnboardingStepKeys.Family,
			student.FamilyDetail != null && (student.FamilyDetail.FatherDetails != null ||
				student.FamilyDetail.MotherDetails != null || student.FamilyDetail.GuardianDetails != null),
			"At least one family or guardian record is available.",
			"Add at least one parent or guardian record.", at);
		SetComputedStep(steps, StudentOnboardingStepKeys.Communication,
			student.ContactDetail != null && !string.IsNullOrWhiteSpace(student.ContactDetail.PrimaryContactNo) &&
			(!string.IsNullOrWhiteSpace(student.ContactDetail.Address1) || student.CommunicationDetail?.LocalAddress != null),
			"Primary contact and address information are available.",
			"Add a primary contact number and local address.", at);
		SetComputedStep(steps, StudentOnboardingStepKeys.Documents, documentsReady,
			"All applicable Offering documents have accepted verification evidence.",
			"Collect and verify each pending document required by this Offering.", at);
		SetComputedStep(steps, StudentOnboardingStepKeys.MedicalAndPreviousSchool,
			student.MedicalRecord != null || student.PreviousSchoolDetail != null,
			"Medical or previous-school information is available.",
			"Add the required medical or previous-school information.", at);

		foreach (var step in steps.Where(step => IsProfileReadinessStep(step.Key)))
			await stepRepository.UpdateAsync(step, false);
	}

	private static void SetComputedStep(IReadOnlyCollection<StudentOnboardingStep> steps, string key,
		bool ready, string readyDetail, string blockedDetail, DateTime at)
	{
		var step = steps.Single(item => item.Key == key);
		if (!step.Required) return;
		if (ready) step.Complete(null, at, readyDetail);
		else step.Block(blockedDetail);
	}

	private static bool IsProfileReadinessStep(string key) => key is
		StudentOnboardingStepKeys.Identity or
		StudentOnboardingStepKeys.Family or
		StudentOnboardingStepKeys.Communication or
		StudentOnboardingStepKeys.Documents or
		StudentOnboardingStepKeys.MedicalAndPreviousSchool;

	private async Task EnsureServiceHandoffsAsync(StudentOnboardingCase onboardingCase)
	{
		var policy = await ResolvePolicyAsync(onboardingCase);
		var rules = await ReadSavedRulesAsync(onboardingCase);
		// Optional services need an explicit family/staff selection. Until that selection is stored,
		// do not fabricate transport, hostel, meal, uniform, device, library, or health requests.
		var definitions = new List<(string Key, bool Required)>();
		if (rules.HasValue ? OnboardingRuleConfiguration.Boolean(rules.Value, "studentAccount") : policy?.RequireStudentAccount == true)
			definitions.Add(("student-account", true));
		if (rules.HasValue ? OnboardingRuleConfiguration.Boolean(rules.Value, "guardianAccount") : policy?.RequireGuardianAccount == true)
			definitions.Add(("guardian-account", true));
		if (!onboardingCase.ExtraProperties.ContainsKey("ReadinessRulesSnapshot") && policy?.RequireServiceConsent == true) definitions.Add(("service-consent", true));
		var existingKeys = (await handoffRepository.GetListAsync(item => item.OnboardingCaseId == onboardingCase.Id))
			.Select(item => item.ServiceKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (var definition in definitions.Where(item => !existingKeys.Contains(item.Key)))
		{
			await handoffRepository.InsertAsync(new StudentOnboardingServiceHandoff(GuidGenerator.Create(),
				CurrentTenant.Id, onboardingCase.Id, definition.Key, definition.Required,
				$"{onboardingCase.Id:N}:{definition.Key}"), false);
		}
	}

	private async Task<StudentOnboardingPolicy?> ResolvePolicyAsync(StudentOnboardingCase onboardingCase)
	{
		var policies = await policyRepository.GetListAsync(item =>
			item.AcademicYearId == onboardingCase.AcademicYearId && item.IsActive);
		return policies
			.Where(item => (item.OfferingId == onboardingCase.OfferingId || !item.OfferingId.HasValue) &&
				(item.StandardId == onboardingCase.IntendedStandardId || !item.StandardId.HasValue))
			.OrderByDescending(item => item.OfferingId == onboardingCase.OfferingId &&
				item.StandardId == onboardingCase.IntendedStandardId)
			.ThenByDescending(item => item.OfferingId == onboardingCase.OfferingId)
			.ThenByDescending(item => item.StandardId == onboardingCase.IntendedStandardId)
			.FirstOrDefault();
	}

	private async Task<StudentOnboardingCaseDto> MapCaseAsync(
		StudentOnboardingCase onboardingCase, bool includeEvents,
		IReadOnlyCollection<StudentOnboardingStep>? loadedSteps = null,
		IReadOnlyDictionary<Guid, OnboardingRuleConfiguration?>? configurations = null,
		OnboardingListReadContext? listReadContext = null, bool useDetailReadContext = false)
	{
		OnboardingRuleConfiguration? accountConfiguration = null;
		if (!onboardingCase.StudentEnrollmentId.HasValue)
			accountConfiguration = configurations != null && configurations.TryGetValue(onboardingCase.AcademicYearId, out var configured)
				? configured : await configurationManager.GetAsync(onboardingCase.AcademicYearId);
		if (loadedSteps == null && await CaptureAutomaticRequirementsAsync(onboardingCase, accountConfiguration))
		{
			var currentSteps = await stepRepository.GetListAsync(step => step.OnboardingCaseId == onboardingCase.Id);
			await RefreshProfileReadinessAsync(onboardingCase, currentSteps, Clock.Now, requirementsCaptured: true);
			await CurrentUnitOfWork!.SaveChangesAsync();
			loadedSteps = currentSteps;
		}
		var application = listReadContext != null ? listReadContext.Applications.GetValueOrDefault(onboardingCase.ApplicationId)
			: await applicationRepository.FindAsync(onboardingCase.ApplicationId);
		var offering = listReadContext != null ? listReadContext.Offerings.GetValueOrDefault(onboardingCase.OfferingId)
			: await offeringRepository.FindAsync(onboardingCase.OfferingId);
		if (!onboardingCase.HasCampusSnapshot) onboardingCase.UseLegacyCampusId(offering?.CampusId);
		var detailReadContext = useDetailReadContext || includeEvents && listReadContext == null
			? await LoadDetailReadContextAsync(onboardingCase) : null;
		var currentEnrollments = listReadContext?.CurrentEnrollments ?? await LoadCurrentEnrollmentReadAsync([onboardingCase]);
		var academicYear = listReadContext == null && detailReadContext == null ? await academicYearRepository.FindAsync(onboardingCase.AcademicYearId) : null;
		var board = listReadContext == null && detailReadContext == null ? await boardRepository.FindAsync(onboardingCase.IntendedBoardId) : null;
		var medium = listReadContext == null && detailReadContext == null ? await mediumRepository.FindAsync(onboardingCase.IntendedMediumId) : null;
		var standard = listReadContext == null && detailReadContext == null ? await standardRepository.FindAsync(onboardingCase.IntendedStandardId) : null;
		var division = listReadContext == null && detailReadContext == null && onboardingCase.DivisionId.HasValue
			? await divisionRepository.FindAsync(onboardingCase.DivisionId.Value)
			: null;
		var student = detailReadContext != null ? detailReadContext.Student : listReadContext != null ? null : includeEvents
			? await studentRepository.GetCredentialsProfileAsync(onboardingCase.StudentId, trackChanges: true)
			: await studentRepository.FindAsync(onboardingCase.StudentId);
		var listStudent = listReadContext?.Students.GetValueOrDefault(onboardingCase.StudentId);
		var listDivision = onboardingCase.DivisionId.HasValue ? listReadContext?.Divisions.GetValueOrDefault(onboardingCase.DivisionId.Value) : null;
		var readDivision = detailReadContext?.Division ?? listDivision;
		// Capture above must still run in its original per-case order. If it changed
		// requirements, loadedSteps contains the freshly refreshed authoritative rows.
		var steps = loadedSteps ?? (listReadContext != null ? listReadContext.Steps[onboardingCase.Id].ToList()
			: await stepRepository.GetListAsync(item => item.OnboardingCaseId == onboardingCase.Id));
		var events = includeEvents
			? await eventRepository.GetListAsync(item => item.OnboardingCaseId == onboardingCase.Id)
			: [];
		var actorNames = listReadContext != null && loadedSteps == null ? listReadContext.ActorNames
			: await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.StudentEnrollments.Admissions.StudentJourneyActorReader>().ReadAsync(events.Select(item => item.CreatorId).Concat(steps.Select(item => item.CompletedByUserId)));
		var feeSelection = application?.GetFeeSelection();
		var feeConfirmed = application != null && await admissionFeeSelectionReader.IsConfirmedAsync(application);
		// Readiness is derived from current evidence even for existing cases, without
		// mutating tracked steps or creating a duplicate confirmation merely on view.
		steps = ProjectFeeReadiness(steps, feeConfirmed);
		var reservedIdentifier = string.IsNullOrWhiteSpace(listStudent?.GrNumber ?? student?.GrNumber) && (listStudent?.GrNo ?? student?.GrNo) == null
			? listReadContext != null ? listReadContext.ReservedIdentifiers.GetValueOrDefault(onboardingCase.Id)
			: await allocationRepository.FindAsync(a => a.OnboardingCaseId == onboardingCase.Id &&
				a.Status == StudentIdentifierAllocationStatus.Reserved)
			: null;
		var handoffs = onboardingCase.StudentEnrollmentId.HasValue
			? (listReadContext != null ? listReadContext.RequiredHandoffs[onboardingCase.Id].ToList()
				: await handoffRepository.GetListAsync(h => h.OnboardingCaseId == onboardingCase.Id && h.Required))
				.Where(handoff => IsApplicableServiceHandoff(onboardingCase, handoff)).ToList()
			: [];
		var requiredHandoffs = onboardingCase.Status != StudentOnboardingStatus.Completed ? handoffs : [];
		var studentAccount = handoffs.Find(h => h.ServiceKey == "student-account");
		var guardianAccount = handoffs.Find(h => h.ServiceKey == "guardian-account");
		var accountPolicy = !onboardingCase.StudentEnrollmentId.HasValue ? await ResolvePolicyAsync(onboardingCase) : null;
		var accountRules = await ReadSavedRulesAsync(onboardingCase,
			!onboardingCase.StudentEnrollmentId.HasValue && configurations == null
				? new Dictionary<Guid, OnboardingRuleConfiguration?> { [onboardingCase.AcademicYearId] = accountConfiguration }
				: configurations);
		var credentialReadiness = await ReadCredentialReadinessAsync(onboardingCase, accountRules, listReadContext: listReadContext);
		var satisfied = steps.Count(step => IsSatisfied(step.Status));
		var primaryBlocker = StudentOnboardingWorkSummary.PrimaryBlocker(steps, requiredHandoffs);
		var progressTotal = steps.Count + requiredHandoffs.Count;
		satisfied += requiredHandoffs.Count(h => h.Status == StudentOnboardingServiceHandoffStatus.Acknowledged);
		return new StudentOnboardingCaseDto
		{
			CapturedStudentFields = includeEvents && student != null
				? AdmissionAdditionalStudentFieldCatalog.ReadStudent(student)
					.Select(field => new CapturedStudentFieldDto
					{
						Key = field.Key, Label = field.Label, Value = field.Value
					}).ToList()
				: [],
			Id = onboardingCase.Id,
			CredentialsPending = credentialReadiness.Pending,
			RequiredCredentialDeliveryConfirmed = credentialReadiness.RequiredDeliveryConfirmed,
			RequiredServiceHandoffs = handoffs.OrderBy(handoff => handoff.ServiceKey).Select(MapHandoff).ToList(),
			PortalAccountOwners = includeEvents && student != null ? MapPortalAccountOwners(student) : null,
			AdmissionRoute = onboardingCase.GetAdmissionRoute(),
			FeeAssignmentConfirmed = feeConfirmed,
			FirstPaymentConfirmed = null,
			FinanceReadinessDetail = feeConfirmed ? "Fee structure confirmed." : "Fees pending. Fee assignment and payment do not block activation.",
			SelectedFeeStructureId = feeSelection?.StructureId,
			FeeStructureConfirmed = feeConfirmed,
			GrNumberLocked = onboardingCase.IsIdentifierLocked("gr") || (listStudent?.IsIdentifierLocked("gr") ?? student?.IsIdentifierLocked("gr")) == true ||
				(listReadContext != null || detailReadContext != null ? readDivision?.IsIdentifierLocked(onboardingCase.AcademicYearId, "gr") == true : division != null && IsIdentifierGroupLocked(division.ExtraProperties, onboardingCase.AcademicYearId, "gr")),
			RollNumberLocked = onboardingCase.IsIdentifierLocked("roll") || (listStudent?.IsRollNumberLocked(onboardingCase.AcademicYearId, onboardingCase.DivisionId) ?? student?.IsRollNumberLocked(onboardingCase.AcademicYearId, onboardingCase.DivisionId)) == true ||
				(listReadContext != null || detailReadContext != null ? readDivision?.IsIdentifierLocked(onboardingCase.AcademicYearId, "roll") == true : division != null && IsIdentifierGroupLocked(division.ExtraProperties, onboardingCase.AcademicYearId, "roll")),
			RollChangeReasonRequired = accountConfiguration?.ResolveRule("rollNumber", onboardingCase, Clock.Now) is { } rollSettings && OnboardingRuleConfiguration.Boolean(rollSettings, "requireChangeReason"),
			RollNumberRuleName = includeEvents && onboardingCase.DivisionId.HasValue && !onboardingCase.RollNumber.HasValue &&
				onboardingCase.Status is not (StudentOnboardingStatus.Completed or StudentOnboardingStatus.Cancelled)
				? StudentOnboardingRollRuleReader.RuleName(StudentOnboardingRollRuleReader.ResolveCaseRule(accountConfiguration, onboardingCase, Clock.Now)) : null,
			GrManualEntryAllowed = accountConfiguration?.AllowsManualGrAssignment(onboardingCase, Clock.Now) ?? true,
			HasDocumentRequirementsSnapshot = onboardingCase.ExtraProperties.ContainsKey("DocumentPoliciesSnapshot"),
			AdmissionConfirmed = application?.Status == AdmissionApplicationStatus.AdmissionFinalized,
			RequirementsNeedReview = false,
			StudentAccountRequired = onboardingCase.StudentEnrollmentId.HasValue ? studentAccount != null
				: accountRules.HasValue ? OnboardingRuleConfiguration.Boolean(accountRules.Value, "studentAccount") : accountPolicy?.RequireStudentAccount == true,
			GuardianAccountRequired = onboardingCase.StudentEnrollmentId.HasValue ? guardianAccount != null
				: accountRules.HasValue ? OnboardingRuleConfiguration.Boolean(accountRules.Value, "guardianAccount") : accountPolicy?.RequireGuardianAccount == true,
			StudentAccountStatus = studentAccount?.Status,
			GuardianAccountStatus = guardianAccount?.Status,
			ConcurrencyStamp = onboardingCase.ConcurrencyStamp,
			ApplicationId = onboardingCase.ApplicationId,
			ApplicationNumber = application?.ApplicationNumber ?? string.Empty,
			ApplicantId = onboardingCase.ApplicantId,
			StudentId = onboardingCase.StudentId,
			StudentName = listStudent != null ? string.Join(" ", new[] { listStudent.FirstName, listStudent.MiddleName, listStudent.LastName }.Where(value => !string.IsNullOrWhiteSpace(value)))
				: student == null ? string.Empty : string.Join(" ", new[] { student.FirstName, student.MiddleName, student.LastName }.Where(value => !string.IsNullOrWhiteSpace(value))),
			OfferingId = onboardingCase.OfferingId,
			OfferingCode = offering?.Code ?? string.Empty,
			CampusId = onboardingCase.GetCampusId(),
			AcademicYearId = onboardingCase.AcademicYearId,
			AcademicYearName = detailReadContext?.YearName ?? listReadContext?.YearNames.GetValueOrDefault(onboardingCase.AcademicYearId) ?? academicYear?.Name ?? string.Empty,
			IntendedBoardId = onboardingCase.IntendedBoardId,
			IntendedBoardName = detailReadContext?.BoardName ?? listReadContext?.BoardNames.GetValueOrDefault(onboardingCase.IntendedBoardId) ?? board?.Type.ToString() ?? string.Empty,
			IntendedMediumId = onboardingCase.IntendedMediumId,
			IntendedMediumName = detailReadContext?.MediumName ?? listReadContext?.MediumNames.GetValueOrDefault(onboardingCase.IntendedMediumId) ?? medium?.Name ?? string.Empty,
			IntendedStageId = onboardingCase.IntendedStageId,
			IntendedStandardId = onboardingCase.IntendedStandardId,
			IntendedStandardName = detailReadContext?.StandardName ?? listReadContext?.StandardNames.GetValueOrDefault(onboardingCase.IntendedStandardId) ?? standard?.Name ?? string.Empty,
			Status = onboardingCase.Status,
			AssignedToUserId = null,
			AssignedToUserName = null,
			DueAt = onboardingCase.DueAt,
			IsHistoricalBackfill = onboardingCase.IsHistoricalBackfill,
			DivisionId = onboardingCase.DivisionId,
			DivisionName = readDivision?.Name ?? division?.Name,
			SeatReservationId = onboardingCase.SeatReservationId,
			GrNumber = listStudent?.GrNumber ?? student?.GrNumber ?? (listStudent?.GrNo ?? student?.GrNo)?.ToString() ?? reservedIdentifier?.Value,
			RollNumber = onboardingCase.RollNumber,
			RollAssignmentMode = listReadContext != null ? listReadContext.RollAssignmentModes[onboardingCase.AcademicYearId]
				: !onboardingCase.StudentEnrollmentId.HasValue ? StudentOnboardingRollRuleReader.AssignmentMode(accountConfiguration)
				: await LazyServiceProvider.LazyGetRequiredService<StudentOnboardingRollRuleReader>().GetAssignmentModeAsync(onboardingCase.AcademicYearId),
			StudentEnrollmentId = onboardingCase.StudentEnrollmentId,
			CurrentEnrollment = currentEnrollments.GetValueOrDefault(onboardingCase.Id),
			StartedAt = onboardingCase.StartedAt,
			ReadyAt = onboardingCase.ReadyAt,
			CompletedAt = onboardingCase.CompletedAt,
			CancelledAt = onboardingCase.CancelledAt,
			CancellationReason = onboardingCase.CancellationReason,
			LastError = onboardingCase.LastError,
			PrimaryBlocker = primaryBlocker,
			ProgressPercent = progressTotal == 0 ? 0 : (int)Math.Round(satisfied * 100d / progressTotal),
			IsOverdue = onboardingCase.Status is not StudentOnboardingStatus.Completed and not StudentOnboardingStatus.Cancelled &&
				DateTime.UtcNow > onboardingCase.DueAt,
			CreationTime = onboardingCase.CreationTime,
			CreatorId = onboardingCase.CreatorId,
			LastModificationTime = onboardingCase.LastModificationTime,
			LastModifierId = onboardingCase.LastModifierId,
			Steps = steps.OrderBy(step => step.DisplayOrder).Select(step => { var dto = MapStep(step); dto.CompletedByName = ShikshaMitra.Students.StudentEnrollments.Admissions.StudentJourneyActorReader.Name(actorNames, step.CompletedByUserId); return dto; }).ToList(),
			Events = events.OrderByDescending(item => item.CreationTime).Select(item => { var dto = MapEvent(item); dto.ActorName = ShikshaMitra.Students.StudentEnrollments.Admissions.StudentJourneyActorMetadata.Name(item.MetadataJson) ?? ShikshaMitra.Students.StudentEnrollments.Admissions.StudentJourneyActorReader.Name(actorNames, item.CreatorId); return dto; }).ToList()
		};
	}

	private static IReadOnlyCollection<StudentOnboardingStep> ProjectFeeReadiness(IReadOnlyCollection<StudentOnboardingStep> steps, bool confirmed) =>
		steps.Select(step =>
		{
			if (step.Key != StudentOnboardingStepKeys.FinanceAccountsServices) return step;
			var status = confirmed ? StudentOnboardingStepStatus.Completed : StudentOnboardingStepStatus.NotRequired;
			if (!step.Required && step.Status == status) return step;
			// Older saved fee gates are projected as optional without rewriting history on GET.
			var projected = new StudentOnboardingStep(step.Id, step.TenantId, step.OnboardingCaseId,
				step.Key, step.Label, step.DisplayOrder, false, status);
			if (!confirmed) projected.Reset("Fees pending. Fee assignment and payment do not block activation.");
			else if (step.CompletedAt.HasValue) projected.Complete(step.CompletedByUserId, step.CompletedAt.Value, step.Detail);
			return projected;
		}).ToList();
	private static StudentOnboardingStepDto MapStep(StudentOnboardingStep step) => new()
	{
		Id = step.Id, Key = step.Key, Label = step.Label, DisplayOrder = step.DisplayOrder,
		Required = step.Required, Status = step.Status, Detail = step.Detail,
		CompletedByUserId = step.CompletedByUserId, CompletedAt = step.CompletedAt, WaiverReason = step.WaiverReason
	};

	private static StudentOnboardingEventDto MapEvent(StudentOnboardingEvent item) => new()
	{
		Id = item.Id, EventType = item.EventType, Description = item.Description,
		MetadataJson = item.MetadataJson, ActorUserId = item.CreatorId, OccurredAt = item.CreationTime
	};

	private static StudentOnboardingPolicyDto MapPolicy(StudentOnboardingPolicy policy) => new()
	{
		Id = policy.Id, ConcurrencyStamp = policy.ConcurrencyStamp, AcademicYearId = policy.AcademicYearId,
		OfferingId = policy.OfferingId, StandardId = policy.StandardId, Name = policy.Name,
		RequireDocuments = policy.RequireDocuments, RequireFamilyDetails = policy.RequireFamilyDetails,
		RequireCommunicationDetails = policy.RequireCommunicationDetails, RequireMedicalDetails = policy.RequireMedicalDetails,
		RequireFeeClearance = policy.RequireFeeClearance, RequireStudentAccount = policy.RequireStudentAccount,
		RequireGuardianAccount = policy.RequireGuardianAccount, RequireServiceConsent = policy.RequireServiceConsent,
		SeatReservationMinutes = policy.SeatReservationMinutes, SlaHours = policy.SlaHours, IsActive = policy.IsActive
	};

	private static StudentOnboardingSettingsDto MapSettings(StudentOnboardingSettings settings) => new()
	{
		Id = settings.Id,
		ConcurrencyStamp = settings.ConcurrencyStamp,
		AcademicYearId = settings.AcademicYearId,
		SchemaVersion = settings.SchemaVersion,
		ConfigurationJson = settings.ConfigurationJson
	};

	private static StudentIdentifierSeriesDto MapSeries(StudentIdentifierSeries series) => new()
	{
		Id = series.Id, ConcurrencyStamp = series.ConcurrencyStamp, AcademicYearId = series.AcademicYearId,
		StandardId = series.StandardId, IdentifierType = series.IdentifierType, Code = series.Code, Name = series.Name,
		Prefix = series.Prefix, Suffix = series.Suffix, Padding = series.Padding, NextSequence = series.NextSequence,
		MaximumSequence = series.MaximumSequence, EffectiveFrom = series.EffectiveFrom, EffectiveUntil = series.EffectiveUntil,
		IsActive = series.IsActive, NextPreview = $"{series.Prefix}{series.NextSequence.ToString().PadLeft(series.Padding, '0')}{series.Suffix}"
	};

	// Keep retired handoffs in persisted history, outside current readiness and operational actions.
	private static bool IsApplicableServiceHandoff(StudentOnboardingCase item, StudentOnboardingServiceHandoff handoff) =>
		handoff.ServiceKey != "finance-first-payment" &&
		!(handoff.Required && handoff.ServiceKey is "student-account" or "guardian-account") &&
		(handoff.ServiceKey != "service-consent" || !item.ExtraProperties.ContainsKey("ReadinessRulesSnapshot"));

	private static StudentOnboardingServiceHandoffDto MapHandoff(StudentOnboardingServiceHandoff handoff) => new()
	{
		Id = handoff.Id, OnboardingCaseId = handoff.OnboardingCaseId, ServiceKey = handoff.ServiceKey,
		Required = handoff.Required, Status = handoff.Status, AttemptCount = handoff.AttemptCount,
		LastAttemptAt = handoff.LastAttemptAt, AcknowledgedAt = handoff.AcknowledgedAt, LastError = handoff.LastError
	};

	private async Task AddEventAsync(Guid caseId, string eventType, string description) =>
		await eventRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.StudentEnrollments.Admissions.StudentJourneyAuditWriter>().CreateOnboardingEvent(caseId, eventType, description), false);

	private async Task<StudentOnboardingCase> GetCaseAsync(Guid id)
	{
		var item = await AsyncExecuter.FirstOrDefaultAsync((await GetScopedCasesAsync()).Where(c => c.Id == id)) ??
			throw new EntityNotFoundException(typeof(StudentOnboardingCase), id);
		if (!item.HasCampusSnapshot)
		{
			var offering = await offeringRepository.FindAsync(item.OfferingId);
			item.UseLegacyCampusId(offering?.CampusId);
		}
		return item;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<IReadOnlyList<StudentOnboardingCampusDto>> GetAvailableCampusesAsync() =>
		(await campusRepository.GetListAsync(c => c.IsActive))
			.OrderBy(c => c.Name).ThenBy(c => c.Code)
			.Select(c => new StudentOnboardingCampusDto { Id = c.Id, Code = c.Code, Name = c.Name })
			.ToList();

	private static bool IsSatisfied(StudentOnboardingStepStatus status) =>
		status is StudentOnboardingStepStatus.Completed or StudentOnboardingStepStatus.Waived or StudentOnboardingStepStatus.NotRequired;

	private static void EnsureConcurrency(StudentOnboardingCase onboardingCase, string? stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp) || !string.Equals(stamp, onboardingCase.ConcurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
	}

	private static void EnsureConcurrency(StudentOnboardingPolicy policy, string? stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp) || !string.Equals(stamp, policy.ConcurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
	}

	private static void EnsureConcurrency(StudentOnboardingSettings settings, string? stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp) ||
		    !string.Equals(stamp, settings.ConcurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
	}
}
