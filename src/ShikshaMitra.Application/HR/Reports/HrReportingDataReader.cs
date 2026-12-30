using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Reports;

public partial class HrReportingDataReader(
	HrEmployeeScopeQueryService employeeScope, IAbpLazyServiceProvider services,
	IRepository<EmployeeLeave, Guid> leaveRepository,
	IAsyncQueryableExecuter executor)
	: ITransientDependency
{
	// Access checks also use EmployeesAsync. Resolve only the readers for the requested dataset.
	private T Service<T>() where T : notnull => services.LazyGetRequiredService<T>();

	private async Task<IQueryable<PerformanceReviewAssignment>> ScopedReviewsAsync()
	{
		var assignments = await Service<IRepository<PerformanceReviewAssignment, Guid>>().GetQueryableAsync();
		return await Service<ProfessionalManagementReadScopeService>().ApplyAsync(assignments);
	}

	internal async Task<IQueryable<Employee>> EmployeesAsync(string dataset, HrReportParametersDto p, UserScopeContext scope)
	{
		var employees = await employeeScope.BuildScopedEmployeeQueryAsync(scope, new HrEmployeeScopeOptions
		{
			AcademicYearId = p.AcademicYearId,
			EducationMediumStageId = p.EducationMediumStageId,
			ActiveOnOrAfter = dataset == "attendance" ? p.FromDate : null,
			JoinedOnOrBefore = dataset == "attendance" ? p.ToDate : null,
			TreatNullStatusAsActive = true,
			IncludeUnassignedEmployeesWhenAcademicYearScoped = (dataset is "attendance" or "leave" or "leave_balances") && p.AcademicYearId.HasValue && !p.EducationMediumStageId.HasValue
		});
		if (p.EmployeeIds.Count > 0) { var ids = p.EmployeeIds.ToArray(); employees = employees.Where(x => Enumerable.Contains(ids, x.Id)); }
		if (p.Departments.Count > 0) { var departments = p.Departments.ToArray(); employees = employees.Where(x => x.Department != null && Enumerable.Contains(departments, x.Department)); }
		if (p.EmployeeGroup.HasValue) { var group = (EmployeeGroupType) p.EmployeeGroup.Value; employees = employees.Where(x => x.EmployeeGroup == group); }
		if (dataset is "leave" or "leave_balances")
		{
			var leaveAccess = Service<LeaveActorAccessService>();
			var allowed = await leaveAccess.ResolveScopedEmployeeIdsAsync(await leaveAccess.ResolveContextAsync());
			if (allowed != null) { var ids = allowed.ToArray(); employees = employees.Where(x => Enumerable.Contains(ids, x.Id)); }
		}
		if (dataset == "performance")
		{
			var reviews = await ScopedReviewsAsync();
			if (p.CycleId.HasValue) reviews = reviews.Where(x => x.CycleId == p.CycleId.Value);
			employees = employees.Where(x => reviews.Select(r => r.EmployeeId).Contains(x.Id));
		}
		return employees;
	}
	internal async IAsyncEnumerable<Dictionary<string, object?>> ReadAsync(HrReportDesignDto d, HrReportParametersDto p,
		UserScopeContext scope, DateTimeOffset now, string timezone, List<string> warnings, Func<Task>? ensureActive = null)
	{
		if (d.DataSource == "attendance")
		{
			await foreach (var batch in AttendanceBatchesAsync(p, scope, now, timezone, ensureActive))
				foreach (var row in batch) yield return row;
			yield break;
		}
		using var tracking = leaveRepository.DisableTracking();
		var employees = await EmployeesAsync(d.DataSource, p, scope);
		if (await executor.CountAsync(employees) > HrReportingEngine.MaximumPopulation) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		if (PayrollIssuedReportBoundary.IsStatutory(d.DataSource))
		{
			await foreach (var row in Service<PayrollStatutoryReportReader>().ReadAsync(d.DataSource, p.Month!, employees, scope, warnings, ensureActive))
				yield return row;
			yield break;
		}
		if (d.DataSource is "employee" or "leave_balances")
		{
			var rows = d.DataSource == "employee" ? StaffRowsAsync(d, p, employees, ensureActive) : BalanceRowsAsync(p, employees, ensureActive);
			await foreach (var row in rows) yield return row;
			yield break;
		}
		var staff = await executor.ToListAsync(employees.Select(x => new { x.Id, x.EmployeeCode, x.FirstName, x.LastName, x.Department }));
		if (staff.Count == 0) yield break;
		var staffIds = staff.Select(x => x.Id).ToArray();
		var staffById = staff.ToDictionary(x => x.Id);
		if (d.DataSource == "performance")
		{
			var query = await ScopedReviewsAsync();
			query = query.Where(x => Enumerable.Contains(staffIds, x.EmployeeId));
			if (p.CycleId.HasValue) query = query.Where(x => x.CycleId == p.CycleId.Value);
			if (await executor.CountAsync(query) > HrReportingEngine.MaximumPopulation) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
			var cycleNames = (await executor.ToListAsync(await Service<IRepository<ProfessionalReviewCycle, Guid>>().GetQueryableAsync())).ToDictionary(x => x.Id, x => x.Name);
			await foreach (var batch in BatchesAsync(query.OrderBy(x => x.CycleId).ThenBy(x => x.Id), ensureActive))
			foreach (var x in batch)
			{
				var e = staffById[x.EmployeeId];
				yield return new Dictionary<string, object?>
				{
					["__employeeId"] = e.Id,
					["__assignmentId"] = x.Id,
					["cycle"] = cycleNames.GetValueOrDefault(x.CycleId),
					["employeeCode"] = e.EmployeeCode,
					["employeeName"] = (e.FirstName + " " + e.LastName).Trim(),
					["department"] = e.Department,
					["status"] = x.Status.ToString(),
					["finalScore"] = x.FinalScore,
					["finalRating"] = x.FinalRating,
					["finalizedAt"] = x.FinalizedAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(x.FinalizedAt.Value, DateTimeKind.Utc)) : null
				};
			}
			yield break;
		}
		if (d.DataSource == "leave")
		{
			await foreach (var row in ReadLeaveAsync(p, staffIds, id =>
			{
				var employee = staffById[id];
				return (employee.EmployeeCode, (employee.FirstName + " " + employee.LastName).Trim(), employee.Department);
			}, ensureActive)) yield return row;
			yield break;
		}

		var metadata = HrReportingCatalogue.Datasets().Single(x => x.Id == d.DataSource);
		var count = 0;
		var departmentsByCode = staff.ToDictionary(x => x.EmployeeCode, x => x.Department);
		var idsByCode = staff.ToDictionary(x => x.EmployeeCode, x => x.Id);
		var request = new HrReportRequestDto
		{
			ReportType = d.DataSource,
			DataSource = d.DataSource,
			PageSize = 200,
			Filters = new() { EmployeeIds = staffIds.ToList(), FromDate = p.FromDate, ToDate = p.ToDate, Month = p.Month, IncludeDrafts = p.IncludeDrafts, TimeZone = p.TimeZone }
		};
		for (var page = 1; ; page++)
		{
			if (ensureActive != null && page % 10 == 1) await ensureActive();
			request.Page = page;
			var batch = await Service<HrReportRowSourceReader>().BuildRowsResultAsync(d.DataSource, request, scope, false);
			warnings.AddRange(batch.Warnings);
			if (batch.TotalCount > HrReportingEngine.MaximumPopulation || !batch.IsDatabaseBacked) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
			foreach (var row in batch.Rows)
			{
				var typed = metadata.Fields.ToDictionary(f => f.Id, f => HrReportingEngine.Parse(row.GetValueOrDefault(f.Id), f.Type));
				if (row.TryGetValue("__components", out var components) && components != null) typed["__components"] = JsonSerializer.Deserialize<List<HrReportingSavedComponent>>(components, HrReportingEngine.Json)!;
				if (d.DataSource.StartsWith("payroll_", StringComparison.Ordinal) && typed.GetValueOrDefault("status") is "Preview") typed["status"] = "Draft";
				if (row.TryGetValue("employeeCode", out var code) && code != null && idsByCode.TryGetValue(code, out var employeeId)) { typed["department"] = departmentsByCode.GetValueOrDefault(code); typed["__employeeId"] = employeeId; }
				if (row.TryGetValue("__employeeId", out var savedId) && Guid.TryParse(savedId, out var id) && staffById.TryGetValue(id, out var employee)) { typed["__employeeId"] = id; typed["department"] = employee.Department; }
				if (typed.TryGetValue("bankAccount", out var account) && account is string bank) typed["bankAccount"] = bank.Length > 4 ? new string('*', bank.Length - 4) + bank[^4..] : "****";
				count++;
				yield return typed;
			}
			if (count >= batch.TotalCount) break;
			if (batch.Rows.Count == 0) throw HrReportingEngine.Invalid("Incomplete source page. Retry the report.");
		}
	}
	private static bool InRange(object? value, HrReportParametersDto p) => value is DateOnly date && date >= p.FromDate && date <= p.ToDate;
}
