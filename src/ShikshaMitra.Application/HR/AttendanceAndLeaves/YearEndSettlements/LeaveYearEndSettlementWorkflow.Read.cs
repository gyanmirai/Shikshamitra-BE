using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public partial class LeaveYearEndSettlementWorkflow
{
	public async Task<LeaveYearEndSettlementRunDto?> GetPageAsync(LeaveYearEndSettlementPageRequest input)
	{
		var runs = await runRepository.GetQueryableAsync();
		var items = await GetSortedItemsQueryAsync(input);
		var years = await academicYearRepository.GetQueryableAsync();
		var staff = await employeeRepository.GetQueryableAsync();
		var allItems = await itemRepository.GetQueryableAsync();
		var actor = currentUser.Id;

		var page = await asyncExecuter.FirstOrDefaultAsync(runs.Where(x => x.AcademicYearId == input.AcademicYearId)
			.Select(run => new
			{
				Run = run,
				IncludesOwnPayout = actor.HasValue && allItems.Any(item =>
					item.RunId == run.Id && item.EncashedDays > 0m &&
					staff.Any(person => person.Id == item.EmployeeId && person.UserId == actor)),
				EndDate = years.Where(year => year.Id == run.AcademicYearId).Select(year => (DateTime?)year.EndDate).FirstOrDefault(),
				Items = items.Where(item => item.RunId == run.Id && item.SourceAcademicYearId == input.AcademicYearId)
					.Skip(input.SkipCount).Take(input.MaxResultCount).ToList()
			}));
		if (page == null)
		{
			return null;
		}

		var employees = await GetEmployeeLookupAsync(page.Items.Select(x => x.EmployeeId).ToHashSet());
		var token = page.Run.Status == LeaveYearEndSettlementRunStatus.Draft && page.Run.TotalItems > 0
			? CreatePageReviewToken(page.Run)
			: null;
		var result = MapRun(page.Run, page.Items, employees, token);
		if (page.Run.Status == LeaveYearEndSettlementRunStatus.Draft && page.EndDate.HasValue)
		{
			result.AwaitingYearEnd = await AwaitingYearEndAsync(page.EndDate.Value);
			result.IncludesOwnPayout = page.IncludesOwnPayout;
		}
		return result;
	}

	public async Task<List<LeaveYearEndSettlementItemDto>> GetExportAsync(
		Guid runId, LeaveYearEndSettlementRowsRequest input)
	{
		await GetRunOrThrowAsync(runId);
		var query = await GetSortedItemsQueryAsync(input);
		var items = await asyncExecuter.ToListAsync(query.Where(item => item.RunId == runId));
		var employees = await GetEmployeeLookupAsync(items.Select(x => x.EmployeeId).ToHashSet());
		return items.Select(item => MapItem(item, employees.GetValueOrDefault(item.EmployeeId))).ToList();
	}

	private async Task<IOrderedQueryable<LeaveYearEndSettlementItem>> GetSortedItemsQueryAsync(
		LeaveYearEndSettlementRowsRequest input)
	{
		var items = await itemRepository.GetQueryableAsync();
		if (input.BlockedOnly)
		{
			items = items.Where(item => item.Status == LeaveYearEndSettlementItemStatus.Blocked);
		}

		if (input.SortBy == "employeeName")
		{
			var employees = await employeeRepository.GetQueryableAsync();
			return Order(item => employees.Where(employee => employee.Id == item.EmployeeId)
				.Select(employee => employee.EmployeeName).FirstOrDefault());
		}

		return input.SortBy switch
		{
			"amount" => Order(item => item.Amount),
			"payrollMonth" => Order(item => item.PayrollMonth),
			"carriedDays" => Order(item => item.CarriedDays),
			"encashedDays" => Order(item => item.EncashedDays),
			"forfeitedDays" => Order(item => item.ForfeitedDays),
			"unusedDays" => Order(item => item.UnusedDays),
			"accruedDays" => Order(item => item.AccruedDays),
			"carryInDays" => Order(item => item.CarryInDays),
			"approvedUsedDays" => Order(item => item.ApprovedUsedDays),
			"pendingDays" => Order(item => item.PendingDays),
			"status" => Order(item => item.Status),
			_ => items.OrderBy(item => item.CreationTime).ThenBy(item => item.Id)
		};

		IOrderedQueryable<LeaveYearEndSettlementItem> Order<TKey>(Expression<Func<LeaveYearEndSettlementItem, TKey>> key) =>
			(input.Descending ? items.OrderByDescending(key) : items.OrderBy(key)).ThenBy(item => item.Id);
	}

	private static string CreatePageReviewToken(LeaveYearEndSettlementRun run) =>
		Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"settlement:{run.Id}:{run.ConcurrencyStamp}")));
}
