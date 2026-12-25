using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Academic.Timetable.Substitutions;

public partial class SubstitutionAppService
{
	// Leave can be approved after a duty is assigned, so check current leave on every read instead of storing a copy.
	private async Task FlagSubstitutesOnLeaveAsync(IReadOnlyList<SubstitutionRequest> rows, IReadOnlyList<SubstitutionDto> dtos)
	{
		var active = rows.Zip(dtos).Where(item => item.First.SubstituteTeacherId.HasValue && item.First.Status is
			SubstitutionStatus.Assigned or SubstitutionStatus.WaitingAck or SubstitutionStatus.Acknowledged).ToList();
		if (active.Count == 0) return;

		var absences = await approvedLeave.ReadAsync(DateOnly.FromDateTime(active.Min(item => item.First.Date)),
			DateOnly.FromDateTime(active.Max(item => item.First.Date)),
			active.Select(item => item.First.SubstituteTeacherId!.Value).ToArray());
		foreach (var (row, dto) in active)
		{
			if (!absences.MayBeAway(row.SubstituteTeacherId, DateOnly.FromDateTime(row.Date), row.StartTime, row.EndTime)) continue;
			dto.ConflictStatus = FormatConflict(SubstitutionConflictStatus.HardBlock);
			dto.ConflictReason = "Substitute is on approved leave. Assign another teacher.";
		}
	}
}
