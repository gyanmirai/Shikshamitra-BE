using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	// The payroll month fence already serializes mark changes. Capture the intent in
	// the same transaction, including imports and corrections, without calling SMTP.
	private async Task QueueAttendanceMailAsync(bool sync, CancellationToken token)
	{
		if (CurrentTenant.Id is not Guid school) return;
		var marks = ChangeTracker.Entries<EmployeeAttendance>()
			.Where(e => e.Entity.TenantId == school && !e.Entity.IsDeleted &&
				(e.State == EntityState.Added || e.State == EntityState.Modified && e.Property(x => x.StatusType).IsModified))
			.Select(e => e.Entity).ToList();
		if (marks.Count == 0) return;

		async Task<List<T>> ReadAsync<T>(IQueryable<T> query) =>
			sync ? query.ToList() : await query.ToListAsync(token);

		var rules = await ReadAsync(Set<AutomatedNotificationsSettings>().AsNoTracking().Where(x => x.TenantId == school));
		var enabled = rules.Where(x => x.NotificationMethods.Contains(NotificationMethodType.Email))
			.ToDictionary(x => x.EmployeeAttendanceStatusType, x => x.Id);
		if (enabled.Count == 0) return;

		var now = Clock.Now.ToUniversalTime();
		foreach (var page in marks.Where(m => enabled.ContainsKey(m.StatusType)).Chunk(500))
		{
			var ids = page.Select(m => m.Id).ToArray();
			var prior = await ReadAsync(Set<EmployeeAttendance>().Where(x => x.TenantId == school &&
				Enumerable.Contains(ids, x.Id)).Select(x => new { x.Id, x.StatusType }));
			var unchanged = prior.Select(x => (x.Id, x.StatusType)).ToHashSet();
			var changed = page.Where(m => !unchanged.Contains((m.Id, m.StatusType))).ToList();
			if (changed.Count == 0) continue;

			var staff = changed.Select(m => m.EmployeeId).Distinct().ToArray();
			var dates = changed.Select(m => m.AttendanceDate).Distinct().ToArray();
			var existing = await ReadAsync(NotificationInfos.Where(x => x.TenantId == school &&
				x.EmployeeId.HasValue && Enumerable.Contains(staff, x.EmployeeId.Value) &&
				x.AttendanceDate.HasValue && Enumerable.Contains(dates, x.AttendanceDate.Value))
				.Select(x => new { x.EmployeeId, x.AttendanceDate, x.NotificationType }));
			var queued = existing.Select(x => (x.EmployeeId!.Value, x.AttendanceDate!.Value, x.NotificationType)).ToHashSet();
			var employees = await ReadAsync(Set<Employee>().Where(e => e.TenantId == school && Enumerable.Contains(staff, e.Id))
				.Select(e => new { e.Id, e.FirstName, e.LastName }));
			var names = employees.ToDictionary(e => e.Id, e => $"{e.FirstName} {e.LastName}".Trim());
			foreach (var mark in changed)
			{
				if (!queued.Add((mark.EmployeeId, mark.AttendanceDate, mark.StatusType)) ||
					!names.TryGetValue(mark.EmployeeId, out var name)) continue;
				NotificationInfos.Add(NotificationInfo.Queue(school, mark.EmployeeId, enabled[mark.StatusType],
					mark.AttendanceDate, mark.StatusType, name, now));
			}
		}
	}
}
