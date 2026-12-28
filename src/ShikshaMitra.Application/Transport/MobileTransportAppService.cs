using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Mobile;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize]
[RemoteService(false)]
public class MobileTransportAppService(
	MobileAcademicContextAppService context,
	TransportPricingModelReader pricing,
	TransportMemberApplicationAppService workflow,
	TransportRequestStopOptionsAppService stopOptions,
	MobileTransportRequestReader requests,
	MobileTransportJourneyReader journeys) : ApplicationService, IMobileTransportAppService
{
	public async Task<MobileTransportContextDto> GetContextAsync(Guid studentId, Guid? academicYearId)
	{
		var placement = await ResolveAsync(studentId, academicYearId);
		var years = await context.GetYearsForStudentAsync(placement.Student);
		return new(studentId, placement.Year.Id, await pricing.GetSchoolDateAsync(Clock.Now),
			DateOnly.FromDateTime(placement.Year.StartDate), DateOnly.FromDateTime(placement.Year.EndDate),
			years.Select(year => new MobileTransportYearDto(year.Id, year.Name, DateOnly.FromDateTime(year.StartDate),
				DateOnly.FromDateTime(year.EndDate))).ToList());
	}

	public async Task<MobileTransportOverviewDto> GetOverviewAsync(Guid studentId, Guid? academicYearId)
	{
		var placement = await ResolveAsync(studentId, academicYearId);
		var schoolDate = await pricing.GetSchoolDateAsync(Clock.Now);
		var overview = await journeys.GetOverviewAsync(placement, schoolDate);
		var latest = (await requests.GetPageAsync(placement, 1, 1)).Items.FirstOrDefault();
		var pending = await requests.GetPendingCountAsync(placement);
		var serviceStatus = overview.Status is "Active" or "ApprovedFuture" ? overview.Status : pending > 0 ? "Pending" : overview.Status;
		return new(studentId, placement.Year.Id, schoolDate, serviceStatus, pending, overview.Assignment, latest);
	}

	public async Task<PagedResultDto<MobileTransportStopDto>> GetStopsAsync(Guid studentId, Guid? academicYearId,
		string? query, int pageNumber, int pageSize)
	{
		ValidatePage(pageNumber, pageSize);
		if (query?.Length > 250) throw Invalid();
		var placement = await ResolveAsync(studentId, academicYearId);
		var page = await stopOptions.ReadOptionsAsync(new TransportPagedRequestDto
		{
			AcademicYearId = placement.Year.Id, AcademicMediumId = placement.MediumId, Search = query,
			PageNumber = pageNumber, PageSize = pageSize
		});
		return new(page.TotalCount, page.Items.Select(stop => new MobileTransportStopDto(stop.Id,
			stop.StopName, stop.Landmark, stop.Latitude, stop.Longitude, stop.GooglePlaceId, stop.ApproxKmFromSchool)).ToList());
	}

	public async Task<List<TransportRequestNearbyStop>> GetNearbyStopsAsync(Guid studentId, Guid? academicYearId,
		string? placeId, decimal? latitude, decimal? longitude)
	{
		if (placeId?.Length > 512 || latitude.HasValue != longitude.HasValue || latitude is < -90 or > 90 ||
			longitude is < -180 or > 180 || !latitude.HasValue && string.IsNullOrWhiteSpace(placeId))
			throw Invalid();
		var placement = await ResolveAsync(studentId, academicYearId);
		return await stopOptions.ReadNearbyAsync(new TransportRequestNearbyStopsInput
		{
			AcademicYearId = placement.Year.Id, AcademicMediumId = placement.MediumId,
			GooglePlaceId = placeId, Latitude = latitude, Longitude = longitude
		});
	}

	public async Task<List<MobileTransportRouteOptionDto>> GetRouteOptionsAsync(Guid studentId, Guid? academicYearId,
		string service, Guid? pickupStopId, Guid? dropStopId, DateOnly? startDate)
	{
		var rows = await workflow.GetFamilyRouteOptionsAsync(await ResolveAsync(studentId, academicYearId), service,
			pickupStopId, dropStopId, startDate);
		return rows.Select(row => new MobileTransportRouteOptionDto(row.RouteId, row.RouteName, row.RouteCode,
			row.CanAssign == true, row.ServiceCoverage, row.Capacity > 0 ? row.Capacity : null,
			row.Capacity > 0 ? row.OccupiedSeats : null, row.Capacity > 0 ? row.RemainingSeats : null,
			row.Capacity > 0 ? row.PickupRemainingSeats : null, row.Capacity > 0 ? row.DropRemainingSeats : null,
			row.EstimatedFeeAmount, row.FeePeriod, row.PricingModel, row.PickupTime, row.DropTime)).ToList();
	}

	public async Task<PagedResultDto<MobileTransportRequestDto>> GetRequestsAsync(Guid studentId, Guid? academicYearId,
		int pageNumber, int pageSize)
	{
		ValidatePage(pageNumber, pageSize);
		return await requests.GetPageAsync(await ResolveAsync(studentId, academicYearId), pageNumber, pageSize);
	}

	public async Task<MobileTransportRequestDto> GetRequestAsync(Guid studentId, Guid? academicYearId, Guid id) =>
		await requests.GetAsync(await ResolveAsync(studentId, academicYearId), id);

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<MobileTransportRequestDto> CreateRequestAsync(Guid studentId, Guid? academicYearId,
		MobileTransportRequestInput input)
	{
		var placement = await ResolveAsync(studentId, academicYearId);
		var request = await workflow.CreateFamilyRequestAsync(placement, input);
		return await requests.GetAsync(placement, request.Id);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<MobileTransportRequestDto> WithdrawAsync(Guid studentId, Guid? academicYearId, Guid id)
	{
		var placement = await ResolveAsync(studentId, academicYearId);
		var request = await workflow.WithdrawFamilyRequestAsync(placement, id);
		return await requests.GetAsync(placement, request.Id);
	}

	public async Task<MobileTransportJourneyDto> GetJourneyAsync(Guid studentId, Guid? academicYearId, DateOnly? date)
	{
		var schoolDate = await pricing.GetSchoolDateAsync(Clock.Now);
		var placement = await ResolveAsync(studentId, academicYearId, academicYearId == null ? date ?? schoolDate : null);
		var requestedDate = date ?? schoolDate;
		if (!TransportPricingModelReader.CoversDate(placement.Year, requestedDate))
			return new(requestedDate, "NoService", []);
		return await journeys.GetDayAsync(placement, requestedDate, schoolDate);
	}

	public async Task<MobileTransportCalendarDto> GetCalendarAsync(Guid studentId, Guid? academicYearId, string month)
	{
		if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) ||
			first.Year == 9999 && first.Month == 12)
			throw Invalid();
		var placement = await ResolveAsync(studentId, academicYearId);
		if (first.AddMonths(1).AddDays(-1) >= DateOnly.FromDateTime(placement.Year.StartDate) &&
			first <= DateOnly.FromDateTime(placement.Year.EndDate))
			return await journeys.GetMonthAsync(placement, first, await pricing.GetSchoolDateAsync(Clock.Now));
		return new(month, Enumerable.Range(0, DateTime.DaysInMonth(first.Year, first.Month))
			.Select(offset => new MobileTransportCalendarDayDto(first.AddDays(offset), "NoService", "NoService")).ToArray());
	}

	// The existing mobile context verifies the tenant, persisted portal association and enrolled year.
	private Task<MobilePlacement> ResolveAsync(Guid studentId, Guid? academicYearId, DateOnly? date = null) =>
		context.ResolveAsync(new MobileAcademicInput { StudentId = studentId, AcademicYearId = academicYearId }, date);

	private static void ValidatePage(int page, int size)
	{
		if (page < 1 || size is < 1 or > 100) throw Invalid();
	}

	private static BusinessException Invalid() => new(TransportErrorCodes.ApplicationLocationInvalid);
}
