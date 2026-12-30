using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using ShikshaMitra.Students;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;

namespace ShikshaMitra.Finance.Fees.FeeRefund;

internal static class FeeRefundColumnFilterQuery
{
    private sealed class Row
    {
        public FeeRefundRequest Request { get; set; } = null!;
        public string Name { get; set; } = "";
        public string GrNo { get; set; } = "";
        public string RollNo { get; set; } = "";
        public string ClassDivision { get; set; } = "";
        public decimal Amount { get; set; }
        public DateTime RequestedAt { get; set; }
    }

    private sealed class HistoricalClassDivision
    {
        public Guid StudentId { get; set; }
        public Guid AcademicYearId { get; set; }
        public string Name { get; set; } = "";
    }

    public static IQueryable<FeeRefundRequest> Apply(IQueryable<FeeRefundRequest> requests,
        IQueryable<Student> students, IReadOnlyCollection<FeeRefundColumnFilter> filters,
        IQueryable<FeePaymentReceipt>? receipts = null,
        IQueryable<StudentEnrollment>? enrollments = null,
        IQueryable<Standard>? standards = null,
        IQueryable<Division>? divisions = null)
    {
        if (filters.Count == 0) return requests;
        IQueryable<HistoricalClassDivision>? historical = null;
        if (enrollments != null && standards != null && divisions != null &&
            filters.Any(filter => filter.Column == "classDivision"))
            historical = from enrollment in enrollments
                         join standard in standards on enrollment.StandardId equals (Guid?)standard.Id
                         join division in divisions on enrollment.DivisionId equals (Guid?)division.Id into divisionMatches
                         from division in divisionMatches.DefaultIfEmpty()
                         where standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == enrollment.AcademicYearId
                         select new HistoricalClassDivision
                         {
                             StudentId = enrollment.StudentId,
                             AcademicYearId = enrollment.AcademicYearId,
                             Name = standard.Name + " / " + (division.Name ?? "—")
                         };
        var useCurrentPlacementOnly = historical is null;
        var rows = from request in requests
                   join student in students on request.StudentId equals student.Id into matches
                   from student in matches.DefaultIfEmpty()
                   let grNumber = student == null ? null : student.GrNumber != null && student.GrNumber != ""
                       ? student.GrNumber : student.GrNo.HasValue ? student.GrNo.Value.ToString() : null
                   select new Row
                   {
                       Request = request,
                       Name = student == null ? request.StudentId.ToString()! :
                           (student.FirstName + " " +
                           (student.MiddleName == null || student.MiddleName == "" ? "" : student.MiddleName + " ") +
                           student.LastName).Trim(),
                       GrNo = grNumber ?? "",
                       RollNo = enrollments == null ? (student != null && student.RollNo.HasValue ? student.RollNo.Value.ToString() : "") :
                           (enrollments.Where(e => e.StudentId == request.StudentId && e.AcademicYearId == request.AcademicYearId)
                               .OrderByDescending(e => e.IsActive).ThenByDescending(e => e.CreationTime).ThenByDescending(e => e.Id)
                               .Select(e => e.RollNumber).FirstOrDefault() ??
                               (student != null && student.AcademicYearId == request.AcademicYearId ? student.RollNo : null)).ToString() ?? "",
                       ClassDivision = useCurrentPlacementOnly || (student != null && student.AcademicYearId == request.AcademicYearId)
                           ? (student == null || student.Standard == null ? "—" : student.Standard.Name) +
                             " / " + (student == null || student.Division == null ? "—" : student.Division.Name)
                           : historical!.Where(p => p.StudentId == request.StudentId && p.AcademicYearId == request.AcademicYearId)
                               .Select(p => p.Name).FirstOrDefault() ?? "— / —",
                       Amount = !request.RefundPolicyVersionId.HasValue && !request.ConcessionRequestId.HasValue
                           ? request.TotalAmount : request.ApprovedAmount != 0 ? request.ApprovedAmount : request.CalculatedAmount,
                       RequestedAt = request.SubmittedAt.HasValue ? request.SubmittedAt.Value.UtcDateTime : request.CreationTime
                   };
        foreach (var group in filters.GroupBy(f => f.Column))
        {
            var row = Expression.Parameter(typeof(Row), "row");
            Expression? alternatives = null;
            foreach (var filter in group)
            {
                var predicate = Build(filter, receipts);
                var body = new ReplaceParameter(predicate.Parameters[0], row).Visit(predicate.Body)!;
                alternatives = alternatives == null ? body : Expression.OrElse(alternatives, body);
            }
            rows = rows.Where(Expression.Lambda<Func<Row, bool>>(alternatives!, row));
        }
        return rows.Select(row => row.Request);
    }

