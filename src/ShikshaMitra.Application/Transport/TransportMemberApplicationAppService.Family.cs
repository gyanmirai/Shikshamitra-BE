using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Students;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.Transport;

public partial class TransportMemberApplicationAppService
{
	// Internal workflow shared with the authorized family facade. A family caller never passes
	// a member, employee, tenant, origin or approval status from the client.
	internal async Task<TransportApplication> CreateFamilyRequestAsync(MobilePlacement placement, MobileTransportRequestInput request)
	{
		var student = placement.Student;
		var yearId = placement.Year.Id;
		var today = await pricingModel.GetSchoolDateAsync(Clock.Now);
		if (student.TenantId != CurrentTenant.Id || !CurrentUser.Id.HasValue || request.ClientRequestKey == Guid.Empty)
			throw new BusinessException(TransportErrorCodes.MemberSourceInvalid);
		await dependencyLock.AcquireAsync();
		var actor = CurrentUser.Id.Value;
		request.PickupLocation = request.PickupLocation?.Normalize();
		request.DropLocation = request.DropLocation?.Normalize();
		var existing = await applicationRepository.GetListAsync(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == yearId && row.StudentId == student.Id && row.MemberType == TransportMemberType.Student);
		var replay = existing.FirstOrDefault(row => row.GetRequestSource() is "ParentApp" or "StudentApp" &&
			row.GetFamilyRequestKey() == request.ClientRequestKey);
		if (replay != null)
		{
			var originalActor = Guid.TryParse(replay.GetProperty<string>("FamilyRequestActorId"), out var recordedActor)
				? recordedActor : replay.CreatorId;
			if (originalActor != actor || !MatchesOriginalFamilyRequest(replay, request))
				throw new BusinessException(TransportErrorCodes.ApplicationDuplicate);
			return replay;
		}

		if (student.AcademicYearId != yearId || student.Status is StudentLifeCycleStatusEnum.InActive or StudentLifeCycleStatusEnum.Left)
			throw new BusinessException(TransportErrorCodes.MemberSourceInvalid);
		if (request.RequestedStartDate < today ||
			(request.ApplicationType == "StopChange" && request.RequestedStartDate == today) ||
			!TransportPricingModelReader.CoversDate(placement.Year, request.RequestedStartDate))
			throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		if (request.ApplicationType is not ("NewEnrollment" or "StopChange" or "RouteTransfer") || request.Notes?.Length > 500)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		if (request.Service is not ("Pickup" or "Drop" or "Both"))
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid);

		var type = Enum.Parse<TransportApplicationType>(request.ApplicationType);
		ValidateFamilyLocation(request.Service is "Pickup" or "Both", request.PickupStopId, request.PickupLocation);
		ValidateFamilyLocation(request.Service is "Drop" or "Both", request.DropStopId, request.DropLocation);
		var selection = new RequestStopSelection(request.PickupStopId, request.DropStopId);
		if (request.PreferredRouteId.HasValue)
			selection.EnsureComplete(request.Service);

		var member = await FindMemberBySourceCoreAsync(yearId, TransportMemberType.Student, student.Id);
		if (type != TransportApplicationType.NewEnrollment)
		{
			if (member?.Status != TransportMemberStatus.Active)
				throw new BusinessException(TransportErrorCodes.MemberNotFound);
			var active = await GetLatestMemberAssignmentAsync(member.Id, yearId);
			if (active == null || !active.IsCurrent || active.EffectiveFrom > ToTimestamp(today))
				throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
		}
		if (type == TransportApplicationType.NewEnrollment && member != null)
		{
			var currentAssignment = await GetLatestMemberAssignmentAsync(member.Id, yearId);
			if (currentAssignment is { IsCurrent: true })
				throw new BusinessException(TransportErrorCodes.MemberAlreadyExists);
		}

