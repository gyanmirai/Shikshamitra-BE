using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Common;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	private sealed record Member(Guid YearId, Guid EmployeeId, Guid GroupId);
	private sealed record GroupEdit(Guid School, Guid[] Employees, Guid[] Groups);
	private sealed record BeforeEdit(GroupEdit Edit, HashSet<Member> Members);
	private sealed record GroupCandidate(Guid Id, Guid RoleId, string? Department, string? First, string? Last,
		EmployeeGroupType? EmployeeGroup, GenderType? GenderType) : IEmployeeGroupCandidate
	{
		public string EmployeeName => string.Join(" ", new[] { First, Last }.Where(x => !string.IsNullOrWhiteSpace(x)));
	}

	// Initial configuration is the baseline for dated policy assignments.
	// Compare persisted values under the payroll lock, including detached and bulk writes.
	private async Task<List<BeforeEdit>> CaptureGroupsAsync(bool sync, CancellationToken token)
	{
		var edits = new List<BeforeEdit>();
		var entries = ChangeTracker.Entries().Where(x => x.State is EntityState.Modified or EntityState.Deleted or EntityState.Added).ToList();
		var newGroups = entries.Where(x => x.State == EntityState.Added && x.Entity is Group)
			.Select(x => ((Group)x.Entity).Id).ToHashSet();
		var changes = new List<(Guid? School, Guid? Employee, Guid? Group)>();
		foreach (var entry in entries)
		{
			switch (entry.Entity)
			{
				case Employee e when entry.State == EntityState.Modified && entry.Properties.Any(x => x.IsModified &&
					x.Metadata.Name is nameof(Employee.RoleId) or nameof(Employee.Department) or nameof(Employee.FirstName)
						or nameof(Employee.LastName) or nameof(Employee.GenderType) or nameof(Employee.EmployeeGroup)):
					changes.Add((e.TenantId, e.Id, null));
					break;
				case Group g when entry.State != EntityState.Added:
					changes.Add((g.TenantId, null, g.Id));
					break;
				case GroupMember m when m.MemberType == GroupMemberType.Employee && !newGroups.Contains(m.GroupId):
					changes.Add((CurrentTenant.Id, null, m.GroupId));
					break;
				case GroupEmployeeRule r when !newGroups.Contains(r.GroupId):
					changes.Add((CurrentTenant.Id, null, r.GroupId));
					break;
			}
		}
		foreach (var school in changes.Where(x => x.School.HasValue).GroupBy(x => x.School!.Value))
		{
			var edit = new GroupEdit(school.Key, school.Select(x => x.Employee).OfType<Guid>().Distinct().ToArray(),
				school.Select(x => x.Group).OfType<Guid>().Distinct().ToArray());
			edits.Add(new(edit, await ReadMembersAsync(edit, sync, token)));
		}
		return edits;
	}

	private async Task<HashSet<Member>> ReadMembersAsync(GroupEdit edit, bool sync, CancellationToken token)
	{
		var groups = Set<Group>().AsNoTracking().Where(g => g.TenantId == edit.School && !g.IsDeleted);
		if (edit.Employees.Length == 0) groups = groups.Where(g => Enumerable.Contains(edit.Groups, g.Id));
		var withRules = groups.Include(g => g.EmployeeRules);
		var detailed = edit.Groups.Length == 0
			? withRules.Include(g => g.Members.Where(m => m.MemberType == GroupMemberType.Employee &&
				Enumerable.Contains(edit.Employees, m.MemberId))).AsSplitQuery()
			: withRules.Include(g => g.Members.Where(m => m.MemberType == GroupMemberType.Employee)).AsSplitQuery();
		var rules = sync ? detailed.ToList() : await detailed.ToListAsync(token);
		var members = new HashSet<Member>();
		if (rules.Count == 0) return members;
		var staff = Set<Employee>().IgnoreAutoIncludes().AsNoTracking().Where(e => e.TenantId == edit.School && !e.IsDeleted);
		if (edit.Groups.Length == 0) staff = staff.Where(e => Enumerable.Contains(edit.Employees, e.Id));
		var candidates = staff.Select(e => new GroupCandidate(e.Id, e.RoleId, e.Department,
			e.FirstName, e.LastName, e.EmployeeGroup, e.GenderType));
		var employees = sync ? candidates.ToList() : await candidates.ToListAsync(token);
		var employeeIds = edit.Employees.ToHashSet();
		var groupIds = edit.Groups.ToHashSet();
		foreach (var group in rules)
		{
			var includeAll = groupIds.Contains(group.Id);
			var matches = HrPolicyGroupMembership.BuildMatcher(group);
			foreach (var employee in employees)
			{
				if ((includeAll || employeeIds.Contains(employee.Id)) && matches(employee))
					members.Add(new(group.AcademicYearId, employee.Id, group.Id));
			}
		}
		return members;
	}

	private async Task SaveGroupChangesAsync(List<BeforeEdit> edits, bool sync, CancellationToken token)
	{
		if (edits.Count == 0) return;
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Clock.Now.ToUniversalTime(),
			TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")));
		foreach (var (edit, before) in edits)
		{
			var after = await ReadMembersAsync(edit, sync, token);
			var changed = before.Except(after).Concat(after.Except(before));
			foreach (var batch in changed.Chunk(100))
			{
				// Preserve the first pre-edit membership across repeated edits on the same school date.
				var args = new List<object>();
				var values = new List<string>();
				foreach (var row in batch)
				{
					values.Add("(" + string.Join(",", Enumerable.Range(args.Count, 7).Select(i => "{" + i + "}")) + ")");
					args.AddRange([Guid.NewGuid(), edit.School, row.YearId, row.GroupId, row.EmployeeId, today, before.Contains(row)]);
				}
				var sql = """
					INSERT INTO "HR_PolicyGroupChanges"
					("Id","TenantId","AcademicYearId","GroupId","EmployeeId","EffectiveFrom","WasMember")
					VALUES
					""" + string.Join(",", values) + """
					 ON CONFLICT ("TenantId","AcademicYearId","EmployeeId","EffectiveFrom","GroupId") DO NOTHING
					""";
				if (sync) Database.ExecuteSqlRaw(sql, args);
				else await Database.ExecuteSqlRawAsync(sql, args, token);
			}
		}
	}
}