    private static Expression<Func<Row, bool>> Build(FeeRefundColumnFilter filter, IQueryable<FeePaymentReceipt>? receipts)
    {
        if (filter.Column == "_receiptNumber" && receipts != null)
        {
            var number = filter.Value.GetString()!.ToLowerInvariant();
            return filter.Type switch
            {
                "equals" => row => (row.Request.OriginalReceiptNumber ?? "").ToLower() == number || receipts.Any(receipt =>
                    receipt.ReceiptNumber.ToLower() == number && row.Request.Lines.Any(line => line.SourceReceiptId == receipt.Id)),
                "startsWith" => row => (row.Request.OriginalReceiptNumber ?? "").ToLower().StartsWith(number) || receipts.Any(receipt =>
                    receipt.ReceiptNumber.ToLower().StartsWith(number) && row.Request.Lines.Any(line => line.SourceReceiptId == receipt.Id)),
                "endsWith" => row => (row.Request.OriginalReceiptNumber ?? "").ToLower().EndsWith(number) || receipts.Any(receipt =>
                    receipt.ReceiptNumber.ToLower().EndsWith(number) && row.Request.Lines.Any(line => line.SourceReceiptId == receipt.Id)),
                _ => row => (row.Request.OriginalReceiptNumber ?? "").ToLower().Contains(number) || receipts.Any(receipt =>
                    receipt.ReceiptNumber.ToLower().Contains(number) && row.Request.Lines.Any(line => line.SourceReceiptId == receipt.Id))
            };
        }
        if (filter.Column == "status")
        {
            var status = (FeeRefundStatus)int.Parse(filter.Value.ToString(), CultureInfo.InvariantCulture);
            return row => row.Request.Status == status;
        }
        if (filter.Column == "refundAmount")
        {
            var amount = decimal.Parse(filter.Value.ToString(), CultureInfo.InvariantCulture);
            return filter.Type switch
            {
                "greaterThan" => row => row.Amount > amount,
                "lessThan" => row => row.Amount < amount,
                _ => row => row.Amount == amount
            };
        }
        if (filter.Column == "requestDate")
        {
            var start = DateTimeOffset.Parse(filter.Value.ToString(), CultureInfo.InvariantCulture);
            start = new DateTimeOffset(start.Date, start.Offset);
            var from = start.UtcDateTime;
            var end = start.AddDays(1).UtcDateTime;
            return filter.Type switch
            {
                "after" => row => row.RequestedAt >= from,
                "before" => row => row.RequestedAt < end,
                _ => row => row.RequestedAt >= from && row.RequestedAt < end
            };
        }
        Expression<Func<Row, string>> field = filter.Column switch
        {
            "_voucherNumber" => row => row.Request.VoucherNumber,
            "name" => row => row.Name + (row.GrNo == "" ? "" : " (" + row.GrNo + ")"),
            "studentNameOnly" => row => row.Name,
            "grNo" => row => row.GrNo,
            "rollNo" => row => row.RollNo,
            "classDivision" => row => row.ClassDivision,
            "_receiptNumber" => row => row.Request.OriginalReceiptNumber ?? "",
            "refundMethod" => row => row.Request.RefundMethod ?? "",
            _ => throw new ArgumentException("Unsupported refund filter column.")
        };
        var value = filter.Value.GetString()!.ToLowerInvariant();
        var lowered = Expression.Call(field.Body, nameof(string.ToLower), Type.EmptyTypes);
        var body = filter.Type == "equals"
            ? (Expression)Expression.Equal(lowered, Expression.Constant(value))
            : Expression.Call(lowered, filter.Type switch
            {
                "startsWith" => nameof(string.StartsWith),
                "endsWith" => nameof(string.EndsWith),
                _ => nameof(string.Contains)
            }, Type.EmptyTypes, Expression.Constant(value));
        return Expression.Lambda<Func<Row, bool>>(body, field.Parameters);
    }

    private sealed class ReplaceParameter(ParameterExpression source, ParameterExpression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == source ? target : node;
    }
}
