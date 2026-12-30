using ShikshaMitra.Finance.ExternalReceivables;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Finance.Reports;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class FeeCollectionSummaryQueryService
{
	internal async Task<List<FeeCollectionSummaryItemDto>> GetAudienceBalancesAsync(
		Guid academicYearId, IQueryable<Guid> candidateIds, CancellationToken cancellationToken = default)
	{
		var input = new GetFeeCollectionSummaryInput { AcademicYearId = academicYearId, StudentRecordsOnly = true };
		var students = (await financeScopeAccessService.GetScopedStudentsQueryAsync()).Where(student =>
			student.AcademicYearId == academicYearId && student.Status == StudentLifeCycleStatusEnum.Enrolled &&
			candidateIds.Contains(student.Id));
		var accounts = await BuildFilteredFeeAccountQueryAsync(input, students.Select(student => student.Id));
		var (rows, singleAccountStudents, rosterAccountStudents) = await BuildPayerRowsAsync(input, students, accounts, cancellationToken);
		await PopulateBalancesAsync(input, rows, singleAccountStudents, rosterAccountStudents, cancellationToken);
		return MapToDto(rows);
	}

	private async Task<(List<FeeCollectionRawRow> Rows, HashSet<Guid> SingleAccountStudents,
		Dictionary<Guid, Guid>? RosterAccountStudents, int TotalCount)>
		BuildPagedPayerRowsAsync(GetFeeCollectionSummaryInput input, CancellationToken cancellationToken)
	{
		EnsureSummaryContextIsValid(input);
		var studentQuery = await BuildFilteredStudentQueryAsync(input, cancellationToken);
		IQueryable<FinanceFeeAccount>? accountQuery = null;
		var payerKeys = studentQuery.Select(s => new
		{
			StudentId = (Guid?) s.Id,
			FinanceFeeAccountId = (Guid?) null,
			FirstName = (string?) s.FirstName,
			LastName = (string?) s.LastName
		});
		if (!input.StudentRecordsOnly)
		{
			accountQuery = await BuildFilteredFeeAccountQueryAsync(input, studentQuery.Select(s => s.Id));
			var singleAccountStudentIds = accountQuery.Where(a => a.StudentId.HasValue)
				.GroupBy(a => a.StudentId!.Value).Where(group => group.Count() == 1).Select(group => group.Key);
			payerKeys = payerKeys.Where(key => !singleAccountStudentIds.Contains(key.StudentId!.Value))
				.Concat(accountQuery.Select(a => new
				{
					a.StudentId,
					FinanceFeeAccountId = (Guid?) a.Id,
					FirstName = (string?) a.ApplicantName,
					LastName = (string?) null
				}));
		}
		var pageKeys = await AsyncExecuter.ToListAsync(payerKeys
			.OrderBy(key => key.LastName ?? string.Empty).ThenBy(key => key.FirstName ?? string.Empty)
			.ThenBy(key => key.StudentId).ThenBy(key => key.FinanceFeeAccountId)
			.Skip(input.SkipCount).Take(input.MaxResultCount), cancellationToken);
		// A short first or nonempty final page determines the exact total without a second query.
		var totalCount = pageKeys.Count < input.MaxResultCount && (input.SkipCount == 0 || pageKeys.Count > 0)
			? input.SkipCount + pageKeys.Count
			: await AsyncExecuter.CountAsync(payerKeys, cancellationToken);
		if (pageKeys.Count == 0) return ([], [], null, totalCount);

		var studentIds = pageKeys.Where(key => !key.FinanceFeeAccountId.HasValue && key.StudentId.HasValue)
			.Select(key => key.StudentId!.Value).ToArray();
		var accountIds = pageKeys.Where(key => key.FinanceFeeAccountId.HasValue)
			.Select(key => key.FinanceFeeAccountId!.Value).ToArray();
		accountQuery ??= await BuildFilteredFeeAccountQueryAsync(input, studentQuery.Select(s => s.Id));
		var (rows, singleAccountStudents, rosterAccountStudents) = await BuildPayerRowsAsync(
			input, studentQuery, accountQuery, cancellationToken, studentIds, accountIds);
		var byKey = rows.ToDictionary(row => (row.StudentId, row.FinanceFeeAccountId));
		// A transfer between selection and hydration can remove a payer from the authorized roster.
		return (pageKeys.Select(key => (key.StudentId, key.FinanceFeeAccountId))
			.Where(byKey.ContainsKey).Select(key => byKey[key]).ToList(),
			singleAccountStudents, rosterAccountStudents, totalCount);
	}

	private async Task<List<FeeCollectionRawRow>> BuildRawRowsAsync(
		GetFeeCollectionSummaryInput input,
		CancellationToken cancellationToken = default)
	{
		EnsureSummaryContextIsValid(input);
		var studentQuery = await BuildFilteredStudentQueryAsync(input, cancellationToken);
		var accountQuery = await BuildFilteredFeeAccountQueryAsync(input, studentQuery.Select(s => s.Id));
		var (rows, singleAccountStudents, rosterAccountStudents) = await BuildPayerRowsAsync(
			input, studentQuery, accountQuery, cancellationToken);
		await PopulateBalancesAsync(input, rows, singleAccountStudents, rosterAccountStudents, cancellationToken);
		return rows;
	}

	private async Task<(List<FeeCollectionRawRow> Rows, HashSet<Guid> SingleAccountStudents,
		Dictionary<Guid, Guid>? RosterAccountStudents, int TotalCount)> BuildPendingSortedRosterAsync(
		GetFeeCollectionSummaryInput input, bool descending, CancellationToken cancellationToken)
	{
		EnsureSummaryContextIsValid(input);
		var students = await BuildFilteredStudentQueryAsync(input, cancellationToken);
		var accounts = await BuildFilteredFeeAccountQueryAsync(input, students.Select(s => s.Id));
		var feeHeads = (await feeHeadRepository.GetQueryableAsync()).Where(head => head.AcademicYearId == input.AcademicYearId).Select(head => head.Id);
		var dues = (await dueFeeRepository.GetQueryableAsync()).Where(due => feeHeads.Contains(due.FeeHeadId));
		// The roster combines legacy principal with principal on authorized linked accounts.
		// Sum decimal principal before converting the sort key to whole paise.
		// SQLite cannot order decimals directly. Equal balances use the student ID on both providers.
		var pending = students.Select(student => new
		{
			student.Id,
			Amount = dues.Where(due => !due.FinanceFeeAccountId.HasValue && due.StudentId == student.Id ||
					due.FinanceFeeAccountId.HasValue && accounts.Any(account => account.Id == due.FinanceFeeAccountId.Value && account.StudentId == student.Id))
				.Sum(due => (decimal?)due.OutstandingAmount) ?? 0m
		}).Select(row => new
		{
			row.Id,
			// Invalid aggregate balances must reach the normal money review guard when paged in.
			PendingPaise = row.Amount > FinanceMoneyPrecision.MaximumStoredAmount ? long.MaxValue : (long)(row.Amount * 100m)
		});
		var ordered = descending ? pending.OrderByDescending(row => row.PendingPaise) : pending.OrderBy(row => row.PendingPaise);
		var pageIds = (await AsyncExecuter.ToListAsync(ordered.ThenBy(row => row.Id).Skip(input.SkipCount)
			.Take(input.MaxResultCount).Select(row => row.Id), cancellationToken)).ToArray();
		var totalCount = pageIds.Length < input.MaxResultCount && (input.SkipCount == 0 || pageIds.Length > 0)
			? input.SkipCount + pageIds.Length : await AsyncExecuter.CountAsync(students, cancellationToken);
		if (pageIds.Length == 0) return ([], [], null, totalCount);

		var (rows, singleAccountStudents, rosterAccountStudents) = await BuildPayerRowsAsync(
			input, students, accounts, cancellationToken, pageIds, []);
		var byStudent = rows.ToDictionary(row => row.StudentId!.Value);
		return (pageIds.Where(byStudent.ContainsKey).Select(id => byStudent[id]).ToList(),
			singleAccountStudents, rosterAccountStudents, totalCount);
	}

	private async Task<(List<FeeCollectionRawRow> Rows, HashSet<Guid> SingleAccountStudents,
		Dictionary<Guid, Guid>? RosterAccountStudents)> BuildPayerRowsAsync(
		GetFeeCollectionSummaryInput input,
		IQueryable<Student> studentQuery,
		IQueryable<FinanceFeeAccount> allAccountQuery,
		CancellationToken cancellationToken,
		Guid[]? pageStudentIds = null,
		Guid[]? pageAccountIds = null)
	{
		var accountQuery = allAccountQuery;
		var rosterOnly = input.StudentRecordsOnly;
		if (rosterOnly && pageStudentIds is not null)
			accountQuery = accountQuery.Where(a => a.StudentId.HasValue && Enumerable.Contains(pageStudentIds, a.StudentId.Value));
		else if (pageAccountIds is not null)
			accountQuery = accountQuery.Where(a => Enumerable.Contains(pageAccountIds, a.Id));
		var accounts = !rosterOnly && pageAccountIds is { Length: 0 }
			? [] : await AsyncExecuter.ToListAsync(accountQuery.Select(a => new
			{
				a.Id, a.StudentId, a.ApplicantName, a.StandardId, a.DivisionId
			}), cancellationToken);
		var linkedStudentIds = accounts.Where(a => a.StudentId.HasValue)
			.Select(a => a.StudentId!.Value).Distinct().ToArray();
		if (pageStudentIds is not null)
		{
			studentQuery = studentQuery.Where(s => Enumerable.Contains(pageStudentIds, s.Id) || Enumerable.Contains(linkedStudentIds, s.Id));
		}
		var students = pageStudentIds is { Length: 0 } && linkedStudentIds.Length == 0
			? [] : await AsyncExecuter.ToListAsync(studentQuery.Select(s => new
		{
			s.Id,
			s.FirstName,
			s.MiddleName,
			s.LastName,
			s.GrNumber,
			s.GrNo,
			s.RollNo,
			s.StandardId,
			s.DivisionId,
			StandardName = s.Standard != null ? s.Standard.Name : string.Empty,
			DivisionName = s.Division != null ? s.Division.Name : string.Empty,
			s.FeeStructureId,
			s.AcademicYearId
		}), cancellationToken);
		if (students.Count == 0 && accounts.Count == 0) return ([], [], null);
		var studentMap = students.ToDictionary(s => s.Id);
		var historicalIds = students.Where(s => s.AcademicYearId != input.AcademicYearId)
			.Select(s => s.Id).ToArray();
		var historicalPlacements = historicalIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync(
			(await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentEnrollment, Guid>>()
				.GetQueryableAsync()).Where(enrollment => enrollment.AcademicYearId == input.AcademicYearId &&
					Enumerable.Contains(historicalIds, enrollment.StudentId))
				.Select(enrollment => new
				{
					enrollment.StudentId,
					enrollment.StandardId,
					enrollment.DivisionId,
					enrollment.RollNumber
				}), cancellationToken);
		var placementMap = historicalPlacements.GroupBy(p => p.StudentId)
			.ToDictionary(group => group.Key, group => group.First());
		var assignedHistoricalIds = historicalIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync(
			(await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentFeeStructure, Guid>>()
				.GetQueryableAsync()).Where(assignment => assignment.AcademicYearId == input.AcademicYearId &&
					Enumerable.Contains(historicalIds, assignment.StudentId)).Select(assignment => assignment.StudentId),
			cancellationToken);
		var assignedHistoricalSet = assignedHistoricalIds.ToHashSet();
		var standardIds = accounts.Select(a => a.StandardId)
			.Concat(historicalPlacements.Where(p => p.StandardId.HasValue).Select(p => p.StandardId!.Value))
			.Distinct().ToList();
		var divisionIds = accounts.Where(a => a.DivisionId.HasValue).Select(a => a.DivisionId!.Value)
			.Concat(historicalPlacements.Where(p => p.DivisionId.HasValue).Select(p => p.DivisionId!.Value))
			.Distinct().ToList();
		var standardNames = standardIds.Count == 0 ? [] :
			(await standardRepository.GetListAsync(s => standardIds.Contains(s.Id), cancellationToken: cancellationToken))
			.ToDictionary(s => s.Id, s => s.Name);
		var divisionNames = divisionIds.Count == 0 ? [] :
			(await divisionRepository.GetListAsync(d => divisionIds.Contains(d.Id), cancellationToken: cancellationToken))
			.ToDictionary(d => d.Id, d => d.Name);
		List<Guid?> accountCounts = rosterOnly || linkedStudentIds.Length == 0 ? []
			: pageAccountIds is null ? accounts.Select(a => a.StudentId).ToList()
			: await AsyncExecuter.ToListAsync(allAccountQuery
				.Where(a => a.StudentId.HasValue && Enumerable.Contains(linkedStudentIds, a.StudentId.Value))
				.Select(a => a.StudentId), cancellationToken);
		var singleAccountStudents = accountCounts.Where(id => id.HasValue).GroupBy(id => id!.Value)
			.Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();
		HashSet<Guid> rosterLinkedStudents = rosterOnly ? linkedStudentIds.ToHashSet() : [];
		var rows = students.Where(s => (pageStudentIds is null || pageStudentIds.Contains(s.Id))
			&& !singleAccountStudents.Contains(s.Id)).Select(s => new FeeCollectionRawRow
			{
				StudentId = s.Id,
				FirstName = s.FirstName,
				MiddleName = s.MiddleName,
				LastName = s.LastName,
				GrNo = string.IsNullOrWhiteSpace(s.GrNumber) ? s.GrNo?.ToString() ?? string.Empty : s.GrNumber,
				RollNo = placementMap.TryGetValue(s.Id, out var placement) ? placement.RollNumber?.ToString() ?? string.Empty : s.RollNo?.ToString() ?? string.Empty,
				StandardId = placementMap.TryGetValue(s.Id, out var placed) ? placed.StandardId ?? Guid.Empty : s.StandardId ?? Guid.Empty,
				StandardName = placementMap.TryGetValue(s.Id, out var named) && named.StandardId.HasValue
				? standardNames.GetValueOrDefault(named.StandardId.Value) ?? string.Empty : s.StandardName,
				DivisionId = placementMap.TryGetValue(s.Id, out var divided) ? divided.DivisionId ?? Guid.Empty : s.DivisionId ?? Guid.Empty,
				DivisionName = placementMap.TryGetValue(s.Id, out var division) && division.DivisionId.HasValue
				? divisionNames.GetValueOrDefault(division.DivisionId.Value) ?? string.Empty : s.DivisionName,
				IsFeeStructureAssigned = s.AcademicYearId == input.AcademicYearId
				? s.FeeStructureId.HasValue || rosterLinkedStudents.Contains(s.Id)
				: assignedHistoricalSet.Contains(s.Id),
				TotalFees = 0d,
				PaidFees = 0d,
				OverdueFees = 0d,
				TotalCharges = 0d,
				PaidCharges = 0m,
				PendingCharges = 0d
			}).ToList();
		if (rosterOnly)
			return (rows, singleAccountStudents, accounts.ToDictionary(account => account.Id, account => account.StudentId!.Value));

		foreach (var account in accounts)
		{
			var linkedStudent = account.StudentId.HasValue ? studentMap.GetValueOrDefault(account.StudentId.Value) : null;
			var row = new FeeCollectionRawRow
			{
				StudentId = account.StudentId,
				FinanceFeeAccountId = account.Id,
				FirstName = account.ApplicantName,
				GrNo = string.IsNullOrWhiteSpace(linkedStudent?.GrNumber)
					? linkedStudent?.GrNo?.ToString() ?? string.Empty : linkedStudent.GrNumber,
				RollNo = linkedStudent?.RollNo?.ToString() ?? string.Empty,
				StandardId = account.StandardId,
				StandardName = standardNames.GetValueOrDefault(account.StandardId) ?? string.Empty,
				DivisionId = account.DivisionId ?? Guid.Empty,
				DivisionName = account.DivisionId.HasValue ? divisionNames.GetValueOrDefault(account.DivisionId.Value) ?? string.Empty : string.Empty,
				IsFeeStructureAssigned = true,
				TotalFees = 0d,
				PaidFees = 0d,
				OverdueFees = 0d,
				TotalCharges = 0d,
				PaidCharges = 0m,
				PendingCharges = 0d
			};
			rows.Add(row);
		}
		return (rows, singleAccountStudents, null);
	}

	private async Task PopulateBalancesAsync(
		GetFeeCollectionSummaryInput input,
		List<FeeCollectionRawRow> rows,
		HashSet<Guid> singleAccountStudents,
		Dictionary<Guid, Guid>? rosterAccountStudents,
		CancellationToken cancellationToken)
	{
		if (rows.Count == 0) return;
		using var tracking = dueFeeRepository.DisableTracking();
		var currentDate = clock.Now.Date;
		var studentIds = rows.Where(row => row.StudentId.HasValue &&
			(!row.FinanceFeeAccountId.HasValue || singleAccountStudents.Contains(row.StudentId.Value)))
			.Select(row => row.StudentId!.Value).Distinct().ToList();
		var accountIds = rows.Where(row => row.FinanceFeeAccountId.HasValue)
			.Select(row => row.FinanceFeeAccountId!.Value).ToList();
		var rowsByPayer = rows.Where(row => !row.FinanceFeeAccountId.HasValue)
			.ToDictionary(row => FinanceReportPayerKey.From(row.StudentId, null));
		if (rosterAccountStudents is not null)
		{
			foreach (var (accountId, studentId) in rosterAccountStudents)
			{
				if (!rowsByPayer.TryGetValue(FinanceReportPayerKey.From(studentId, null), out var row)) continue;
				accountIds.Add(accountId);
				rowsByPayer[FinanceReportPayerKey.From(null, accountId)] = row;
			}
		}
		foreach (var row in rows.Where(row => row.FinanceFeeAccountId.HasValue))
		{
			rowsByPayer[FinanceReportPayerKey.From(null, row.FinanceFeeAccountId)] = row;
			// A single linked account owns the enrolled student's legacy obligations too.
			if (row.StudentId.HasValue && singleAccountStudents.Contains(row.StudentId.Value))
				rowsByPayer[FinanceReportPayerKey.From(row.StudentId, null)] = row;
		}
		var feeHeadQ = await feeHeadRepository.GetQueryableAsync();
		var yearFeeHeads = feeHeadQ.Where(f => f.AcademicYearId == input.AcademicYearId).Select(f => f.Id);
		var duesQuery = (await dueFeeRepository.GetQueryableAsync())
			.Where(d => yearFeeHeads.Contains(d.FeeHeadId) &&
				((!d.FinanceFeeAccountId.HasValue && d.StudentId.HasValue && studentIds.Contains(d.StudentId.Value)) ||
				 (d.FinanceFeeAccountId.HasValue && accountIds.Contains(d.FinanceFeeAccountId.Value))));
		var (dues, lateBalances) = await lateFeeBalanceService.GetSummaryBalancesAsync(duesQuery, input.AcademicYearId, currentDate, cancellationToken);
		var isOverdue = DueFeeCollectionStatusResolver.OverdueOn(currentDate).Compile();
		foreach (var due in dues)
		{
			if (!rowsByPayer.TryGetValue(FinanceReportPayerKey.From(due.StudentId, due.FinanceFeeAccountId), out var row)) continue;
			row.TotalFees += (double) (due.OriginalAmount - due.GetOptionalServiceCancellationAmount());
			// Collection history stays gross; cash returned is reported independently.
			row.PaidFees += (double) due.PaidAmount;
			row.RefundAmount += due.RefundedAmount;
			// Pending includes every unpaid obligation, including installments not yet demanded.
			row.OutstandingFees += due.OutstandingAmount;
			if (isOverdue(due)) row.OverdueFees += (double) due.OutstandingAmount;
			var lateBalance = lateBalances[due.Id];
			row.TotalCharges += (double) Math.Max(0m, lateBalance.Total - lateBalance.WaivedAmount);
			row.PaidCharges += lateBalance.PaidAmount;
			row.PendingCharges += (double) lateBalance.PendingAmount;
		}
		var charges = await BuildChargeAggregatesByStudentAsync(studentIds, input.AcademicYearId, cancellationToken);
		foreach (var item in charges)
		{
			if (!rowsByPayer.TryGetValue(FinanceReportPayerKey.From(item.Key, null), out var row)) continue;
			row.TotalCharges += (double) item.Value.TotalCharges;
			row.PaidCharges += item.Value.PaidCharges;
			row.PendingCharges += (double) item.Value.PendingCharges;
		}
		await PopulateChargeRefundsAsync(input.AcademicYearId, studentIds, accountIds, rowsByPayer, cancellationToken);
		var concessions = await AsyncExecuter.ToListAsync((await concessionRequestRepository.GetQueryableAsync())
			.Where(c => studentIds.Contains(c.StudentId) && c.AcademicYearId == input.AcademicYearId &&
				(c.Status == ConcessionRequestStatus.Approved || c.Status == ConcessionRequestStatus.PartiallyReversed))
			.GroupBy(c => c.StudentId).Select(g => new
			{
				StudentId = g.Key,
				Amount = (g.SelectMany(c => c.ConcessionDueFeeAllocations).Sum(a => (double?) a.ConcessionAmount) ?? 0d) -
					(g.SelectMany(c => c.ConcessionReversals).Sum(r => (double?) r.Amount) ?? 0d)
			}), cancellationToken);
		foreach (var concession in concessions)
			if (rowsByPayer.TryGetValue(FinanceReportPayerKey.From(concession.StudentId, null), out var row))
				row.TotalConcessionAmount = concession.Amount;
	}

	private async Task PopulateChargeRefundsAsync(Guid academicYearId, List<Guid> studentIds, List<Guid> accountIds,
		Dictionary<FinanceReportPayerKey, FeeCollectionRawRow> rowsByPayer, CancellationToken cancellationToken)
	{
		var tenantId = CurrentTenant.Id;
		var refunds = await feeRefundRepository.GetQueryableAsync();
		var chargeRefunds = await AsyncExecuter.ToListAsync(refunds
			.Where(refund => refund.TenantId == tenantId && refund.AcademicYearId == academicYearId &&
				(refund.Status == FeeRefundStatus.Processed || refund.Status == FeeRefundStatus.Reversed) &&
				((!refund.FinanceFeeAccountId.HasValue && refund.StudentId.HasValue && studentIds.Contains(refund.StudentId.Value)) ||
				 (refund.FinanceFeeAccountId.HasValue && accountIds.Contains(refund.FinanceFeeAccountId.Value))))
			.SelectMany(refund => refund.Lines, (refund, line) => new { refund, line })
			.Where(x => (x.line.ChargeId.HasValue || x.line.LateFeeDueFeeId.HasValue) &&
				x.line.ProcessedAmount > x.line.ReversedAmount)
			.Select(x => new { x.refund.StudentId, x.refund.FinanceFeeAccountId, x.line.InstallmentLabel,
				x.line.FeeHeadName, x.line.ProcessedAmount, x.line.ReversedAmount }), cancellationToken);

		foreach (var payer in chargeRefunds.GroupBy(refund => rowsByPayer[
			FinanceReportPayerKey.From(refund.StudentId, refund.FinanceFeeAccountId)]))
		{
			payer.Key.RefundedCharges = payer
				.GroupBy(line => string.IsNullOrWhiteSpace(line.InstallmentLabel) ? line.FeeHeadName : line.InstallmentLabel)
				.OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
				.Select(group => new RefundedChargeSummaryDto(group.Key, group.Sum(line => line.ProcessedAmount - line.ReversedAmount)))
				.ToList();
		}
	}

	private async Task<Dictionary<Guid, StudentChargeAggregate>> BuildChargeAggregatesByStudentAsync(
		List<Guid> studentIds,
		Guid academicYearId,
		CancellationToken cancellationToken = default,
		(DateTime StartUtc, DateTime EndUtc)? duePeriod = null)
	{
		var result = studentIds.ToDictionary(id => id, _ => StudentChargeAggregate.Empty);

		if (studentIds.Count == 0)
			return result;

		var chargeQ = await chargeRepository.GetQueryableAsync();
		var approvedCharges = await AsyncExecuter.ToListAsync(
			chargeQ
				.Where(c => c.StudentId.HasValue && studentIds.Contains(c.StudentId.Value)
						 && c.AcademicYearId == academicYearId
						 && c.Status == ChargeStatus.Approved)
				.Select(c => new { c.Id, StudentId = c.StudentId!.Value, c.Amount, c.DueDate }),
			cancellationToken);

		if (duePeriod is { } period)
			approvedCharges.RemoveAll(charge =>
				charge.DueDate is not { } dueDate ||
				dueDate.UtcDateTime < period.StartUtc || dueDate.UtcDateTime >= period.EndUtc);

		if (approvedCharges.Count == 0)
			return result;

		var chargeIds = approvedCharges.Select(c => c.Id).Distinct().ToList();
		var metaQ = await feeRecordMetadataRepository.GetQueryableAsync();

		var chargeCollQ = await chargeCollectionRecordRepository.GetQueryableAsync();
		var paymentFacts = await AsyncExecuter.ToListAsync(
			chargeCollQ
				.Where(r => r.StudentId.HasValue && studentIds.Contains(r.StudentId.Value)
						 && chargeIds.Contains(r.ChargeId)
						 && !metaQ.Any(m => m.Id == r.FeeRecordMetadataId && m.Status == FeeCollectionStatus.Reversed))
				.Select(r => new { r.ChargeId, r.Amount }),
			cancellationToken);

		// Convert each legacy allocation before adding it: the new paid-money projection is decimal.
		var paidDict = paymentFacts.GroupBy(x => x.ChargeId)
			.ToDictionary(g => g.Key, g => g.Sum(x => Convert.ToDecimal(x.Amount)));
		var waivers = await AsyncExecuter.ToListAsync((await chargeWaiverRepository.GetQueryableAsync())
			.Where(waiver => chargeIds.Contains(waiver.ChargeId))
			.GroupBy(waiver => waiver.ChargeId)
			.Select(group => new { ChargeId = group.Key, Amount = group.Sum(waiver => waiver.EffectiveAmount) }),
			cancellationToken);
		var waivedPerCharge = waivers.ToDictionary(waiver => waiver.ChargeId, waiver => waiver.Amount);

		foreach (var group in approvedCharges.GroupBy(c => c.StudentId))
		{
			var total = 0m;
			var paid = 0m;
			var pending = 0m;
			foreach (var charge in group)
			{
				var netAmount = Math.Max(0m, charge.Amount - waivedPerCharge.GetValueOrDefault(charge.Id));
				var collected = paidDict.GetValueOrDefault(charge.Id, 0m);
				total += netAmount;
				paid += collected;
				pending += Math.Max(0m, netAmount - collected);
			}
			result[group.Key] = new StudentChargeAggregate(total, paid, pending);
		}

		return result;
	}
}
