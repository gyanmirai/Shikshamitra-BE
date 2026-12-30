using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

public static class SalaryPaymentLimits
{
	public const int MaxSelection = 1000;
}

/// <summary>Why an unpaid payslip cannot be placed on the bank sheet.</summary>
public static class SalaryBankSheetIssues
{
	public const string ExceptionPending = "EXCEPTION_PENDING";
	public const string CorrectionPending = "CORRECTION_PENDING";
	public const string NothingToPay = "NOTHING_TO_PAY";
	public const string BankDetailsMissing = "BANK_DETAILS_MISSING";
	public const string AccountHolderMissing = "ACCOUNT_HOLDER_MISSING";
	public const string AccountNumberInvalid = "ACCOUNT_NUMBER_INVALID";
	public const string IfscInvalid = "IFSC_INVALID";
}

public static class SalaryPaymentOutcomes
{
	public const string ExceptionPending = "EXCEPTION_PENDING";
	public const string Recorded = "RECORDED";
	public const string AlreadyPaid = "ALREADY_PAID";
	public const string OwnPayslip = "OWN_PAYSLIP";
	public const string CorrectionPending = "CORRECTION_PENDING";
	public const string Changed = "CHANGED";
	public const string NotAvailable = "NOT_AVAILABLE";
}

/// <summary>One issued payslip. The account number is always masked here.</summary>
public record SalaryPaymentRowDto(Guid DocumentId, Guid EmployeeId, string EmployeeName, string? EmployeeCode,
	decimal NetPay, bool IsPaid, DateTimeOffset? PaidAt, string? PaymentReference,
	string? BankName, string? MaskedAccountNumber, string? IfscCode)
{
	public string? SheetIssue { get; init; }
	public bool CorrectionPending { get; init; }
	public bool IsOwnPayslip { get; init; }
	public bool BankDetailsChanged { get; init; }
	public string? BankRevision { get; init; }
	public bool CanOpenException { get; init; }
	public SalaryPaymentExceptionDto? PaymentException { get; init; }
}

public record SalaryPaymentMonthDto(string MonthYear, List<SalaryPaymentRowDto> Items,
	int TotalCount, SalaryPaymentSummaryDto Summary);

public record SalaryPaymentSummaryDto(int Unpaid, int Paid, int Review,
	decimal UnpaidNetPay, decimal PaidNetPay, decimal ReviewNetPay);

public record SalaryPaymentSelectionDto(string MonthYear, int TotalCount, List<SalaryPaymentRowDto> Items);

public class SalaryPaymentCriteria
{
	[DisableAuditing, StringLength(100)] public string? Search { get; set; }
	[DisableAuditing, Required, MaxLength(40)] public List<SalaryPaymentFilter> Filters { get; set; } = [];
}

public sealed class SalaryPaymentQueryDto : SalaryPaymentCriteria
{
	[Required, RegularExpression("all|unpaid|paid|review")] public string Status { get; set; } = "all";
	[Range(0, int.MaxValue)] public int SkipCount { get; set; }
	[Range(1, 100)] public int MaxResultCount { get; set; } = 25;
	[StringLength(64)] public string? Sorting { get; set; }
}

public sealed class SalaryPaymentSelectionInput : SalaryPaymentCriteria
{
	[Required, StringLength(7)] public string MonthYear { get; set; } = string.Empty;
	[MinLength(1), MaxLength(SalaryPaymentLimits.MaxSelection)] public List<Guid>? DocumentIds { get; set; }
}

public sealed class SalaryPaymentFilter
{
	[Required, StringLength(32)] public string Column { get; set; } = string.Empty;
	[Required, StringLength(20)] public string Type { get; set; } = string.Empty;
	[Required, StringLength(200)] public string Value { get; set; } = string.Empty;
	[StringLength(40)] public string? Maximum { get; set; }
}

public class CreateSalaryBankSheetDto
{
	[DisableAuditing] public Dictionary<Guid, string> BankRevisions { get; set; } = [];
	public bool ConfirmChangedDetails { get; set; }
	[Required, StringLength(7)] public string MonthYear { get; set; } = string.Empty;
	[Required, MinLength(1), MaxLength(SalaryPaymentLimits.MaxSelection)] public List<Guid> DocumentIds { get; set; } = [];
}

public class RecordSalaryPaymentsDto
{
	[Required, StringLength(7)] public string MonthYear { get; set; } = string.Empty;
	[Required, MinLength(1), MaxLength(SalaryPaymentLimits.MaxSelection)] public List<Guid> DocumentIds { get; set; } = [];
	public Guid IdempotencyKey { get; set; }
	public DateTimeOffset PaidAt { get; set; }
	[Required, StringLength(200), DisableAuditing] public string Reference { get; set; } = string.Empty;
}

public class RecordSalaryPaymentsDtoValidator : AbstractValidator<RecordSalaryPaymentsDto>
{
	public RecordSalaryPaymentsDtoValidator()
	{
		RuleFor(x => x.IdempotencyKey).NotEmpty().WithMessage("A request key is required.");
		RuleFor(x => x.PaidAt).NotEmpty().WithMessage("Enter the payment date.");
	}
}

public record SalaryPaymentResultDto(Guid DocumentId, string? EmployeeName, string Outcome);

public record RecordSalaryPaymentsResultDto(List<SalaryPaymentResultDto> Items);

/// <summary>Prepares bank sheets and records payments made elsewhere. Nothing here moves money.</summary>
public interface ISalaryPaymentAppService : IApplicationService
{
	Task<SalaryPaymentMonthDto> GetMonthAsync(string monthYear, SalaryPaymentQueryDto? input = null);
	Task<SalaryPaymentSelectionDto> GetSelectionAsync(SalaryPaymentSelectionInput input);
	Task<byte[]> CreateBankSheetAsync(CreateSalaryBankSheetDto input);
	Task<RecordSalaryPaymentsResultDto> RecordAsync(RecordSalaryPaymentsDto input);
	Task<SalaryPaymentExceptionDto> OpenExceptionAsync(OpenSalaryPaymentExceptionDto input);
	Task<SalaryPaymentExceptionDto> ResolveExceptionAsync(Guid id, ResolveSalaryPaymentExceptionDto input);
}
