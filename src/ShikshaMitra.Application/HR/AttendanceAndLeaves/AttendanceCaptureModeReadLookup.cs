using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static class AttendanceCaptureModeReadLookup
{
	internal static Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode> BuildFallbackLookup(
		List<Guid> employeeIds,
		List<DateOnly> dates,
		AttendanceCaptureMode fallback) =>
		employeeIds
			.SelectMany(employeeId => dates.Select(date => (employeeId, date)))
			.ToDictionary(x => (x.employeeId, x.date), _ => fallback);

	internal static Dictionary<(Guid EmployeeId, Guid AcademicYearId), HashSet<string>> BuildGroupKeysByEmployeeYear(
		IReadOnlyList<IEmployeeGroupCandidate> employees,
		Dictionary<Guid, List<Group>> groupsByYear)
	{
		var lookup = new Dictionary<(Guid EmployeeId, Guid AcademicYearId), HashSet<string>>();
		foreach (var (academicYearId, groups) in groupsByYear)
		{
			if (groups.Count == 0) continue;
			var matches = groups.ToDictionary(group => ToTargetKey(group.Id), HrPolicyGroupMembership.BuildMatcher);
			foreach (var employee in employees)
			{
				var keys = matches.Where(group => group.Value(employee)).Select(group => group.Key)
					.ToHashSet(StringComparer.OrdinalIgnoreCase);
				if (keys.Count > 0)
				{
					lookup[(employee.Id, academicYearId)] = keys;
				}
			}
		}

		return lookup;
	}

	internal static async Task<Dictionary<(Guid, Guid), DatedPolicyMembership>> LoadTimelinesAsync(
		IGroupRepository repository, IEnumerable<Guid> years, Guid[] ids, DateOnly first,
		Dictionary<(Guid, Guid), HashSet<string>> current)
	{
		var timelines = new Dictionary<(Guid, Guid), DatedPolicyMembership>();
		foreach (var year in years)
		{
			var changes = await repository.ReadPolicyChangesAsync(year, first, ids);
			foreach (var staff in (changes ?? []).GroupBy(x => x.EmployeeId))
			{
				var key = (staff.Key, year);
				timelines[key] = new DatedPolicyMembership(current.GetValueOrDefault(key) ?? [], staff);
			}
		}
		return timelines;
	}

	internal static List<string> BuildTargetKeys(
		List<Guid> employeeIds,
		Dictionary<(Guid EmployeeId, Guid AcademicYearId), HashSet<string>> groupKeysByEmployeeYear,
		IEnumerable<DatedPolicyMembership> timelines) =>
		employeeIds
			.Select(ToTargetKey)
			.Concat(groupKeysByEmployeeYear.Values.SelectMany(x => x))
			.Concat(timelines.SelectMany(x => x.AllKeys))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

	internal static AttendanceCaptureMode ResolveCaptureMode(
		HrPolicyAssignment? assignment,
		Guid academicYearId,
		AttendanceCaptureModePolicyLookup policyLookup,
		AttendanceCaptureMode fallback)
	{
		if (assignment is not null)
		{
			return policyLookup.AssignedModes.TryGetValue(assignment.AttendancePolicyId, out var policy) &&
			       policy.AcademicYearId == academicYearId
				? policy.CaptureMode
				: fallback;
		}

		return policyLookup.DefaultModes.GetValueOrDefault(academicYearId, fallback);
	}

	private static string ToTargetKey(Guid id) => id.ToString("D").ToLowerInvariant();
}

internal sealed record AttendanceCaptureModePolicyLookup(
	Dictionary<Guid, AttendanceCaptureMode> DefaultModes,
	Dictionary<Guid, (Guid AcademicYearId, AttendanceCaptureMode CaptureMode)> AssignedModes);
