using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities.Events;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus;
using Volo.Abp.Linq;

namespace ShikshaMitra.Academic.Timetable.RoomAvailability;

public class CalendarDayChangedEventHandler 
    : ILocalEventHandler<EntityCreatedEventData<AcademicCalendarDay>>,
      ILocalEventHandler<EntityUpdatedEventData<AcademicCalendarDay>>,
      ITransientDependency
{
    private readonly IRepository<RoomReservation, Guid> _reservationRepository;
    private readonly IRepository<CalendarImpactLog, Guid> _impactRepository;
    private readonly IRepository<AcademicCalendar, Guid> _calendarRepository;
    private readonly IRepository<Standard, Guid> _standardRepository;
    private readonly IRepository<Division, Guid> _divisionRepository;
    private readonly IAsyncQueryableExecuter _queries;

    public CalendarDayChangedEventHandler(
        IRepository<RoomReservation, Guid> reservationRepository,
        IRepository<CalendarImpactLog, Guid> impactRepository,
        IRepository<AcademicCalendar, Guid> calendarRepository,
        IRepository<Standard, Guid> standardRepository,
        IRepository<Division, Guid> divisionRepository,
        IAsyncQueryableExecuter queries)
    {
        _reservationRepository = reservationRepository;
        _impactRepository = impactRepository;
        _calendarRepository = calendarRepository;
        _standardRepository = standardRepository;
        _divisionRepository = divisionRepository;
        _queries = queries;
    }

    public async Task HandleEventAsync(EntityCreatedEventData<AcademicCalendarDay> eventData)
    {
        await ProcessCalendarImpactAsync(eventData.Entity);
    }

    public async Task HandleEventAsync(EntityUpdatedEventData<AcademicCalendarDay> eventData)
    {
        await ProcessCalendarImpactAsync(eventData.Entity);
    }

    private async Task ProcessCalendarImpactAsync(AcademicCalendarDay day)
    {
        if (day.Status != CalendarDayStatus.Active) return;
        if (!day.AutoScanImpacts) return;
        if (!CalendarDayBlockingRules.BlocksTimetable(day.DayType)) return;
        if (day.DayType is not (DayType.EmergencyClosure or DayType.Holiday)) return;
        var calendar = await _calendarRepository.FindAsync(day.AcademicCalendarId);
        if (calendar == null || calendar.TenantId != day.TenantId) return;

        // Query active reservations overlapping the blocked date
        var affectedReservations = await _reservationRepository.GetListAsync(r =>
            r.TenantId == day.TenantId && r.Date == day.Date.Date &&
            (r.Status == RoomReservationStatus.Approved ||
             r.Status == RoomReservationStatus.Active ||
             r.Status == RoomReservationStatus.PendingApproval)
        );

        if (day.StartTime.HasValue && day.EndTime.HasValue)
            affectedReservations = affectedReservations.Where(reservation =>
                reservation.StartTime < day.EndTime.Value && reservation.EndTime > day.StartTime.Value).ToList();

        if (!day.AppliesToAll)
        {
            affectedReservations = affectedReservations
                .Where(r => r.StandardId == day.StandardId && 
                           (!day.DivisionId.HasValue || r.DivisionId == day.DivisionId))
                .ToList();
        }

        if (calendar.AcademicMediumId is Guid mediumId && mediumId != Guid.Empty)
        {
            var standards = (await _standardRepository.GetQueryableAsync()).Where(standard =>
                standard.TenantId == day.TenantId && standard.EducationMediumStage.EducationMediumId == mediumId);
            var standardIds = (await _queries.ToListAsync(standards.Select(standard => standard.Id))).ToHashSet();
            var divisionIds = (await _queries.ToListAsync((await _divisionRepository.GetQueryableAsync())
                .Where(division => division.TenantId == day.TenantId && standardIds.Contains(division.StandardId))
                .Select(division => division.Id))).ToHashSet();
            affectedReservations = affectedReservations.Where(reservation => reservation.StandardId.HasValue
                ? standardIds.Contains(reservation.StandardId.Value)
                : reservation.DivisionId.HasValue
                    ? divisionIds.Contains(reservation.DivisionId.Value)
                    : reservation.GetCalendarMediumId() == mediumId).ToList();
        }

        foreach (var reservation in affectedReservations)
        {
            reservation.Cancel(Guid.Empty, $"Cancelled automatically: Overlaps with Calendar Event '{day.Title}' ({day.DayType})");
            await _reservationRepository.UpdateAsync(reservation);

            var impact = new CalendarImpactLog(
                Guid.NewGuid(),
                day.TenantId,
                day.Id,
                CalendarImpactType.TimetableSlot,
                $"Room Reservation Overlap: {reservation.Purpose}",
                day.Date,
                $"Room Reservation ID {reservation.Id} auto-cancelled due to Calendar Day Block: {day.Title}"
            );
            impact.Resolve(Guid.Empty, "Reservation cancelled automatically by System.");
            await _impactRepository.InsertAsync(impact);
        }
    }
}
