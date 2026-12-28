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

	private static BusinessException Invalid() => new(TransportErrorCodes.ApplicationLocationInvalid);
}
