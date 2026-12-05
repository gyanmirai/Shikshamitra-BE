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
        DateOnly? to = null, CancellationToken cancellationToken = default, FinanceDashboardFilter? filter = null, bool roleView = false);
    Task<FinanceDashboardActivityDto> GetActivityAsync(Guid academicYearId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default, FinanceDashboardFilter? filter = null, bool roleView = false);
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
}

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
}

public record FinanceDashboardDayDto(DateOnly Date, decimal Amount);

public record FinanceDashboardPaymentMethodDto(PaymentMethodEnum Method, decimal Amount);
