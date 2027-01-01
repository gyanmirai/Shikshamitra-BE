using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.ApplicationManagement)]
[ExposeServices(typeof(ITransportMemberAppService), typeof(ITransportApplicationAppService), typeof(TransportMemberApplicationAppService))]
[RemoteService(false)]
public partial class TransportMemberApplicationAppService(
	IRepository<TransportMember, Guid> memberRepository,
	IRepository<TransportApplication, Guid> applicationRepository,
	IRepository<TransportMemberRouteAssignment, Guid> memberAssignmentRepository,
	IRepository<TransportRoute, Guid> routeRepository,
	IRepository<TransportStop, Guid> stopRepository,
	IRepository<TransportRouteStop, Guid> routeStopRepository,
	IRepository<TransportScheduledTrip, Guid> scheduledTripRepository,
	IRepository<TransportScheduledTripStop, Guid> scheduledTripStopRepository,
	IRepository<TransportRouteAssignment, Guid> routeVehicleAssignmentRepository,
	IRepository<TransportVehicle, Guid> vehicleRepository,
	IStudentRepository studentRepository,
	IRepository<StudentContactDetail, Guid> studentContactDetailRepository,
	TransportAcademicScope academicScope,
	StudentRecordsEnrollmentScopeService enrollmentScope,
	StudentScopeAccessService studentScopeAccessService,
	ITransportSettingsDependencyLock dependencyLock,
	TransportPricingModelReader pricingModel,
	TransportRouteStopPricingReader routeStopPricing,
	IReadOnlyRepository<AcademicYear, Guid> academicYearRepository,
	IBackgroundJobManager backgroundJobs,
	TransportStudentFeeSyncStatusReader financeSync,
	TransportMemberSourceFlags sourceFlags,
	NotificationSchoolTimeZone schoolTimeZone,
	TransportStaffEnrollmentAccess employeeScope,
	TransportRequestStudentIdentityReader studentIdentity,
	TransportSeatingWriter seating,
	TransportSeatingReader seatingReader
) : ApplicationService, ITransportMemberAppService, ITransportApplicationAppService
{
	private static readonly TransportApplicationStatus[] OpenApplicationStatuses =
		[TransportApplicationStatus.Pending, TransportApplicationStatus.Hold];

	public async Task<PagedResultDto<TransportMemberCandidateDto>> GetCandidatesAsync(TransportMemberCandidateListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetCandidatesAsync));

		if (input.MemberType == TransportMemberType.Student)
		{
			var result = await GetStudentCandidatesAsync(input, input.SkipCount, input.NormalizedPageSize);
			await PopulateStudentCandidateIdentityAsync(input.AcademicYearId, result.Rows);
			return new PagedResultDto<TransportMemberCandidateDto>(result.TotalCount, result.Rows);
		}

		if (input.MemberType == TransportMemberType.Employee)
		{
			var result = await GetEmployeeCandidatesAsync(input, input.SkipCount, input.NormalizedPageSize);
			return new PagedResultDto<TransportMemberCandidateDto>(result.TotalCount, result.Rows);
		}

		var combinedTake = input.SkipCount + input.NormalizedPageSize;
		var studentCandidates = await GetStudentCandidatesAsync(input, 0, combinedTake);
		var employeeCandidates = await GetEmployeeCandidatesAsync(input, 0, combinedTake);
		var rows = studentCandidates.Rows
			.Concat(employeeCandidates.Rows)
			.OrderBy(candidate => candidate.Name)
			.Skip(input.SkipCount)
			.Take(input.NormalizedPageSize)
			.ToList();
		await PopulateStudentCandidateIdentityAsync(input.AcademicYearId, rows);

		return new PagedResultDto<TransportMemberCandidateDto>(studentCandidates.TotalCount + employeeCandidates.TotalCount, rows);
	}

	public async Task<PagedResultDto<TransportMemberDto>> GetListAsync(TransportMemberListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetListAsync));

		var query = await memberRepository.GetQueryableAsync();
		query = query.Where(member => member.TenantId == CurrentTenant.Id && member.AcademicYearId == input.AcademicYearId);
		query = await ScopeMembersAsync(query, input.AcademicYearId);

		if (input.MemberType.HasValue)
		{
			query = query.Where(member => member.MemberType == input.MemberType.Value);
		}

		if (input.MemberStatus.HasValue)
		{
			query = query.Where(member => member.Status == input.MemberStatus.Value);
		}

		if (input.RouteId.HasValue)
		{
			query = query.Where(member => member.CurrentRouteId == input.RouteId.Value);
		}

		if (input.StopId.HasValue)
		{
			query = query.Where(member => member.CurrentStopId == input.StopId.Value);
		}

		var search = NormalizeSearch(input.Search);
		if (!string.IsNullOrWhiteSpace(search))
		{
			query = query.Where(member =>
				member.DisplayName.ToLower().Contains(search) ||
				(member.MemberCode != null && member.MemberCode.ToLower().Contains(search)) ||
				(member.Role != null && member.Role.ToLower().Contains(search)) ||
				(member.ClassName != null && member.ClassName.ToLower().Contains(search)) ||
				(member.DivisionName != null && member.DivisionName.ToLower().Contains(search)) ||
				(member.PhoneNo != null && member.PhoneNo.ToLower().Contains(search)));
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query
			.OrderBy(member => member.DisplayName)
			.ThenBy(member => member.Id)
			.Skip(input.SkipCount)
			.Take(input.NormalizedPageSize));

		return new PagedResultDto<TransportMemberDto>(
			totalCount,
			await MapMembersAsync(rows));
	}

	async Task<TransportMemberDto> ITransportMemberAppService.GetAsync(Guid memberId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(ITransportMemberAppService.GetAsync));
		var member = await GetMemberForYearAsync(memberId, academicYearId);
		return (await MapMembersAsync([member])).Single();
	}

	public async Task<PagedResultDto<TransportMemberRouteAssignmentDto>> GetAssignmentsAsync(Guid memberId, TransportMemberAssignmentListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetAssignmentsAsync));
		await GetMemberForYearAsync(memberId, input.AcademicYearId);

		var query = await memberAssignmentRepository.GetQueryableAsync();
		query = query.Where(assignment =>
			assignment.AcademicYearId == input.AcademicYearId &&
			assignment.MemberId == memberId);

		var totalCount = await AsyncExecuter.CountAsync(query);
		var assignments = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(assignment => assignment.EffectiveFrom)
				.Skip(input.SkipCount)
				.Take(input.NormalizedPageSize));

		return new PagedResultDto<TransportMemberRouteAssignmentDto>(
			totalCount,
			await MapMemberAssignmentsAsync(assignments));
	}

	public async Task<TransportMemberDto> ChangeStatusAsync(Guid memberId, Guid academicYearId, ChangeTransportMemberStatusDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(ChangeStatusAsync));
		await dependencyLock.AcquireAsync();
		var member = await GetMemberForYearAsync(memberId, academicYearId);
		EnsureNoScheduledCancellation(member);
		var previousStatus = member.Status;
		var effectiveDate = input.EffectiveDate ?? Clock.Now;
		if (member.MemberType == TransportMemberType.Student)
		{
			var latest = await GetLatestMemberAssignmentAsync(member.Id, academicYearId);
			if (input.Status == TransportMemberStatus.Inactive && member.Status == TransportMemberStatus.Active && latest != null &&
				(latest.IsCurrent || latest.GetDiscontinuation() != null || latest.EffectiveTo?.Date >= Clock.Now.Date) ||
				input.Status == TransportMemberStatus.Active && latest?.GetDiscontinuation() != null)
				throw new BusinessException(TransportErrorCodes.DiscontinuationRequired);
		}

		if (input.Status == TransportMemberStatus.Inactive)
		{
			await CloseCurrentMemberAssignmentAsync(member.Id, academicYearId, effectiveDate, input.Remarks);
			member.Deactivate(effectiveDate, input.Remarks);
			var otherActiveMembership = await memberRepository.AnyAsync(other => other.TenantId == member.TenantId &&
				other.Id != member.Id && other.MemberType == member.MemberType && other.Status == TransportMemberStatus.Active &&
				(member.MemberType == TransportMemberType.Student ? other.StudentId == member.StudentId : other.EmployeeId == member.EmployeeId));
			await sourceFlags.SetAsync(member.MemberType, member.SourceId, otherActiveMembership);
		}
		else
		{
			var snapshot = await GetSourceSnapshotAsync(academicYearId, member.MemberType, member.StudentId, member.EmployeeId);
			var hasAnotherActiveMembership = await memberRepository.AnyAsync(other => other.AcademicYearId == academicYearId &&
				other.TenantId == member.TenantId && other.Id != member.Id && other.MemberType == member.MemberType &&
				other.Status == TransportMemberStatus.Active &&
				(member.MemberType == TransportMemberType.Student ? other.StudentId == member.StudentId : other.EmployeeId == member.EmployeeId));
			if (hasAnotherActiveMembership)
				throw new BusinessException(TransportErrorCodes.MemberAlreadyExists).WithData("SourceId", member.SourceId);

			var latestAssignment = await GetLatestMemberAssignmentAsync(member.Id, academicYearId);
			if (latestAssignment == null)
			{
				throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid)
					.WithData("MemberId", member.Id);
			}

			var validation = await ValidateRouteStopAssignmentAsync(
				academicYearId,
				latestAssignment.RouteId,
				latestAssignment.StopId,
				member.Id);
			if (member.Status != TransportMemberStatus.Active || member.CurrentRouteId != validation.Route.Id || member.CurrentStopId != validation.Stop.Id)
			{
				var fareDate = input.EffectiveDate.HasValue
					? DateOnly.FromDateTime(effectiveDate)
					: await pricingModel.GetSchoolDateAsync(effectiveDate);
				var fare = await ResolveFareAsync(academicYearId, validation.Route.Id, validation.Stop.Id, fareDate);
				var assignment = new TransportMemberRouteAssignment(
					GuidGenerator.Create(),
					CurrentTenant.Id,
					snapshot.AcademicMediumId,
					member.Id,
					validation.Route.Id,
					validation.Stop.Id,
					null,
					effectiveDate,
					fare?.Amount,
					input.Remarks);
				assignment.SetAcademicYear(academicYearId);
				if (fare != null)
					assignment.RecordPricingVersion(fare.Version.Id, fare.Version.FeePeriod, fare.StopPriceVersionId);
				await memberAssignmentRepository.InsertAsync(assignment, autoSave: false);
			}

			member.Activate(
				validation.Route.Id,
				validation.Stop.Id,
				effectiveDate,
				input.Remarks);
			await sourceFlags.SetAsync(member.MemberType, member.SourceId, true);
		}

		await memberRepository.UpdateAsync(member, autoSave: true);
		if (member.Status != previousStatus)
			await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureMembershipAsync(member);
		return (await MapMembersAsync([member])).Single();
	}

	public async Task<TransportApplicationListResultDto> GetListAsync(TransportApplicationListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetListAsync));

		var query = await applicationRepository.GetQueryableAsync();
		query = query.Where(application => application.TenantId == CurrentTenant.Id && application.AcademicYearId == input.AcademicYearId);
		query = await ScopeApplicationsAsync(query, input.AcademicYearId);

		if (input.MemberType.HasValue)
		{
			query = query.Where(application => application.MemberType == input.MemberType.Value);
		}

		if (input.ApplicationType.HasValue)
		{
			query = query.Where(application => application.ApplicationType == input.ApplicationType.Value);
		}

		var search = NormalizeSearch(input.Search);
		if (!string.IsNullOrWhiteSpace(search))
		{
			query = query.Where(application =>
				application.ApplicantName.ToLower().Contains(search) ||
				(application.ApplicantCode != null && application.ApplicantCode.ToLower().Contains(search)) ||
				(application.ApplicantRole != null && application.ApplicantRole.ToLower().Contains(search)) ||
				(application.ApplicantClassName != null && application.ApplicantClassName.ToLower().Contains(search)) ||
				(application.ApplicantDivisionName != null && application.ApplicantDivisionName.ToLower().Contains(search)) ||
				(application.ApplicantPhoneNo != null && application.ApplicantPhoneNo.ToLower().Contains(search)) ||
				(application.AreaLocality != null && application.AreaLocality.ToLower().Contains(search)) ||
				(application.Landmark != null && application.Landmark.ToLower().Contains(search)));
		}

		var statusCounts = (await AsyncExecuter.ToListAsync(query
			.GroupBy(application => application.Status)
			.Select(group => new { Status = group.Key, Count = group.LongCount() })))
			.ToDictionary(group => (int)group.Status, group => group.Count);
		var totalCount = statusCounts.Values.Sum();
		if (input.ApplicationStatus.HasValue)
		{
			totalCount = statusCounts.GetValueOrDefault((int)input.ApplicationStatus.Value);
			query = query.Where(application => application.Status == input.ApplicationStatus.Value);
		}

		var rows = await AsyncExecuter.ToListAsync(query
			.OrderByDescending(application => application.CreationTime)
			.ThenBy(application => application.Id)
			.Skip(input.SkipCount)
			.Take(input.NormalizedPageSize));

		return new TransportApplicationListResultDto
		{
			TotalCount = totalCount,
			Items = await MapApplicationsAsync(rows),
			StatusCounts = statusCounts,
		};
	}

	async Task<TransportApplicationDto> ITransportApplicationAppService.GetAsync(Guid applicationId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(ITransportApplicationAppService.GetAsync));
		var application = await GetApplicationForYearAsync(applicationId, academicYearId);
		return (await MapApplicationsAsync([application])).Single();
	}

	public async Task<TransportApplicationDto> CreateAsync(Guid academicYearId, CreateUpdateTransportApplicationDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(CreateAsync));
		NormalizeInput(input);
		await dependencyLock.AcquireAsync();

		TransportMember? existingMember = null;
		if (input.ApplicationType is TransportApplicationType.StopChange or TransportApplicationType.RouteTransfer)
		{
			existingMember = await ResolveExistingMemberForStopChangeAsync(academicYearId, input);
			input.MemberType = existingMember.MemberType;
			input.MemberId = existingMember.Id;
			input.StudentId = existingMember.StudentId;
			input.EmployeeId = existingMember.EmployeeId;
		}

		var snapshot = await GetSourceSnapshotAsync(academicYearId, input.MemberType, input.StudentId, input.EmployeeId);
		await EnsureApplicationCanBeCreatedAsync(academicYearId, input, snapshot.SourceId, existingMember?.Id);
		var estimate = await ValidateRequestPreferencesAsync(academicYearId, input);
		if (input.ApplicationType == TransportApplicationType.RouteTransfer)
			await ValidateTransferRequestAsync(academicYearId, existingMember!, input, estimate);

		var application = await InsertRequestAsync(academicYearId, input, snapshot, estimate);
		return (await MapApplicationsAsync([application])).Single();
	}

	private async Task<TransportApplication> InsertRequestAsync(Guid academicYearId, CreateUpdateTransportApplicationDto input,
		MemberSourceSnapshot snapshot, decimal? estimate, string? familySource = null, MobileTransportRequestInput? familyRequest = null)
	{
		var application = new TransportApplication(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			snapshot.AcademicMediumId,
			input.ApplicationType,
			input.MemberType,
			input.MemberId,
			input.StudentId,
			input.EmployeeId,
			input.RequestedStopId,
			input.PickupType,
			input.Landmark,
			input.AreaLocality,
			input.AddressLine1,
			input.Description,
			snapshot.Name,
			snapshot.MemberCode,
			snapshot.Role,
			snapshot.ClassName,
			snapshot.DivisionName,
			snapshot.PhoneNo,
			snapshot.PhotoUrl);
		application.SetAcademicYear(academicYearId);

		RecordRequestPreferences(application, input, estimate);
		if (familyRequest != null && familySource != null)
		{
			application.RecordFamilyRequest(familySource, familyRequest.ClientRequestKey,
				familyRequest.PickupLocation, familyRequest.DropLocation,
				estimate.HasValue ? (await pricingModel.ResolveAsync(academicYearId, familyRequest.RequestedStartDate))?.FeePeriod : null);
			application.SetProperty("FamilyRequestActorId", CurrentUser.Id!.Value.ToString("D"));
			application.SetProperty("FamilyOriginalService", familyRequest.Service);
			application.SetProperty("FamilyOriginalStartDate", familyRequest.RequestedStartDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
			application.SetProperty("FamilyOriginalNotes", familyRequest.Notes?.Trim() ?? string.Empty);
			if (estimate.HasValue) application.SetProperty("FamilyOriginalEstimatedFee", estimate.Value);
			if (familyRequest.PreferredRouteId is { } preferredId)
			{
				var preferred = await routeRepository.FindAsync(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == academicYearId && row.Id == preferredId);
				if (preferred != null) application.SetProperty("FamilyOriginalPreferredRouteName", preferred.RouteName);
			}
			var requestedIds = new[] { application.RequestedPickupStopId, application.RequestedDropStopId }.OfType<Guid>().Distinct().ToArray();
			if (requestedIds.Length != 0)
			{
				var names = (await stopRepository.GetListAsync(stop => stop.TenantId == CurrentTenant.Id &&
					stop.AcademicYearId == academicYearId && Enumerable.Contains(requestedIds, stop.Id))).ToDictionary(stop => stop.Id, stop => stop.StopName);
				if (application.RequestedPickupStopId is { } pickup && names.TryGetValue(pickup, out var pickupName))
					application.SetProperty("FamilyOriginalPickupStopName", pickupName);
				if (application.RequestedDropStopId is { } drop && names.TryGetValue(drop, out var dropName))
					application.SetProperty("FamilyOriginalDropStopName", dropName);
			}
		}
		await applicationRepository.InsertAsync(application, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>()
			.CaptureAsync(TransportNotificationEventKeys.ReviewRequested, application.Id);
		await LazyServiceProvider.LazyGetRequiredService<TransportRequestNotificationCapture>().CaptureAsync(application);
		return application;
	}

	public async Task<TransportApplicationDto> UpdateAsync(Guid applicationId, Guid academicYearId, CreateUpdateTransportApplicationDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(UpdateAsync));
		NormalizeInput(input);
		await dependencyLock.AcquireAsync();

		var application = await GetApplicationForYearAsync(applicationId, academicYearId);
		EnsureApplicationEditable(application);

		input.ApplicationType = application.ApplicationType;
		TransportMember? transferMember = null;
		if (application.ApplicationType is TransportApplicationType.StopChange or TransportApplicationType.RouteTransfer &&
			application.MemberId.HasValue)
		{
			var member = await GetMemberForYearAsync(application.MemberId.Value, academicYearId);
			transferMember = member;
			input.MemberType = member.MemberType;
			input.StudentId = member.StudentId;
			input.EmployeeId = member.EmployeeId;
			input.MemberId = member.Id;
		}

		var snapshot = await GetSourceSnapshotAsync(academicYearId, application.MemberType, application.StudentId, application.EmployeeId);
		var estimate = await ValidateRequestPreferencesAsync(academicYearId, input);
		if (application.ApplicationType == TransportApplicationType.RouteTransfer)
		{
			if (application.GetTransferSourceAssignmentId() != input.TransferSourceAssignmentId || transferMember == null)
				throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
			await ValidateTransferRequestAsync(academicYearId, transferMember, input, estimate);
		}

		application.UpdateRequest(input.RequestedStopId, input.PickupType, input.Landmark, input.AreaLocality, input.AddressLine1, input.Description);
		RecordRequestPreferences(application, input, estimate);
		application.UpdateApplicantSnapshot(
			snapshot.Name,
			snapshot.MemberCode,
			snapshot.Role,
			snapshot.ClassName,
			snapshot.DivisionName,
			snapshot.PhoneNo,
			snapshot.PhotoUrl);

		await applicationRepository.UpdateAsync(application, autoSave: true);
		return (await MapApplicationsAsync([application])).Single();
	}

	public async Task<List<TransportSuggestedRouteDto>> GetRouteOptionsAsync(TransportApplicationRouteOptionsRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetRouteOptionsAsync));
		return await ReadRouteOptionsAsync(input);
	}

	private async Task<List<TransportSuggestedRouteDto>> ReadRouteOptionsAsync(TransportApplicationRouteOptionsRequestDto input)
	{
		var selection = new RequestStopSelection(input.PickupStopId, input.DropStopId);
		var ids = selection.StopIds();
		if (ids.Length == 0 || !selection.IsAllowedBy(input.PickupType))
			return [];

		var routeQuery = await routeRepository.GetQueryableAsync();
		var linkQuery = await routeStopRepository.GetQueryableAsync();
		var stopQuery = await stopRepository.GetQueryableAsync();
		var routes = await AsyncExecuter.ToListAsync(routeQuery.Where(route =>
			route.AcademicYearId == input.AcademicYearId && route.Status == TransportRecordStatus.Active &&
			!route.IsPlanningDraft &&
			(from link in linkQuery
			 join stop in stopQuery on link.StopId equals stop.Id
			 where link.RouteId == route.Id && stop.AcademicYearId == input.AcademicYearId &&
				stop.Status == TransportRecordStatus.Active && Enumerable.Contains(ids, stop.Id)
			 select stop.Id).Distinct().Count() == ids.Length)
			.OrderBy(route => route.RouteName)
			.ThenBy(route => route.RouteCode));

		var schedules = await GetPublishedScheduleStopsAsync(input.AcademicYearId, routes.Select(route => route.Id).ToArray());
		var schedulesByRoute = schedules.ToLookup(schedule => schedule.RouteId);
		var options = routes.Select(route =>
		{
			var (canAssign, coverage) = GetScheduleMatch(route, selection, schedulesByRoute[route.Id]);
			return new TransportSuggestedRouteDto
			{
				RouteId = route.Id,
				RouteName = route.RouteName,
				RouteCode = route.RouteCode,
				StartPoint = route.StartPoint,
				EndPoint = route.EndPoint,
				Status = route.Status.ToString(),
				CanAssign = canAssign,
				ServiceCoverage = coverage
			};
		}).Where(option => option.CanAssign == true || input.IncludeLinkedRoutes)
			.OrderByDescending(option => option.CanAssign).ToList();
		var eligibleOptions = options.Where(option => option.CanAssign == true).ToList();
		var routeIds = eligibleOptions.Select(option => option.RouteId).ToList();
		if (routeIds.Count == 0)
			return options;

		var date = input.EffectiveDate ?? await pricingModel.GetSchoolDateAsync(Clock.Now);
		var capacities = await GetRouteCapacityRowsAsync(routeIds, input.AcademicYearId, reserveFrom: ToTimestamp(date));
		var stopsByRoute = await GetRouteStopsForRoutesAsync(routeIds, input.AcademicYearId);
		var yearId = input.AcademicYearId;
		var version = await pricingModel.ResolveAsync(yearId, date);
		var fareAmounts = await GetRouteFareAmountsAsync(yearId, routeIds, ids, date, version);

		foreach (var option in eligibleOptions)
		{
			var routeId = option.RouteId;
			var capacity = IncludeScheduleCapacity(capacities[routeId], routeId, selection, schedulesByRoute[routeId]);
			option.Capacity = capacity.Capacity;
			option.OccupiedSeats = capacity.OccupiedSeats;
			option.RemainingSeats = Math.Max(0, capacity.Capacity - capacity.OccupiedSeats);
			if (selection.Pickup.HasValue)
			{
				var pickup = IncludeScheduleCapacity(capacities[routeId], routeId, new(selection.Pickup, null), schedulesByRoute[routeId]);
				option.PickupRemainingSeats = Math.Max(0, pickup.Capacity - pickup.OccupiedSeats);
			}
			if (selection.Drop.HasValue)
			{
				var drop = IncludeScheduleCapacity(capacities[routeId], routeId, new(null, selection.Drop), schedulesByRoute[routeId]);
				option.DropRemainingSeats = Math.Max(0, drop.Capacity - drop.OccupiedSeats);
			}
			option.EstimatedFeeAmount = fareAmounts[routeId];
			option.FeePeriod = version?.FeePeriod;
			option.PricingModel = version?.Model;
			option.Stops = stopsByRoute.GetValueOrDefault(routeId) ?? [];
		}
		return options;
	}

	private async Task<decimal?> ValidateRequestPreferencesAsync(Guid academicYearId, CreateUpdateTransportApplicationDto input)
	{
		if (input.RequestedLatitude.HasValue != input.RequestedLongitude.HasValue ||
			input.RequestedLatitude is < -90 or > 90 || input.RequestedLongitude is < -180 or > 180)
			throw new BusinessException(TransportErrorCodes.ApplicationLocationInvalid);
		if (input.InitialStatus is not (null or TransportApplicationStatus.Pending or TransportApplicationStatus.Hold))
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		if (input.InitialStatus == TransportApplicationStatus.Hold)
			EnsureHoldReason(input.Remarks);

		var selection = new RequestStopSelection(input.RequestedPickupStopId, input.RequestedDropStopId);
		if (!selection.IsAllowedBy(input.PickupType))
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid);
		if (selection.Representative is null && input.RequestedStopId is { } oldStop)
			await GetActiveStopForYearAsync(oldStop, academicYearId);
		if (input.RequestedStartDate.HasValue)
		{
			await EnsureApplicationDateAsync(academicYearId, input.RequestedStartDate.Value);
		}
		if (input.PreferredRouteId is not { } routeId)
		{
			foreach (var id in selection.StopIds())
				await GetActiveStopForYearAsync(id, academicYearId);
			return null;
		}

		selection.EnsureComplete(input.PickupType);
		await ValidateRouteStopSelectionAsync(academicYearId, routeId, selection, null, reserveFrom: null);
		var fareDate = input.RequestedStartDate ?? await pricingModel.GetSchoolDateAsync(Clock.Now);
		return (await ResolveFareAsync(academicYearId, routeId, selection, fareDate))?.Amount;
	}

	private void RecordRequestPreferences(TransportApplication application, CreateUpdateTransportApplicationDto input, decimal? estimate)
	{
		application.SetRequestPreferences(input.PreferredRouteId, input.RequestedPickupStopId, input.RequestedDropStopId,
			input.RequestedStartDate, input.RequestedLatitude, input.RequestedLongitude, input.RequestedGooglePlaceId, estimate);
		if (application.ApplicationType == TransportApplicationType.RouteTransfer)
			application.RecordTransferConfirmation(input.TransferSourceAssignmentId!.Value, input.ParentConfirmationMethod,
				input.ParentConfirmationMethod == null ? null : input.TransferConfirmedFeePeriod);
		if (input.InitialStatus == TransportApplicationStatus.Hold)
			application.ChangeStatus(TransportApplicationStatus.Hold, CurrentUser.Id, input.Remarks);
	}

	public async Task<List<TransportSuggestedRouteDto>> GetSuggestedRoutesAsync(Guid applicationId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetSuggestedRoutesAsync));
		var application = await GetApplicationForYearAsync(applicationId, academicYearId);
		if (application.RequestedPickupStopId.HasValue || application.RequestedDropStopId.HasValue)
		{
			return await GetRouteOptionsAsync(new TransportApplicationRouteOptionsRequestDto
			{
				AcademicYearId = academicYearId,
				PickupType = application.PickupType,
				PickupStopId = application.RequestedPickupStopId,
				DropStopId = application.RequestedDropStopId,
				EffectiveDate = application.RequestedStartDate
			});
		}

		var routeQuery = await routeRepository.GetQueryableAsync();
		var routeStopQuery = await routeStopRepository.GetQueryableAsync();
		var stopQuery = await stopRepository.GetQueryableAsync();

		var rows = await AsyncExecuter.ToListAsync(
			from route in routeQuery
			join routeStop in routeStopQuery on route.Id equals routeStop.RouteId
			join stop in stopQuery on routeStop.StopId equals stop.Id
			where route.AcademicYearId == academicYearId &&
				route.Status == TransportRecordStatus.Active &&
				stop.AcademicYearId == academicYearId &&
				stop.Status == TransportRecordStatus.Active &&
				(!application.RequestedStopId.HasValue || routeStop.StopId == application.RequestedStopId.Value)
			select route);

		var routeIds = rows.Select(route => route.Id).Distinct().ToList();
		var routes = await routeRepository.GetListAsync(route => routeIds.Contains(route.Id));
		var routeStops = await GetRouteStopsForRoutesAsync(routeIds, academicYearId);
		var capacities = await GetRouteCapacityRowsAsync(routeIds, academicYearId);

		return routes
			.OrderBy(route => route.RouteName)
			.Select(route =>
			{
				capacities.TryGetValue(route.Id, out var capacity);
				capacity ??= new RouteCapacityRow(0, 0);
				routeStops.TryGetValue(route.Id, out var stops);
				return new TransportSuggestedRouteDto
				{
					RouteId = route.Id,
					RouteName = route.RouteName,
					RouteCode = route.RouteCode,
					StartPoint = route.StartPoint,
					EndPoint = route.EndPoint,
					Capacity = capacity.Capacity,
					OccupiedSeats = capacity.OccupiedSeats,
					RemainingSeats = capacity.Capacity > 0 ? Math.Max(capacity.Capacity - capacity.OccupiedSeats, 0) : 0,
					Status = route.Status.ToString(),
					Stops = stops ?? new List<TransportRouteStopDto>()
				};
			})
			.ToList();
	}

	public async Task<TransportApplicationDto> AssignRouteStopAsync(Guid applicationId, Guid academicYearId, AssignTransportApplicationRouteStopDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(AssignRouteStopAsync));
		await dependencyLock.AcquireAsync();
		var application = await GetApplicationForYearAsync(applicationId, academicYearId);
		EnsureApplicationEditable(application);

		if (application.ApplicationType == TransportApplicationType.RouteTransfer)
			throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
		var existingMemberId = application.ApplicationType == TransportApplicationType.StopChange ? application.MemberId : null;
		await ValidateRouteStopAssignmentAsync(academicYearId, input.RouteId, input.StopId, existingMemberId);
		var currentAssignment = existingMemberId.HasValue
			? await GetLatestMemberAssignmentAsync(existingMemberId.Value, academicYearId)
			: null;
		var amount = currentAssignment is { IsCurrent: true }
			&& currentAssignment.RouteId == input.RouteId && currentAssignment.StopId == input.StopId
				? currentAssignment.FeeAmountSnapshot
				: null;
		if (!amount.HasValue)
		{
			var today = await pricingModel.GetSchoolDateAsync(Clock.Now);
			amount = (await ResolveFareAsync(academicYearId, input.RouteId, input.StopId, today))?.Amount;
		}
		application.AssignRouteStop(input.RouteId, input.StopId, amount);

		await applicationRepository.UpdateAsync(application, autoSave: true);
		return (await MapApplicationsAsync([application])).Single();
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportApplicationDto> ChangeStatusAsync(Guid applicationId, Guid academicYearId, ChangeTransportApplicationStatusDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(ChangeStatusAsync));
		await dependencyLock.AcquireAsync();
		var application = await GetApplicationForYearAsync(applicationId, academicYearId);

		if (application.ApplicationType == TransportApplicationType.RouteTransfer)
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add);

		if (application.Status == TransportApplicationStatus.Approved && input.Status == TransportApplicationStatus.Approved &&
			(!input.RouteId.HasValue || input.RouteId == application.AssignedRouteId) &&
			(!input.PickupStopId.HasValue || input.PickupStopId == application.AssignedPickupStopId) &&
			(!input.DropStopId.HasValue || input.DropStopId == application.AssignedDropStopId) &&
			(!input.EffectiveDate.HasValue || DateOnly.FromDateTime(input.EffectiveDate.Value) == application.EffectiveStartDate))
		{
			await seating.VerifyApprovalRetryAsync(application.ApprovedAssignmentId, input.SeatSelections);
			return (await MapApplicationsAsync([application])).Single();
		}

		EnsureApplicationEditable(application);
		var previousStatus = application.Status;
		var previousRemarks = application.StatusRemarks;
		switch (input.Status)
		{
			case TransportApplicationStatus.Approved:
				await ApproveApplicationAsync(application, input);
				break;
			case TransportApplicationStatus.Hold:
				EnsureHoldReason(input.Remarks);
				application.ChangeStatus(input.Status, CurrentUser.Id, input.Remarks);
				break;
			case TransportApplicationStatus.Rejected:
			case TransportApplicationStatus.Cancelled:
				application.ChangeStatus(input.Status, CurrentUser.Id, input.Remarks);
				break;
			default:
				throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus)
					.WithData("Status", input.Status.ToString());
		}

		await applicationRepository.UpdateAsync(application, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportRequestNotificationCapture>().CaptureAsync(application);
		if (application.StudentId.HasValue && CurrentUser.Id.HasValue &&
			(previousStatus != application.Status || previousRemarks != application.StatusRemarks))
			await LazyServiceProvider.LazyGetRequiredService<TransportRequestDiscussionAppService>().AddDecisionAsync(
				new RequestSubject(application.Id, application.StudentId.Value, academicYearId, application.AcademicMediumId,
					false, CurrentUser.Id), $"Request status: {application.Status}.");
		return (await MapApplicationsAsync([application])).Single();
	}

	public async Task<TransportApplicationDto> RetryFinanceAsync(Guid applicationId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(RetryFinanceAsync));
		await dependencyLock.AcquireAsync();
		var application = await GetApplicationForYearAsync(applicationId, academicYearId);
		if (application.Status != TransportApplicationStatus.Approved || !application.StudentId.HasValue ||
			application.ApprovedAssignmentId is not { } assignmentId)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);

		var assignment = await memberAssignmentRepository.GetAsync(assignmentId);
		if (assignment.AcademicYearId != academicYearId || assignment.MemberId != application.MemberId ||
			(!assignment.IsCurrent && (!assignment.FeeAmountSnapshot.HasValue || assignment.EffectiveTo <= assignment.EffectiveFrom)))
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);

		var yearId = academicYearId;
		if (!assignment.FeeAmountSnapshot.HasValue)
		{
			var today = await pricingModel.GetSchoolDateAsync(Clock.Now);
			var date = DateOnly.FromDateTime(assignment.EffectiveFrom);
			if (date <= today)
				date = today.AddDays(1);
			var selection = assignment.PickupStopId.HasValue || assignment.DropStopId.HasValue
				? new RequestStopSelection(assignment.PickupStopId, assignment.DropStopId)
				: RequestStopSelection.FromLegacy(assignment.StopId, application.PickupType);

			var fare = await ResolveFareAsync(yearId, assignment.RouteId, selection, date);
			if (fare != null)
			{
				assignment.ResolvePendingFare(fare.Amount, ToTimestamp(date), application.Id);
				assignment.RecordPricingVersion(fare.Version.Id, fare.Version.FeePeriod, fare.StopPriceVersionId, fare.SecondStopPriceVersionId);
				application.RecordFeeEstimate(fare.Amount);
				await memberAssignmentRepository.UpdateAsync(assignment, autoSave: false);
				await applicationRepository.UpdateAsync(application, autoSave: true);
				await QueueStudentFeeAsync(application, assignment, yearId, date, fare.Version.FeePeriod);
			}
		}
		else
		{
			var statuses = await financeSync.GetAsync([assignment.Id]);
			var period = assignment.GetProperty<string>("PricingFeePeriod");
			if (period != null && statuses.TryGetValue(assignment.Id, out var status) && status.State == "ActionRequired")
			{
				var sourceId = assignment.GetProperty<Guid?>("FareResolutionApplicationId") ?? assignment.ApplicationId;
				if (sourceId is { } ownerId)
				{
					var owner = ownerId == application.Id ? application : await GetApplicationForYearAsync(ownerId, academicYearId);
					var date = DateOnly.FromDateTime(assignment.FareEffectiveFrom ?? assignment.EffectiveFrom);
					await QueueStudentFeeAsync(owner, assignment, yearId, date, period);
				}
			}
		}

		return (await MapApplicationsAsync([application])).Single();
	}

	private async Task ApproveApplicationAsync(TransportApplication application, ChangeTransportApplicationStatusDto input)
	{
		var yearScopeId = application.AcademicYearId ?? throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		var snapshot = await GetSourceSnapshotAsync(yearScopeId, application.MemberType, application.StudentId, application.EmployeeId);
		var routeId = input.RouteId ?? application.PreferredRouteId ?? application.AssignedRouteId;
		if (!routeId.HasValue)
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid).WithData("ApplicationId", application.Id);

		var legacy = !input.RouteId.HasValue && !input.PickupStopId.HasValue && !input.DropStopId.HasValue &&
			!application.PreferredRouteId.HasValue && !application.RequestedPickupStopId.HasValue &&
			!application.RequestedDropStopId.HasValue && application.AssignedStopId.HasValue;
		var selection = legacy
			? RequestStopSelection.FromLegacy(application.AssignedStopId, application.PickupType)
			: new RequestStopSelection(input.PickupStopId ?? application.RequestedPickupStopId,
				input.DropStopId ?? application.RequestedDropStopId);
		if (selection.Representative is not { } stopId)
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid).WithData("ApplicationId", application.Id);

		var member = await FindMemberBySourceAsync(yearScopeId, application.MemberType, application.SourceId);
		if (application.ApplicationType == TransportApplicationType.NewEnrollment && member is { Status: TransportMemberStatus.Active })
			throw new BusinessException(TransportErrorCodes.MemberAlreadyExists).WithData("SourceId", application.SourceId);
		if (application.ApplicationType is TransportApplicationType.StopChange or TransportApplicationType.RouteTransfer)
		{
			member = application.MemberId.HasValue ? await GetMemberForYearAsync(application.MemberId.Value, yearScopeId) : member;
			if (member == null || member.Status != TransportMemberStatus.Active)
				throw new BusinessException(TransportErrorCodes.MemberNotFound).WithData("SourceId", application.SourceId);
		}
		if (member != null) EnsureNoScheduledCancellation(member);

		var yearId = yearScopeId;
		var schoolToday = await pricingModel.GetSchoolDateAsync(Clock.Now);
		var date = input.EffectiveDate is { } suppliedDate
			? DateOnly.FromDateTime(suppliedDate)
			: application.RequestedStartDate ?? schoolToday;
		if (date < application.RequestedStartDate)
			throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		if (!legacy || input.EffectiveDate.HasValue || application.RequestedStartDate.HasValue)
			await EnsureApplicationDateAsync(yearId, date);

		if (legacy)
			await ValidateRouteStopAssignmentAsync(yearScopeId, routeId.Value, stopId, member?.Id);
		else
		{
			selection.EnsureComplete(application.PickupType);
			await ValidateRouteStopSelectionAsync(yearScopeId, routeId.Value, selection, member?.Id, ToTimestamp(date));
		}

		var prior = member == null ? null : await GetLatestMemberAssignmentAsync(member.Id, yearScopeId);
		if (application.ApplicationType is TransportApplicationType.StopChange or TransportApplicationType.RouteTransfer &&
			prior?.GetDiscontinuation() != null)
			throw new BusinessException(TransportErrorCodes.DiscontinuationChanged);
		if (application.ApplicationType == TransportApplicationType.RouteTransfer)
		{
			if (application.GetParentConfirmationMethod() == null)
				throw new BusinessException(TransportErrorCodes.ApplicationTransferConfirmationRequired);
			if (member == null || prior == null || !prior.IsCurrent || prior.Id != application.GetTransferSourceAssignmentId() ||
				prior.EffectiveFrom > ToTimestamp(schoolToday) || prior.RouteId == routeId ||
				routeId != application.PreferredRouteId || date != application.RequestedStartDate || date < schoolToday ||
				selection != new RequestStopSelection(application.RequestedPickupStopId, application.RequestedDropStopId))
				throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
			var original = await GetAssignmentSelectionAsync(prior);
			if (original.Pickup.HasValue != selection.Pickup.HasValue || original.Drop.HasValue != selection.Drop.HasValue)
				throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
			if (input.SeatSelections is { Count: > 0 } &&
				input.SeatSelections.Count != (selection.Pickup.HasValue && selection.Drop.HasValue ? 2 : 1))
				throw new BusinessException(TransportErrorCodes.SeatAllocationInvalid);
			await EnsureTransferDestinationAsync(yearId, routeId.Value, selection, date, true);
		}
		if (prior is { IsCurrent: true } && date < DateOnly.FromDateTime(prior.EffectiveFrom))
			throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		if (input.SeatSelections is { Count: > 0 })
		{
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add);
			if (date < schoolToday) throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		}
		var effectiveDate = ToTimestamp(date);
		if (member != null && application.ApplicationType == TransportApplicationType.StopChange &&
			prior is { IsCurrent: true } && prior.RouteId == routeId && prior.StopId == stopId &&
			(prior.PickupStopId.HasValue || prior.DropStopId.HasValue
				? selection == new RequestStopSelection(prior.PickupStopId, prior.DropStopId)
				: selection.StopIds().Length == 1))
		{
			var seatPlan = await seating.PrepareApprovalAsync(yearScopeId, routeId.Value, prior.Id, prior.Id,
				selection.Pickup, selection.Drop, application.StudentId.HasValue, effectiveDate, input.SeatSelections);
			var fareStart = date;
			if (!prior.FeeAmountSnapshot.HasValue)
			{
				var earliest = DateOnly.FromDateTime(prior.EffectiveFrom);
				if (earliest < schoolToday.AddDays(1))
					earliest = schoolToday.AddDays(1);
				fareStart = input.EffectiveDate.HasValue ? date : date > earliest ? date : earliest;
				var pendingFare = await ResolveFareAsync(yearId, routeId.Value, selection, fareStart);
				if (pendingFare != null)
				{
					if (fareStart < earliest)
						throw new BusinessException(TransportErrorCodes.ApplicationFareDateInvalid);
					prior.ResolvePendingFare(pendingFare.Amount, ToTimestamp(fareStart), application.Id);
					prior.RecordPricingVersion(pendingFare.Version.Id, pendingFare.Version.FeePeriod,
						pendingFare.StopPriceVersionId, pendingFare.SecondStopPriceVersionId);
					await memberAssignmentRepository.UpdateAsync(prior, autoSave: false);
					await QueueStudentFeeAsync(application, prior, yearId, fareStart, pendingFare.Version.FeePeriod);
				}
			}

			application.LinkMember(member.Id);
			application.RecordApproval(routeId.Value, selection.Pickup, selection.Drop, prior.FeeAmountSnapshot,
				fareStart, prior.Id, CurrentUser.Id, input.Remarks);
			await seating.CommitAsync(seatPlan, effectiveDate);
			return;
		}

		var priorAssignmentId = prior is { IsCurrent: true } ? prior.Id : (Guid?)null;
		var assignmentId = GuidGenerator.Create();
		var seatPlanForNewAssignment = await seating.PrepareApprovalAsync(yearScopeId, routeId.Value, assignmentId,
			priorAssignmentId, selection.Pickup, selection.Drop, application.StudentId.HasValue, effectiveDate, input.SeatSelections);
		var fare = await ResolveFareAsync(yearId, routeId.Value, selection, date);
		var reactivatingDiscontinuedMember = member?.Status == TransportMemberStatus.Inactive && prior?.GetDiscontinuation() != null;
		if (application.ApplicationType == TransportApplicationType.RouteTransfer &&
			(application.EstimatedFeeAmount != fare?.Amount ||
			 application.GetTransferConfirmedFeePeriod() != (await pricingModel.ResolveAsync(yearId, date))?.FeePeriod))
			throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
		if (member == null)
		{
			member = new TransportMember(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				snapshot.AcademicMediumId,
				application.MemberType,
				application.StudentId,
				application.EmployeeId,
				snapshot.Name,
				snapshot.MemberCode,
				snapshot.Role,
				snapshot.ClassName,
				snapshot.DivisionName,
				snapshot.PhoneNo,
				snapshot.PhotoUrl,
				input.Remarks);
			member.SetAcademicYear(yearScopeId);
			await memberRepository.InsertAsync(member, autoSave: false);
		}
		else
		{
			member.UpdateSnapshot(snapshot.Name, snapshot.MemberCode, snapshot.Role, snapshot.ClassName, snapshot.DivisionName, snapshot.PhoneNo, snapshot.PhotoUrl);
			await CloseCurrentMemberAssignmentAsync(member.Id, yearScopeId, effectiveDate, input.Remarks ?? "Transport reassigned");
		}

		if (date <= schoolToday)
			member.Activate(routeId.Value, stopId, effectiveDate, input.Remarks);
		await memberRepository.UpdateAsync(member, autoSave: false);

		var assignment = new TransportMemberRouteAssignment(
			assignmentId, CurrentTenant.Id, snapshot.AcademicMediumId, member.Id, routeId.Value, stopId,
			application.Id, effectiveDate, fare?.Amount, input.Remarks);
		assignment.SetAcademicYear(yearScopeId);
		assignment.RecordServiceStops(selection.Pickup, selection.Drop, priorAssignmentId);
		if (fare != null)
			assignment.RecordPricingVersion(fare.Version.Id, fare.Version.FeePeriod, fare.StopPriceVersionId, fare.SecondStopPriceVersionId);

		await memberAssignmentRepository.InsertAsync(assignment, autoSave: false);
		await seating.CommitAsync(seatPlanForNewAssignment, effectiveDate);
		if (date <= schoolToday)
		{
			await sourceFlags.SetAsync(member.MemberType, member.SourceId, true);
			if (reactivatingDiscontinuedMember)
				await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureMembershipAsync(member);
		}
		else
		{
			var localStart = date.ToDateTime(TimeOnly.MinValue);
			var utcStart = TimeZoneInfo.ConvertTimeToUtc(localStart, await schoolTimeZone.GetAsync());
			var delay = utcStart - Clock.Now.ToUniversalTime();
			await backgroundJobs.EnqueueAsync(new TransportAssignmentActivationArgs(CurrentTenant.Id, assignment.Id),
				delay: delay > TimeSpan.Zero ? delay : null);
		}
		application.LinkMember(member.Id);
		application.RecordApproval(routeId.Value, selection.Pickup, selection.Drop, fare?.Amount, date, assignment.Id,
			CurrentUser.Id, input.Remarks);
		if (fare != null)
			await QueueStudentFeeAsync(application, assignment, yearId, date, fare.Version.FeePeriod);
	}

	private async Task QueueStudentFeeAsync(TransportApplication application, TransportMemberRouteAssignment assignment,
		Guid academicYearId, DateOnly fareDate, string feePeriod)
	{
		if (application.StudentId is not { } studentId || !assignment.FeeAmountSnapshot.HasValue)
			return;

		await backgroundJobs.EnqueueAsync(new TransportStudentFeeRequestedV1(
			CurrentTenant.Id, academicYearId, studentId, application.Id, assignment.Id, fareDate,
			assignment.PriorAssignmentId, assignment.FeeAmountSnapshot, feePeriod));
	}

	private async Task EnsureApplicationDateAsync(Guid yearId, DateOnly date)
	{
		var year = await academicYearRepository.FindAsync(yearId);
		if (year == null || !TransportPricingModelReader.CoversDate(year, date))
			throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
	}

	private static DateTime ToTimestamp(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

	private static void EnsureHoldReason(string? remarks)
	{
		if (string.IsNullOrWhiteSpace(remarks) || remarks.Trim().Length > 500)
			throw new BusinessException(TransportErrorCodes.ApplicationHoldReasonRequired);
	}

	private Task<ResolvedFare?> ResolveFareAsync(Guid academicYearId, Guid routeId, Guid stopId, DateOnly effectiveDate) =>
		ResolveFareAsync(academicYearId, routeId, new RequestStopSelection(stopId, null), effectiveDate);

	private async Task<ResolvedFare?> ResolveFareAsync(Guid yearId, Guid routeId, RequestStopSelection selection, DateOnly effectiveDate)
	{
		var version = await pricingModel.ResolveAsync(yearId, effectiveDate);
		var stopIds = selection.StopIds();
		var (prices, distances) = await GetFareInputsAsync(yearId, [routeId], stopIds, effectiveDate, version);
		return CalculateFare(routeId, stopIds, version, prices, distances);
	}

	private async Task<Dictionary<Guid, decimal?>> GetRouteFareAmountsAsync(Guid academicYearId, List<Guid> routeIds,
		Guid[] stopIds, DateOnly date, TransportPricingVersionDto? version)
	{
		var (prices, distances) = await GetFareInputsAsync(academicYearId, routeIds.ToArray(), stopIds, date, version);
		return routeIds.ToDictionary(routeId => routeId, routeId => CalculateFare(routeId, stopIds, version, prices, distances)?.Amount);
	}

	private async Task<(Dictionary<(Guid, Guid), TransportRouteStopPrice>? Prices, Dictionary<(Guid, Guid), decimal>? Distances)>
		GetFareInputsAsync(Guid academicYearId, Guid[] routeIds, Guid[] stopIds, DateOnly date, TransportPricingVersionDto? version)
	{
		return version?.Model switch
		{
			nameof(TransportPricingModelType.StopBased) =>
				(await routeStopPricing.GetPricesForRoutesAsync(academicYearId, routeIds, stopIds, date), null),
			nameof(TransportPricingModelType.DistanceBased) =>
				(null, await routeStopPricing.GetDistancesForRoutesAsync(academicYearId, routeIds, stopIds)),
			_ => (null, null)
		};
	}

	private static ResolvedFare? CalculateFare(Guid routeId, Guid[] ids, TransportPricingVersionDto? version,
		Dictionary<(Guid, Guid), TransportRouteStopPrice>? prices, Dictionary<(Guid, Guid), decimal>? distances)
	{
		if (version?.Model == nameof(TransportPricingModelType.SchoolFixed) && version.Amount is { } fixedAmount)
			return new ResolvedFare(fixedAmount, version);
		if (version == null || ids.Length == 0)
			return null;
		if (prices != null)
		{
			var rows = ids.Select(stopId => prices.GetValueOrDefault((routeId, stopId))).ToArray();
			if (rows.Any(row => row?.Amount == null))
				return null;
			var amount = decimal.Round(rows.Average(row => row!.Amount!.Value), 2, MidpointRounding.AwayFromZero);
			return new ResolvedFare(amount, version, rows[0]!.Id, rows.Length == 2 ? rows[1]!.Id : null);
		}

		if (distances != null && version.RatePerKm is { } rate && ids.All(stopId => distances.ContainsKey((routeId, stopId))))
		{
			var meanDistance = ids.Average(stopId => distances[(routeId, stopId)]);
			return new ResolvedFare(decimal.Round(rate * meanDistance, 2, MidpointRounding.AwayFromZero), version);
		}

		return null;
	}

	private sealed record ResolvedFare(decimal Amount, TransportPricingVersionDto Version,
		Guid? StopPriceVersionId = null, Guid? SecondStopPriceVersionId = null);

	private async Task<TransportMember> ResolveExistingMemberForStopChangeAsync(Guid academicYearId, CreateUpdateTransportApplicationDto input)
	{
		TransportMember? member = null;
		if (input.MemberId.HasValue)
		{
			member = await GetMemberForYearAsync(input.MemberId.Value, academicYearId);
		}
		else
		{
			var sourceId = input.MemberType == TransportMemberType.Student ? input.StudentId : input.EmployeeId;
			if (sourceId.HasValue)
			{
				await GetSourceSnapshotAsync(academicYearId, input.MemberType, input.StudentId, input.EmployeeId);
				member = await FindMemberBySourceAsync(academicYearId, input.MemberType, sourceId.Value);
			}
		}

		if (member == null || member.Status != TransportMemberStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.MemberNotFound);
		}
		if ((await GetLatestMemberAssignmentAsync(member.Id, academicYearId))?.GetDiscontinuation() != null)
			throw new BusinessException(TransportErrorCodes.DiscontinuationChanged);

		return member;
	}

	public async Task<TransportRouteTransferContextDto> GetTransferContextAsync(Guid memberId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetTransferContextAsync));
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add);
		var member = await GetMemberForYearAsync(memberId, academicYearId);
		var today = await pricingModel.GetSchoolDateAsync(Clock.Now);
		var timestamp = ToTimestamp(today);
		var assignments = await memberAssignmentRepository.GetQueryableAsync();
		var source = await AsyncExecuter.FirstOrDefaultAsync(assignments.Where(row =>
			row.MemberId == memberId && row.AcademicYearId == academicYearId &&
			row.EffectiveFrom <= timestamp && (row.EffectiveTo == null || row.EffectiveTo > timestamp))
			.OrderByDescending(row => row.EffectiveFrom));
		if (member.MemberType != TransportMemberType.Student || member.Status != TransportMemberStatus.Active || source == null)
			throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
		var selection = await GetAssignmentSelectionAsync(source);
		var service = selection.Pickup.HasValue && selection.Drop.HasValue ? "Both" : selection.Drop.HasValue ? "Drop" : "Pickup";
		var route = await routeRepository.GetAsync(source.RouteId);
		var currentStopIds = selection.StopIds();
		var names = (await stopRepository.GetListAsync(stop => stop.AcademicYearId == academicYearId &&
			Enumerable.Contains(currentStopIds, stop.Id))).ToDictionary(stop => stop.Id, stop => stop.StopName);
		var currentSeats = new List<TransportTransferSeatDto>();
		if (route.Status == TransportRecordStatus.Active && !route.IsPlanningDraft)
		{
			var workspace = await seatingReader.LoadAsync(academicYearId, source.RouteId, timestamp);
			var rider = workspace.Riders.FirstOrDefault(row => row.Assignment.Id == source.Id);
			if (rider != null)
			{
				foreach (var timing in TransportSeatingReader.EligibleTimings(workspace, rider))
				{
					if (timing.Trip.Direction == "Pickup" && !selection.Pickup.HasValue ||
						timing.Trip.Direction == "Drop" && !selection.Drop.HasValue) continue;
					var seat = workspace.Occupied.FirstOrDefault(row => row.AssignmentId == source.Id &&
						row.ScheduledTripId == timing.Trip.Id);
					currentSeats.Add(new(timing.Trip.Direction, timing.Vehicle?.RegistrationNo, seat?.Row, seat?.Position,
						timing.Layout?.Definition));
				}
			}
		}
		var destinations = await GetTransferRoutesAsync(academicYearId, source.RouteId, selection);
		var latest = await GetLatestMemberAssignmentAsync(memberId, academicYearId);
		return new(source.Id, service, today, route.RouteName,
			selection.Pickup is Guid pickup ? names.GetValueOrDefault(pickup) : null,
			selection.Drop is Guid drop ? names.GetValueOrDefault(drop) : null,
			source.FeeAmountSnapshot, source.GetProperty<string>("PricingFeePeriod"), currentSeats, destinations,
			latest?.Id != source.Id || !source.IsCurrent ? "A future transport change is already scheduled." : null);
	}

	private async Task<RequestStopSelection> GetAssignmentSelectionAsync(TransportMemberRouteAssignment assignment)
	{
		if (assignment.PickupStopId.HasValue || assignment.DropStopId.HasValue)
			return new(assignment.PickupStopId, assignment.DropStopId);
		var application = assignment.ApplicationId.HasValue ? await applicationRepository.FindAsync(assignment.ApplicationId.Value) : null;
		return RequestStopSelection.FromLegacy(assignment.StopId, application?.PickupType);
	}

	private async Task<List<TransportTransferRouteDto>> GetTransferRoutesAsync(Guid yearId, Guid sourceRouteId, RequestStopSelection service)
	{
		var routes = await routeRepository.GetQueryableAsync();
		var trips = await scheduledTripRepository.GetQueryableAsync();
		var tripStops = await scheduledTripStopRepository.GetQueryableAsync();
		var links = await routeStopRepository.GetQueryableAsync();
		var stops = await stopRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(from route in routes
			join trip in trips on route.Id equals trip.RouteId
			join tripStop in tripStops on trip.Id equals tripStop.ScheduledTripId
			join stop in stops on tripStop.StopId equals stop.Id
			where route.AcademicYearId == yearId && route.Id != sourceRouteId && route.Status == TransportRecordStatus.Active &&
				!route.IsPlanningDraft && trip.AcademicYearId == yearId && trip.PublishedAt != null && !trip.NeedsReview &&
				stop.AcademicYearId == yearId && stop.Status == TransportRecordStatus.Active &&
				links.Any(link => link.RouteId == route.Id && link.StopId == stop.Id)
			select new { RouteId = route.Id, route.RouteName, trip.Direction, StopId = stop.Id, stop.StopName });
		return rows.GroupBy(row => new { row.RouteId, row.RouteName }).Select(group =>
			new TransportTransferRouteDto(group.Key.RouteId, group.Key.RouteName,
				group.Where(row => row.Direction == "Pickup").Select(row => new TransportTransferStopDto(row.StopId, row.StopName))
					.Distinct().OrderBy(row => row.StopName).ToArray(),
				group.Where(row => row.Direction == "Drop").Select(row => new TransportTransferStopDto(row.StopId, row.StopName))
					.Distinct().OrderBy(row => row.StopName).ToArray()))
			.Where(route => (!service.Pickup.HasValue || route.PickupStops.Count > 0) &&
				(!service.Drop.HasValue || route.DropStops.Count > 0))
			.OrderBy(route => route.RouteName).ToList();
	}

	private async Task ValidateTransferRequestAsync(Guid yearId, TransportMember member, CreateUpdateTransportApplicationDto input, decimal? estimate)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add);
		var today = await pricingModel.GetSchoolDateAsync(Clock.Now);
		var source = await GetLatestMemberAssignmentAsync(member.Id, yearId);
		if (member.MemberType != TransportMemberType.Student || member.Status != TransportMemberStatus.Active ||
			source == null || !source.IsCurrent || source.Id != input.TransferSourceAssignmentId ||
			source.EffectiveFrom > ToTimestamp(today) || input.PreferredRouteId == source.RouteId ||
			input.PreferredRouteId == null || input.RequestedStartDate == null || input.RequestedStartDate < today ||
			string.IsNullOrWhiteSpace(input.Description) || input.Description.Length > 500)
			throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
		var original = await GetAssignmentSelectionAsync(source);
		var selection = new RequestStopSelection(input.RequestedPickupStopId, input.RequestedDropStopId);
		if (original.Pickup.HasValue != selection.Pickup.HasValue || original.Drop.HasValue != selection.Drop.HasValue)
			throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
		await EnsureTransferDestinationAsync(yearId, input.PreferredRouteId.Value, selection, input.RequestedStartDate.Value, false);
		if (input.ParentConfirmationMethod != null)
		{
			if (input.ParentConfirmationMethod is not ("Phone" or "WhatsApp" or "InPerson"))
				throw new BusinessException(TransportErrorCodes.ApplicationTransferConfirmationRequired);
			var pricing = await pricingModel.ResolveAsync(yearId, input.RequestedStartDate.Value);
			if (estimate != input.TransferConfirmedFareAmount || pricing?.FeePeriod != input.TransferConfirmedFeePeriod)
				throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
		}
	}

	private async Task EnsureTransferDestinationAsync(Guid yearId, Guid routeId, RequestStopSelection selection, DateOnly date, bool approving)
	{
		var trips = await scheduledTripRepository.GetQueryableAsync();
		var stops = await scheduledTripStopRepository.GetQueryableAsync();
		var timings = await AsyncExecuter.ToListAsync(from trip in trips
			join stop in stops on trip.Id equals stop.ScheduledTripId
			where trip.AcademicYearId == yearId && trip.RouteId == routeId && trip.PublishedAt != null && !trip.NeedsReview &&
				(trip.Direction == "Pickup" && selection.Pickup == stop.StopId || trip.Direction == "Drop" && selection.Drop == stop.StopId)
			select new PublishedScheduleStop(trip.RouteId, trip.Direction, stop.StopId, trip.SeatCapacity));
		if (selection.Pickup.HasValue && !timings.Any(row => row.Direction == "Pickup") ||
			selection.Drop.HasValue && !timings.Any(row => row.Direction == "Drop"))
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid);
		if (!approving) return;
		var capacity = IncludeScheduleCapacity(await GetRouteCapacityAsync(routeId, yearId, null, ToTimestamp(date)), routeId, selection, timings);
		if (capacity.Capacity <= capacity.OccupiedSeats)
			throw new BusinessException(TransportErrorCodes.ApplicationCapacityExceeded);
	}

	private async Task EnsureApplicationCanBeCreatedAsync(
		Guid academicYearId,
		CreateUpdateTransportApplicationDto input,
		Guid sourceId,
		Guid? existingMemberId,
		bool family = false)
	{
		var existingMember = existingMemberId.HasValue
			? await memberRepository.FindAsync(existingMemberId.Value)
			: await FindMemberBySourceAsync(academicYearId, input.MemberType, sourceId);
		if (input.ApplicationType == TransportApplicationType.NewEnrollment && existingMember is { Status: TransportMemberStatus.Active, MemberType: TransportMemberType.Student })
		{
			var latest = await GetLatestMemberAssignmentAsync(existingMember.Id, academicYearId);
			if (latest?.GetDiscontinuation() != null)
				existingMember = await LazyServiceProvider.LazyGetRequiredService<TransportDiscontinuationFinalizer>()
					.FinalizeAsync(latest, await pricingModel.GetSchoolDateAsync(Clock.Now));
		}

		if (input.ApplicationType == TransportApplicationType.NewEnrollment &&
			existingMember is { Status: TransportMemberStatus.Active })
		{
			throw new BusinessException(TransportErrorCodes.MemberAlreadyExists)
				.WithData("SourceId", sourceId);
		}
		if (existingMember != null) EnsureNoScheduledCancellation(existingMember);

		var query = await applicationRepository.GetQueryableAsync();
		var hasOpenApplication = await AsyncExecuter.AnyAsync(query.Where(application =>
			application.AcademicYearId == academicYearId &&
			application.MemberType == input.MemberType &&
			(application.ApplicationType == input.ApplicationType ||
			 input.ApplicationType != TransportApplicationType.NewEnrollment && application.ApplicationType != TransportApplicationType.NewEnrollment) &&
			OpenApplicationStatuses.Contains(application.Status) &&
			(input.MemberType == TransportMemberType.Student
				? application.StudentId == sourceId
				: application.EmployeeId == sourceId)));

		if (hasOpenApplication)
		{
			throw new BusinessException(TransportErrorCodes.ApplicationDuplicate)
				.WithData("SourceId", sourceId);
		}
	}

	private static void EnsureNoScheduledCancellation(TransportMember member)
	{
		if (member.GetProperty<DateTime?>("TransportCancellationEndDate").HasValue)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus)
				.WithData("Reason", "Transport service is scheduled to end.");
	}

	private async Task<RouteStopValidation> ValidateRouteStopAssignmentAsync(
		Guid academicYearId,
		Guid routeId,
		Guid stopId,
		Guid? excludingMemberId)
	{
		var route = await GetActiveRouteForYearAsync(routeId, academicYearId);
		var stop = await GetActiveStopForYearAsync(stopId, academicYearId);
		var routeStop = await routeStopRepository.FirstOrDefaultAsync(row => row.RouteId == routeId && row.StopId == stopId);
		if (routeStop == null)
		{
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid)
				.WithData("RouteId", routeId)
				.WithData("StopId", stopId);
		}

		var capacity = await GetRouteCapacityAsync(routeId, academicYearId, excludingMemberId);
		if (capacity.Capacity > 0 && capacity.OccupiedSeats >= capacity.Capacity)
		{
			throw new BusinessException(TransportErrorCodes.ApplicationCapacityExceeded)
				.WithData("RouteId", routeId)
				.WithData("Capacity", capacity.Capacity);
		}

		return new RouteStopValidation(route, stop);
	}

	private async Task ValidateRouteStopSelectionAsync(Guid yearScopeId, Guid routeId, RequestStopSelection selection,
		Guid? excludingMemberId, DateTime? reserveFrom)
	{
		var route = await GetActiveRouteForYearAsync(routeId, yearScopeId);
		var ids = selection.StopIds();
		var links = await routeStopRepository.GetQueryableAsync();
		var stops = await stopRepository.GetQueryableAsync();
		var activeCount = await AsyncExecuter.CountAsync(
			(from link in links
			 join stop in stops on link.StopId equals stop.Id
			 where link.RouteId == routeId && stop.AcademicYearId == yearScopeId &&
				stop.Status == TransportRecordStatus.Active && Enumerable.Contains(ids, stop.Id)
			 select stop.Id).Distinct());
		if (route.IsPlanningDraft || activeCount != ids.Length)
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid).WithData("RouteId", routeId);
		var schedules = await GetPublishedScheduleStopsAsync(yearScopeId, [routeId]);
		if (!GetScheduleMatch(route, selection, schedules).CanAssign)
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid).WithData("RouteId", routeId);
		if (!reserveFrom.HasValue)
			return;

		var capacity = IncludeScheduleCapacity(await GetRouteCapacityAsync(routeId, yearScopeId, excludingMemberId, reserveFrom),
			routeId, selection, schedules);
		if (capacity.Capacity > 0 && capacity.OccupiedSeats >= capacity.Capacity)
			throw new BusinessException(TransportErrorCodes.ApplicationCapacityExceeded)
				.WithData("RouteId", routeId).WithData("Capacity", capacity.Capacity);
	}

	private async Task<List<PublishedScheduleStop>> GetPublishedScheduleStopsAsync(Guid yearScopeId, Guid[] routeIds)
	{
		if (routeIds.Length == 0)
			return [];
		var trips = await scheduledTripRepository.GetQueryableAsync();
		var stops = await scheduledTripStopRepository.GetQueryableAsync();
		return await AsyncExecuter.ToListAsync(
			from trip in trips
			join stop in stops on trip.Id equals stop.ScheduledTripId
			where trip.AcademicYearId == yearScopeId && trip.PublishedAt != null &&
				Enumerable.Contains(routeIds, trip.RouteId)
			select new PublishedScheduleStop(trip.RouteId, trip.Direction, stop.StopId, trip.SeatCapacity));
	}

	private static (bool CanAssign, string? ServiceCoverage) GetScheduleMatch(TransportRoute route,
		RequestStopSelection selection, IEnumerable<PublishedScheduleStop> schedules)
	{
		if (!schedules.Any())
			return (!route.IsManagedByPlanner && selection.StopIds().Length == 1, null);

		var pickupStop = selection.Pickup ?? selection.Drop;
		var dropStop = selection.Drop ?? selection.Pickup;
		var pickup = schedules.Any(schedule => schedule.Direction == "Pickup" && schedule.StopId == pickupStop);
		var drop = schedules.Any(schedule => schedule.Direction == "Drop" && schedule.StopId == dropStop);
		var canAssign = (!selection.Pickup.HasValue || pickup) && (!selection.Drop.HasValue || drop);
		var coverage = pickup && drop ? "Both" : pickup ? "Pickup" : drop ? "Drop" : null;
		return (canAssign, coverage);
	}

	private static RouteCapacityRow IncludeScheduleCapacity(RouteCapacityRow capacity, Guid routeId,
		RequestStopSelection selection, IEnumerable<PublishedScheduleStop> schedules)
	{
		return schedules.Where(schedule => schedule.RouteId == routeId &&
				(schedule.Direction == "Pickup" && schedule.StopId == selection.Pickup ||
				 schedule.Direction == "Drop" && schedule.StopId == selection.Drop))
			.Select(schedule =>
			{
				var tripCapacity = schedule.Capacity.GetValueOrDefault();
				if (tripCapacity <= 0 || capacity.Capacity > 0 && capacity.Capacity < tripCapacity)
					tripCapacity = capacity.Capacity;
				var tripOccupied = schedule.Direction == "Pickup" ? capacity.PickupOccupiedSeats : capacity.DropOccupiedSeats;
				return new RouteCapacityRow(tripCapacity, tripOccupied);
			})
			.Where(trip => trip.Capacity > 0)
			.OrderBy(trip => trip.Capacity - trip.OccupiedSeats)
			.ThenBy(trip => trip.Capacity)
			.FirstOrDefault() ?? capacity;
	}

	private sealed record PublishedScheduleStop(Guid RouteId, string Direction, Guid StopId, int? Capacity);

	private sealed record RequestStopSelection(Guid? Pickup, Guid? Drop)
	{
		public Guid? Representative => Pickup ?? Drop;

		public Guid[] StopIds() => Pickup == Drop
			? Pickup is { } same ? [same] : []
			: Pickup is { } pickup && Drop is { } drop ? [pickup, drop] : [Representative!.Value];

		public bool IsAllowedBy(string? service)
		{
			var (pickup, drop) = Directions(service);
			return (pickup || !Pickup.HasValue) && (drop || !Drop.HasValue);
		}

		public void EnsureComplete(string? service)
		{
			var (pickup, drop) = Directions(service);
			if (pickup != Pickup.HasValue || drop != Drop.HasValue)
				throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid);
		}

		public static RequestStopSelection FromLegacy(Guid? stop, string? service)
		{
			var (pickup, drop) = Directions(service);
			return new RequestStopSelection(pickup ? stop : null, drop ? stop : null);
		}

		private static (bool Pickup, bool Drop) Directions(string? service) => service?.Trim().ToLowerInvariant() switch
		{
			"drop" or "drop only" or "droponly" or "drop-off" => (false, true),
			"both" or "pickup & drop" or "pickup and drop" or "pickupanddrop" or "pickup/drop" => (true, true),
			_ => (true, false)
		};
	}

	private async Task<TransportRoute> GetActiveRouteForYearAsync(Guid routeId, Guid academicYearId)
	{
		var route = await routeRepository.FindAsync(routeId);
		if (route == null || route.AcademicYearId != academicYearId || route.Status != TransportRecordStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid)
				.WithData("RouteId", routeId);
		}

		return route;
	}

	private async Task<TransportStop> GetActiveStopForYearAsync(Guid stopId, Guid academicYearId)
	{
		var stop = await stopRepository.FindAsync(stopId);
		if (stop == null || stop.AcademicYearId != academicYearId || stop.Status != TransportRecordStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid)
				.WithData("StopId", stopId);
		}

		return stop;
	}

	private async Task<TransportMember> GetMemberForYearAsync(Guid memberId, Guid academicYearId)
	{
		var query = await ScopeMembersAsync((await memberRepository.GetQueryableAsync()).Where(member =>
			member.Id == memberId && member.TenantId == CurrentTenant.Id && member.AcademicYearId == academicYearId), academicYearId);
		return await AsyncExecuter.FirstOrDefaultAsync(query) ?? throw new EntityNotFoundException(typeof(TransportMember), memberId);
	}

	private async Task<TransportApplication> GetApplicationForYearAsync(Guid applicationId, Guid academicYearId)
	{
		var query = await ScopeApplicationsAsync((await applicationRepository.GetQueryableAsync()).Where(application =>
			application.Id == applicationId && application.TenantId == CurrentTenant.Id && application.AcademicYearId == academicYearId), academicYearId);
		return await AsyncExecuter.FirstOrDefaultAsync(query) ?? throw new EntityNotFoundException(typeof(TransportApplication), applicationId);
	}

	private async Task<TransportMember?> FindMemberBySourceAsync(Guid academicYearId, TransportMemberType memberType, Guid sourceId)
	{
		var selected = await FindMemberBySourceCoreAsync(academicYearId, memberType, sourceId);
		return selected == null ? null : await GetMemberForYearAsync(selected.Id, academicYearId);
	}

	private async Task<TransportMember?> FindMemberBySourceCoreAsync(Guid academicYearId, TransportMemberType memberType, Guid sourceId)
	{
		var query = (await memberRepository.GetQueryableAsync()).Where(member => member.TenantId == CurrentTenant.Id &&
			member.AcademicYearId == academicYearId && member.MemberType == memberType &&
			(memberType == TransportMemberType.Student ? member.StudentId == sourceId : member.EmployeeId == sourceId));
		var matches = await AsyncExecuter.ToListAsync(query.OrderByDescending(member => member.Status == TransportMemberStatus.Active)
			.ThenByDescending(member => member.EffectiveFrom).ThenByDescending(member => member.CreationTime).Take(2));
		if (matches.Count > 1 && matches.All(member => member.Status == TransportMemberStatus.Active))
			throw new BusinessException(TransportErrorCodes.MemberAlreadyExists).WithData("SourceId", sourceId);
		return matches.FirstOrDefault();
	}

	private async Task<IQueryable<Guid>> GetScopedStudentSourcesAsync(Guid academicYearId)
	{
		var students = await studentScopeAccessService.ApplyCurrentUserScopeAsync(await studentRepository.GetQueryableWithoutAutoIncludesAsync());
		var enrollments = await enrollmentScope.GetQueryableAsync();
		return students.Where(student => student.AcademicYearId == academicYearId).Select(student => student.Id)
			.Union(enrollments.Where(enrollment => enrollment.AcademicYearId == academicYearId).Select(enrollment => enrollment.StudentId));
	}

	private async Task<IQueryable<TransportMember>> ScopeMembersAsync(IQueryable<TransportMember> query, Guid academicYearId)
	{
		var employees = (await employeeScope.GetScopedEmployeesAsync()).Select(employee => employee.Id);
		if (await studentScopeAccessService.CurrentUserHasAcademicYearWideScopeAsync(academicYearId))
			return query.Where(member => member.StudentId.HasValue || (member.EmployeeId.HasValue && employees.Contains(member.EmployeeId.Value)));
		var students = await GetScopedStudentSourcesAsync(academicYearId);
		return query.Where(member => (member.StudentId.HasValue && students.Contains(member.StudentId.Value)) ||
			(member.EmployeeId.HasValue && employees.Contains(member.EmployeeId.Value)));
	}

	private async Task<IQueryable<TransportApplication>> ScopeApplicationsAsync(IQueryable<TransportApplication> query, Guid academicYearId)
	{
		var employees = (await employeeScope.GetScopedEmployeesAsync()).Select(employee => employee.Id);
		if (await studentScopeAccessService.CurrentUserHasAcademicYearWideScopeAsync(academicYearId))
			return query.Where(application => application.StudentId.HasValue || (application.EmployeeId.HasValue && employees.Contains(application.EmployeeId.Value)));
		var students = await GetScopedStudentSourcesAsync(academicYearId);
		return query.Where(application => (application.StudentId.HasValue && students.Contains(application.StudentId.Value)) ||
			(application.EmployeeId.HasValue && employees.Contains(application.EmployeeId.Value)));
	}

	private async Task CloseCurrentMemberAssignmentAsync(Guid memberId, Guid academicYearId, DateTime effectiveTo, string? remarks)
	{
		var query = await memberAssignmentRepository.GetQueryableAsync();
		var current = await AsyncExecuter.ToListAsync(query.Where(assignment =>
			assignment.AcademicYearId == academicYearId &&
			assignment.MemberId == memberId &&
			assignment.EffectiveTo == null));

		foreach (var assignment in current)
		{
			await seating.CloseAssignmentAsync(assignment.Id, effectiveTo);
			assignment.Close(effectiveTo, remarks);
			await memberAssignmentRepository.UpdateAsync(assignment, autoSave: false);
		}
	}

	private async Task<TransportMemberRouteAssignment?> GetLatestMemberAssignmentAsync(Guid memberId, Guid academicYearId)
	{
		var query = await memberAssignmentRepository.GetQueryableAsync();
		return await AsyncExecuter.FirstOrDefaultAsync(
			query
				.Where(assignment =>
					assignment.AcademicYearId == academicYearId &&
					assignment.MemberId == memberId)
				.OrderByDescending(assignment => assignment.EffectiveTo == null)
				.ThenByDescending(assignment => assignment.EffectiveFrom)
				.ThenByDescending(assignment => assignment.CreationTime));
	}

	private async Task<MemberSourceSnapshot> GetSourceSnapshotAsync(
		Guid academicYearId,
		TransportMemberType memberType,
		Guid? studentId,
		Guid? employeeId)
	{
		if (memberType == TransportMemberType.Student)
		{
			if (!studentId.HasValue)
			{
				throw new BusinessException(TransportErrorCodes.MemberSourceInvalid);
			}

			var student = await studentScopeAccessService.GetStudentAsync(studentId.Value, nameof(GetSourceSnapshotAsync));
			if (student.AcademicYearId != academicYearId || student.Status is StudentLifeCycleStatusEnum.InActive or StudentLifeCycleStatusEnum.Left)
			{
				throw new BusinessException(TransportErrorCodes.MemberSourceInvalid)
					.WithData("StudentId", studentId.Value);
			}

			var identity = (await studentIdentity.GetAsync(academicYearId, [student.Id])).GetValueOrDefault(student.Id);
			return new MemberSourceSnapshot(
				TransportMemberType.Student,
				student.Id,
				student.AcademicMediumId,
				GetStudentName(student),
				student.GrNo?.ToString(),
				"Student",
				identity?.AssignedClassName,
				identity?.DivisionName,
				student.ContactDetail?.PrimaryContactNo,
				student.PhotoBlobName);
		}

		if (!employeeId.HasValue)
		{
			throw new BusinessException(TransportErrorCodes.MemberSourceInvalid);
		}

		var employee = await AsyncExecuter.FirstOrDefaultAsync((await employeeScope.GetScopedEmployeesAsync()).Where(employee => employee.Id == employeeId.Value));
		if (employee == null ||
			(employee.EmployeeStatusType.HasValue && employee.EmployeeStatusType != EmployeeStatusType.Active))
		{
			throw new BusinessException(TransportErrorCodes.MemberSourceInvalid)
				.WithData("EmployeeId", employeeId.Value);
		}

		return new MemberSourceSnapshot(
			TransportMemberType.Employee,
			employee.Id,
			Guid.Empty,
			GetEmployeeName(employee),
			employee.EmployeeCode,
			string.IsNullOrWhiteSpace(employee.Designation) ? "Employee" : employee.Designation,
			null,
			null,
			employee.MobileNo,
			employee.ProfilePictureBlobName);
	}

	private async Task<CandidateQueryResult> GetStudentCandidatesAsync(TransportMemberCandidateListRequestDto input, int skipCount, int pageSize)
	{
		var search = NormalizeSearch(input.Search);
		var activeSourceIds = await GetSourceIdsWithActiveMembershipAsync(input.AcademicYearId, TransportMemberType.Student);
		var openSourceIds = await GetSourceIdsWithOpenApplicationAsync(input.AcademicYearId, TransportMemberType.Student);
		var query = await studentScopeAccessService.ApplyCurrentUserScopeAsync(await studentRepository.GetQueryableWithoutAutoIncludesAsync());
		query = query.Where(student =>
			student.AcademicYearId == input.AcademicYearId &&
			student.Status != StudentLifeCycleStatusEnum.InActive &&
			student.Status != StudentLifeCycleStatusEnum.Left);

		if (!string.IsNullOrWhiteSpace(search))
		{
			var searchTerm = GetPrimarySearchTerm(search);
			var hasGrNoSearch = int.TryParse(searchTerm, out var grNoSearch);
			query = query.Where(student =>
				(student.FirstName != null && student.FirstName.ToLower().Contains(searchTerm)) ||
				(student.MiddleName != null && student.MiddleName.ToLower().Contains(searchTerm)) ||
				(student.LastName != null && student.LastName.ToLower().Contains(searchTerm)) ||
				(student.GrNumber != null && student.GrNumber.ToLower().Contains(searchTerm)) ||
				(hasGrNoSearch && student.GrNo == grNoSearch));
		}

		if (input.ExcludeExisting)
		{
			query = query.Where(student =>
				!activeSourceIds.Contains(student.Id) &&
				!openSourceIds.Contains(student.Id));
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var students = await AsyncExecuter.ToListAsync(query
			.OrderBy(student => student.FirstName)
			.ThenBy(student => student.MiddleName)
			.ThenBy(student => student.LastName)
			.Skip(skipCount)
			.Take(pageSize));
		var phoneByStudentId = await GetStudentPhoneMapAsync(students.Select(student => student.Id).ToList());

		var rows = students.Select(student => new TransportMemberCandidateDto
		{
			SourceId = student.Id,
			MemberType = TransportMemberType.Student,
			Name = GetStudentName(student),
			MemberCode = student.GrNo?.ToString(),
			Role = "Student",
			PhoneNo = phoneByStudentId.TryGetValue(student.Id, out var phoneNo) ? phoneNo : null,
			PhotoUrl = student.PhotoBlobName,
			HasActiveMembership = activeSourceIds.Contains(student.Id),
			HasOpenApplication = openSourceIds.Contains(student.Id)
		}).ToList();

		return new CandidateQueryResult(totalCount, rows);
	}

	private async Task PopulateStudentCandidateIdentityAsync(Guid academicYearId, List<TransportMemberCandidateDto> candidates)
	{
		var ids = candidates.Where(row => row.MemberType == TransportMemberType.Student).Select(row => row.SourceId).ToArray();
		var identities = await studentIdentity.GetAsync(academicYearId, ids);
		foreach (var row in candidates.Where(row => row.MemberType == TransportMemberType.Student))
		{
			if (!identities.TryGetValue(row.SourceId, out var identity))
				continue;
			row.GrNumber = identity.GrNumber;
			row.ApplicationNumber = identity.ApplicationNumber;
			row.BoardName = identity.BoardName;
			row.MediumName = identity.MediumName;
			row.StandardName = identity.StandardName;
			row.StandardIsIntended = identity.StandardIsIntended;
			row.ClassName = identity.AssignedClassName;
			row.DivisionName = identity.DivisionName;
		}
	}

	private async Task<CandidateQueryResult> GetEmployeeCandidatesAsync(TransportMemberCandidateListRequestDto input, int skipCount, int pageSize)
	{
		var search = NormalizeSearch(input.Search);
		var activeSourceIds = await GetSourceIdsWithActiveMembershipAsync(input.AcademicYearId, TransportMemberType.Employee);
		var openSourceIds = await GetSourceIdsWithOpenApplicationAsync(input.AcademicYearId, TransportMemberType.Employee);
		var query = await employeeScope.GetScopedEmployeesAsync();
		query = query.Where(employee =>
			!employee.EmployeeStatusType.HasValue ||
			employee.EmployeeStatusType == EmployeeStatusType.Active);

		if (!string.IsNullOrWhiteSpace(search))
		{
			var searchTerm = GetPrimarySearchTerm(search);
			query = query.Where(employee =>
				(employee.FirstName != null && employee.FirstName.ToLower().Contains(searchTerm)) ||
				(employee.MiddleName != null && employee.MiddleName.ToLower().Contains(searchTerm)) ||
				(employee.LastName != null && employee.LastName.ToLower().Contains(searchTerm)) ||
				(employee.EmployeeCode != null && employee.EmployeeCode.ToLower().Contains(searchTerm)) ||
				(employee.Designation != null && employee.Designation.ToLower().Contains(searchTerm)) ||
				(employee.MobileNo != null && employee.MobileNo.ToLower().Contains(searchTerm)));
		}

		if (input.ExcludeExisting)
		{
			query = query.Where(employee =>
				!activeSourceIds.Contains(employee.Id) &&
				!openSourceIds.Contains(employee.Id));
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var employees = await AsyncExecuter.ToListAsync(query
			.OrderBy(employee => employee.FirstName)
			.ThenBy(employee => employee.MiddleName)
			.ThenBy(employee => employee.LastName)
			.Skip(skipCount)
			.Take(pageSize));

		var rows = employees.Select(employee => new TransportMemberCandidateDto
		{
			SourceId = employee.Id,
			MemberType = TransportMemberType.Employee,
			Name = GetEmployeeName(employee),
			MemberCode = employee.EmployeeCode,
			Role = string.IsNullOrWhiteSpace(employee.Designation) ? "Employee" : employee.Designation,
			PhoneNo = employee.MobileNo,
			PhotoUrl = employee.ProfilePictureBlobName,
			HasActiveMembership = activeSourceIds.Contains(employee.Id),
			HasOpenApplication = openSourceIds.Contains(employee.Id)
		}).ToList();

		return new CandidateQueryResult(totalCount, rows);
	}

	private async Task<Dictionary<Guid, string>> GetStudentPhoneMapAsync(List<Guid> studentIds)
	{
		if (studentIds.Count == 0)
		{
			return new Dictionary<Guid, string>();
		}

		var contactQuery = await studentContactDetailRepository.GetQueryableAsync();
		var contacts = await AsyncExecuter.ToListAsync(contactQuery
			.Where(contact => studentIds.Contains(contact.Id))
			.Select(contact => new { contact.Id, contact.PrimaryContactNo }));

		return contacts.ToDictionary(contact => contact.Id, contact => contact.PrimaryContactNo);
	}

	private async Task<HashSet<Guid>> GetSourceIdsWithActiveMembershipAsync(Guid academicYearId, TransportMemberType memberType)
	{
		var query = await memberRepository.GetQueryableAsync();
		var sourceIds = await AsyncExecuter.ToListAsync(query
			.Where(member =>
				member.AcademicYearId == academicYearId &&
				member.MemberType == memberType &&
				member.Status == TransportMemberStatus.Active)
			.Select(member => (member.MemberType == TransportMemberType.Student ? member.StudentId : member.EmployeeId) ?? Guid.Empty));

		return sourceIds.ToHashSet();
	}

	private async Task<HashSet<Guid>> GetSourceIdsWithOpenApplicationAsync(Guid academicYearId, TransportMemberType memberType)
	{
		var query = await applicationRepository.GetQueryableAsync();
		var sourceIds = await AsyncExecuter.ToListAsync(query
			.Where(application =>
				application.AcademicYearId == academicYearId &&
				application.MemberType == memberType &&
				OpenApplicationStatuses.Contains(application.Status))
			.Select(application => (application.MemberType == TransportMemberType.Student ? application.StudentId : application.EmployeeId) ?? Guid.Empty));

		return sourceIds.ToHashSet();
	}

	private async Task<RouteCapacityRow> GetRouteCapacityAsync(Guid routeId, Guid academicYearId, Guid? excludingMemberId,
		DateTime? reserveFrom = null)
	{
		var capacityRows = await GetRouteCapacityRowsAsync([routeId], academicYearId, excludingMemberId, reserveFrom);
		return capacityRows.TryGetValue(routeId, out var row) ? row : new RouteCapacityRow(0, 0);
	}

	private async Task<IReadOnlyDictionary<Guid, RouteCapacityRow>> GetRouteCapacityRowsAsync(
		List<Guid> routeIds,
		Guid academicYearId,
		Guid? excludingMemberId = null,
		DateTime? reserveFrom = null)
	{
		if (routeIds.Count == 0)
		{
			return new Dictionary<Guid, RouteCapacityRow>();
		}

		var assignmentQuery = await routeVehicleAssignmentRepository.GetQueryableAsync();
		var currentVehicleAssignments = await AsyncExecuter.ToListAsync(assignmentQuery.Where(assignment =>
			assignment.AcademicYearId == academicYearId &&
			assignment.EffectiveTo == null &&
			routeIds.Contains(assignment.RouteId)));

		var vehicleIds = currentVehicleAssignments.Select(assignment => assignment.VehicleId).Distinct().ToList();
		var vehicles = (await vehicleRepository.GetListAsync(vehicle => vehicleIds.Contains(vehicle.Id)))
			.ToDictionary(vehicle => vehicle.Id);

		var memberAssignmentQuery = await memberAssignmentRepository.GetQueryableAsync();
		var memberQuery = await memberRepository.GetQueryableAsync();
		var tenantId = CurrentTenant.Id;
		var reservationDate = reserveFrom ?? ToTimestamp(await pricingModel.GetSchoolDateAsync(Clock.Now));
		var currentMemberAssignments = await AsyncExecuter.ToListAsync(
			from assignment in memberAssignmentQuery
			join member in memberQuery on assignment.MemberId equals member.Id
			where assignment.AcademicYearId == academicYearId && member.AcademicYearId == academicYearId &&
				assignment.TenantId == tenantId && member.TenantId == tenantId &&
				(assignment.EffectiveTo == null || assignment.EffectiveTo > reservationDate) &&
				Enumerable.Contains(routeIds, assignment.RouteId) &&
				(!excludingMemberId.HasValue || assignment.MemberId != excludingMemberId.Value)
			select new { assignment.RouteId, assignment.PickupStopId, assignment.DropStopId, member.MemberType,
				SourceId = member.StudentId ?? member.EmployeeId ?? Guid.Empty });

		var assignmentsByRoute = currentMemberAssignments.ToLookup(assignment => assignment.RouteId);
		return routeIds.ToDictionary(
			routeId => routeId,
			routeId =>
			{
				var vehicleAssignment = currentVehicleAssignments.FirstOrDefault(assignment => assignment.RouteId == routeId);
				var capacity = vehicleAssignment != null && vehicles.TryGetValue(vehicleAssignment.VehicleId, out var vehicle)
					? vehicle.SeatingCapacity
					: 0;
				var assignments = assignmentsByRoute[routeId];
				var occupied = assignments.Select(assignment => (assignment.MemberType, assignment.SourceId)).Distinct().Count();
				var pickup = assignments.Where(assignment => assignment.PickupStopId.HasValue || !assignment.DropStopId.HasValue)
					.Select(assignment => (assignment.MemberType, assignment.SourceId)).Distinct().Count();
				var drop = assignments.Where(assignment => assignment.DropStopId.HasValue || !assignment.PickupStopId.HasValue)
					.Select(assignment => (assignment.MemberType, assignment.SourceId)).Distinct().Count();
				return new RouteCapacityRow(capacity, occupied, pickup, drop);
			});
	}

	private async Task<IReadOnlyDictionary<Guid, List<TransportRouteStopDto>>> GetRouteStopsForRoutesAsync(List<Guid> routeIds, Guid academicYearId)
	{
		if (routeIds.Count == 0)
		{
			return new Dictionary<Guid, List<TransportRouteStopDto>>();
		}

		var routeStopQuery = await routeStopRepository.GetQueryableAsync();
		var stopQuery = await stopRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(
			from routeStop in routeStopQuery
			join stop in stopQuery on routeStop.StopId equals stop.Id
			where routeIds.Contains(routeStop.RouteId) && stop.AcademicYearId == academicYearId
			orderby routeStop.StopSequence
			select new { routeStop.RouteId, RouteStop = routeStop, Stop = stop });

		return rows
			.GroupBy(row => row.RouteId)
			.ToDictionary(
				group => group.Key,
				group => group.Select(row => new TransportRouteStopDto
				{
					Id = row.RouteStop.Id,
					StopId = row.RouteStop.StopId,
					StopName = row.Stop.StopName,
					Order = row.RouteStop.StopSequence,
					ExpectedArrivalTime = row.RouteStop.ExpectedArrivalTime,
					ExpectedDepartureTime = row.RouteStop.ExpectedDepartureTime,
					DistanceFromPrevious = row.RouteStop.DistanceFromPrevious,
					CreationTime = row.RouteStop.CreationTime,
					CreatorId = row.RouteStop.CreatorId,
					LastModificationTime = row.RouteStop.LastModificationTime,
					LastModifierId = row.RouteStop.LastModifierId
				}).ToList());
	}

	private async Task<List<TransportMemberDto>> MapMembersAsync(List<TransportMember> members)
	{
		if (members.Count == 0)
		{
			return new List<TransportMemberDto>();
		}

		var routeIds = members.Select(member => member.CurrentRouteId ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();
		var stopIds = members.Select(member => member.CurrentStopId ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();
		var routes = (await routeRepository.GetListAsync(route => routeIds.Contains(route.Id))).ToDictionary(route => route.Id);
		var stops = (await stopRepository.GetListAsync(stop => stopIds.Contains(stop.Id))).ToDictionary(stop => stop.Id);

		return members.Select(member =>
		{
			TransportRoute? route = null;
			if (member.CurrentRouteId.HasValue)
			{
				routes.TryGetValue(member.CurrentRouteId.Value, out route);
			}

			TransportStop? stop = null;
			if (member.CurrentStopId.HasValue)
			{
				stops.TryGetValue(member.CurrentStopId.Value, out stop);
			}

			return new TransportMemberDto
			{
				Id = member.Id,
				AcademicYearId = member.AcademicYearId ?? Guid.Empty,
				AcademicMediumId = member.AcademicMediumId,
				MemberType = member.MemberType,
				StudentId = member.StudentId,
				EmployeeId = member.EmployeeId,
				SourceId = member.SourceId,
				Status = member.Status,
				StatusName = member.Status.ToString(),
				CurrentRouteId = member.CurrentRouteId,
				CurrentRouteName = route?.RouteName,
				CurrentStopId = member.CurrentStopId,
				CurrentStopName = stop?.StopName,
				EffectiveFrom = member.EffectiveFrom,
				EffectiveTo = member.EffectiveTo,
				Name = member.DisplayName,
				MemberCode = member.MemberCode,
				Role = member.Role,
				ClassName = member.ClassName,
				DivisionName = member.DivisionName,
				PhoneNo = member.PhoneNo,
				PhotoUrl = member.PhotoUrl,
				Remarks = member.Remarks,
				CreationTime = member.CreationTime,
				CreatorId = member.CreatorId,
				LastModificationTime = member.LastModificationTime,
				LastModifierId = member.LastModifierId
			};
		}).ToList();
	}

	private async Task<List<TransportApplicationDto>> MapApplicationsAsync(List<TransportApplication> applications)
	{
		if (applications.Count == 0)
		{
			return new List<TransportApplicationDto>();
		}

		var routeIds = applications.SelectMany(application => new[] { application.AssignedRouteId, application.PreferredRouteId })
			.OfType<Guid>().Distinct().ToArray();
		var stopIds = applications
			.SelectMany(application => new[] { application.RequestedStopId, application.AssignedStopId,
				application.RequestedPickupStopId, application.RequestedDropStopId,
				application.AssignedPickupStopId, application.AssignedDropStopId })
			.OfType<Guid>().Distinct().ToArray();

		var routes = (await routeRepository.GetListAsync(route => Enumerable.Contains(routeIds, route.Id))).ToDictionary(route => route.Id);
		var stops = (await stopRepository.GetListAsync(stop => Enumerable.Contains(stopIds, stop.Id))).ToDictionary(stop => stop.Id);
		var financeAssignmentIds = applications.Where(application => application.StudentId.HasValue)
			.Select(application => application.ApprovedAssignmentId).OfType<Guid>().Distinct().ToArray();
		var financeStatuses = financeAssignmentIds.Length == 0
			? new Dictionary<Guid, TransportStudentFeeSyncStatus>()
			: await financeSync.GetAsync(financeAssignmentIds);
		var identities = await studentIdentity.GetAsync(applications[0].AcademicYearId ?? Guid.Empty,
			applications.Select(application => application.StudentId).OfType<Guid>().Distinct().ToArray());

		return applications.Select(application =>
		{
			var identity = identities.GetValueOrDefault(application.StudentId ?? Guid.Empty);
			TransportRoute? route = null;
			if (application.AssignedRouteId.HasValue)
			{
				routes.TryGetValue(application.AssignedRouteId.Value, out route);
			}

			TransportStop? requestedStop = null;
			if (application.RequestedStopId.HasValue)
			{
				stops.TryGetValue(application.RequestedStopId.Value, out requestedStop);
			}

			TransportStop? assignedStop = null;
			if (application.AssignedStopId.HasValue)
			{
				stops.TryGetValue(application.AssignedStopId.Value, out assignedStop);
			}

			var requested = application.RequestedPickupStopId.HasValue || application.RequestedDropStopId.HasValue
				? new RequestStopSelection(application.RequestedPickupStopId, application.RequestedDropStopId)
				: RequestStopSelection.FromLegacy(application.RequestedStopId, application.PickupType);
			var assigned = application.AssignedPickupStopId.HasValue || application.AssignedDropStopId.HasValue
				? new RequestStopSelection(application.AssignedPickupStopId, application.AssignedDropStopId)
				: RequestStopSelection.FromLegacy(application.AssignedStopId, application.PickupType);
			var requestedPickup = stops.GetValueOrDefault(requested.Pickup ?? Guid.Empty);
			var requestedDrop = stops.GetValueOrDefault(requested.Drop ?? Guid.Empty);
			var finance = application.StudentId.HasValue && application.ApprovedAssignmentId is { } assignmentId
				? financeStatuses.GetValueOrDefault(assignmentId) ??
					new TransportStudentFeeSyncStatus(application.EstimatedFeeAmount.HasValue ? "Pending" : "FarePending")
				: null;

			return new TransportApplicationDto
			{
				Id = application.Id,
				RequestSource = application.GetRequestSource(),
				RequestedPickupLocation = application.GetRequestedPickupLocation(),
				RequestedDropLocation = application.GetRequestedDropLocation(),
				OriginalRequestedPickupStopId = application.GetOriginalRequestedPickupStopId(),
				OriginalRequestedDropStopId = application.GetOriginalRequestedDropStopId(),
				OriginalPreferredRouteId = application.GetOriginalPreferredRouteId(),
				AcademicYearId = application.AcademicYearId ?? Guid.Empty,
				AcademicMediumId = application.AcademicMediumId,
				ApplicationType = application.ApplicationType,
				TransferSourceAssignmentId = application.GetTransferSourceAssignmentId(),
				ParentConfirmationMethod = application.GetParentConfirmationMethod(),
				TransferConfirmedFeePeriod = application.GetTransferConfirmedFeePeriod(),
				ApplicationTypeName = application.ApplicationType.ToString(),
				Status = application.Status,
				StatusName = application.Status.ToString(),
				MemberType = application.MemberType,
				MemberId = application.MemberId,
				StudentId = application.StudentId,
				EmployeeId = application.EmployeeId,
				SourceId = application.SourceId,
				RequestedStopId = application.RequestedStopId,
				RequestedStopName = requestedStop?.StopName,
				RequestedStopKmFromSchool = requestedStop?.ApproxKmFromSchool,
				PreferredRouteId = application.PreferredRouteId,
				PreferredRouteName = routes.GetValueOrDefault(application.PreferredRouteId ?? Guid.Empty)?.RouteName,
				RequestedPickupStopId = requested.Pickup,
				RequestedPickupStopName = requestedPickup?.StopName,
				RequestedPickupStopKmFromSchool = requestedPickup?.ApproxKmFromSchool,
				RequestedDropStopId = requested.Drop,
				RequestedDropStopName = requestedDrop?.StopName,
				RequestedDropStopKmFromSchool = requestedDrop?.ApproxKmFromSchool,
				RequestedLatitude = application.RequestedLatitude,
				RequestedLongitude = application.RequestedLongitude,
				RequestedGooglePlaceId = application.GetRequestedGooglePlaceId(),
				RequestedStartDate = application.RequestedStartDate,
				EffectiveStartDate = application.EffectiveStartDate,
				FinanceSyncStatus = finance?.State,
				FinanceSyncReason = finance?.Reason,
				AssignedRouteId = application.AssignedRouteId,
				AssignedRouteName = route?.RouteName,
				AssignedStopId = application.AssignedStopId,
				AssignedStopName = assignedStop?.StopName,
				AssignedStopKmFromSchool = assignedStop?.ApproxKmFromSchool,
				AssignedPickupStopId = assigned.Pickup,
				AssignedPickupStopName = stops.GetValueOrDefault(assigned.Pickup ?? Guid.Empty)?.StopName,
				AssignedDropStopId = assigned.Drop,
				AssignedDropStopName = stops.GetValueOrDefault(assigned.Drop ?? Guid.Empty)?.StopName,
				PickupType = application.PickupType,
				Landmark = application.Landmark,
				AreaLocality = application.AreaLocality,
				AddressLine1 = application.AddressLine1,
				Description = application.Description,
				EstimatedFeeAmount = application.EstimatedFeeAmount,
				Name = application.ApplicantName,
				MemberCode = application.ApplicantCode,
				GrNumber = identity?.GrNumber,
				ApplicationNumber = identity?.ApplicationNumber,
				BoardName = identity?.BoardName,
				MediumName = identity?.MediumName,
				StandardName = identity?.StandardName,
				StandardIsIntended = identity?.StandardIsIntended,
				Role = application.ApplicantRole,
				ClassName = identity?.AssignedClassName ?? ReadAcademicSnapshotName(application.ApplicantClassName),
				DivisionName = identity?.DivisionName ?? ReadAcademicSnapshotName(application.ApplicantDivisionName),
				PhoneNo = application.ApplicantPhoneNo,
				PhotoUrl = application.ApplicantPhotoUrl,
				StatusRemarks = application.StatusRemarks,
				ReviewedAt = application.ReviewedAt,
				ReviewedById = application.ReviewedById,
				CreationTime = application.CreationTime,
				CreatorId = application.CreatorId,
				LastModificationTime = application.LastModificationTime,
				LastModifierId = application.LastModifierId
			};
		}).ToList();
	}

	private async Task<List<TransportMemberRouteAssignmentDto>> MapMemberAssignmentsAsync(List<TransportMemberRouteAssignment> assignments)
	{
		if (assignments.Count == 0)
		{
			return new List<TransportMemberRouteAssignmentDto>();
		}

		var routeIds = assignments.Select(assignment => assignment.RouteId).Distinct().ToList();
		var stopIds = assignments
			.SelectMany(assignment => new Guid?[] { assignment.StopId, assignment.PickupStopId, assignment.DropStopId })
			.OfType<Guid>().Distinct().ToArray();
		var routes = (await routeRepository.GetListAsync(route => routeIds.Contains(route.Id))).ToDictionary(route => route.Id);
		var stops = (await stopRepository.GetListAsync(stop => stopIds.Contains(stop.Id))).ToDictionary(stop => stop.Id);

		var today = await pricingModel.GetSchoolDateAsync(Clock.Now);
		return assignments.Select(assignment =>
		{
			routes.TryGetValue(assignment.RouteId, out var route);
			stops.TryGetValue(assignment.StopId, out var stop);
			return new TransportMemberRouteAssignmentDto
			{
				Id = assignment.Id,
				AcademicYearId = assignment.AcademicYearId ?? Guid.Empty,
				AcademicMediumId = assignment.AcademicMediumId,
				MemberId = assignment.MemberId,
				RouteId = assignment.RouteId,
				RouteName = route?.RouteName ?? string.Empty,
				RouteCode = route?.RouteCode ?? string.Empty,
				StopId = assignment.StopId,
				StopName = stop?.StopName ?? string.Empty,
				PickupStopId = assignment.PickupStopId,
				PickupStopName = stops.GetValueOrDefault(assignment.PickupStopId ?? Guid.Empty)?.StopName,
				DropStopId = assignment.DropStopId,
				DropStopName = stops.GetValueOrDefault(assignment.DropStopId ?? Guid.Empty)?.StopName,
				ApplicationId = assignment.ApplicationId,
				EffectiveFrom = assignment.EffectiveFrom,
				EffectiveTo = assignment.EffectiveTo,
				IsCurrent = DateOnly.FromDateTime(assignment.EffectiveFrom) <= today &&
					(!assignment.EffectiveTo.HasValue || DateOnly.FromDateTime(assignment.EffectiveTo.Value) > today),
				FeeAmountSnapshot = assignment.FeeAmountSnapshot,
				FareEffectiveFrom = assignment.FareEffectiveFrom,
				Remarks = assignment.Remarks,
				CreationTime = assignment.CreationTime,
				CreatorId = assignment.CreatorId,
				LastModificationTime = assignment.LastModificationTime,
				LastModifierId = assignment.LastModifierId
			};
		}).ToList();
	}

	private async Task EnsureCanUseYearAsync(Guid academicYearId, string operation)
	{
		await academicScope.EnsureAsync(academicYearId, operation);
	}

	private static void EnsureApplicationEditable(TransportApplication application)
	{
		if (!OpenApplicationStatuses.Contains(application.Status))
		{
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus)
				.WithData("ApplicationId", application.Id)
				.WithData("Status", application.Status.ToString());
		}
	}

	private static void NormalizeInput(CreateUpdateTransportApplicationDto input)
	{
		input.RequestedStopId ??= input.PreferredStopId;
		if (input.PreferredRouteId.HasValue && input.RequestedStopId.HasValue &&
			!input.RequestedPickupStopId.HasValue && !input.RequestedDropStopId.HasValue)
		{
			var selection = RequestStopSelection.FromLegacy(input.RequestedStopId, input.PickupType);
			input.RequestedPickupStopId = selection.Pickup;
			input.RequestedDropStopId = selection.Drop;
		}
		if (input.StudentId == Guid.Empty)
		{
			input.StudentId = null;
		}

		if (input.EmployeeId == Guid.Empty)
		{
			input.EmployeeId = null;
		}

		if (input.MemberId == Guid.Empty)
		{
			input.MemberId = null;
		}
	}

	private static string? NormalizeSearch(string? value) =>
		string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

	// Older request snapshots stored the academic IDs in the name fields.
	private static string? ReadAcademicSnapshotName(string? value) =>
		Guid.TryParse(value, out _) ? null : value;

	private static string GetPrimarySearchTerm(string search) =>
		search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? search;

	private static bool MatchesCandidateSearch(TransportMemberCandidateDto candidate, string search) =>
		Contains(candidate.Name, search) ||
		Contains(candidate.MemberCode, search) ||
		Contains(candidate.Role, search) ||
		Contains(candidate.ClassName, search) ||
		Contains(candidate.DivisionName, search) ||
		Contains(candidate.PhoneNo, search);

	private static bool Contains(string? value, string search) =>
		!string.IsNullOrWhiteSpace(value) && value.ToLowerInvariant().Contains(search);

	private static string GetStudentName(Student student)
	{
		var parts = new[] { student.FirstName, student.MiddleName, student.LastName }
			.Where(part => !string.IsNullOrWhiteSpace(part));
		var name = string.Join(" ", parts);
		return string.IsNullOrWhiteSpace(name) ? student.Id.ToString("N") : name;
	}

	private static string GetEmployeeName(Employee employee)
	{
		var name = employee.EmployeeName;
		return string.IsNullOrWhiteSpace(name) ? employee.EmployeeCode : name;
	}

	private sealed record MemberSourceSnapshot(
		TransportMemberType MemberType,
		Guid SourceId,
		Guid AcademicMediumId,
		string Name,
		string? MemberCode,
		string? Role,
		string? ClassName,
		string? DivisionName,
		string? PhoneNo,
		string? PhotoUrl);

	private sealed record CandidateQueryResult(int TotalCount, List<TransportMemberCandidateDto> Rows);

	private sealed record RouteCapacityRow(int Capacity, int OccupiedSeats, int PickupOccupiedSeats = 0, int DropOccupiedSeats = 0);

	private sealed record RouteStopValidation(TransportRoute Route, TransportStop Stop);
}
