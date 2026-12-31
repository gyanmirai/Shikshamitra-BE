using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.Academic.Timetable;

public class EfCoreTimetableRepository(
    IDbContextProvider<ShikshaMitraDbContext> dbContextProvider
) : EfCoreRepository<ShikshaMitraDbContext, Timetables.Timetable, Guid>(dbContextProvider),
    ITimetableRepository
{
    public async Task<Timetables.Timetable?> FindByStandardAndDivisionAsync(Guid standardId, Guid divisionId)
    {
        var dbSet = await GetDbSetAsync();
        return await dbSet
            .Include(x => x.Slots)
                .ThenInclude(s => s.Subjects)
            .FirstOrDefaultAsync(x => x.StandardId == standardId && x.DivisionId == divisionId);
    }

    public async Task<IReadOnlyList<PublishedTimetableSlot>?> ReadPublishedSlotsAsync(Guid? tenantId,
        Guid standardId, Guid divisionId, Guid mediumId)
    {
        var db = await GetDbContextAsync();
        var query =
            from timetable in db.Set<Timetables.Timetable>()
            where timetable.TenantId == tenantId && timetable.StandardId == standardId &&
                timetable.DivisionId == divisionId && timetable.Status == TimetableStatus.Published
            join slot in db.Set<TimetableSlot>() on timetable.Id equals slot.TimetableId into slotRows
            from slot in slotRows.DefaultIfEmpty()
            join entry in db.Set<TimetableSlotSubject>() on (Guid?)slot!.Id equals entry.TimetableSlotId into entryRows
            from entry in entryRows.DefaultIfEmpty()
            join subject in db.Set<Subject>().Where(x => x.TenantId == tenantId && x.EducationMediumId == mediumId)
                on (Guid?)entry!.SubjectId equals subject.Id into subjectRows
            from subject in subjectRows.DefaultIfEmpty()
            join teacher in db.Set<Employee>().Where(x => x.TenantId == tenantId)
                on entry!.TeacherId equals teacher.Id into teacherRows
            from teacher in teacherRows.DefaultIfEmpty()
            join room in db.Set<Room>().Where(x => x.TenantId == tenantId)
                on entry!.RoomId equals room.Id into roomRows
            from room in roomRows.DefaultIfEmpty()
            select new
            {
                SlotId = (Guid?)slot!.Id,
                Day = (TimetableDayOfWeek?)slot.Day,
                Sequence = (int?)slot.Sequence,
                StartTime = (TimeOnly?)slot.StartTime,
                EndTime = (TimeOnly?)slot.EndTime,
                Type = (SlotType?)slot.SlotType,
                slot.ElectiveGroupId,
                SubjectId = (Guid?)entry!.SubjectId,
                SubjectName = subject!.Name,
                subject.Color,
                Status = (SubjectMasterStatus?)subject.Status,
                TeacherId = (Guid?)teacher!.Id,
                teacher.FirstName,
                teacher.LastName,
                room!.RoomName
            };
        var rows = await query.ToListAsync();
        // A published week without saved slots can still display configured breaks.
        if (rows.Count == 0)
            return null;

        return rows.Where(row => row.SlotId.HasValue).GroupBy(row => row.SlotId)
            .Select(group =>
            {
                var slot = group.First();
                var subjects = group.Where(row => row.SubjectId.HasValue)
                    .Select(row => new PublishedTimetableSubject(row.SubjectId!.Value, row.SubjectName,
                        row.Color, row.Status,
                        row.TeacherId.HasValue
                            ? string.Join(" ", new[] { row.FirstName, row.LastName }.Where(name => !string.IsNullOrWhiteSpace(name)))
                            : null,
                        row.RoomName)).ToList();
                return new PublishedTimetableSlot(slot.Day!.Value, slot.Sequence!.Value, slot.StartTime!.Value,
                    slot.EndTime!.Value, slot.Type!.Value, slot.ElectiveGroupId, subjects);
            }).ToList();
    }

    public async Task<List<Timetables.Timetable>> GetByStandardIdAsync(Guid standardId)
    {
        var dbSet = await GetDbSetAsync();
        return await dbSet
            .Include(x => x.Slots)
                .ThenInclude(s => s.Subjects)
            .Where(x => x.StandardId == standardId)
            .ToListAsync();
    }

    public async Task<List<Timetables.Timetable>> GetByEmployeeIdAsync(Guid employeeId, Guid? academicYearId = null)
    {
        var dbSet = await GetDbSetAsync();
        var query = dbSet
            .Include(x => x.Slots)
                .ThenInclude(s => s.Subjects)
            .Where(x => x.Slots.Any(slot => slot.Subjects.Any(subject => subject.TeacherId == employeeId)));

        if (academicYearId.HasValue)
        {
            var dbContext = await GetDbContextAsync();
            var standardIds = dbContext.Set<Standard>()
                .Where(s => s.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == academicYearId.Value)
                .Select(s => s.Id);

            query = query.Where(x => standardIds.Contains(x.StandardId));
        }

        return await query.ToListAsync();
    }

    public async Task<List<Timetables.Timetable>> GetAllWithSlotsAsync()
    {
        var dbSet = await GetDbSetAsync();
        return await dbSet
            .Include(x => x.Slots)
                .ThenInclude(s => s.Subjects)
            .ToListAsync();
    }

    public async Task<List<TimetableConflictCandidate>> GetRoomOccupationsAsync(
        IReadOnlyCollection<Guid> roomIds,
        TimetableDayOfWeek day,
        TimeOnly startTime,
        TimeOnly endTime)
    {
        if (roomIds.Count == 0) return [];

        // Child slots have no TenantId; begin at the ABP-filtered timetable root.
        var roomIdArray = roomIds.ToArray();
        var dbSet = await GetDbSetAsync();
        var query = from timetable in dbSet.AsNoTracking()
                    where timetable.Status == TimetableStatus.Published
                    from slot in timetable.Slots
                    where slot.Day == day && slot.StartTime < endTime && slot.EndTime > startTime
                    from subject in slot.Subjects
                    where subject.RoomId.HasValue && Enumerable.Contains(roomIdArray, subject.RoomId.Value)
                    orderby timetable.Id, slot.Id, subject.Id
                    select new TimetableConflictCandidate(
                        timetable.StandardId,
                        timetable.DivisionId,
                        subject.SubjectId,
                        slot.Day,
                        slot.StartTime,
                        slot.EndTime,
                        subject.TeacherId,
                        subject.RoomId);

        return await query.ToListAsync();
    }

    public async Task<List<TimetableConflictCandidate>> GetConflictCandidatesAsync(
        Guid standardId,
        Guid divisionId,
        IReadOnlyCollection<TimetableDayOfWeek> days,
        TimeOnly startTime,
        TimeOnly endTime,
        IReadOnlyCollection<Guid> teacherIds,
        IReadOnlyCollection<Guid> roomIds)
    {
        if (days.Count == 0 || (teacherIds.Count == 0 && roomIds.Count == 0))
        {
            return [];
        }

        // Child slot entities have no TenantId. Always begin at the ABP-filtered root;
        // conflicts also include other classes outside the caller's display scope.
        var dbSet = await GetDbSetAsync();
        var db = await GetDbContextAsync();
        var standards = db.Set<Standard>().AsNoTracking();
        var targetYearId = await standards.Where(standard => standard.Id == standardId)
            .Select(standard => (Guid?)standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId)
            .SingleOrDefaultAsync();
        var published = dbSet.AsNoTracking().Where(timetable =>
            timetable.Status == TimetableStatus.Published &&
            (timetable.StandardId != standardId || timetable.DivisionId != divisionId));
        if (targetYearId.HasValue)
        {
            var sameYearStandards = standards
                .Where(standard => standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == targetYearId.Value)
                .Select(standard => standard.Id);
            published = published.Where(timetable => sameYearStandards.Contains(timetable.StandardId));
        }
        var query = from timetable in published
                    from slot in timetable.Slots
                    where days.Contains(slot.Day) && slot.StartTime < endTime && slot.EndTime > startTime
                    from subject in slot.Subjects
                    where (subject.TeacherId.HasValue && teacherIds.Contains(subject.TeacherId.Value)) ||
                          (subject.RoomId.HasValue && roomIds.Contains(subject.RoomId.Value))
                    orderby timetable.Id, slot.Id, subject.Id
                    select new TimetableConflictCandidate(
                        timetable.StandardId,
                        timetable.DivisionId,
                        subject.SubjectId,
                        slot.Day,
                        slot.StartTime,
                        slot.EndTime,
                        subject.TeacherId,
                        subject.RoomId);

        return await query.ToListAsync();
    }

    public override async Task<IQueryable<Timetables.Timetable>> WithDetailsAsync()
    {
        return (await GetQueryableAsync())
            .Include(x => x.Slots)
                .ThenInclude(s => s.Subjects);
    }
}
