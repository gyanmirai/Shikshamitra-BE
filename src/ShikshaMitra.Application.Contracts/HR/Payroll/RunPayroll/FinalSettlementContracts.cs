using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public interface IEmployeeFinalSettlementAppService : IApplicationService
{
	Task<FinalSettlementDto> GetAsync(Guid employeeId);
	Task<FinalSettlementDto> SaveAsync(Guid employeeId, SaveFinalSettlementRequest input);
	Task<FinalSettlementDto> WithdrawAsync(Guid employeeId, string concurrencyStamp);
}

public class SaveFinalSettlementRequest
{
	/// <summary>The stamp of the settlement being changed. Empty for a new one.</summary>
	public string? ConcurrencyStamp { get; set; }
	public decimal LeaveDays { get; set; }
	public Guid? LeaveComponentId { get; set; }
	public FinalSettlementNotice Notice { get; set; }
	public decimal NoticeDays { get; set; }
	public Guid? NoticeComponentId { get; set; }
	public List<FinalSettlementLineDto> Lines { get; set; } = [];
}

public class FinalSettlementLineDto
{
	public string Name { get; set; } = string.Empty;
	public decimal Amount { get; set; }
	public bool IsEarning { get; set; }
	public string Reason { get; set; } = string.Empty;
	public Guid? EarningComponentId { get; set; }
}

public class SaveFinalSettlementRequestValidator : AbstractValidator<SaveFinalSettlementRequest>
{
	public SaveFinalSettlementRequestValidator()
	{
		RuleFor(x => x.LeaveDays).InclusiveBetween(0m, 366m).PrecisionScale(5, 2, true);
		RuleFor(x => x.Notice).IsInEnum();
		RuleFor(x => x.NoticeDays).InclusiveBetween(0m, 366m).PrecisionScale(5, 2, true);
		RuleFor(x => x.NoticeDays).GreaterThan(0m).When(x => x.Notice != FinalSettlementNotice.None);
		RuleFor(x => x.Lines).NotNull().Must(x => x == null || x.Count <= 10).WithMessage("Add up to 10 other amounts.");
		RuleForEach(x => x.Lines).NotNull().ChildRules(line =>
		{
			line.RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
			line.RuleFor(x => x.Reason).NotEmpty().MaximumLength(512);
			line.RuleFor(x => x.Amount).GreaterThan(0m).LessThan(100_000_000m).PrecisionScale(10, 2, true);
		});
	}
}

public class FinalSettlementDto
{
	public DateOnly LastDay { get; set; }

	/// <summary>The payroll month that pays, or will pay, the dues. Empty when no later month is open.</summary>
	public string? PayMonth { get; set; }

	/// <summary>The exit month was already locked, so a later payroll pays the dues.</summary>
	public bool PaidAfterExitMonth { get; set; }
	public decimal? DailyRate { get; set; }
	public decimal LeaveDaysAvailable { get; set; }
	public decimal SuggestedLeaveDays { get; set; }
	public decimal PendingLeaveDays { get; set; }
	public bool LeaveYearClosed { get; set; }
	public int? AgreedNoticeDays { get; set; }
	public DateOnly? NoticeGivenOn { get; set; }
	public int? NoticeDaysShort { get; set; }
	public FinalSettlementRecordDto? Current { get; set; }

	/// <summary>Net pay and lock blockers of the payroll row that carries the current settlement.</summary>
	public FinalSettlementPayrollDto? Payroll { get; set; }

	/// <summary>Settlements whose payroll month is locked.</summary>
	public List<FinalSettlementRecordDto> Locked { get; set; } = [];
}

public class FinalSettlementRecordDto
{
	public Guid Id { get; set; }
	public DateOnly LastDay { get; set; }
	public string PayMonth { get; set; } = string.Empty;
	public decimal LeaveDays { get; set; }
	public decimal LeaveAmount { get; set; }
	public Guid? LeaveComponentId { get; set; }
	public FinalSettlementNotice Notice { get; set; }
	public decimal NoticeDays { get; set; }
	public decimal NoticeAmount { get; set; }
	public Guid? NoticeComponentId { get; set; }
	public List<FinalSettlementLineDto> Lines { get; set; } = [];

	/// <summary>Amounts due to the person less amounts recovered from them.</summary>
	public decimal Total { get; set; }
	public string ConcurrencyStamp { get; set; } = string.Empty;
}

public class FinalSettlementPayrollDto
{
	public decimal NetPay { get; set; }
	public List<string> BlockingIssues { get; set; } = [];
}
