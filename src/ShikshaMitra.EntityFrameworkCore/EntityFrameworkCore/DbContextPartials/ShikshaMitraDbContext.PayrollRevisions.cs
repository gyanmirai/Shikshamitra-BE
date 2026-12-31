using System;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Setup;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<PayrollPreviewRun> PayrollPreviewRuns => Set<PayrollPreviewRun>();
	public DbSet<PayrollPreviewEmployee> PayrollPreviewEmployees => Set<PayrollPreviewEmployee>();
	public DbSet<PayrollMonthRevision> PayrollMonthRevisions => Set<PayrollMonthRevision>();
	public DbSet<PayrollInputRevision> PayrollInputRevisions => Set<PayrollInputRevision>();
	public DbSet<PayrollApprovalSettings> PayrollApprovalSettings => Set<PayrollApprovalSettings>();
	public DbSet<PayrollSubmission> PayrollSubmissions => Set<PayrollSubmission>();
	public DbSet<PayrollSubmissionEmployee> PayrollSubmissionEmployees => Set<PayrollSubmissionEmployee>();
	public DbSet<PayrollEmployeeClaim> PayrollEmployeeClaims => Set<PayrollEmployeeClaim>();
	public DbSet<PayrollCommandReceipt> PayrollCommandReceipts => Set<PayrollCommandReceipt>();

	public override int SaveChanges(bool acceptAllChangesOnSuccess)
	{
		if (_registerRead || _salaryRead) return CompleteSummaryRead();
		LazyServiceProvider?.LazyGetService<IRequestWriteGuard>()?.Validate(ChangeTracker);
		DetectChangesAndValidateLibraryEvidence();
		using var authorizationScopeChange = AuthorizationScopeChanges.Invalidate(ChangeTracker, LazyServiceProvider);
		var changes = ReadInputChanges();
		if (changes.Length == 0) return SaveEmployeeChanges(acceptAllChangesOnSuccess);
		using var transaction = Database.CurrentTransaction == null ? Database.BeginTransaction() : null;
		foreach (var change in changes)
		{
			if (change.Payroll) Database.ExecuteSqlInterpolated(InvalidatePayrollInputs(change.Tenant));
			foreach (var month in change.Months)
				Database.ExecuteSqlInterpolated(InvalidatePayrollMonth(change.Tenant!.Value, month));
			if (change.HrSetup) Database.ExecuteSqlInterpolated(HrSetupRevision.Invalidate(change.Tenant!.Value));
		}
		var membership = CaptureGroupsAsync(true, default).GetAwaiter().GetResult();
		QueueAttendanceMailAsync(true, default).GetAwaiter().GetResult();
		var result = SaveEmployeeChanges(acceptAllChangesOnSuccess);
		SaveGroupChangesAsync(membership, true, default).GetAwaiter().GetResult();
		transaction?.Commit();
		return result;
	}

	public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
	{
		if (_registerRead || _salaryRead)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return CompleteSummaryRead();
		}
		LazyServiceProvider?.LazyGetService<IRequestWriteGuard>()?.Validate(ChangeTracker);
		DetectChangesAndValidateLibraryEvidence();
		using var authorizationScopeChange = AuthorizationScopeChanges.Invalidate(ChangeTracker, LazyServiceProvider);
		var changes = ReadInputChanges();
		if (changes.Length == 0) return await SaveEmployeeChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
		// The fence and the input write must commit together, including callers without an ABP transaction.
		await using var transaction = Database.CurrentTransaction == null ? await Database.BeginTransactionAsync(cancellationToken) : null;
		foreach (var change in changes)
		{
			if (change.Payroll) await Database.ExecuteSqlInterpolatedAsync(InvalidatePayrollInputs(change.Tenant), cancellationToken);
			foreach (var month in change.Months)
				await Database.ExecuteSqlInterpolatedAsync(InvalidatePayrollMonth(change.Tenant!.Value, month), cancellationToken);
			if (change.HrSetup) await Database.ExecuteSqlInterpolatedAsync(HrSetupRevision.Invalidate(change.Tenant!.Value), cancellationToken);
		}
		var membership = await CaptureGroupsAsync(false, cancellationToken);
		await QueueAttendanceMailAsync(false, cancellationToken);
		var result = await SaveEmployeeChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
		await SaveGroupChangesAsync(membership, false, cancellationToken);
		if (transaction != null) await transaction.CommitAsync(cancellationToken);
		return result;
	}

	private (Guid? Tenant, bool Payroll, string[] Months, bool HrSetup)[] ReadInputChanges() => ChangeTracker.Entries()
		.Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
		.Select(entry => new
		{
			Tenant = entry.Entity is IMultiTenant scoped ? scoped.TenantId : CurrentTenant.Id,
			Payroll = PreparePayrollInputChange(entry),
			HrSetup = IsHrSetupInput(entry),
			Entry = entry
		})
		.Where(change => (change.Payroll || (change.HrSetup && change.Tenant.HasValue)) && !IsAdvisorySetupReviewOnly(change.Entry))
		.GroupBy(change => change.Tenant).OrderBy(group => group.Key)
		.Select(group =>
		{
			var payroll = group.Where(change => change.Payroll).ToArray();
			var months = payroll.Select(change => PayrollMonth(change.Entry)).ToArray();
			// A shared change supersedes all monthly changes in the same atomic save.
			var shared = payroll.Length != 0 && (group.Key == null || months.Any(month => month == null));
			return (group.Key, shared, shared ? Array.Empty<string>() : months.OfType<string>().Distinct().Order().ToArray(),
				group.Key.HasValue && group.Any(change => change.HrSetup));
		})
		.ToArray();

	private static string? PayrollMonth(EntityEntry entry) => entry.Entity switch
	{
		// A move across periods affects both. Fall back to the shared fence for such exceptional writes.
		EmployeeAttendance row when entry.State != EntityState.Modified ||
			Equals(entry.Property(nameof(row.AttendanceDate)).OriginalValue, row.AttendanceDate)
			=> row.AttendanceDate.ToString("yyyy-MM", CultureInfo.InvariantCulture),
		EmployeeLeave leave when leave.StartDateOnly.Year == leave.EndDateOnly.Year &&
			leave.StartDateOnly.Month == leave.EndDateOnly.Month &&
			Equals(entry.Property(nameof(leave.StartDateOnly)).OriginalValue, leave.StartDateOnly) &&
			Equals(entry.Property(nameof(leave.EndDateOnly)).OriginalValue, leave.EndDateOnly)
			=> leave.StartDateOnly.ToString("yyyy-MM", CultureInfo.InvariantCulture),
		PayrollAdjustment adjustment when entry.State != EntityState.Modified ||
			Equals(entry.Property(nameof(adjustment.MonthYear)).OriginalValue, adjustment.MonthYear)
			=> PayrollRunRules.ParseMonth(adjustment.MonthYear).InternalFormat,
		EmployeeFinalSettlement settlement when entry.State != EntityState.Modified ||
			Equals(entry.Property(nameof(settlement.PayMonth)).OriginalValue, settlement.PayMonth)
			=> settlement.PayMonth,
		// Other months keep their results. Their own calculation reads the decision when it next runs.
		SalaryTdsDecision decision when entry.State != EntityState.Deleted => decision.RecordedMonth,
		_ => null
	};

	private static FormattableString InvalidatePayrollMonth(Guid tenantId, string month) => $"""
		INSERT INTO "HR_PayrollMonthRevisions" ("TenantId", "Month", "Revision") VALUES ({tenantId}, {month}, {Guid.NewGuid()})
		ON CONFLICT ("TenantId", "Month") DO UPDATE SET "Revision" = EXCLUDED."Revision"
		""";

	private bool PreparePayrollInputChange(EntityEntry entry)
	{
		// Payroll consumes approved leave. An approval and its subsequent cancellation both affect pay.
		if (entry.Entity is EmployeeLeave leave && leave.Status != EmployeeLeaveStatusType.Approved &&
			entry.Property(nameof(leave.Status)).OriginalValue is not EmployeeLeaveStatusType.Approved)
			return false;

		var attendance = entry.Entity as EmployeeAttendance;
		var isLinkedImportRow = entry.Entity is AttendanceImportRow { HasVerifiedAttendanceRemarksUpdate: true };
		var remarksOnly = (attendance != null || isLinkedImportRow) && IsTrackedRemarksOnly(entry);

		if (attendance != null && entry.State != EntityState.Deleted)
		{
			var facts = entry.Property(nameof(EmployeeAttendance.PayrollFactsChangedAt));
			if (!remarksOnly)
				facts.CurrentValue = Clock.Now.ToUniversalTime();
			else if (facts.OriginalValue is null)
				facts.CurrentValue = entry.Property(nameof(EmployeeAttendance.LastModificationTime)).OriginalValue
					?? entry.Property(nameof(EmployeeAttendance.CreationTime)).OriginalValue;
		}

		return !remarksOnly && IsPayrollInput(entry.Entity, entry.Metadata.ClrType);
	}

	private static bool IsTrackedRemarksOnly(EntityEntry entry)
	{
		if (entry.State != EntityState.Modified) return false;
		var remarks = entry.Property(nameof(EmployeeAttendance.Remarks));
		return remarks.IsModified && !Equals(remarks.CurrentValue, remarks.OriginalValue) &&
			entry.Properties.All(property => !property.IsModified || property.Metadata.Name is
				nameof(EmployeeAttendance.Remarks) or nameof(EmployeeAttendance.LastModificationTime) or
				nameof(EmployeeAttendance.LastModifierId) or "ConcurrencyStamp");
	}

	private static FormattableString InvalidatePayrollInputs(Guid? tenantId) => $"""
		INSERT INTO "HR_PayrollInputRevisions" ("Id", "TenantId", "Revision") VALUES ({tenantId ?? Guid.Empty}, {tenantId}, {Guid.NewGuid()})
		ON CONFLICT ("Id") DO UPDATE SET "Revision" = EXCLUDED."Revision"
		""";

	internal static bool IsPayrollInput(object entity, Type? entityType = null)
	{
		if (entity is PayrollAdjustment adjustment) return !adjustment.IsSystemGenerated;
		if (entity is EmployeeFinalSettlement) return true;
		// The leave carries the payroll effect of an early return, and the employee that of an exit correction.
		if (entity is StaffServiceBookEntry or EmployeeLeaveEarlyReturn or EmployeeExitCorrection) return false;
		if (entity is EmployeeFamilyMember or NotificationInfo or ShikshaMitra.HR.AttendanceAndLeaves.Settings.AutomatedNotificationsSettings or StaffAttendanceDayLock)
			return false;
		if (entity is LeaveYearEndSettlementRun) return false;
		if (entity is LeaveYearEndSettlementItem settlement)
			return settlement.Status == LeaveYearEndSettlementItemStatus.Finalized;
		if (entity is HrSetupConfigurationRevision or HrSetupReadinessSnapshot) return false;
		var ns = (entityType ?? entity.GetType()).Namespace ?? "";
		return (ns.StartsWith("ShikshaMitra.HR.", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.ProfessionalManagement", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.Payroll.AttendanceImports", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.Employees.ICards", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.Employees.Onboarding", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.Calendar.Event", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.Payroll.RunPayroll", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.Payroll.SalarySlips", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.Audit", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.Reports", StringComparison.Ordinal)
			&& !ns.StartsWith("ShikshaMitra.HR.Dashboard", StringComparison.Ordinal))
			|| ns.StartsWith("ShikshaMitra.TenantSettings.AcademicYears", StringComparison.Ordinal)
			|| ns.StartsWith("ShikshaMitra.Security.UserScope", StringComparison.Ordinal)
			|| ns.StartsWith("ShikshaMitra.Groups", StringComparison.Ordinal);
	}
}
