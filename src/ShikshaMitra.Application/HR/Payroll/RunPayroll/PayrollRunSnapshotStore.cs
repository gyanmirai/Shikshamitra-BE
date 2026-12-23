using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollRunSnapshotStore(
	IRepository<PayrollRunReview, Guid> payrollRunReviewRepository,
	IRepository<PayrollRunItemSnapshot, Guid> payrollRunItemSnapshotRepository,
	PayrollReviewContinuity continuity,
	ICurrentTenant currentTenant,
	IGuidGenerator guidGenerator,
	IUnitOfWorkManager unitOfWorkManager,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	internal const string CurrentZoneUnavailableProperty = "HrAttendanceCurrentZoneUnavailable";

	public async Task<List<Guid>> GetLockedEmployeeIdsAsync(string monthYear, Guid[] employeeIds)
	{
		var query = await payrollRunItemSnapshotRepository.GetQueryableAsync();
		return await asyncExecuter.ToListAsync(query.Where(x =>
			x.MonthYear == monthYear && x.IsLocked && Enumerable.Contains(employeeIds, x.EmployeeId))
			.Select(x => x.EmployeeId));
	}

	public async Task<List<PayrollRunItemSnapshot>> GetForEmployeesAsync(string monthYear, Guid[] employeeIds, bool trackChanges = true)
	{
		if (employeeIds.Length == 0) return [];
		using var tracking = trackChanges ? null : payrollRunItemSnapshotRepository.DisableTracking();
		var query = await payrollRunItemSnapshotRepository.GetQueryableAsync();
		return await asyncExecuter.ToListAsync(query.Where(x =>
			x.MonthYear == monthYear && Enumerable.Contains(employeeIds, x.EmployeeId)));
	}

	public async Task UpsertAsync(
		string monthYear,
		IReadOnlyCollection<RunPayrollItem> items,
		bool preserveReviewedSnapshots = false)
		=> await UpsertWithAttendanceBasisAsync(monthYear, items, preserveReviewedSnapshots, Guid.Empty,
			new Dictionary<Guid, PayrollBasisCaptureResult>());

	internal async Task UpsertWithAttendanceBasisAsync(string monthYear, IReadOnlyCollection<RunPayrollItem> items,
		bool preserveReviewedSnapshots, Guid inputRevision, IReadOnlyDictionary<Guid, PayrollBasisCaptureResult> attendanceEvidence,
		PayrollPreviewRun? publishingRun = null)
	{
		var existingByEmployee = (await GetForEmployeesAsync(monthYear, items.Select(x => x.EmployeeId).ToArray()))
			.ToDictionary(x => x.EmployeeId, x => x);
		var newSnapshots = new List<PayrollRunItemSnapshot>();

		foreach (var item in items)
		{
			var issuesJson = JsonSerializer.Serialize(item.IssueCodes ?? new List<string>());
			var attendancePolicyWarningsJson = JsonSerializer.Serialize(item.AttendancePolicyWarnings ?? new List<string>());
			var earningsJson = JsonSerializer.Serialize(item.EarningComponents ?? new List<RunPayrollComponentItem>());
			var deductionsJson = JsonSerializer.Serialize(item.DeductionComponents ?? new List<RunPayrollComponentItem>());
			var employerContributionsJson = JsonSerializer.Serialize(item.EmployerContributions ?? new List<RunPayrollComponentItem>());
			var adjustmentsJson = JsonSerializer.Serialize(item.PayrollAdjustments ?? new List<PayrollAdjustmentDto>());
			var evidence = attendanceEvidence.GetValueOrDefault(item.EmployeeId);
			var basisJson = evidence?.Basis is { } basis ? JsonSerializer.Serialize(basis) : null;
			var basisVersion = evidence?.RequiredVersion;
			var currentZoneUnavailable = evidence?.CurrentZoneUnavailable == true;
			var basisRevision = basisVersion.HasValue ? inputRevision : (Guid?) null;

			if (existingByEmployee.TryGetValue(item.EmployeeId, out var existing))
			{
				if (existing.IsLocked)
				{
					continue;
				}

				var basisChanged = existing.CorrectionBasisVersion != basisVersion || existing.CorrectionBasisInputRevision != basisRevision ||
					!SameBasis(existing.CorrectionBasisJson, basisJson) ||
					existing.GetProperty<bool>(CurrentZoneUnavailableProperty) != currentZoneUnavailable;
				if (basisChanged && preserveReviewedSnapshots && existing.ReviewStatus == ReviewStatuses.Reviewed)
					throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
				var shouldResetReview = publishingRun is null && !preserveReviewedSnapshots &&
					existing.ReviewStatus == ReviewStatuses.Reviewed &&
					(basisChanged || PayrollRunProjection.SnapshotValuesChanged(existing, item, issuesJson, attendancePolicyWarningsJson,
						earningsJson, deductionsJson, employerContributionsJson, adjustmentsJson));
				PayrollRunProjection.ApplySnapshotValues(existing, item, issuesJson, attendancePolicyWarningsJson, earningsJson, deductionsJson, employerContributionsJson, adjustmentsJson);
				(existing.CorrectionBasisVersion, existing.CorrectionBasisJson, existing.CorrectionBasisInputRevision) =
					(basisVersion, basisJson, basisRevision);
				SetZoneEvidence(existing, currentZoneUnavailable);
				if (shouldResetReview)
				{
					existing.MarkPending();
					await DeleteReviewForEmployeeAsync(monthYear, item.EmployeeId);
				}

				await payrollRunItemSnapshotRepository.UpdateAsync(existing, autoSave: false);
				continue;
			}

			var snapshot = new PayrollRunItemSnapshot(
				guidGenerator.Create(),
				currentTenant.Id,
				monthYear,
				item.EmployeeId);
			PayrollRunProjection.ApplySnapshotValues(snapshot, item, issuesJson, attendancePolicyWarningsJson, earningsJson, deductionsJson, employerContributionsJson, adjustmentsJson);
			(snapshot.CorrectionBasisVersion, snapshot.CorrectionBasisJson, snapshot.CorrectionBasisInputRevision) =
				(basisVersion, basisJson, basisRevision);
			SetZoneEvidence(snapshot, currentZoneUnavailable);
			newSnapshots.Add(snapshot);
		}

		if (newSnapshots.Count > 0)
			await payrollRunItemSnapshotRepository.InsertManyAsync(newSnapshots, autoSave: false);

		await unitOfWorkManager.Current!.SaveChangesAsync();

		// Compare stored values after database rounding and JSON normalization, under the publication lock.
		if (publishingRun != null)
		{
			var reviewedIds = existingByEmployee.Values.Where(x => !x.IsLocked && x.ReviewStatus == ReviewStatuses.Reviewed)
				.Select(x => x.EmployeeId).ToArray();
			if (reviewedIds.Length == 0) return;
			var persisted = (await GetForEmployeesAsync(monthYear, reviewedIds, trackChanges: false)).ToDictionary(x => x.EmployeeId);
			await continuity.ReconcileAsync(publishingRun, existingByEmployee, persisted);
			await unitOfWorkManager.Current.SaveChangesAsync();
		}
	}

	private static void SetZoneEvidence(PayrollRunItemSnapshot snapshot, bool unavailable)
	{
		if (unavailable) snapshot.SetProperty(CurrentZoneUnavailableProperty, true);
		else snapshot.ExtraProperties.Remove(CurrentZoneUnavailableProperty);
	}

	private static bool SameBasis(string? previous, string? current)
	{
		if (previous == current) return true;
		if (previous is null || current is null) return false;
		using var left = JsonDocument.Parse(previous);
		using var right = JsonDocument.Parse(current);
		return JsonElement.DeepEquals(left.RootElement, right.RootElement);
	}

	private async Task DeleteReviewForEmployeeAsync(string monthYear, Guid employeeId)
	{
		var query = await payrollRunReviewRepository.GetQueryableAsync();
		var reviews = await asyncExecuter.ToListAsync(query.Where(x =>
			x.MonthYear == monthYear &&
			x.EmployeeId == employeeId));
		foreach (var review in reviews)
		{
			await payrollRunReviewRepository.DeleteAsync(review, autoSave: false);
		}
	}
}
