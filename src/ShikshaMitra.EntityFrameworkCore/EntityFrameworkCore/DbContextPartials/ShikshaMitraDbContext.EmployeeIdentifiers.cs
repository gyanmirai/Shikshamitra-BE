using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;
using ShikshaMitra.HR;
using Volo.Abp;
using ShikshaMitra.Employees;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;
using Volo.Abp.Security.Encryption;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	internal bool HrProtectionMaintenanceConfirmed { get; set; }
	internal bool HrStatutoryProtectionMaintenanceConfirmed { get; set; }
	internal bool StudentProtectionMaintenanceConfirmed { get; set; }
	internal IStringEncryptionService? LegacyStudentEncryption { get; set; }

	protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
	{
		base.OnConfiguring(optionsBuilder);
		if (_registerRead)
		{
			optionsBuilder.ReplaceService<IModelCacheKeyFactory, RegisterModelKeyFactory>();
			optionsBuilder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
			return;
		}
		if (_salaryRead)
		{
			optionsBuilder.ReplaceService<IModelCacheKeyFactory, SalaryModelKeyFactory>();
			optionsBuilder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
			return;
		}
		optionsBuilder.AddInterceptors(HrProtectionStorageMigration.Instance, HrStatutoryProtectionStorageMigration.Instance,
			StudentProtectionStorageMigration.Instance, AdmissionApplicantContactLookupMigration.Instance);
		SavingChanges += (_, _) =>
		{
			foreach (var entry in ChangeTracker.Entries<Employee>())
			{
				if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
				var employee = entry.Entity;
				entry.Property("PanLookup").CurrentValue = EmployeeFieldProtection.PanLookup(employee.TenantId, employee.PanNo);
				entry.Property("AdharLookup").CurrentValue = EmployeeFieldProtection.AdharLookup(employee.TenantId, employee.AdharNo);
			}
			foreach (var entry in ChangeTracker.Entries<AdmissionApplicant>())
			{
				if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
				var applicant = entry.Entity;
				entry.Property(AdmissionApplicantContactLookup.Column).CurrentValue = AdmissionApplicantContactLookup.FromProperties(
					applicant.TenantId, name => applicant.ExtraProperties.TryGetValue(name, out var value) ? value?.ToString() : null);
			}
		};
	}

	// The unique index is authoritative when two requests pass the initial duplicate check.
	private static string? EmployeeIdentifierConflict(DbUpdateException error) =>
		error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } database
			? database.ConstraintName switch
			{
				"IX_Employees_TenantId_PanLookup_Unique" => HRErrorCodes.EmployeePanAlreadyExists,
				"IX_Employees_TenantId_AdharLookup_Unique" => HRErrorCodes.EmployeeAdharAlreadyExists,
				_ => null
			}
			: null;

	private int SaveEmployeeChanges(bool acceptAllChangesOnSuccess)
	{
		try { return SaveGrNumberChanges(acceptAllChangesOnSuccess); }
		catch (DbUpdateException error) when (EmployeeIdentifierConflict(error) is { } code)
		{
			throw new BusinessException(code);
		}
	}

	private async Task<int> SaveEmployeeChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
	{
		try { return await SaveGrNumberChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }
		catch (DbUpdateException error) when (EmployeeIdentifierConflict(error) is { } code)
		{
			throw new BusinessException(code);
		}
	}
}
