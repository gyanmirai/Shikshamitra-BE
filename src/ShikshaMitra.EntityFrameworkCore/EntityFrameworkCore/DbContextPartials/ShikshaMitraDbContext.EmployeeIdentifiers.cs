using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Employees;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	internal bool HrProtectionMaintenanceConfirmed { get; set; }

	protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
	{
		base.OnConfiguring(optionsBuilder);
		optionsBuilder.AddInterceptors(HrProtectionStorageMigration.Instance);
		SavingChanges += (_, _) =>
		{
			foreach (var entry in ChangeTracker.Entries<Employee>())
			{
				if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
				var employee = entry.Entity;
				entry.Property("PanLookup").CurrentValue = EmployeeFieldProtection.PanLookup(employee.TenantId, employee.PanNo);
				entry.Property("AdharLookup").CurrentValue = EmployeeFieldProtection.AdharLookup(employee.TenantId, employee.AdharNo);
			}
		};
	}
}
