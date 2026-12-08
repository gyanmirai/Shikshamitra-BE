using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Examination.Exams.Dtos;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;

namespace ShikshaMitra.Academic.Examination.Exams;

public partial class ExamAppService
{
	public async Task<ExamRoomCapacityDto> GetRoomCapacityAsync(Guid examId)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanAccessExamAsync(exam);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.View);
		return new ExamRoomCapacityDto
		{
			RequiredSeats = await GetRequiredRoomSeatsAsync(exam),
			UsableSeats = await GetUsableRoomSeatsAsync()
		};
	}

	private async Task<Dictionary<Guid, Dictionary<Guid, int>>> GetRequiredRoomSeatsAsync(Exam exam)
	{
		var tenantId = exam.TenantId;
		var divisionIds = exam.ExamDivisions.Select(division => division.DivisionId).Distinct().ToArray();
		await EnsureCanAccessClassDivisionsAsync(exam.StandardId, divisionIds,
			exam.ExamSubjects.Select(subject => subject.SubjectId).ToArray());
		var counts = exam.ExamSubjects.Where(HasRoomSchedule).ToDictionary(subject => subject.SubjectId,
			_ => divisionIds.ToDictionary(id => id, _ => 0));
		if (divisionIds.Length == 0 || counts.Count == 0) return counts;

		var students = await AsyncExecuter.ToListAsync((await studentRepository.GetQueryableAsync())
			.Where(student => student.TenantId == tenantId && student.StandardId == exam.StandardId &&
				student.DivisionId.HasValue && Enumerable.Contains(divisionIds, student.DivisionId.Value))
			.Select(student => new { student.Id, DivisionId = student.DivisionId!.Value }));
		var applicability = await LazyServiceProvider.LazyGetRequiredService<StudentExamSubjectApplicabilityResolver>()
			.ResolveAsync(exam, students.Select(student => student.Id).ToList(), readOnly: true);
		foreach (var student in students)
		{
			foreach (var subjectId in applicability[student.Id])
			{
				if (counts.TryGetValue(subjectId, out var byDivision))
					byDivision[student.DivisionId]++;
			}
		}
		return counts;
	}

	private async Task<Dictionary<Guid, int>> GetUsableRoomSeatsAsync(Guid[]? roomIds = null)
	{
		if (roomIds is { Length: 0 }) return [];
		var tenantId = CurrentTenant.Id;
		var rooms = LazyServiceProvider.LazyGetRequiredService<IRepository<Room, Guid>>();
		using var noTracking = rooms.DisableTracking();
		var query = (await rooms.GetQueryableAsync()).Where(room => room.TenantId == tenantId);
		if (roomIds != null) query = query.Where(room => Enumerable.Contains(roomIds, room.Id));
		var result = await AsyncExecuter.ToListAsync(query);
		return result.ToDictionary(room => room.Id, RoomSeatingLayout.GetUsableCapacity);
	}

	private async Task<List<(Guid SubjectId, List<(Guid DivisionId, List<Guid> RoomIds, int Capacity)> Divisions)>>
		ValidateRoomAssignmentsAsync(Exam exam, IReadOnlyCollection<ExamRoomSubjectDto> input)
	{
		var subjectIds = exam.ExamSubjects.Select(subject => subject.SubjectId).ToHashSet();
		var divisionIds = exam.ExamDivisions.Select(division => division.DivisionId).ToHashSet();
		if (input.Select(subject => subject.SubjectId).Distinct().Count() != input.Count ||
			input.Any(subject => !subjectIds.Contains(subject.SubjectId) ||
				subject.Divisions.Select(division => division.DivisionId).Distinct().Count() != subject.Divisions.Count ||
				subject.Divisions.Any(division => !divisionIds.Contains(division.DivisionId))))
		{
			throw RoomCapacityError("Assign rooms only once for each subject and division in this exam.");
		}

		var bySubject = input.ToDictionary(subject => subject.SubjectId,
			subject => subject.Divisions.ToDictionary(division => division.DivisionId, division => division.RoomIds.Distinct().ToList()));
		var required = await GetRequiredRoomSeatsAsync(exam);
		var usable = await GetUsableRoomSeatsAsync(bySubject.Values.SelectMany(subject => subject.Values)
			.SelectMany(rooms => rooms).Distinct().ToArray());
		if (bySubject.Values.SelectMany(subject => subject.Values).SelectMany(rooms => rooms).Any(id => !usable.ContainsKey(id)))
			throw RoomCapacityError("A selected room is unavailable. Choose another room to continue.");

		var assignments = new List<(Guid, List<(Guid, List<Guid>, int)>)>();
		var demands = new List<ExamRoomDemand>();
		foreach (var subject in exam.ExamSubjects)
		{
			var divisions = new List<(Guid, List<Guid>, int)>();
			foreach (var (divisionId, count) in required.GetValueOrDefault(subject.SubjectId) ?? [])
			{
				var roomIds = bySubject.GetValueOrDefault(subject.SubjectId)?.GetValueOrDefault(divisionId) ?? [];
				var capacity = roomIds.Sum(id => usable[id]);
				if (capacity < count)
					throw await DescribeRoomShortageAsync(subject.SubjectId, divisionId, capacity, count);
				if (roomIds.Count > 0) divisions.Add((divisionId, roomIds, capacity));
				if (count > 0) demands.Add(new ExamRoomDemand(subject, roomIds, count));
			}
			assignments.Add((subject.SubjectId, divisions));
		}

		foreach (var day in demands.GroupBy(demand => demand.Subject.ExamDate!.Value.Date))
		{
			var starts = day.Select(demand => demand.Subject.StartTime!.Value.TimeOfDay).Distinct();
			foreach (var start in starts)
			{
				var sitting = day.Where(demand => demand.Subject.StartTime!.Value.TimeOfDay <= start &&
					demand.Subject.EndTime!.Value.TimeOfDay > start).ToArray();
				if (!CanSeatSimultaneousStudents(sitting, usable))
					throw RoomCapacityError($"Shared rooms cannot seat all {sitting.Sum(demand => demand.Count)} students sitting exams on {day.Key:dd MMM yyyy} at {start:hh\\:mm}. Add rooms with enough seats to continue.");
			}
		}

		return assignments;
	}

	private async Task<AbpValidationException> DescribeRoomShortageAsync(Guid subjectId, Guid divisionId, int capacity, int required)
	{
		var subject = await subjectRepository.FindAsync(subjectId);
		var division = await divisionRepository.FindAsync(divisionId);
		var seats = capacity == 1 ? "seat" : "seats";
		var students = required == 1 ? "student" : "students";
		return RoomCapacityError(
			$"{subject?.Name ?? "Subject"}, division {division?.Name ?? "selected"} has {capacity} usable {seats} for {required} {students}. Add rooms with enough seats to continue.",
			$"roomDetails.{subjectId}.{divisionId}.roomIds");
	}

	private static AbpValidationException RoomCapacityError(string message, string member = "roomDetails") =>
		new([new ValidationResult(message, [member])]);

	private static bool HasRoomSchedule(ExamSubject subject) =>
		subject.ExamDate.HasValue && subject.StartTime.HasValue && subject.EndTime.HasValue;

	private sealed record ExamRoomDemand(ExamSubject Subject, IReadOnlyList<Guid> RoomIds, int Count);

	private static bool CanSeatSimultaneousStudents(ExamRoomDemand[] sitting, IReadOnlyDictionary<Guid, int> usable)
	{
		var memberships = sitting.SelectMany(demand => demand.RoomIds).ToArray();
		var rooms = memberships.Distinct().ToArray();
		if (rooms.Length == memberships.Length) return true;

		// Route each group's demand through its assigned rooms, reserving each room's capacity once.
		var total = sitting.Sum(demand => demand.Count);
		var sink = sitting.Length + rooms.Length + 1;
		var remaining = new int[sink + 1, sink + 1];
		var roomNodes = rooms.Select((id, index) => (id, node: sitting.Length + index + 1))
			.ToDictionary(room => room.id, room => room.node);
		for (var index = 0; index < sitting.Length; index++)
		{
			var group = index + 1;
			var demand = sitting[index];
			remaining[0, group] = demand.Count;
			foreach (var id in demand.RoomIds) remaining[group, roomNodes[id]] = demand.Count;
		}
		foreach (var (id, node) in roomNodes) remaining[node, sink] = usable[id];

		var parents = new int[sink + 1];
		while (total > 0)
		{
			Array.Fill(parents, -1);
			parents[0] = 0;
			var queue = new Queue<int>();
			queue.Enqueue(0);
			while (queue.Count > 0 && parents[sink] == -1)
			{
				var from = queue.Dequeue();
				for (var to = 1; to <= sink; to++)
				{
					if (parents[to] != -1 || remaining[from, to] == 0) continue;
					parents[to] = from;
					queue.Enqueue(to);
				}
			}
			if (parents[sink] == -1) return false;

			var seats = total;
			for (var node = sink; node != 0; node = parents[node])
				seats = Math.Min(seats, remaining[parents[node], node]);
			for (var node = sink; node != 0; node = parents[node])
			{
				remaining[parents[node], node] -= seats;
				remaining[node, parents[node]] += seats;
			}
			total -= seats;
		}
		return true;
	}
}
