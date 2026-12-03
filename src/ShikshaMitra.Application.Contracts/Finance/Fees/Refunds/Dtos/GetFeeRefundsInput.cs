using System;
using ShikshaMitra.Finance.Common;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Finance.Fees.FeeRefund.Dtos;

public class GetFeeRefundsInput : PagedAndSortedResultRequestDto, IFinanceClassDivisionFilter
{
    public bool AwaitingMyReview { get; set; }
    public Guid? AcademicYearId { get; set; }
    public Guid? StudentId { get; set; }
    public Guid? BoardId { get; set; }
    public Guid? FinanceFeeAccountId { get; set; }
    /// <summary>Intersects the authorized result before counting and pagination; never grants source access.</summary>
    public Guid? FinanceExternalSourceLinkId { get; set; }

    public Guid? AcademicMediumId { get; set; }

    public FeeRefundStatus? Status { get; set; }
    public bool LegacyHistory { get; set; }
    public int? WorkflowVersion { get; set; }

    public string? Search { get; set; }

    /// <summary>JSON column filters applied before counting and pagination.</summary>
    public string? Filters { get; set; }

    public Guid? StandardId { get; set; }

    public Guid? DivisionId { get; set; }
}
