using System;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalAppService
{
	private static AppraisalStatus ParseStatus(string value) =>
		Enum.TryParse<AppraisalStatus>(value, out var status) && Enum.IsDefined(status) && status.ToString() == value
			? status : throw new BusinessException(AppraisalErrors.InvalidInput);

	private static IQueryable<ReviewRow> FilterReviews(IQueryable<ReviewRow> query, AppraisalColumnFilter filter)
	{
		if (filter.Column == "status" && filter.Type == "equals")
		{
			var status = ParseStatus(filter.Value);
			return query.Where(x => x.Review.Status == status);
		}
		if (filter.Column == "endsOn" && DateOnly.TryParseExact(filter.Value, "dd-MM-yyyy",
			CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
			return filter.Type switch
			{
				"equals" => query.Where(x => x.Cycle.EndsOn == date),
				"before" => query.Where(x => x.Cycle.EndsOn < date),
				"after" => query.Where(x => x.Cycle.EndsOn > date),
				_ => throw new BusinessException(AppraisalErrors.InvalidInput)
			};

		if (filter.Column is not ("employeeName" or "reviewerName" or "cycleName"))
			throw new BusinessException(AppraisalErrors.InvalidInput);
		var term = filter.Value.Trim().ToUpperInvariant();
		var values = query.Select(x => new
		{
			Row = x,
			Text = (filter.Column == "employeeName" ? x.EmployeeName :
				filter.Column == "reviewerName" ? x.ReviewerName : x.Cycle.Name).Trim().ToUpper()
		});
		return (filter.Type switch
		{
			"contains" => values.Where(x => x.Text.Contains(term)),
			"equals" => values.Where(x => x.Text == term),
			"startsWith" => values.Where(x => x.Text.StartsWith(term)),
			"endsWith" => values.Where(x => x.Text.EndsWith(term)),
			_ => throw new BusinessException(AppraisalErrors.InvalidInput)
		}).Select(x => x.Row);
	}

	private static IOrderedQueryable<ReviewRow> SortReviews(IQueryable<ReviewRow> query, AppraisalReviewListInput input)
	{
		IOrderedQueryable<ReviewRow> Order<T>(Expression<Func<ReviewRow, T>> key) =>
			input.Descending ? query.OrderByDescending(key) : query.OrderBy(key);

		return input.SortBy switch
		{
			null => query.OrderByDescending(x => x.Cycle.StartsOn).ThenBy(x => x.Cycle.Id).ThenBy(x => x.EmployeeName),
			"employeeName" => Order(x => x.EmployeeName.ToUpper()),
			"cycleName" => Order(x => x.Cycle.Name.ToUpper()),
			"reviewerName" => Order(x => x.ReviewerName.ToUpper()),
			"endsOn" => Order(x => x.Cycle.EndsOn),
			"status" => Order(x => x.Review.Status == AppraisalStatus.Acknowledged ? 0 :
				x.Review.Status == AppraisalStatus.AwaitingApproval ? 1 :
				x.Review.Status == AppraisalStatus.AwaitingPublication ? 2 :
				x.Review.Status == AppraisalStatus.AwaitingReflection ? 3 :
				x.Review.Status == AppraisalStatus.AwaitingReview ? 4 :
				x.Review.Status == AppraisalStatus.Disputed ? 5 :
				x.Review.Status == AppraisalStatus.Published ? 6 : 7),
			_ => throw new BusinessException(AppraisalErrors.InvalidInput)
		};
	}
}
