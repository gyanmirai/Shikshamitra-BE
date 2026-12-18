using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.Transport.Notifications;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.ApplicationManagement)]
[ExposeServices(typeof(ITransportMemberAppService), typeof(ITransportApplicationAppService), typeof(TransportMemberApplicationAppService))]
[RemoteService(false)]
public class TransportMemberApplicationAppService(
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
	IRepository<Employee, Guid> employeeRepository,
	IRepository<EducationMedium, Guid> academicMediumRepository,
	IRepository<EducationBoard, Guid> academicBoardRepository,
	StudentScopeAccessService studentScopeAccessService,
	ITransportSettingsDependencyLock dependencyLock,
	TransportPricingModelReader pricingModel,
	TransportRouteStopPricingReader routeStopPricing,
	IReadOnlyRepository<AcademicYear, Guid> academicYearRepository,
	IBackgroundJobManager backgroundJobs,
	TransportStudentFeeSyncStatusReader financeSync,
	TransportMemberSourceFlags sourceFlags,
	NotificationSchoolTimeZone schoolTimeZone,
	TransportRequestStudentIdentityReader studentIdentity
) : ApplicationService, ITransportMemberAppService, ITransportApplicationAppService
{
	private static readonly TransportApplicationStatus[] OpenApplicationStatuses =
		[TransportApplicationStatus.Pending, TransportApplicationStatus.Hold];

	public async Task<PagedResultDto<TransportMemberCandidateDto>> GetCandidatesAsync(TransportMemberCandidateListRequestDto input)
	{
		await EnsureCanUseMediumAsync(input.AcademicMediumId, nameof(GetCandidatesAsync));

		if (input.MemberType == TransportMemberType.Student)
		{
			var result = await GetStudentCandidatesAsync(input, input.SkipCount, input.NormalizedPageSize);
			await PopulateStudentCandidateIdentityAsync(input.AcademicMediumId, result.Rows);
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
		await PopulateStudentCandidateIdentityAsync(input.AcademicMediumId, rows);

		return new PagedResultDto<TransportMemberCandidateDto>(studentCandidates.TotalCount + employeeCandidates.TotalCount, rows);
	}

	public async Task<PagedResultDto<TransportMemberDto>> GetListAsync(TransportMemberListRequestDto input)
	{
		await EnsureCanUseMediumAsync(input.AcademicMediumId, nameof(GetListAsync));

		var query = await memberRepository.GetQueryableAsync();
		query = query.Where(member => member.AcademicMediumId == input.AcademicMediumId);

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

		var members = await AsyncExecuter.ToListAsync(query);
		var search = NormalizeSearch(input.Search);
		if (!string.IsNullOrWhiteSpace(search))
		{
			members = members
				.Where(member => MatchesMemberSearch(member, search))
				.ToList();
		}

		var totalCount = members.Count;
		var rows = members
			.OrderBy(member => member.DisplayName)
			.Skip(input.SkipCount)
			.Take(input.NormalizedPageSize)
			.ToList();

		return new PagedResultDto<TransportMemberDto>(
			totalCount,
			await MapMembersAsync(rows));
	}

	async Task<TransportMemberDto> ITransportMemberAppService.GetAsync(Guid memberId, Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(ITransportMemberAppService.GetAsync));
		var member = await GetMemberForMediumAsync(memberId, academicMediumId);
		return (await MapMembersAsync([member])).Single();
	}

	public async Task<PagedResultDto<TransportMemberRouteAssignmentDto>> GetAssignmentsAsync(Guid memberId, TransportMemberAssignmentListRequestDto input)
	{
		await EnsureCanUseMediumAsync(input.AcademicMediumId, nameof(GetAssignmentsAsync));
		await GetMemberForMediumAsync(memberId, input.AcademicMediumId);

		var query = await memberAssignmentRepository.GetQueryableAsync();
		query = query.Where(assignment =>
			assignment.AcademicMediumId == input.AcademicMediumId &&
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

	public async Task<TransportMemberDto> ChangeStatusAsync(Guid memberId, Guid academicMediumId, ChangeTransportMemberStatusDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(ChangeStatusAsync));
		await dependencyLock.AcquireAsync();
		var member = await GetMemberForMediumAsync(memberId, academicMediumId);
		var previousStatus = member.Status;
		var effectiveDate = input.EffectiveDate ?? Clock.Now;

		if (input.Status == TransportMemberStatus.Inactive)
		{
			await CloseCurrentMemberAssignmentAsync(member.Id, academicMediumId, effectiveDate, input.Remarks);
			member.Deactivate(effectiveDate, input.Remarks);
			await sourceFlags.SetAsync(member.MemberType, member.SourceId, false);
		}
		else
		{
			var latestAssignment = await GetLatestMemberAssignmentAsync(member.Id, academicMediumId);
			if (latestAssignment == null)
			{
				throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid)
					.WithData("MemberId", member.Id);
			}

			var validation = await ValidateRouteStopAssignmentAsync(
				academicMediumId,
				latestAssignment.RouteId,
				latestAssignment.StopId,
				member.Id);
			if (member.Status != TransportMemberStatus.Active || member.CurrentRouteId != validation.Route.Id || member.CurrentStopId != validation.Stop.Id)
			{
				var fareDate = input.EffectiveDate.HasValue
					? DateOnly.FromDateTime(effectiveDate)
					: await pricingModel.GetSchoolDateAsync(effectiveDate);
				var fare = await ResolveFareAsync(academicMediumId, validation.Route.Id, validation.Stop.Id, fareDate);
				var assignment = new TransportMemberRouteAssignment(
					GuidGenerator.Create(),
					CurrentTenant.Id,
					academicMediumId,
					member.Id,
					validation.Route.Id,
					validation.Stop.Id,
					null,
					effectiveDate,
					fare?.Amount,
					input.Remarks);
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

	public async Task<PagedResultDto<TransportApplicationDto>> GetListAsync(TransportApplicationListRequestDto input)
	{
		await EnsureCanUseMediumAsync(input.AcademicMediumId, nameof(GetListAsync));

		var query = await applicationRepository.GetQueryableAsync();
		query = query.Where(application => application.AcademicMediumId == input.AcademicMediumId);

		if (input.MemberType.HasValue)
		{
			query = query.Where(application => application.MemberType == input.MemberType.Value);
		}

		if (input.ApplicationStatus.HasValue)
		{
			query = query.Where(application => application.Status == input.ApplicationStatus.Value);
		}

		if (input.ApplicationType.HasValue)
		{
			query = query.Where(application => application.ApplicationType == input.ApplicationType.Value);
		}

		var applications = await AsyncExecuter.ToListAsync(query);
		var search = NormalizeSearch(input.Search);
		if (!string.IsNullOrWhiteSpace(search))
		{
			applications = applications
				.Where(application => MatchesApplicationSearch(application, search))
				.ToList();
		}

		var totalCount = applications.Count;
		var rows = applications
			.OrderByDescending(application => application.CreationTime)
			.Skip(input.SkipCount)
			.Take(input.NormalizedPageSize)
			.ToList();

		return new PagedResultDto<TransportApplicationDto>(
			totalCount,
			await MapApplicationsAsync(rows));
	}

	async Task<TransportApplicationDto> ITransportApplicationAppService.GetAsync(Guid applicationId, Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(ITransportApplicationAppService.GetAsync));
		var application = await GetApplicationForMediumAsync(applicationId, academicMediumId);
		return (await MapApplicationsAsync([application])).Single();
	}

	public async Task<TransportApplicationDto> CreateAsync(Guid academicMediumId, CreateUpdateTransportApplicationDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(CreateAsync));
		NormalizeInput(input);
		await dependencyLock.AcquireAsync();

		TransportMember? existingMember = null;
		if (input.ApplicationType == TransportApplicationType.StopChange)
		{
			existingMember = await ResolveExistingMemberForStopChangeAsync(academicMediumId, input);
			input.MemberType = existingMember.MemberType;
			input.MemberId = existingMember.Id;
			input.StudentId = existingMember.StudentId;
			input.EmployeeId = existingMember.EmployeeId;
		}

		var snapshot = await GetSourceSnapshotAsync(academicMediumId, input.MemberType, input.StudentId, input.EmployeeId);
		await EnsureApplicationCanBeCreatedAsync(academicMediumId, input, snapshot.SourceId, existingMember?.Id);
		var estimate = await ValidateRequestPreferencesAsync(academicMediumId, input);

		var application = new TransportApplication(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			academicMediumId,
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

		RecordRequestPreferences(application, input, estimate);
		await applicationRepository.InsertAsync(application, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>()
			.CaptureAsync(TransportNotificationEventKeys.ReviewRequested, application.Id);
		await LazyServiceProvider.LazyGetRequiredService<TransportRequestNotificationCapture>().CaptureAsync(application);
		return (await MapApplicationsAsync([application])).Single();
	}

	public async Task<TransportApplicationDto> UpdateAsync(Guid applicationId, Guid academicMediumId, CreateUpdateTransportApplicationDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(UpdateAsync));
		NormalizeInput(input);
		await dependencyLock.AcquireAsync();

		var application = await GetApplicationForMediumAsync(applicationId, academicMediumId);
		EnsureApplicationEditable(application);

		if (application.ApplicationType == TransportApplicationType.StopChange && application.MemberId.HasValue)
		{
			var member = await GetMemberForMediumAsync(application.MemberId.Value, academicMediumId);
			input.MemberType = member.MemberType;
			input.StudentId = member.StudentId;
			input.EmployeeId = member.EmployeeId;
			input.MemberId = member.Id;
		}

		var snapshot = await GetSourceSnapshotAsync(academicMediumId, application.MemberType, application.StudentId, application.EmployeeId);
		var estimate = await ValidateRequestPreferencesAsync(academicMediumId, input);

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
		await EnsureCanUseMediumAsync(input.AcademicMediumId, nameof(GetRouteOptionsAsync));
		var selection = new RequestStopSelection(input.PickupStopId, input.DropStopId);
		var ids = selection.StopIds();
		if (ids.Length == 0 || !selection.IsAllowedBy(input.PickupType))
			return [];

		var routeQuery = await routeRepository.GetQueryableAsync();
		var linkQuery = await routeStopRepository.GetQueryableAsync();
		var stopQuery = await stopRepository.GetQueryableAsync();
		var routes = await AsyncExecuter.ToListAsync(routeQuery.Where(route =>
			route.AcademicMediumId == input.AcademicMediumId && route.Status == TransportRecordStatus.Active &&
			!route.IsPlanningDraft &&
			(from link in linkQuery
			 join stop in stopQuery on link.StopId equals stop.Id
			 where link.RouteId == route.Id && stop.AcademicMediumId == input.AcademicMediumId &&
				stop.Status == TransportRecordStatus.Active && Enumerable.Contains(ids, stop.Id)
			 select stop.Id).Distinct().Count() == ids.Length)
			.OrderBy(route => route.RouteName)
			.ThenBy(route => route.RouteCode));

		var schedules = await GetPublishedScheduleStopsAsync(input.AcademicMediumId, routes.Select(route => route.Id).ToArray());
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
		var capacities = await GetRouteCapacityRowsAsync(routeIds, input.AcademicMediumId, reserveFrom: ToTimestamp(date));
		var stopsByRoute = await GetRouteStopsForRoutesAsync(routeIds, input.AcademicMediumId);
		var yearId = await GetAcademicYearIdAsync(input.AcademicMediumId);
		var version = await pricingModel.ResolveAsync(yearId, date);
		var fareAmounts = await GetRouteFareAmountsAsync(yearId, routeIds, ids, date, version);

		foreach (var option in eligibleOptions)
		{
			var routeId = option.RouteId;
			var capacity = IncludeScheduleCapacity(capacities[routeId], routeId, selection, schedulesByRoute[routeId]);
			option.Capacity = capacity.Capacity;
			option.OccupiedSeats = capacity.OccupiedSeats;
			option.RemainingSeats = Math.Max(0, capacity.Capacity - capacity.OccupiedSeats);
			option.EstimatedFeeAmount = fareAmounts[routeId];
			option.FeePeriod = version?.FeePeriod;
			option.PricingModel = version?.Model;
			option.Stops = stopsByRoute.GetValueOrDefault(routeId) ?? [];
		}
		return options;
	}

	private async Task<decimal?> ValidateRequestPreferencesAsync(Guid academicMediumId, CreateUpdateTransportApplicationDto input)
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
			await GetActiveStopForMediumAsync(oldStop, academicMediumId);
		Guid? yearId = null;
		if (input.RequestedStartDate.HasValue)
		{
			yearId = await GetAcademicYearIdAsync(academicMediumId);
			await EnsureApplicationDateAsync(yearId.Value, input.RequestedStartDate.Value);
		}
		if (input.PreferredRouteId is not { } routeId)
		{
			foreach (var id in selection.StopIds())
				await GetActiveStopForMediumAsync(id, academicMediumId);
			return null;
		}

		selection.EnsureComplete(input.PickupType);
		await ValidateRouteStopSelectionAsync(academicMediumId, routeId, selection, null, reserveFrom: null);
		var fareDate = input.RequestedStartDate ?? await pricingModel.GetSchoolDateAsync(Clock.Now);
		yearId ??= await GetAcademicYearIdAsync(academicMediumId);
		return (await ResolveFareAsync(yearId.Value, routeId, selection, fareDate))?.Amount;
	}

	private void RecordRequestPreferences(TransportApplication application, CreateUpdateTransportApplicationDto input, decimal? estimate)
	{
		application.SetRequestPreferences(input.PreferredRouteId, input.RequestedPickupStopId, input.RequestedDropStopId,
			input.RequestedStartDate, input.RequestedLatitude, input.RequestedLongitude, input.RequestedGooglePlaceId, estimate);
		if (input.InitialStatus == TransportApplicationStatus.Hold)
			application.ChangeStatus(TransportApplicationStatus.Hold, CurrentUser.Id, input.Remarks);
	}

	public async Task<List<TransportSuggestedRouteDto>> GetSuggestedRoutesAsync(Guid applicationId, Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(GetSuggestedRoutesAsync));
		var application = await GetApplicationForMediumAsync(applicationId, academicMediumId);
		if (application.RequestedPickupStopId.HasValue || application.RequestedDropStopId.HasValue)
		{
			return await GetRouteOptionsAsync(new TransportApplicationRouteOptionsRequestDto
			{
				AcademicMediumId = academicMediumId,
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
			where route.AcademicMediumId == academicMediumId &&
				route.Status == TransportRecordStatus.Active &&
				stop.AcademicMediumId == academicMediumId &&
				stop.Status == TransportRecordStatus.Active &&
				(!application.RequestedStopId.HasValue || routeStop.StopId == application.RequestedStopId.Value)
			select route);

		var routeIds = rows.Select(route => route.Id).Distinct().ToList();
		var routes = await routeRepository.GetListAsync(route => routeIds.Contains(route.Id));
		var routeStops = await GetRouteStopsForRoutesAsync(routeIds, academicMediumId);
		var capacities = await GetRouteCapacityRowsAsync(routeIds, academicMediumId);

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

	public async Task<TransportApplicationDto> AssignRouteStopAsync(Guid applicationId, Guid academicMediumId, AssignTransportApplicationRouteStopDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(AssignRouteStopAsync));
		await dependencyLock.AcquireAsync();
		var application = await GetApplicationForMediumAsync(applicationId, academicMediumId);
		EnsureApplicationEditable(application);

		var existingMemberId = application.ApplicationType == TransportApplicationType.StopChange ? application.MemberId : null;
		await ValidateRouteStopAssignmentAsync(academicMediumId, input.RouteId, input.StopId, existingMemberId);
		var currentAssignment = existingMemberId.HasValue
			? await GetLatestMemberAssignmentAsync(existingMemberId.Value, academicMediumId)
			: null;
		var amount = currentAssignment is { IsCurrent: true }
			&& currentAssignment.RouteId == input.RouteId && currentAssignment.StopId == input.StopId
				? currentAssignment.FeeAmountSnapshot
				: null;
		if (!amount.HasValue)
		{
			var today = await pricingModel.GetSchoolDateAsync(Clock.Now);
			amount = (await ResolveFareAsync(academicMediumId, input.RouteId, input.StopId, today))?.Amount;
		}
		application.AssignRouteStop(input.RouteId, input.StopId, amount);

		await applicationRepository.UpdateAsync(application, autoSave: true);
		return (await MapApplicationsAsync([application])).Single();
	}

	public async Task<TransportApplicationDto> ChangeStatusAsync(Guid applicationId, Guid academicMediumId, ChangeTransportApplicationStatusDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(ChangeStatusAsync));
		await dependencyLock.AcquireAsync();
		var application = await GetApplicationForMediumAsync(applicationId, academicMediumId);

		if (application.Status == TransportApplicationStatus.Approved && input.Status == TransportApplicationStatus.Approved &&
			(!input.RouteId.HasValue || input.RouteId == application.AssignedRouteId) &&
			(!input.PickupStopId.HasValue || input.PickupStopId == application.AssignedPickupStopId) &&
			(!input.DropStopId.HasValue || input.DropStopId == application.AssignedDropStopId) &&
			(!input.EffectiveDate.HasValue || DateOnly.FromDateTime(input.EffectiveDate.Value) == application.EffectiveStartDate))
			return (await MapApplicationsAsync([application])).Single();

		EnsureApplicationEditable(application);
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
		return (await MapApplicationsAsync([application])).Single();
	}

	public async Task<TransportApplicationDto> RetryFinanceAsync(Guid applicationId, Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(RetryFinanceAsync));
		await dependencyLock.AcquireAsync();
		var application = await GetApplicationForMediumAsync(applicationId, academicMediumId);
		if (application.Status != TransportApplicationStatus.Approved || !application.StudentId.HasValue ||
			application.ApprovedAssignmentId is not { } assignmentId)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);

		var assignment = await memberAssignmentRepository.GetAsync(assignmentId);
		if (assignment.AcademicMediumId != academicMediumId || assignment.MemberId != application.MemberId ||
			(!assignment.IsCurrent && (!assignment.FeeAmountSnapshot.HasValue || assignment.EffectiveTo <= assignment.EffectiveFrom)))
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);

		var yearId = await GetAcademicYearIdAsync(academicMediumId);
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
					var owner = ownerId == application.Id ? application : await GetApplicationForMediumAsync(ownerId, academicMediumId);
					var date = DateOnly.FromDateTime(assignment.FareEffectiveFrom ?? assignment.EffectiveFrom);
					await QueueStudentFeeAsync(owner, assignment, yearId, date, period);
				}
			}
		}

		return (await MapApplicationsAsync([application])).Single();
	}

	private async Task ApproveApplicationAsync(TransportApplication application, ChangeTransportApplicationStatusDto input)
	{
		var mediumId = application.AcademicMediumId;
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

		var member = await FindMemberBySourceAsync(mediumId, application.MemberType, application.SourceId);
		if (application.ApplicationType == TransportApplicationType.NewEnrollment && member is { Status: TransportMemberStatus.Active })
			throw new BusinessException(TransportErrorCodes.MemberAlreadyExists).WithData("SourceId", application.SourceId);
		if (application.ApplicationType == TransportApplicationType.StopChange)
		{
			member = application.MemberId.HasValue ? await GetMemberForMediumAsync(application.MemberId.Value, mediumId) : member;
			if (member == null || member.Status != TransportMemberStatus.Active)
				throw new BusinessException(TransportErrorCodes.MemberNotFound).WithData("SourceId", application.SourceId);
		}

		var yearId = await GetAcademicYearIdAsync(mediumId);
		var schoolToday = await pricingModel.GetSchoolDateAsync(Clock.Now);
		var date = input.EffectiveDate is { } suppliedDate
			? DateOnly.FromDateTime(suppliedDate)
			: application.RequestedStartDate ?? schoolToday;
		if (date < application.RequestedStartDate)
			throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		if (!legacy || input.EffectiveDate.HasValue || application.RequestedStartDate.HasValue)
			await EnsureApplicationDateAsync(yearId, date);

		if (legacy)
			await ValidateRouteStopAssignmentAsync(mediumId, routeId.Value, stopId, member?.Id);
		else
		{
			selection.EnsureComplete(application.PickupType);
			await ValidateRouteStopSelectionAsync(mediumId, routeId.Value, selection, member?.Id, ToTimestamp(date));
		}

		var prior = member == null ? null : await GetLatestMemberAssignmentAsync(member.Id, mediumId);
		if (prior is { IsCurrent: true } && date < DateOnly.FromDateTime(prior.EffectiveFrom))
			throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		if (member != null && application.ApplicationType == TransportApplicationType.StopChange &&
			prior is { IsCurrent: true } && prior.RouteId == routeId && prior.StopId == stopId &&
			(prior.PickupStopId.HasValue || prior.DropStopId.HasValue
				? selection == new RequestStopSelection(prior.PickupStopId, prior.DropStopId)
				: selection.StopIds().Length == 1))
		{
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
			return;
		}

		var priorAssignmentId = prior is { IsCurrent: true } ? prior.Id : (Guid?)null;
		var effectiveDate = ToTimestamp(date);
		var fare = await ResolveFareAsync(yearId, routeId.Value, selection, date);
		var snapshot = await GetSourceSnapshotAsync(mediumId, application.MemberType, application.StudentId, application.EmployeeId);
		if (member == null)
		{
			member = new TransportMember(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				mediumId,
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
			await memberRepository.InsertAsync(member, autoSave: false);
		}
		else
		{
			member.UpdateSnapshot(snapshot.Name, snapshot.MemberCode, snapshot.Role, snapshot.ClassName, snapshot.DivisionName, snapshot.PhoneNo, snapshot.PhotoUrl);
			await CloseCurrentMemberAssignmentAsync(member.Id, mediumId, effectiveDate, input.Remarks ?? "Transport reassigned");
		}

		if (date <= schoolToday)
			member.Activate(routeId.Value, stopId, effectiveDate, input.Remarks);
		await memberRepository.UpdateAsync(member, autoSave: false);

		var assignment = new TransportMemberRouteAssignment(
			GuidGenerator.Create(), CurrentTenant.Id, mediumId, member.Id, routeId.Value, stopId,
			application.Id, effectiveDate, fare?.Amount, input.Remarks);
		assignment.RecordServiceStops(selection.Pickup, selection.Drop, priorAssignmentId);
		if (fare != null)
			assignment.RecordPricingVersion(fare.Version.Id, fare.Version.FeePeriod, fare.StopPriceVersionId, fare.SecondStopPriceVersionId);

		await memberAssignmentRepository.InsertAsync(assignment, autoSave: false);
		if (date <= schoolToday)
			await sourceFlags.SetAsync(member.MemberType, member.SourceId, true);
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

	private async Task<Guid> GetAcademicYearIdAsync(Guid mediumId)
	{
		var medium = await academicMediumRepository.GetAsync(mediumId);
		var board = await academicBoardRepository.GetAsync(medium.EducationBoardId);
		return board.AcademicYearId;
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

	private async Task<ResolvedFare?> ResolveFareAsync(Guid mediumId, Guid routeId, Guid stopId, DateOnly effectiveDate)
	{
		var yearId = await GetAcademicYearIdAsync(mediumId);
		return await ResolveFareAsync(yearId, routeId, new RequestStopSelection(stopId, null), effectiveDate);
	}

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

	private async Task<TransportMember> ResolveExistingMemberForStopChangeAsync(Guid academicMediumId, CreateUpdateTransportApplicationDto input)
	{
		TransportMember? member = null;
		if (input.MemberId.HasValue)
		{
			member = await GetMemberForMediumAsync(input.MemberId.Value, academicMediumId);
		}
		else
		{
			var sourceId = input.MemberType == TransportMemberType.Student ? input.StudentId : input.EmployeeId;
			if (sourceId.HasValue)
			{
				member = await FindMemberBySourceAsync(academicMediumId, input.MemberType, sourceId.Value);
			}
		}

		if (member == null || member.Status != TransportMemberStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.MemberNotFound);
		}

		return member;
	}

	private async Task EnsureApplicationCanBeCreatedAsync(
		Guid academicMediumId,
		CreateUpdateTransportApplicationDto input,
		Guid sourceId,
		Guid? existingMemberId)
	{
		var existingMember = existingMemberId.HasValue
			? await memberRepository.FindAsync(existingMemberId.Value)
			: await FindMemberBySourceAsync(academicMediumId, input.MemberType, sourceId);

		if (input.ApplicationType == TransportApplicationType.NewEnrollment &&
			existingMember is { Status: TransportMemberStatus.Active })
		{
			throw new BusinessException(TransportErrorCodes.MemberAlreadyExists)
				.WithData("SourceId", sourceId);
		}

		var query = await applicationRepository.GetQueryableAsync();
		var hasOpenApplication = await AsyncExecuter.AnyAsync(query.Where(application =>
			application.AcademicMediumId == academicMediumId &&
			application.MemberType == input.MemberType &&
			application.ApplicationType == input.ApplicationType &&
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

	private async Task<RouteStopValidation> ValidateRouteStopAssignmentAsync(
		Guid academicMediumId,
		Guid routeId,
		Guid stopId,
		Guid? excludingMemberId)
	{
		var route = await GetActiveRouteForMediumAsync(routeId, academicMediumId);
		var stop = await GetActiveStopForMediumAsync(stopId, academicMediumId);
		var routeStop = await routeStopRepository.FirstOrDefaultAsync(row => row.RouteId == routeId && row.StopId == stopId);
		if (routeStop == null)
		{
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid)
				.WithData("RouteId", routeId)
				.WithData("StopId", stopId);
		}

		var capacity = await GetRouteCapacityAsync(routeId, academicMediumId, excludingMemberId);
		if (capacity.Capacity > 0 && capacity.OccupiedSeats >= capacity.Capacity)
		{
			throw new BusinessException(TransportErrorCodes.ApplicationCapacityExceeded)
				.WithData("RouteId", routeId)
				.WithData("Capacity", capacity.Capacity);
		}

		return new RouteStopValidation(route, stop);
	}

	private async Task ValidateRouteStopSelectionAsync(Guid mediumId, Guid routeId, RequestStopSelection selection,
		Guid? excludingMemberId, DateTime? reserveFrom)
	{
		var route = await GetActiveRouteForMediumAsync(routeId, mediumId);
		var ids = selection.StopIds();
		var links = await routeStopRepository.GetQueryableAsync();
		var stops = await stopRepository.GetQueryableAsync();
		var activeCount = await AsyncExecuter.CountAsync(
			(from link in links
			 join stop in stops on link.StopId equals stop.Id
			 where link.RouteId == routeId && stop.AcademicMediumId == mediumId &&
				stop.Status == TransportRecordStatus.Active && Enumerable.Contains(ids, stop.Id)
			 select stop.Id).Distinct());
		if (route.IsPlanningDraft || activeCount != ids.Length)
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid).WithData("RouteId", routeId);
		var schedules = await GetPublishedScheduleStopsAsync(mediumId, [routeId]);
		if (!GetScheduleMatch(route, selection, schedules).CanAssign)
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid).WithData("RouteId", routeId);
		if (!reserveFrom.HasValue)
			return;

		var capacity = IncludeScheduleCapacity(await GetRouteCapacityAsync(routeId, mediumId, excludingMemberId, reserveFrom),
			routeId, selection, schedules);
		if (capacity.Capacity > 0 && capacity.OccupiedSeats >= capacity.Capacity)
			throw new BusinessException(TransportErrorCodes.ApplicationCapacityExceeded)
				.WithData("RouteId", routeId).WithData("Capacity", capacity.Capacity);
	}

	private async Task<List<PublishedScheduleStop>> GetPublishedScheduleStopsAsync(Guid mediumId, Guid[] routeIds)
	{
		if (routeIds.Length == 0)
			return [];
		var trips = await scheduledTripRepository.GetQueryableAsync();
		var stops = await scheduledTripStopRepository.GetQueryableAsync();
		return await AsyncExecuter.ToListAsync(
			from trip in trips
			join stop in stops on trip.Id equals stop.ScheduledTripId
			where trip.AcademicMediumId == mediumId && trip.PublishedAt != null &&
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

	private async Task<TransportRoute> GetActiveRouteForMediumAsync(Guid routeId, Guid academicMediumId)
	{
		var route = await routeRepository.FindAsync(routeId);
		if (route == null || route.AcademicMediumId != academicMediumId || route.Status != TransportRecordStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid)
				.WithData("RouteId", routeId);
		}

		return route;
	}

	private async Task<TransportStop> GetActiveStopForMediumAsync(Guid stopId, Guid academicMediumId)
	{
		var stop = await stopRepository.FindAsync(stopId);
		if (stop == null || stop.AcademicMediumId != academicMediumId || stop.Status != TransportRecordStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid)
				.WithData("StopId", stopId);
		}

		return stop;
	}

	private async Task<TransportMember> GetMemberForMediumAsync(Guid memberId, Guid academicMediumId)
	{
		var member = await memberRepository.FindAsync(memberId);
		if (member == null || member.AcademicMediumId != academicMediumId)
		{
			throw new EntityNotFoundException(typeof(TransportMember), memberId);
		}

		return member;
	}

	private async Task<TransportApplication> GetApplicationForMediumAsync(Guid applicationId, Guid academicMediumId)
	{
		var application = await applicationRepository.FindAsync(applicationId);
		if (application == null || application.AcademicMediumId != academicMediumId)
		{
			throw new EntityNotFoundException(typeof(TransportApplication), applicationId);
		}

		return application;
	}

	private async Task<TransportMember?> FindMemberBySourceAsync(Guid academicMediumId, TransportMemberType memberType, Guid sourceId)
	{
		var query = await memberRepository.GetQueryableAsync();
		return await AsyncExecuter.FirstOrDefaultAsync(query.Where(member =>
			member.AcademicMediumId == academicMediumId &&
			member.MemberType == memberType &&
			(memberType == TransportMemberType.Student
				? member.StudentId == sourceId
				: member.EmployeeId == sourceId)));
	}

	private async Task CloseCurrentMemberAssignmentAsync(Guid memberId, Guid academicMediumId, DateTime effectiveTo, string? remarks)
	{
		var query = await memberAssignmentRepository.GetQueryableAsync();
		var current = await AsyncExecuter.ToListAsync(query.Where(assignment =>
			assignment.AcademicMediumId == academicMediumId &&
			assignment.MemberId == memberId &&
			assignment.EffectiveTo == null));

		foreach (var assignment in current)
		{
			assignment.Close(effectiveTo, remarks);
			await memberAssignmentRepository.UpdateAsync(assignment, autoSave: false);
		}
	}

	private async Task<TransportMemberRouteAssignment?> GetLatestMemberAssignmentAsync(Guid memberId, Guid academicMediumId)
	{
		var query = await memberAssignmentRepository.GetQueryableAsync();
		return await AsyncExecuter.FirstOrDefaultAsync(
			query
				.Where(assignment =>
					assignment.AcademicMediumId == academicMediumId &&
					assignment.MemberId == memberId)
				.OrderByDescending(assignment => assignment.EffectiveTo == null)
				.ThenByDescending(assignment => assignment.EffectiveFrom)
				.ThenByDescending(assignment => assignment.CreationTime));
	}

	private async Task<MemberSourceSnapshot> GetSourceSnapshotAsync(
		Guid academicMediumId,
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
			if (student.AcademicMediumId != academicMediumId || student.Status is StudentLifeCycleStatusEnum.InActive or StudentLifeCycleStatusEnum.Left)
			{
				throw new BusinessException(TransportErrorCodes.MemberSourceInvalid)
					.WithData("StudentId", studentId.Value);
			}

			return new MemberSourceSnapshot(
				TransportMemberType.Student,
				student.Id,
				GetStudentName(student),
				student.GrNo?.ToString(),
				"Student",
				student.StandardId?.ToString(),
				student.DivisionId?.ToString(),
				student.ContactDetail?.PrimaryContactNo,
				student.PhotoBlobName);
		}

		if (!employeeId.HasValue)
		{
			throw new BusinessException(TransportErrorCodes.MemberSourceInvalid);
		}

		var employee = await employeeRepository.FindAsync(employeeId.Value);
		if (employee == null ||
			(employee.EmployeeStatusType.HasValue && employee.EmployeeStatusType != EmployeeStatusType.Active))
		{
			throw new BusinessException(TransportErrorCodes.MemberSourceInvalid)
				.WithData("EmployeeId", employeeId.Value);
		}

		return new MemberSourceSnapshot(
			TransportMemberType.Employee,
			employee.Id,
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
		var activeSourceIds = await GetSourceIdsWithActiveMembershipAsync(input.AcademicMediumId, TransportMemberType.Student);
		var openSourceIds = await GetSourceIdsWithOpenApplicationAsync(input.AcademicMediumId, TransportMemberType.Student);
		var query = await studentRepository.GetQueryableWithoutAutoIncludesAsync();
		query = query.Where(student =>
			student.AcademicMediumId == input.AcademicMediumId &&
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
			ClassName = student.StandardId?.ToString(),
			DivisionName = student.DivisionId?.ToString(),
			PhoneNo = phoneByStudentId.TryGetValue(student.Id, out var phoneNo) ? phoneNo : null,
			PhotoUrl = student.PhotoBlobName,
			HasActiveMembership = activeSourceIds.Contains(student.Id),
			HasOpenApplication = openSourceIds.Contains(student.Id)
		}).ToList();

		return new CandidateQueryResult(totalCount, rows);
	}

	private async Task PopulateStudentCandidateIdentityAsync(Guid academicMediumId, List<TransportMemberCandidateDto> candidates)
	{
		var ids = candidates.Where(row => row.MemberType == TransportMemberType.Student).Select(row => row.SourceId).ToArray();
		var identities = await studentIdentity.GetAsync(academicMediumId, ids);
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
		}
	}

	private async Task<CandidateQueryResult> GetEmployeeCandidatesAsync(TransportMemberCandidateListRequestDto input, int skipCount, int pageSize)
	{
		var search = NormalizeSearch(input.Search);
		var activeSourceIds = await GetSourceIdsWithActiveMembershipAsync(input.AcademicMediumId, TransportMemberType.Employee);
		var openSourceIds = await GetSourceIdsWithOpenApplicationAsync(input.AcademicMediumId, TransportMemberType.Employee);
		var query = await employeeRepository.GetQueryableAsync();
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

	private async Task<HashSet<Guid>> GetSourceIdsWithActiveMembershipAsync(Guid academicMediumId, TransportMemberType memberType)
	{
		var query = await memberRepository.GetQueryableAsync();
		var sourceIds = await AsyncExecuter.ToListAsync(query
			.Where(member =>
				member.AcademicMediumId == academicMediumId &&
				member.MemberType == memberType &&
				member.Status == TransportMemberStatus.Active)
			.Select(member => member.SourceId));

		return sourceIds.ToHashSet();
	}

	private async Task<HashSet<Guid>> GetSourceIdsWithOpenApplicationAsync(Guid academicMediumId, TransportMemberType memberType)
	{
		var query = await applicationRepository.GetQueryableAsync();
		var sourceIds = await AsyncExecuter.ToListAsync(query
			.Where(application =>
				application.AcademicMediumId == academicMediumId &&
				application.MemberType == memberType &&
				OpenApplicationStatuses.Contains(application.Status))
			.Select(application => application.SourceId));

		return sourceIds.ToHashSet();
	}

	private async Task<RouteCapacityRow> GetRouteCapacityAsync(Guid routeId, Guid academicMediumId, Guid? excludingMemberId,
		DateTime? reserveFrom = null)
	{
		var capacityRows = await GetRouteCapacityRowsAsync([routeId], academicMediumId, excludingMemberId, reserveFrom);
		return capacityRows.TryGetValue(routeId, out var row) ? row : new RouteCapacityRow(0, 0);
	}

	private async Task<IReadOnlyDictionary<Guid, RouteCapacityRow>> GetRouteCapacityRowsAsync(
		List<Guid> routeIds,
		Guid academicMediumId,
		Guid? excludingMemberId = null,
		DateTime? reserveFrom = null)
	{
		if (routeIds.Count == 0)
		{
			return new Dictionary<Guid, RouteCapacityRow>();
		}

		var assignmentQuery = await routeVehicleAssignmentRepository.GetQueryableAsync();
		var currentVehicleAssignments = await AsyncExecuter.ToListAsync(assignmentQuery.Where(assignment =>
			assignment.AcademicMediumId == academicMediumId &&
			assignment.EffectiveTo == null &&
			routeIds.Contains(assignment.RouteId)));

		var vehicleIds = currentVehicleAssignments.Select(assignment => assignment.VehicleId).Distinct().ToList();
		var vehicles = (await vehicleRepository.GetListAsync(vehicle => vehicleIds.Contains(vehicle.Id)))
			.ToDictionary(vehicle => vehicle.Id);

		var memberAssignmentQuery = await memberAssignmentRepository.GetQueryableAsync();
		var currentMemberAssignments = await AsyncExecuter.ToListAsync(memberAssignmentQuery.Where(assignment =>
			assignment.AcademicMediumId == academicMediumId &&
			(assignment.EffectiveTo == null || reserveFrom.HasValue && assignment.EffectiveTo > reserveFrom) &&
			routeIds.Contains(assignment.RouteId) &&
			(!excludingMemberId.HasValue || assignment.MemberId != excludingMemberId.Value)));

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
				var occupied = assignments.Select(assignment => assignment.MemberId).Distinct().Count();
				var pickup = assignments.Where(assignment => assignment.PickupStopId.HasValue || !assignment.DropStopId.HasValue)
					.Select(assignment => assignment.MemberId).Distinct().Count();
				var drop = assignments.Where(assignment => assignment.DropStopId.HasValue || !assignment.PickupStopId.HasValue)
					.Select(assignment => assignment.MemberId).Distinct().Count();
				return new RouteCapacityRow(capacity, occupied, pickup, drop);
			});
	}

	private async Task<IReadOnlyDictionary<Guid, List<TransportRouteStopDto>>> GetRouteStopsForRoutesAsync(List<Guid> routeIds, Guid academicMediumId)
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
			where routeIds.Contains(routeStop.RouteId) && stop.AcademicMediumId == academicMediumId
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
		var identities = await studentIdentity.GetAsync(applications[0].AcademicMediumId,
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
				AcademicMediumId = application.AcademicMediumId,
				ApplicationType = application.ApplicationType,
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
				ClassName = application.ApplicantClassName,
				DivisionName = application.ApplicantDivisionName,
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

	private async Task EnsureCanUseMediumAsync(Guid academicMediumId, string operation)
	{
		await academicMediumRepository.GetAsync(academicMediumId);
		await studentScopeAccessService.EnsureCanAccessMediumAsync(academicMediumId, operation);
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

	private static string GetPrimarySearchTerm(string search) =>
		search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? search;

	private static bool MatchesCandidateSearch(TransportMemberCandidateDto candidate, string search) =>
		Contains(candidate.Name, search) ||
		Contains(candidate.MemberCode, search) ||
		Contains(candidate.Role, search) ||
		Contains(candidate.ClassName, search) ||
		Contains(candidate.DivisionName, search) ||
		Contains(candidate.PhoneNo, search);

	private static bool MatchesMemberSearch(TransportMember member, string search) =>
		Contains(member.DisplayName, search) ||
		Contains(member.MemberCode, search) ||
		Contains(member.Role, search) ||
		Contains(member.ClassName, search) ||
		Contains(member.DivisionName, search) ||
		Contains(member.PhoneNo, search);

	private static bool MatchesApplicationSearch(TransportApplication application, string search) =>
		Contains(application.ApplicantName, search) ||
		Contains(application.ApplicantCode, search) ||
		Contains(application.ApplicantRole, search) ||
		Contains(application.ApplicantClassName, search) ||
		Contains(application.ApplicantDivisionName, search) ||
		Contains(application.ApplicantPhoneNo, search) ||
		Contains(application.AreaLocality, search) ||
		Contains(application.Landmark, search);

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
