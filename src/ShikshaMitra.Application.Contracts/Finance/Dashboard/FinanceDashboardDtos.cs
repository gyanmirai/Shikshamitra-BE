using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Collections;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Finance.Dashboard;

public interface IFinanceDashboardAppService : IApplicationService
{
    Task<FinanceDashboardOverviewDto> GetOverviewAsync(Guid academicYearId, DateOnly? from = null,
        DateOnly? to = null, CancellationToken cancellationToken = default, FinanceDashboardFilter? filter = null, bool roleView = false, bool includeDetails = false);
    Task<FinanceDashboardActivityDto> GetActivityAsync(Guid academicYearId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default, FinanceDashboardFilter? filter = null, bool roleView = false);
    Task<IReadOnlyList<FinanceDashboardWorkDto>> GetChecklistAsync(Guid academicYearId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default);
}

public sealed record FinanceDashboardFilter(Guid? BoardId, Guid? MediumId, Guid? ClassId, Guid? DivisionId)
{
    public bool HasSelection => BoardId.HasValue || MediumId.HasValue || ClassId.HasValue || DivisionId.HasValue;
}

public record FinanceDashboardOverviewDto(FinanceDashboardBalancesDto? Balances,
    IReadOnlyList<FinanceDashboardWorkDto> Work, FinanceDashboardWorkDto? RefundsAwaitingPayment)
{
    public IReadOnlyList<FinanceDashboardWorkDto> ReviewWork { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FinanceDashboardAcademicClassDto>? AcademicClasses { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FinanceDashboardAcademicDivisionDto>? AcademicDivisions { get; init; }
}

public record FinanceDashboardBalancesDto(decimal Outstanding, decimal Overdue, int StudentsWithOverdueFees,
    IReadOnlyList<FinanceDashboardClassDto> Classes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FinanceDashboardAgingBucketDto>? OverdueAging { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FinanceDashboardFeeDetailsDto? Details { get; init; }
}

public record FinanceDashboardFeeGroupDto(Guid? ClassId, Guid? BoardId, Guid? MediumId,
    string Name, string? BoardMedium, decimal Assigned, decimal Collected, decimal Outstanding, decimal Overdue);

public record FinanceDashboardFeeDetailsDto(decimal Assigned, decimal Collected,
    IReadOnlyList<FinanceDashboardFeeGroupDto> Classes, IReadOnlyList<FinanceDashboardFeeGroupDto> FeeHeads,
    decimal? ConcessionsApplied, decimal? AdjustmentsApplied, decimal? ChargesPosted, decimal? WaiversApplied,
    decimal? PendingConcessions = null, decimal? PendingAdjustments = null, decimal? PendingCharges = null,
    decimal? PendingWaivers = null,
    IReadOnlyList<FinanceDashboardFeeGroupDto>? Months = null);

public sealed record FinanceDashboardAgingBucketDto(int MinimumDaysOverdue, int? MaximumDaysOverdue,
    decimal Outstanding);

public record FinanceDashboardClassDto(Guid? ClassId, string ClassName, Guid? BoardId, Guid? MediumId,
    string? BoardMedium, decimal Outstanding, decimal Overdue, int StudentsWithOverdueFees, decimal? SeparateCharges);

public sealed record FinanceDashboardAcademicClassDto(Guid ClassId, string ClassName, Guid BoardId,
    Guid MediumId, string BoardMedium, string BoardName, string MediumName);

public sealed record FinanceDashboardAcademicDivisionDto(Guid DivisionId, Guid ClassId, string Name);

public record FinanceDashboardWorkDto(string Kind, int Count, decimal? Amount = null);

public record FinanceDashboardActivityDto(decimal? ConfirmedFees, int? ReceiptCount,
    IReadOnlyList<FinanceDashboardDayDto> Days, decimal? ConfirmedIncome, decimal? ConfirmedExpenses,
    int? AccountEntryCount, string? CollectionsUnavailable,
    IReadOnlyList<FinanceDashboardPaymentMethodDto> PaymentMethods)
{
    public decimal? NetMovement => ConfirmedIncome - ConfirmedExpenses;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PaidRefunds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? YearWideAccounts { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PendingVerificationCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PendingVerificationAmount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FinanceDashboardAccountMonthDto>? AccountMonths { get; init; }
    public IReadOnlyList<FinanceDashboardAccountCategoryDto>? AccountCategories { get; init; }
}

public record FinanceDashboardAccountMonthDto(int Year, int Month, decimal? Income, decimal? Expenses);
public record FinanceDashboardAccountCategoryDto(string Name, decimal? Income, decimal? Expenses);

public record FinanceDashboardDayDto(DateOnly Date, decimal Amount);

public record FinanceDashboardPaymentMethodDto(PaymentMethodEnum Method, decimal Amount);
