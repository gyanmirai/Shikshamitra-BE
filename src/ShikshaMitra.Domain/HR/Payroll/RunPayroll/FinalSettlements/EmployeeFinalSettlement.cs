using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Another amount due to or from a leaver, entered with a reason.</summary>
public sealed record FinalSettlementLine(string Name, decimal Amount, bool IsEarning, string Reason, Guid? EarningComponentId = null);

/// <summary>One month's full gross and the payroll policy's day count, which price leave and notice days.</summary>
public sealed record PayrollDayPrice(decimal MonthlyGross, decimal BasisDays)
{
	public decimal DailyRate => Price(1m);

	public decimal Price(decimal days) => Math.Round(MonthlyGross / BasisDays * days, 2, MidpointRounding.AwayFromZero);
}

public sealed record FinalSettlementTerms(decimal LeaveDays, Guid? LeaveComponentId, FinalSettlementNotice Notice,
	decimal NoticeDays, Guid? NoticeComponentId, IReadOnlyList<FinalSettlementLine> Lines);

/// <summary>The dues added to a leaver's last payroll. It can change until that payroll is locked.</summary>
public class EmployeeFinalSettlement : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public const int MaxLines = 10;

	public Guid? TenantId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public DateOnly LastDay { get; private set; }

	/// <summary>The payroll month that pays the settlement, as yyyy-MM.</summary>
	public string PayMonth { get; private set; } = string.Empty;

	/// <summary>The leave year the paid days came from, so they are not paid again.</summary>
	public Guid? AcademicYearId { get; private set; }
	public decimal? MonthlyGross { get; private set; }
	public decimal? BasisDays { get; private set; }
	public decimal LeaveDays { get; private set; }
	public decimal LeaveAmount { get; private set; }
	public Guid? LeaveComponentId { get; private set; }
	public FinalSettlementNotice Notice { get; private set; }
	public decimal NoticeDays { get; private set; }
	public decimal NoticeAmount { get; private set; }
	public Guid? NoticeComponentId { get; private set; }
	public string LinesJson { get; private set; } = "[]";
	public bool IsWithdrawn { get; private set; }

	private EmployeeFinalSettlement() { }

	public EmployeeFinalSettlement(Guid id, Guid? tenantId, Guid employeeId, DateOnly lastDay, string payMonth) : base(id)
	{
		TenantId = tenantId;
		EmployeeId = employeeId;
		LastDay = lastDay;
		PayMonth = payMonth;
	}

	public IReadOnlyList<FinalSettlementLine> GetLines() => JsonSerializer.Deserialize<List<FinalSettlementLine>>(LinesJson)!;

	public void Update(FinalSettlementTerms terms, Guid? academicYearId, PayrollDayPrice? price)
	{
		var noticeDays = terms.Notice == FinalSettlementNotice.None ? 0m : terms.NoticeDays;
		if (terms.LeaveDays < 0m || noticeDays < 0m || terms.Lines.Count > MaxLines || terms.Lines.Any(x =>
			x.Amount <= 0m || string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(x.Reason)))
			throw new BusinessException(HRErrorCodes.FinalSettlementLineInvalid);
		if (terms.LeaveDays == 0m && noticeDays == 0m && terms.Lines.Count == 0)
			throw new BusinessException(HRErrorCodes.FinalSettlementEmpty);
		if (terms.LeaveDays + noticeDays > 0m && price == null)
			throw new BusinessException(HRErrorCodes.FinalSettlementRateUnavailable);

		AcademicYearId = academicYearId;
		MonthlyGross = price?.MonthlyGross;
		BasisDays = price?.BasisDays;
		LeaveDays = terms.LeaveDays;
		LeaveAmount = LeaveDays == 0m ? 0m : price!.Price(LeaveDays);
		LeaveComponentId = LeaveDays == 0m ? null : terms.LeaveComponentId;
		NoticeDays = noticeDays;
		Notice = noticeDays == 0m ? FinalSettlementNotice.None : terms.Notice;
		NoticeAmount = noticeDays == 0m ? 0m : price!.Price(noticeDays);
		NoticeComponentId = Notice == FinalSettlementNotice.PayInLieu ? terms.NoticeComponentId : null;
		LinesJson = JsonSerializer.Serialize(terms.Lines.Select(x => x with
		{
			Name = x.Name.Trim(), Reason = x.Reason.Trim(), EarningComponentId = x.IsEarning ? x.EarningComponentId : null
		}));
	}

	public void Withdraw() => IsWithdrawn = true;

	/// <summary>Every amount to post, in payslip order.</summary>
	public IEnumerable<FinalSettlementLine> GetPostings()
	{
		if (LeaveAmount > 0m)
			yield return new("Leave Encashment", LeaveAmount, true, FormattableString.Invariant($"Final settlement: {LeaveDays:0.##} unused leave days"), LeaveComponentId);
		if (NoticeAmount > 0m)
			yield return Notice == FinalSettlementNotice.PayInLieu
				? new("Notice Pay", NoticeAmount, true, FormattableString.Invariant($"Final settlement: pay for {NoticeDays:0.##} notice days"), NoticeComponentId)
				: new("Notice Period Recovery", NoticeAmount, false, FormattableString.Invariant($"Final settlement: {NoticeDays:0.##} notice days not worked"));
		foreach (var line in GetLines()) yield return line;
	}
}
