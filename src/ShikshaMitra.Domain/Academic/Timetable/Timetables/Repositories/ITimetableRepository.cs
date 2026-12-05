using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Timetable.Timetables;

public interface ITimetableRepository : IRepository<Timetable, Guid>
{
    Task<Timetable?> FindByStandardAndDivisionAsync(Guid standardId, Guid divisionId);

    Task<IReadOnlyList<PublishedTimetableSlot>?> ReadPublishedSlotsAsync(Guid? tenantId,
        Guid standardId, Guid divisionId, Guid mediumId);

    Task<List<Timetable>> GetByStandardIdAsync(Guid standardId);

    Task<List<Timetable>> GetByEmployeeIdAsync(Guid employeeId, Guid? academicYearId = null);

    Task<List<Timetable>> GetAllWithSlotsAsync();

    Task<List<TimetableConflictCandidate>> GetRoomOccupationsAsync(
        IReadOnlyCollection<Guid> roomIds,
        TimetableDayOfWeek day,
        TimeOnly startTime,
        TimeOnly endTime);

    Task<List<TimetableConflictCandidate>> GetConflictCandidatesAsync(
        Guid standardId,
        Guid divisionId,
        IReadOnlyCollection<TimetableDayOfWeek> days,
        TimeOnly startTime,
        TimeOnly endTime,
        IReadOnlyCollection<Guid> teacherIds,
        IReadOnlyCollection<Guid> roomIds);
}
