using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Charges;

namespace ShikshaMitra.EntityFrameworkCore.Finance.Fees.Charges;

internal static class ChargeColumnFilterQuery
{
    private sealed class Row
    {
        public ChargeRequest Request { get; set; } = null!;
        public int StudentCount { get; set; }
    }

    private static readonly IReadOnlyDictionary<string, LambdaExpression> Fields = new Dictionary<string, LambdaExpression>
    {
        ["chargeName"] = (Expression<Func<Row, string>>)(r => r.Request.ChargeName),
        ["description"] = (Expression<Func<Row, string>>)(r => r.Request.PurposeDescription),
        ["amount"] = (Expression<Func<Row, decimal>>)(r => r.Request.Amount),
        ["studentCount"] = (Expression<Func<Row, int>>)(r => r.StudentCount),
        ["dueDate"] = (Expression<Func<Row, DateTimeOffset>>)(r => r.Request.DueDate!.Value)
    };

    private static readonly IReadOnlyDictionary<string, LambdaExpression> CategoryFields =
        new Dictionary<string, LambdaExpression>
        {
            ["categoryName"] = (Expression<Func<ChargeCategory, string>>)(category => category.StudentChargeDisplayName)
        };

    public static async Task<IQueryable<ChargeRequest>> ApplyAsync(IQueryable<ChargeRequest> requests,
        IQueryable<Charge> visibleLines, IQueryable<ChargeCategory> categories,
        IReadOnlyCollection<ChargeColumnFilter> filters, CancellationToken cancellationToken)
    {
        requests = requests.Where(request => request.SchoolDueDate == null);
        if (filters.Any(filter => filter.Column == "dueDate"))
            requests = requests.Where(request => request.DueDate.HasValue);
        var categoryFilters = filters.Where(filter => filter.Column == "categoryName").ToArray();
        if (categoryFilters.Length > 0)
        {
            // Presentation names live in ExtraProperties. Resolve only referenced category rows before paging requests.
            var referenced = await categories
                .Where(category => requests.Any(request => request.ChargeCategoryId == category.Id))
                .ToListAsync(cancellationToken);
            var matchingIds = ChargeColumnFilter.Apply(referenced.AsQueryable(), categoryFilters, CategoryFields)
                .Select(category => category.Id).ToArray();
            requests = requests.Where(request => Enumerable.Contains(matchingIds, request.ChargeCategoryId));
        }

        var requestFilters = filters.Where(filter => filter.Column is not "categoryName" and not "workflowStatus").ToArray();
        if (requestFilters.Length == 0) return requests;
        var rows = requests.Select(request => new Row
        {
            Request = request,
            StudentCount = visibleLines.Count(c => c.ChargeRequestId == request.Id)
        });
        return ChargeColumnFilter.Apply(rows, requestFilters, Fields).Select(row => row.Request);
    }
}
