using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.Academic.Examination.Exams;

namespace ShikshaMitra.Academic.Examination.SeatAllocation;

public partial class ExamSeatAllocationAppService
{
    private static Dictionary<Guid, HashSet<Guid>> GetAssignedRoomsByDivision(IEnumerable<ExamSubject> subjects) =>
        subjects.SelectMany(subject => subject.RoomAssignments)
            .GroupBy(assignment => assignment.DivisionId)
            .ToDictionary(group => group.Key, group => group.SelectMany(assignment => assignment.RoomIds).ToHashSet());

    private static ILookup<Guid, Guid> GetAssignedDivisionsByRoom(IEnumerable<ExamSubject> subjects) =>
        subjects.SelectMany(subject => subject.RoomAssignments)
            .SelectMany(assignment => assignment.RoomIds.Select(roomId => (roomId, assignment.DivisionId)))
            .ToLookup(assignment => assignment.roomId, assignment => assignment.DivisionId);

    private static Dictionary<Guid, List<SeatingRosterStudent>> AllocateStudentsToRooms(
        List<SeatingRosterStudent> students,
        Dictionary<Guid, int> capacityByRoom,
        Dictionary<Guid, HashSet<Guid>>? assignedRoomsByDivision)
    {
        var studentsByRoom = capacityByRoom.Keys.ToDictionary(id => id, _ => new List<SeatingRosterStudent>());
        var rooms = capacityByRoom.Keys.ToArray();
        var availableRoomsByDivision = assignedRoomsByDivision?.ToDictionary(
            pair => pair.Key, pair => rooms.Where(pair.Value.Contains).ToArray());
        var remainingCapacity = capacityByRoom.Values.Sum();

        Guid[] AllowedRooms(SeatingRosterStudent student) => availableRoomsByDivision == null
            ? rooms
            : availableRoomsByDivision.GetValueOrDefault(student.DivisionId ?? Guid.Empty) ?? [];

        bool TryPlace(SeatingRosterStudent student, HashSet<Guid> visitedRooms)
        {
            var allowedRooms = AllowedRooms(student);
            foreach (var roomId in allowedRooms)
            {
                if (visitedRooms.Contains(roomId) || studentsByRoom[roomId].Count >= capacityByRoom[roomId])
                    continue;
                studentsByRoom[roomId].Add(student);
                return true;
            }

            if (availableRoomsByDivision == null)
                return false;

            // Reassign a student in a shared room if another permitted room has space.
            // This prevents a flexible division from consuming the only room of another division.
            foreach (var roomId in allowedRooms)
            {
                if (!visitedRooms.Add(roomId))
                    continue;
                var occupants = studentsByRoom[roomId];
                for (var index = occupants.Count - 1; index >= 0; index--)
                {
                    if (!TryPlace(occupants[index], visitedRooms))
                        continue;
                    occupants[index] = student;
                    return true;
                }
            }
            return false;
        }

        foreach (var student in students)
        {
            if (remainingCapacity == 0)
                break;
            if (TryPlace(student, []))
                remainingCapacity--;
        }

        // Moving students between permitted rooms must preserve the requested order within each room.
        var studentOrder = students.Select((student, index) => (student.Id, index))
            .ToDictionary(pair => pair.Id, pair => pair.index);
        foreach (var occupants in studentsByRoom.Values)
            occupants.Sort((left, right) => studentOrder[left.Id].CompareTo(studentOrder[right.Id]));
        return studentsByRoom;
    }

    private static bool UsesAssignedDivisionRooms(string? rulesJson)
    {
        if (string.IsNullOrWhiteSpace(rulesJson))
            return false;
        try
        {
            using var document = JsonDocument.Parse(rulesJson);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.EnumerateObject().Any(property =>
                    property.Name.Equals("mixDivisions", StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.False);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
