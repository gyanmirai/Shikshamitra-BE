using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public class TransportFeeReportReader(
	IStudentRepository students,
	StudentScopeAccessService studentScope,
	StudentRecordsEnrollmentScopeService enrollmentScope,
	FinanceScopeAccessService financeScope,
	TransportRequestStudentIdentityReader identities,
	IRepository<AcademicYear, Guid> years,
	IRepository<Standard, Guid> standards,
	IRepository<Division, Guid> divisions,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportStop, Guid> stops,
	IRepository<TransportRouteStop, Guid> routeStops,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportApplication, Guid> applications,
	TransportPricingModelReader pricing,
	TransportRouteStopPricingReader stopPricing,
	TransportStudentFeeSyncStatusReader financeSync,
	IRepository<FeeHead, Guid> feeHeads,
	IRepository<DueFee, Guid> dues,
	IRepository<FeeRecordMetadata, Guid> collections,
	IRepository<FeeCollectionDueFeeAllocation, Guid> allocations) : ApplicationService, ITransientDependency
{
	public async Task<TransportReportPreviewDto> ReadAsync(TransportReportRequestDto input, bool all = false)
	{
		return input.ReportType switch
		{
			"PricingCoverage" => await PricingCoverageAsync(input),
			"FinanceSyncStatus" => await FinanceSyncAsync(input),
			"StudentFareRegister" => await StudentFaresAsync(input),
			"FeeCollection" => await FeeCollectionAsync(input),
			_ => throw new BusinessException(TransportErrorCodes.ReportRequestInvalid)
		};
	}

	internal async Task EnsureSubjectsAsync(TransportReportRequestDto input, Guid[] studentIds, Guid[] financeAccountIds)
	{
		var ids = studentIds.Distinct().ToArray();
		if (ids.Length > 0)
		{
			var query = await StudentQueryAsync(input);
			if (await AsyncExecuter.CountAsync(query.Where(row => Enumerable.Contains(ids, row.Id))) != ids.Length)
				throw new AbpAuthorizationException("Access to the report's Finance student records has changed.");
		}
		var accounts = financeAccountIds.Distinct().ToArray();
		if (accounts.Length > 0)
		{
			var accountQuery = await financeScope.GetScopedFeeCollectionAccountsQueryAsync(input.AcademicYearId);
			if (await AsyncExecuter.CountAsync(accountQuery.Where(account =>
				Enumerable.Contains(accounts, account.Id))) != accounts.Length)
				throw new AbpAuthorizationException("Access to the report's Finance accounts has changed.");
		}
	}

	private async Task<TransportReportPreviewDto> PricingCoverageAsync(TransportReportRequestDto input)
	{
		var date = input.AsOf ?? await pricing.GetSchoolDateAsync(Clock.Now);
		var version = await pricing.ResolveAsync(input.AcademicYearId, date);
		var routeQuery = (await routes.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == input.AcademicYearId && row.Status == TransportRecordStatus.Active);
		var stopQuery = (await stops.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == input.AcademicYearId && row.Status == TransportRecordStatus.Active);
		var selectedRoutes = await AsyncExecuter.ToListAsync(routeQuery.Where(row => !input.RouteId.HasValue || row.Id == input.RouteId));
		var activeStops = await AsyncExecuter.ToListAsync(stopQuery.Where(row => !input.StopId.HasValue || row.Id == input.StopId));
		var routeIds = selectedRoutes.Select(row => row.Id).ToArray();
		var stopIds = activeStops.Select(row => row.Id).ToArray();
		var linkQuery = (await routeStops.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id);
		var pairs = await AsyncExecuter.ToListAsync(from link in linkQuery
			join route in routeQuery on link.RouteId equals route.Id
			join stop in stopQuery on link.StopId equals stop.Id
			where Enumerable.Contains(routeIds, route.Id) && Enumerable.Contains(stopIds, stop.Id)
			select new { link.RouteId, link.StopId });
		var scopeIds = routeIds.Append(TransportRouteStopPrice.SharedRouteScope).ToArray();
		var prices = version?.Model == nameof(TransportPricingModelType.StopBased)
			? await stopPricing.GetPricesForRoutesAsync(input.AcademicYearId, scopeIds, stopIds, date) : [];
		var distances = version?.Model == nameof(TransportPricingModelType.DistanceBased)
			? await stopPricing.GetDistancesForRoutesAsync(input.AcademicYearId, routeIds, stopIds) : [];
		var stopsById = activeStops.ToDictionary(stop => stop.Id);
		var rows = new List<Dictionary<string, string?>>();
		foreach (var route in selectedRoutes.OrderBy(route => route.RouteName))
		{
			var linked = pairs.Where(pair => pair.RouteId == route.Id).Select(pair => pair.StopId).Distinct().ToArray();
			foreach (var stop in linked.Select(id => stopsById[id]).OrderBy(stop => stop.StopName))
				rows.Add(CoverageRow(route, stop, version, prices, distances, date));
			if (linked.Length == 0 && !input.StopId.HasValue)
				rows.Add(CoverageRow(route, null, version, prices, distances, date));
		}
		if (!input.RouteId.HasValue)
		{
			var linked = pairs.Select(pair => pair.StopId).ToHashSet();
			foreach (var stop in activeStops.Where(stop => !linked.Contains(stop.Id)).OrderBy(stop => stop.StopName))
				rows.Add(CoverageRow(null, stop, version, prices, distances, date));
		}
		if (rows.Count == 0 && !input.StopId.HasValue && !input.RouteId.HasValue)
			rows.Add(CoverageRow(null, null, version, prices, distances, date));
		rows = rows.Where(row => Matches(input.Status, row["status"])).ToList();
		return Result(rows, SummaryByStatus(rows), [],
			("route", "Route"), ("routeState", "Route status"), ("stop", "Stop"), ("asOf", "Pricing date"),
			("model", "Pricing model"), ("period", "Fee period"), ("modelFrom", "Model effective from"),
			("distance", "One-way distance (km)"), ("ratePerKm", "Rate per km (INR)"),
			("fare", "Fare per period (INR)"), ("priceFrom", "Stop fare effective from"), ("status", "Status"));
	}

	internal static Dictionary<string, string?> CoverageRow(TransportRoute? route, TransportStop? stop,
		TransportPricingVersionDto? version, Dictionary<(Guid, Guid), TransportRouteStopPrice> prices,
		Dictionary<(Guid, Guid), decimal> distances, DateOnly date)
	{
		var key = (route?.Id ?? TransportRouteStopPrice.SharedRouteScope, stop?.Id ?? Guid.Empty);
		var price = prices.GetValueOrDefault(key);
		decimal? distance = distances.TryGetValue(key, out var km) ? km : null;
		decimal? fare = version?.Model switch
		{
			nameof(TransportPricingModelType.SchoolFixed) => version.Amount,
			nameof(TransportPricingModelType.StopBased) => price?.Amount,
			nameof(TransportPricingModelType.DistanceBased) when version.RatePerKm is > 0 && distance.HasValue =>
				decimal.Round(version.RatePerKm.Value * distance.Value, 2, MidpointRounding.AwayFromZero),
			_ => null
		};
		return Row(("route", route?.RouteName ?? (stop != null ? "Unassigned" : "School")),
			("routeState", route?.PublicationStatus), ("stop", stop?.StopName), ("asOf", Date(date)),
			("model", version?.Model), ("period", version?.FeePeriod), ("modelFrom", Date(version?.EffectiveFrom)),
			("distance", Amount(distance)), ("ratePerKm", Amount(version?.RatePerKm)), ("fare", Amount(fare)),
			("priceFrom", Date(price?.EffectiveFrom)), ("status", fare.HasValue ? "Configured" : "FarePending"));
	}

	private async Task<TransportReportPreviewDto> FinanceSyncAsync(TransportReportRequestDto input)
	{
		var scopedStudents = await StudentQueryAsync(input);
		var studentIds = scopedStudents.Select(row => row.Id);
		var query = (await applications.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == input.AcademicYearId && row.MemberType == TransportMemberType.Student &&
			row.Status == TransportApplicationStatus.Approved && row.StudentId.HasValue && studentIds.Contains(row.StudentId.Value));
		if (input.RouteId is Guid routeId) query = query.Where(row => row.AssignedRouteId == routeId);
		if (input.StopId is Guid stopId) query = query.Where(row => row.AssignedPickupStopId == stopId ||
			row.AssignedDropStopId == stopId || row.AssignedStopId == stopId);
		if (input.From is DateOnly from) query = query.Where(row => row.EffectiveStartDate >= from);
		if (input.To is DateOnly to) query = query.Where(row => row.EffectiveStartDate <= to);
		var approved = await AsyncExecuter.ToListAsync(query.OrderByDescending(row => row.EffectiveStartDate).ThenBy(row => row.Id));
		var assignmentIds = approved.Select(row => row.ApprovedAssignmentId).OfType<Guid>().Distinct().ToArray();
		var assignmentMap = await AssignmentMapAsync(input, scopedStudents, assignmentIds);
		var statuses = await financeSync.GetAsync(assignmentMap.Keys.ToArray());
		var people = await PeopleAsync(input, scopedStudents, approved.Select(row => row.StudentId!.Value).Distinct().ToArray());
		var routeNames = await RouteNamesAsync(input);
		var stopNames = await StopNamesAsync(input);
		var rows = new List<Dictionary<string, string?>>();
		var subjects = new HashSet<Guid>();
		foreach (var application in approved)
		{
			if (!people.TryGetValue(application.StudentId!.Value, out var student)) continue;
			assignmentMap.TryGetValue(application.ApprovedAssignmentId ?? Guid.Empty, out var record);
			var assignment = record != null && record.StudentId == application.StudentId && record.Assignment.MemberId == application.MemberId
				? record.Assignment : null;
			var sync = assignment == null
				? new TransportStudentFeeSyncStatus("ActionRequired", "Approved assignment record is unavailable.")
				: statuses.GetValueOrDefault(assignment.Id) ?? new TransportStudentFeeSyncStatus(
					assignment.FeeAmountSnapshot.HasValue ? "Pending" : "FarePending");
			if (!Matches(input.Status, sync.State)) continue;
			var selection = ServiceStops(application.AssignedPickupStopId, application.AssignedDropStopId,
				application.AssignedStopId, application.PickupType);
			rows.Add(PersonRow(student, ("route", Name(routeNames, application.AssignedRouteId)),
				("pickup", Name(stopNames, selection.Pickup)), ("drop", Name(stopNames, selection.Drop)),
				("legacyStop", selection.Direction == "Unspecified" ? Name(stopNames, application.AssignedStopId) : null),
				("request", application.ApplicationType.ToString()), ("approved", Date(application.ReviewedAt)),
				("effective", Date(application.EffectiveStartDate)),
				("fareEffective", assignment?.FeeAmountSnapshot.HasValue == true ? Date(assignment.FareEffectiveFrom ?? assignment.EffectiveFrom) : null),
				("fare", Amount(assignment?.FeeAmountSnapshot)), ("period", assignment?.GetProperty<string>("PricingFeePeriod")),
				("status", sync.State), ("reason", sync.Reason)));
			subjects.Add(student.Id);
		}
		return Result(rows, SummaryByStatus(rows), subjects.ToArray(), PersonColumns.Concat(new[]
		{
			("route", "Route"), ("pickup", "Pickup stop"), ("drop", "Drop stop"), ("legacyStop", "Legacy stop"), ("request", "Request type"),
			("approved", "Approved date (UTC)"), ("effective", "Service start"), ("fareEffective", "Fare effective from"),
			("fare", "Approved fare (INR)"), ("period", "Fee period"), ("status", "Finance sync status"), ("reason", "Action required")
		}).ToArray());
	}

	private async Task<TransportReportPreviewDto> StudentFaresAsync(TransportReportRequestDto input)
	{
		var date = input.AsOf ?? await pricing.GetSchoolDateAsync(Clock.Now);
		var year = await years.GetAsync(input.AcademicYearId);
		var scopedStudents = await StudentQueryAsync(input);
		var query = await ScopedAssignmentsAsync(input, scopedStudents);
		var end = year.EndDate.Date.AddDays(1);
		var start = year.StartDate.Date;
		query = query.Where(row => row.Assignment.EffectiveFrom < end &&
			(!row.Assignment.EffectiveTo.HasValue || row.Assignment.EffectiveTo > start));
		if (input.RouteId is Guid routeId) query = query.Where(row => row.Assignment.RouteId == routeId);
		if (input.StopId is Guid stopId) query = query.Where(row => row.Assignment.StopId == stopId ||
			row.Assignment.PickupStopId == stopId || row.Assignment.DropStopId == stopId);
		var records = await AsyncExecuter.ToListAsync(query.OrderByDescending(row => row.Assignment.EffectiveFrom).ThenBy(row => row.Assignment.Id));
		var people = await PeopleAsync(input, scopedStudents, records.Select(row => row.StudentId).Distinct().ToArray());
		var routeNames = await RouteNamesAsync(input);
		var stopNames = await StopNamesAsync(input);
		var sourceIds = records.Select(row => row.Assignment.ApplicationId).OfType<Guid>().Distinct().ToArray();
		var sourceApplications = await applications.GetListAsync(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == input.AcademicYearId && Enumerable.Contains(sourceIds, row.Id));
		var sources = sourceApplications.ToDictionary(row => row.Id);
		var model = await pricing.FindAsync(input.AcademicYearId);
		var versions = model?.GetRates().ToDictionary(rate => rate.Id, rate => TransportPricingModelReader.ToVersion(model, rate)) ?? [];
		var rows = new List<Dictionary<string, string?>>();
		var subjects = new HashSet<Guid>();
		foreach (var record in records)
		{
			if (!people.TryGetValue(record.StudentId, out var student)) continue;
			var assignment = record.Assignment;
			var status = AssignmentStatus(assignment, date);
			if (!Matches(input.Status, status)) continue;
			var source = sources.GetValueOrDefault(assignment.ApplicationId ?? Guid.Empty);
			var selection = ServiceStops(assignment.PickupStopId, assignment.DropStopId, assignment.StopId, source?.PickupType);
			var version = versions.GetValueOrDefault(assignment.GetProperty<Guid?>("PricingModelVersionId") ?? Guid.Empty);
			rows.Add(PersonRow(student, ("route", Name(routeNames, assignment.RouteId)), ("pickup", Name(stopNames, selection.Pickup)),
				("drop", Name(stopNames, selection.Drop)), ("legacyStop", selection.Direction == "Unspecified" ? Name(stopNames, assignment.StopId) : null),
				("service", selection.Direction),
				("effective", Date(assignment.EffectiveFrom)), ("end", Date(assignment.EffectiveTo)),
				("fareEffective", assignment.FeeAmountSnapshot.HasValue ? Date(assignment.FareEffectiveFrom ?? assignment.EffectiveFrom) : null), ("model", version?.Model),
				("period", assignment.GetProperty<string>("PricingFeePeriod")), ("fare", Amount(assignment.FeeAmountSnapshot)),
				("fareState", assignment.FeeAmountSnapshot.HasValue ? "Recorded" : "FarePending"), ("status", status),
				("asOf", Date(date))));
			subjects.Add(student.Id);
		}
		return Result(rows, SummaryByStatus(rows), subjects.ToArray(), PersonColumns.Concat(new[]
		{
			("route", "Route"), ("pickup", "Pickup stop"), ("drop", "Drop stop"), ("legacyStop", "Legacy stop"), ("service", "Service"),
			("effective", "Service start"), ("end", "Service end (exclusive)"), ("fareEffective", "Fare effective from"),
			("model", "Approved pricing model"), ("period", "Fee period"), ("fare", "Recorded fare (INR)"),
			("fareState", "Fare status"), ("status", "Assignment status"), ("asOf", "Status date")
		}).ToArray());
	}

	private async Task<TransportReportPreviewDto> FeeCollectionAsync(TransportReportRequestDto input)
	{
		var today = await pricing.GetSchoolDateAsync(Clock.Now);
		var scopedStudents = await StudentQueryAsync(input);
		var studentIds = scopedStudents.Select(row => row.Id);
		var accounts = await financeScope.GetScopedFeeCollectionAccountsQueryAsync(input.AcademicYearId);
		var heads = await feeHeads.GetListAsync(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == input.AcademicYearId &&
			row.Module == FeeHeadModule.Transport);
		var headNames = heads.ToDictionary(row => row.Id, row => row.Name);
		var headIds = headNames.Keys.ToArray();
		var query = (await dues.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id && Enumerable.Contains(headIds, row.FeeHeadId));
		if (input.From is DateOnly from)
		{
			var start = from.ToDateTime(TimeOnly.MinValue);
			query = query.Where(row => (row.ScheduleDueDate ?? row.DueDate) >= start);
		}
		if (input.To is DateOnly to)
		{
			var end = to.ToDateTime(TimeOnly.MaxValue);
			query = query.Where(row => (row.ScheduleDueDate ?? row.DueDate) <= end);
		}
		var scopedDues = from due in query
			join account in accounts on due.FinanceFeeAccountId equals (Guid?)account.Id into payerAccounts
			from account in payerAccounts.DefaultIfEmpty()
			let studentId = due.StudentId ?? (account == null ? null : account.StudentId)
			where (!due.FinanceFeeAccountId.HasValue || (account != null &&
				(!due.StudentId.HasValue || !account.StudentId.HasValue || due.StudentId == account.StudentId))) &&
				studentId.HasValue && studentIds.Contains(studentId.Value)
			select new { Due = due, StudentId = studentId.Value };
		var records = await AsyncExecuter.ToListAsync(scopedDues.OrderBy(row => row.Due.ScheduleDueDate ?? row.Due.DueDate).ThenBy(row => row.Due.Id));
		var people = await PeopleAsync(input, scopedStudents, records.Select(row => row.StudentId).Distinct().ToArray());
		var recon = await ReconciliationAsync(input, scopedDues.Select(row => row.Due.Id));
		var rows = new List<Dictionary<string, string?>>();
		var included = new List<DueFee>();
		var subjects = new HashSet<Guid>();
		var statusDate = today.ToDateTime(TimeOnly.MinValue);
		foreach (var record in records)
		{
			if (!people.TryGetValue(record.StudentId, out var student)) continue;
			var due = record.Due;
			var inReconciliation = recon.GetValueOrDefault(due.Id);
			var status = CollectionStatus(due, statusDate, inReconciliation);
			if (!Matches(input.Status, status)) continue;
			var principal = FeePrincipalOverview.Calculate([due], statusDate, (decimal)inReconciliation);
			rows.Add(PersonRow(student, ("feeHead", headNames[due.FeeHeadId]), ("installment", due.GetDisplayInstallmentLabel()),
				("demand", Date(due.DemandDate)), ("due", Date(due.ScheduleDueDate ?? due.DueDate)),
				("billStatus", due.IsBillGeneratedOn(statusDate) ? "Generated" : "Scheduled"),
				("original", Amount(principal.TotalFee)), ("concession", Amount(principal.ConcessionAmount)),
				("adjustment", Amount(principal.AdjustmentCreditAmount)), ("effectivePrincipal", Amount(due.EffectiveObligationAmount)),
				("net", Amount(principal.NetFee)),
				("collected", Amount(principal.GrossPaidAmount)), ("refunded", Amount(principal.RefundedAmount)),
				("applied", Amount(principal.PaidFee)), ("overpayment", Amount(principal.OverpaymentAmount)),
				("outstanding", Amount(principal.TotalOutstandingFee)),
				("reconciliation", Amount(principal.ReconciliationAmount)), ("status", status), ("balanceDate", Date(today))));
			included.Add(due);
			subjects.Add(student.Id);
		}
		var totals = FeePrincipalOverview.Calculate(included, statusDate, included.Sum(due => (decimal)recon.GetValueOrDefault(due.Id)));
		var summary = new Dictionary<string, decimal>
		{
			["Original principal (INR)"] = totals.TotalFee,
			["Concessions (INR)"] = totals.ConcessionAmount,
			["Adjustment credits (INR)"] = totals.AdjustmentCreditAmount,
			["Effective principal (INR)"] = included.Sum(due => due.EffectiveObligationAmount),
			["Net principal (INR)"] = totals.NetFee,
			["Gross collected (INR)"] = totals.GrossPaidAmount,
			["Refunded (INR)"] = totals.RefundedAmount,
			["Applied payments (INR)"] = totals.PaidFee,
			["Overpayment (INR)"] = totals.OverpaymentAmount,
			["Outstanding principal (INR)"] = totals.TotalOutstandingFee,
			["In reconciliation (INR)"] = totals.ReconciliationAmount
		};
		var result = Result(rows, summary, subjects.ToArray(), PersonColumns.Concat(new[]
		{
			("feeHead", "Transport fee head"), ("installment", "Installment"), ("demand", "Demand date"), ("due", "Due date"),
			("billStatus", "Bill status"), ("original", "Original (INR)"), ("concession", "Concession (INR)"),
			("adjustment", "Adjustment credits (INR)"), ("effectivePrincipal", "Effective principal (INR)"),
			("net", "Net principal (INR)"), ("collected", "Gross collected (INR)"),
			("refunded", "Refunded (INR)"), ("applied", "Applied payments (INR)"), ("overpayment", "Overpayment (INR)"), ("outstanding", "Outstanding principal (INR)"),
			("reconciliation", "In reconciliation (INR)"), ("status", "Status"), ("balanceDate", "Balance date")
		}).ToArray());
		result.FinanceAccountIds = included.Select(due => due.FinanceFeeAccountId).OfType<Guid>().Distinct().ToArray();
		return result;
	}

	private async Task<Dictionary<Guid, double>> ReconciliationAsync(TransportReportRequestDto input, IQueryable<Guid> dueIds)
	{
		var metaIds = (await collections.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == input.AcademicYearId && row.Status == FeeCollectionStatus.InReconciliation).Select(row => row.Id);
		var rows = await AsyncExecuter.ToListAsync((await allocations.GetQueryableAsync()).Where(row =>
			row.TenantId == CurrentTenant.Id && dueIds.Contains(row.DueFeeId) && metaIds.Contains(row.FeeRecordMetadataId))
			.GroupBy(row => row.DueFeeId).Select(group => new { Id = group.Key, Amount = group.Sum(row => row.Amount) }));
		return rows.ToDictionary(row => row.Id, row => row.Amount);
	}

	private async Task<IQueryable<Student>> StudentQueryAsync(TransportReportRequestDto input)
	{
		var financeIds = await financeScope.GetScopedStudentIdsQueryAsync();
		var source = await students.GetQueryableWithoutAutoIncludesAsync();
		var current = (await studentScope.ApplyCurrentUserScopeAsync(source)).Where(row =>
			row.TenantId == CurrentTenant.Id && row.AcademicYearId == input.AcademicYearId &&
			financeIds.Contains(row.Id) &&
			(!input.StandardId.HasValue || row.StandardId == input.StandardId) &&
			(!input.DivisionId.HasValue || row.DivisionId == input.DivisionId)).Select(row => row.Id);
		var historical = (await HistoricalEnrollmentsAsync(input)).Select(row => row.StudentId);
		return source.Where(row => row.TenantId == CurrentTenant.Id && (current.Contains(row.Id) ||
			(row.AcademicYearId != input.AcademicYearId && historical.Contains(row.Id))));
	}

	private async Task<IQueryable<StudentEnrollment>> HistoricalEnrollmentsAsync(TransportReportRequestDto input)
	{
		var financeEnrollments = await financeScope.GetScopedFeeCollectionEnrollmentsQueryAsync(input.AcademicYearId);
		var transportEnrollments = await enrollmentScope.FilterHierarchyAsync(await enrollmentScope.GetQueryableAsync(),
			null, null);
		return transportEnrollments.Where(row => row.AcademicYearId == input.AcademicYearId &&
			financeEnrollments.Any(finance => finance.Id == row.Id) &&
			(!input.StandardId.HasValue || row.StandardId == input.StandardId) &&
			(!input.DivisionId.HasValue || row.DivisionId == input.DivisionId));
	}

	private async Task<IQueryable<AssignmentRecord>> ScopedAssignmentsAsync(TransportReportRequestDto input, IQueryable<Student> scopedStudents)
	{
		var studentIds = scopedStudents.Select(row => row.Id);
		return from assignment in await assignments.GetQueryableAsync()
			join member in await members.GetQueryableAsync() on assignment.MemberId equals member.Id
			where assignment.TenantId == CurrentTenant.Id && member.TenantId == CurrentTenant.Id &&
				assignment.AcademicYearId == input.AcademicYearId && member.AcademicYearId == input.AcademicYearId &&
				member.MemberType == TransportMemberType.Student && member.StudentId.HasValue && studentIds.Contains(member.StudentId.Value)
			select new AssignmentRecord { Assignment = assignment, StudentId = member.StudentId!.Value };
	}

	private async Task<Dictionary<Guid, AssignmentRecord>> AssignmentMapAsync(TransportReportRequestDto input,
		IQueryable<Student> scopedStudents, Guid[] ids)
	{
		var query = await ScopedAssignmentsAsync(input, scopedStudents);
		return (await AsyncExecuter.ToListAsync(query.Where(row => Enumerable.Contains(ids, row.Assignment.Id))))
			.ToDictionary(row => row.Assignment.Id);
	}

	private async Task<Dictionary<Guid, Person>> PeopleAsync(TransportReportRequestDto input, IQueryable<Student> scopedStudents, Guid[] ids)
	{
		var rows = await AsyncExecuter.ToListAsync(scopedStudents.Where(row => Enumerable.Contains(ids, row.Id))
			.Select(row => new { row.Id, row.FirstName, row.MiddleName, row.LastName, row.GrNumber, row.GrNo,
				CurrentPlacement = row.AcademicYearId == input.AcademicYearId,
				Standard = row.Standard == null ? null : row.Standard.Name, Division = row.Division == null ? null : row.Division.Name }));
		var metadata = await identities.GetAsync(input.AcademicYearId, rows.Where(row => row.CurrentPlacement).Select(row => row.Id).ToArray());
		var historicalIds = rows.Where(row => !row.CurrentPlacement).Select(row => row.Id).ToArray();
		var historical = new Dictionary<Guid, HistoricalPlacement>();
		if (historicalIds.Length > 0)
		{
			var standardQuery = (await standards.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id);
			var divisionQuery = (await divisions.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id);
			var placements = await AsyncExecuter.ToListAsync(from enrollment in await HistoricalEnrollmentsAsync(input)
				where Enumerable.Contains(historicalIds, enrollment.StudentId)
				join standard in standardQuery on enrollment.StandardId equals (Guid?)standard.Id
				join division in divisionQuery on enrollment.DivisionId equals (Guid?)division.Id into enrolledDivisions
				from division in enrolledDivisions.DefaultIfEmpty()
				orderby enrollment.IsActive descending, enrollment.CreationTime descending, enrollment.Id
				select new HistoricalPlacement(enrollment.StudentId, standard.Name, division == null ? null : division.Name));
			historical = placements.DistinctBy(row => row.StudentId).ToDictionary(row => row.StudentId);
		}
		return rows.ToDictionary(row => row.Id, row => new Person(row.Id,
			string.Join(" ", new[] { row.FirstName, row.MiddleName, row.LastName }.Where(value => !string.IsNullOrWhiteSpace(value))),
			metadata.GetValueOrDefault(row.Id)?.GrNumber ?? row.GrNumber ?? row.GrNo?.ToString(CultureInfo.InvariantCulture),
			metadata.GetValueOrDefault(row.Id)?.ApplicationNumber,
			row.CurrentPlacement ? row.Standard ?? metadata.GetValueOrDefault(row.Id)?.StandardName : historical.GetValueOrDefault(row.Id)?.Standard,
			row.CurrentPlacement ? row.Division : historical.GetValueOrDefault(row.Id)?.Division));
	}

	private async Task<Dictionary<Guid, string>> RouteNamesAsync(TransportReportRequestDto input) =>
		(await AsyncExecuter.ToListAsync((await routes.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == input.AcademicYearId).Select(row => new { row.Id, row.RouteName })))
		.ToDictionary(row => row.Id, row => row.RouteName);

	private async Task<Dictionary<Guid, string>> StopNamesAsync(TransportReportRequestDto input) =>
		(await AsyncExecuter.ToListAsync((await stops.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == input.AcademicYearId).Select(row => new { row.Id, row.StopName })))
		.ToDictionary(row => row.Id, row => row.StopName);

	internal static string AssignmentStatus(TransportMemberRouteAssignment assignment, DateOnly date) =>
		DateOnly.FromDateTime(assignment.EffectiveFrom) > date ? "Scheduled" :
		assignment.EffectiveTo is DateTime end && DateOnly.FromDateTime(end) <= date ? "Ended" : "Active";

	internal static string CollectionStatus(DueFee due, DateTime date, double reconciliation) =>
		due.GetOptionalServiceCancellationId().HasValue ? "Cancelled" : DueFeeCollectionStatusResolver.Resolve(due, date, reconciliation).ToString();

	private static (Guid? Pickup, Guid? Drop, string Direction) ServiceStops(Guid? pickup, Guid? drop, Guid? representative, string? legacy)
	{
		if (!pickup.HasValue && !drop.HasValue)
		{
			(pickup, drop) = legacy?.Trim().ToLowerInvariant() switch
			{
				"both" or "pickup & drop" or "pickup and drop" or "pickupanddrop" or "pickup/drop" => (representative, representative),
				"drop" or "drop only" or "droponly" or "drop-off" => (null, representative),
				"pickup" or "pickup only" or "pickuponly" or "pick-up" => (representative, null),
				_ => (null, null)
			};
		}
		return (pickup, drop, pickup.HasValue && drop.HasValue ? "Both" : pickup.HasValue ? "Pickup" : drop.HasValue ? "Drop" : "Unspecified");
	}

	private static readonly (string Key, string Label)[] PersonColumns =
		[("student", "Student"), ("gr", "GR no."), ("application", "Application no."), ("class", "Class"), ("division", "Division")];
	private sealed record Person(Guid Id, string Name, string? Gr, string? Application, string? Standard, string? Division);
	private sealed record HistoricalPlacement(Guid StudentId, string Standard, string? Division);
	private sealed class AssignmentRecord
	{
		public required TransportMemberRouteAssignment Assignment { get; init; }
		public Guid StudentId { get; init; }
	}
	private static Dictionary<string, string?> PersonRow(Person person, params (string Key, string? Value)[] values) =>
		Row(new (string Key, string? Value)[] { ("student", person.Name), ("gr", person.Gr), ("application", person.Application),
			("class", person.Standard), ("division", person.Division) }.Concat(values).ToArray());
	private static Dictionary<string, string?> Row(params (string Key, string? Value)[] values) => values.ToDictionary(value => value.Key, value => value.Value);
	private static Dictionary<string, decimal> SummaryByStatus(List<Dictionary<string, string?>> rows) =>
		rows.GroupBy(row => row["status"]!).ToDictionary(group => group.Key, group => (decimal)group.Count());
	private static TransportReportPreviewDto Result(List<Dictionary<string, string?>> rows, Dictionary<string, decimal> summary,
		Guid[] students, params (string Key, string Label)[] columns) => new()
	{
		Columns = columns.Select(column => new TransportReportColumnDto
		{
			Key = column.Key, Label = column.Label,
			Numeric = column.Key is "distance" or "ratePerKm" or "fare" or "original" or "concession" or "adjustment" or
				"effectivePrincipal" or "net" or "collected" or "refunded" or "applied" or "overpayment" or "outstanding" or "reconciliation"
		}).ToList(),
		Rows = rows, TotalCount = rows.Count, Summary = summary, StudentIds = students
	};
	private static bool Matches(string? filter, string? value) => string.IsNullOrWhiteSpace(filter) || string.Equals(filter, value, StringComparison.OrdinalIgnoreCase);
	private static string? Name(Dictionary<Guid, string> names, Guid? id) => id.HasValue ? names.GetValueOrDefault(id.Value) : null;
	private static string? Amount(decimal? value) => value?.ToString("0.00", CultureInfo.InvariantCulture);
	private static string? Date(DateTime? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	private static string? Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
