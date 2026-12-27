using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Groups;

namespace ShikshaMitra.Application.Groups;

public partial class GroupAppService
{
	internal async Task<(long Total, List<GroupDirectoryRow> Rows)> ReadReportDirectoryAsync(
		Guid academicYearId, string? search, int skip, int take, bool export)
	{
		var total = await _groupRepository.Value.GetCountAsync(academicYearId, search);
		if (export && total > take)
			throw CommunicationReportCatalog.Invalid("Narrow the filters to export up to 10,000 rows.");

		var groups = await _groupRepository.Value.GetListWithDetailsAsync(academicYearId, search, skip, take);
		var result = new List<GroupDirectoryRow>(groups.Count);
		foreach (var group in groups)
		{
			var studentCount = (await ResolveStudentMemberIdsAsync(group)).Count;
			var staffCount = (await ResolveEmployeeMemberIdsAsync(group)).Count;
			result.Add(new(group, studentCount, staffCount));
		}
		return (total, result);
	}
}

internal sealed record GroupDirectoryRow(Group Group, int Students, int Staff);
