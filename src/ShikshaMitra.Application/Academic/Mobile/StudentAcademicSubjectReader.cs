using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Academic.Mobile;

/// <summary>Reads published subjects for an already authorized staff profile placement.</summary>
public sealed class StudentAcademicSubjectReader(IRepository<AssignedSubject, Guid> assignedSubjects,
	IRepository<StudentElectiveSelection, Guid> electives, ICurrentTenant tenant) : ITransientDependency
{
	public async Task<List<AssignedSubject>> GetSubjectsAsync(MobilePlacement placement)
	{
		var assignments = await assignedSubjects.GetListAsync(row => row.TenantId == tenant.Id &&
			row.StandardId == placement.StandardId && row.Status == SubjectStatus.Published);
		var groups = assignments.Where(row => row.ElectiveGroupId.HasValue)
			.Select(row => row.ElectiveGroupId!.Value).Distinct().ToArray();
		if (groups.Length == 0) return assignments;

		var selections = await electives.GetListAsync(row => row.TenantId == tenant.Id &&
			row.StudentId == placement.Student.Id && row.AcademicMediumId == placement.MediumId &&
			row.IsLocked && Enumerable.Contains(groups, row.ElectiveGroupId));
		var approved = selections.ToLookup(row => row.ElectiveGroupId, row => row.SelectedSubjectId);
		return assignments.Where(row => !row.ElectiveGroupId.HasValue ||
			approved[row.ElectiveGroupId.Value].Distinct().SequenceEqual([row.SubjectId])).ToList();
	}
}