		var representative = request.PickupLocation ?? request.DropLocation;
		var input = new CreateUpdateTransportApplicationDto
		{
			ApplicationType = type, MemberType = TransportMemberType.Student, StudentId = student.Id,
			MemberId = type == TransportApplicationType.NewEnrollment ? null : member!.Id,
			PickupType = request.Service, PreferredRouteId = request.PreferredRouteId,
			RequestedStopId = selection.Representative, RequestedPickupStopId = selection.Pickup, RequestedDropStopId = selection.Drop,
			RequestedStartDate = request.RequestedStartDate, RequestedLatitude = representative?.Latitude,
			RequestedLongitude = representative?.Longitude, RequestedGooglePlaceId = representative?.GooglePlaceId,
			Landmark = representative?.Landmark, AreaLocality = representative?.Locality,
			AddressLine1 = representative?.Address, Description = request.Notes, InitialStatus = TransportApplicationStatus.Pending
		};
		await EnsureApplicationCanBeCreatedAsync(yearId, input, student.Id, input.MemberId, family: true);
		var estimate = await ValidateRequestPreferencesAsync(yearId, input);
		if (request.PreferredRouteId is { } selectedRoute)
			await EnsureFamilyPublishedRouteAsync(yearId, selectedRoute, selection);
		if (type == TransportApplicationType.RouteTransfer)
		{
			var prior = await GetLatestMemberAssignmentAsync(member!.Id, yearId);
			if (prior == null || !prior.IsCurrent || prior.EffectiveFrom > ToTimestamp(today) ||
				prior.RouteId == request.PreferredRouteId)
				throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
			var original = await GetAssignmentSelectionAsync(prior);
			if (original.Pickup.HasValue != (request.Service is "Pickup" or "Both") ||
				original.Drop.HasValue != (request.Service is "Drop" or "Both"))
				throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);
			if (request.PreferredRouteId is { } routeId)
				await EnsureTransferDestinationAsync(yearId, routeId, selection, request.RequestedStartDate, false);
			input.TransferSourceAssignmentId = prior.Id;
			if (string.IsNullOrWhiteSpace(input.Description)) input.Description = "Family route transfer request";
			// Staff retain their existing confirmation/approval requirement, even for a family request.
		}

		var snapshot = new MemberSourceSnapshot(TransportMemberType.Student, student.Id, placement.MediumId,
			GetStudentName(student), student.GrNo?.ToString(), "Student", placement.StandardName, placement.DivisionName,
			student.ContactDetail?.PrimaryContactNo, student.PhotoBlobName);
		return await InsertRequestAsync(yearId, input, snapshot, estimate,
			placement.IsGuardian ? "ParentApp" : "StudentApp", request);
	}

	private static bool MatchesOriginalFamilyRequest(TransportApplication application, MobileTransportRequestInput request) =>
		application.ApplicationType.ToString() == request.ApplicationType &&
		application.GetProperty<string>("FamilyOriginalService") == request.Service &&
		application.GetProperty<string>("FamilyOriginalStartDate") == request.RequestedStartDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) &&
		(application.GetProperty<string>("FamilyOriginalNotes") ?? string.Empty) == (request.Notes?.Trim() ?? string.Empty) &&
		application.GetOriginalRequestedPickupStopId() == request.PickupStopId &&
		application.GetOriginalRequestedDropStopId() == request.DropStopId &&
		application.GetOriginalPreferredRouteId() == request.PreferredRouteId &&
		application.GetRequestedPickupLocation() == request.PickupLocation &&
		application.GetRequestedDropLocation() == request.DropLocation;

	private static void ValidateFamilyLocation(bool required, Guid? stopId, TransportRequestedLocation? location)
	{
		if (stopId == Guid.Empty || !required && (stopId.HasValue || location?.HasDetails == true) ||
			required && !stopId.HasValue && location?.HasDetails != true)
			throw new BusinessException(TransportErrorCodes.ApplicationLocationInvalid);
	}

	private async Task EnsureFamilyPublishedRouteAsync(Guid yearId, Guid routeId, RequestStopSelection selection)
	{
		var directions = await AsyncExecuter.ToListAsync(from trip in await scheduledTripRepository.GetQueryableAsync()
			join stop in await scheduledTripStopRepository.GetQueryableAsync() on trip.Id equals stop.ScheduledTripId
			where trip.TenantId == CurrentTenant.Id && stop.TenantId == CurrentTenant.Id && trip.AcademicYearId == yearId &&
				trip.RouteId == routeId && trip.PublishedAt.HasValue && !trip.NeedsReview &&
				(trip.Direction == "Pickup" && stop.StopId == selection.Pickup || trip.Direction == "Drop" && stop.StopId == selection.Drop)
			select trip.Direction);
		if (selection.Pickup.HasValue && !directions.Contains("Pickup") || selection.Drop.HasValue && !directions.Contains("Drop"))
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid);
	}

	internal async Task<TransportApplication> WithdrawFamilyRequestAsync(MobilePlacement placement, Guid id)
	{
		await dependencyLock.AcquireAsync();
		var request = await applicationRepository.FindAsync(row => row.Id == id && row.TenantId == CurrentTenant.Id &&
			row.StudentId == placement.Student.Id && row.AcademicYearId == placement.Year.Id && row.MemberType == TransportMemberType.Student)
			?? throw new EntityNotFoundException(typeof(TransportApplication), id);
		if (request.GetRequestSource() == "Staff") throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		if (request.Status == TransportApplicationStatus.Cancelled) return request;
		EnsureApplicationEditable(request);
		var reviewer = request.ReviewedById;
		request.ChangeStatus(TransportApplicationStatus.Cancelled, CurrentUser.Id, "Withdrawn by family");
		await applicationRepository.UpdateAsync(request, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportRequestNotificationCapture>().CaptureAsync(request);
		await LazyServiceProvider.LazyGetRequiredService<TransportRequestDiscussionAppService>().AddFamilyActivityAsync(
			new RequestSubject(request.Id, placement.Student.Id, placement.Year.Id, request.AcademicMediumId, false, reviewer),
			"Request withdrawn by family.", placement.IsGuardian ? "Parent" : "Student");
		return request;
	}

	internal async Task<List<TransportSuggestedRouteDto>> GetFamilyRouteOptionsAsync(MobilePlacement placement,
		string service, Guid? pickupStopId, Guid? dropStopId, DateOnly? startDate)
	{
		if (service is not ("Pickup" or "Drop" or "Both"))
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid);
		var selection = new RequestStopSelection(pickupStopId, dropStopId);
		if ((service is "Pickup" or "Both") != pickupStopId.HasValue || (service is "Drop" or "Both") != dropStopId.HasValue)
			return [];
		if (startDate.HasValue && !TransportPricingModelReader.CoversDate(placement.Year, startDate.Value))
			throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		var options = await ReadRouteOptionsAsync(new TransportApplicationRouteOptionsRequestDto
		{
			AcademicYearId = placement.Year.Id, AcademicMediumId = placement.MediumId, PickupType = service,
			PickupStopId = pickupStopId, DropStopId = dropStopId, EffectiveDate = startDate
		});
		var routeIds = options.Select(row => row.RouteId).ToArray();
		if (routeIds.Length == 0) return [];
		var ids = selection.StopIds();
		var scheduledStops = await AsyncExecuter.ToListAsync(from trip in await scheduledTripRepository.GetQueryableAsync()
			join stop in await scheduledTripStopRepository.GetQueryableAsync() on trip.Id equals stop.ScheduledTripId
			where trip.AcademicYearId == placement.Year.Id && trip.PublishedAt.HasValue && !trip.NeedsReview &&
				Enumerable.Contains(routeIds, trip.RouteId) && Enumerable.Contains(ids, stop.StopId)
			orderby trip.StartTime, stop.Order, trip.Id
			select new { trip.RouteId, trip.Direction, stop.StopId, Time = stop.ArrivalTime ?? stop.DepartureTime });
		var byRoute = scheduledStops.ToLookup(row => row.RouteId);
		foreach (var option in options)
		{
			var schedules = byRoute[option.RouteId];
			var pickup = schedules.FirstOrDefault(row => row.Direction == "Pickup" && row.StopId == pickupStopId);
			var drop = schedules.FirstOrDefault(row => row.Direction == "Drop" && row.StopId == dropStopId);
			option.PickupTime = pickup?.Time;
			option.DropTime = drop?.Time;
			option.CanAssign = option.CanAssign == true && (!pickupStopId.HasValue || pickup != null) &&
				(!dropStopId.HasValue || drop != null);
		}
		return options.Where(row => row.CanAssign == true).ToList();
	}
}
