using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

/// <summary>
/// Reads approved leave as absence windows. Callers get no leave type, reason or remarks,
/// so timetable screens can use it without exposing HR details.
/// </summary>
public class ApprovedLeaveAbsenceReader(IEmployeeLeaveRepository leaves, IRepository<Employee, Guid> employees)
	: DomainService
{
	/// <param name="start">First school date to check.</param>
	/// <param name="end">Last school date to check.</param>
	/// <param name="teacherReferences">Employee or linked login IDs. Null reads every employee in the school.</param>
	public async Task<ApprovedLeaveAbsences> ReadAsync(DateOnly start, DateOnly end,
		IReadOnlyCollection<Guid>? teacherReferences = null)
	{
		if (teacherReferences is { Count: 0 }) return new([]);

		var staff = await employees.GetQueryableAsync();
		if (teacherReferences is not null)
		{
			var ids = teacherReferences.Distinct().ToArray();
			staff = staff.Where(employee => Enumerable.Contains(ids, employee.Id) ||
				employee.UserId.HasValue && Enumerable.Contains(ids, employee.UserId.Value));
		}

		var query = from leave in await leaves.GetQueryableAsync()
			join employee in staff on leave.EmployeeId equals employee.Id
			where leave.Status == EmployeeLeaveStatusType.Approved && leave.StartDateOnly <= end && leave.EndDateOnly >= start
			select new ApprovedLeaveAbsence(employee.Id, employee.UserId, leave.StartDateOnly, leave.EndDateOnly,
				leave.HalfDay, leave.ApprovedLeaveStart, leave.ApprovedLeaveEnd);
		return new(await AsyncExecuter.ToListAsync(query));
	}
}

public sealed record ApprovedLeaveAbsence(Guid EmployeeId, Guid? UserId, DateOnly StartDate, DateOnly EndDate,
	bool HalfDay, TimeOnly? LeaveStart, TimeOnly? LeaveEnd)
{
	/// <summary>Older half days have no recorded hours, so nobody can tell which periods are free.</summary>
	public bool HoursUnknown => HalfDay && !(LeaveStart < LeaveEnd);

	public bool Overlaps(DateOnly date, TimeOnly start, TimeOnly end) =>
		StartDate <= date && EndDate >= date && (!HalfDay || HoursUnknown || LeaveStart < end && LeaveEnd > start);
}

public sealed class ApprovedLeaveAbsences(IReadOnlyCollection<ApprovedLeaveAbsence> absences)
{
	private readonly ILookup<Guid, ApprovedLeaveAbsence> byReference = absences
		.SelectMany(absence => new[] { absence.EmployeeId, absence.UserId }.OfType<Guid>().Distinct()
			.Select(id => (Id: id, Absence: absence)))
		.ToLookup(item => item.Id, item => item.Absence);

	/// <summary>True when the teacher may be away for any part of the interval.</summary>
	public bool MayBeAway(Guid? teacherReference, DateOnly date, TimeOnly start, TimeOnly end) =>
		teacherReference is Guid id && byReference[id].Any(absence => absence.Overlaps(date, start, end));

	/// <summary>True only when recorded leave covers part of the interval. Half days without hours are ignored.</summary>
	public bool IsAway(Guid? teacherReference, DateOnly date, TimeOnly start, TimeOnly end) =>
		teacherReference is Guid id && byReference[id].Any(absence => !absence.HoursUnknown && absence.Overlaps(date, start, end));
}
