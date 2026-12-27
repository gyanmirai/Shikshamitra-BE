using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Reads history from the issued evidence without activating calculation or issuance.</summary>
public class PayslipCorrectionReader(
	IRepository<PayslipCorrection, Guid> corrections,
	SalarySlipAccessService access,
	PayslipCorrectionEvidence evidence,
	PayslipCorrectionApproval approval) : ITransientDependency
{
	internal async Task<List<PayslipCorrectionDto>> GetAsync(Guid documentId)
	{
		var document = await evidence.FindDocumentBasisAsync(documentId)
			?? throw new EntityNotFoundException(typeof(PayslipDocument), documentId);
		await access.EnsureEmployeeScopeAllowedAsync(document.EmployeeId);
		await evidence.ReadIssuedBasisAsync(document);
		var history = new List<PayslipCorrectionDto>();
		foreach (var correction in (await corrections.GetListAsync(x => x.SalarySlipId == document.SalarySlipId))
			.OrderByDescending(x => x.CreationTime))
			history.Add(await WithApprovalAsync(correction));
		return history;
	}

	internal async Task<PayslipCorrectionDto> WithApprovalAsync(PayslipCorrection correction) =>
		ToDto(correction) with { Approval = await approval.DescribeAsync(correction) };

	internal static PayslipCorrectionDto ToDto(PayslipCorrection value)
	{
		using var original = JsonDocument.Parse(value.OriginalSnapshotJson);
		var facts = original.RootElement;
		return new(value.Id, value.SourceDocumentId, value.Reason, value.Status, value.ConcurrencyStamp,
			value.CandidateJson == null ? null : JsonSerializer.Deserialize<RunPayrollItem>(value.CandidateJson),
			value.ReviewedBy, value.ReviewedAt, value.ResultDocumentId, value.SettlementMonth)
		{
			SourceMonth = value.SourceMonth,
			AttendanceEvidenceVersion = value.CorrectionBasisVersion,
			Attendance = ReadAttendance(value),
			Adjustments = PayslipCorrectionLines.ToDtos(PayslipCorrectionLines.Read(value), value),
			OriginalAdjustments = PayslipCorrectionLines.ToDtos(PayslipCorrectionLines.ReadOriginal(value), value),
			OriginalEarningComponents = ReadAmounts(facts, nameof(PayrollRunItemSnapshot.EarningComponentsJson)),
			OriginalDeductionComponents = ReadAmounts(facts, nameof(PayrollRunItemSnapshot.DeductionComponentsJson)),
			OriginalNetPay = facts.GetProperty("NetPay").GetDecimal(),
			OriginalDeductions = facts.GetProperty("TotalDeduction").GetDecimal(),
			OriginalEarnings = facts.GetProperty("NetPay").GetDecimal() + facts.GetProperty("TotalDeduction").GetDecimal(),
			OriginalEmployerCost = facts.GetProperty("EmployerCost").GetDecimal()
		};
	}

	private static List<PayslipCorrectionAmountDto> ReadAmounts(JsonElement facts, string field) =>
		(JsonSerializer.Deserialize<List<RunPayrollComponentItem>>(facts.GetProperty(field).GetString() ?? "[]") ?? [])
			.Select(x => new PayslipCorrectionAmountDto(x.Name, x.Amount)).ToList();

	private static List<PayslipCorrectionAttendanceDto> ReadAttendance(PayslipCorrection value)
	{
		if (!value.CorrectionBasisVersion.HasValue)
			return JsonSerializer.Deserialize<List<PayslipCorrectionAttendanceDto>>(value.AttendanceJson)!;
		var basis = PayslipCorrectionEvidence.ReadCorrectionBasis(value);
		var candidate = FrozenPayslipAttendanceReplay.Read(basis, value.AttendanceJson);
		return basis.Days.Zip(candidate.Days).Zip(candidate.Results).Select(item => new PayslipCorrectionAttendanceDto
		{
			Date = item.First.First.Date,
			RecordPresent = item.First.Second.RecordPresent,
			Status = item.Second.Classified ?? EmployeeAttendanceStatusType.FullDayLeave,
			TimeIn = item.First.Second.In.LegacyValue,
			TimeOut = item.First.Second.Out.LegacyValue,
			SchoolLocalTimeIn = FrozenPayslipAttendanceReplay.Clock(item.First.Second.In.SchoolClock),
			SchoolLocalTimeOut = FrozenPayslipAttendanceReplay.Clock(item.First.Second.Out.SchoolClock),
			RequiresExplicitPunchEdit = item.First.First.Mode.HasValue && item.First.First.Mode != FrozenAttendanceMode.ApprovedHalfNoAttendance,
			AttendanceReadOnly = !item.First.First.EmploymentEligible || item.First.First.UnresolvedHalfDayContext ||
				item.First.First.Mode == FrozenAttendanceMode.ApprovedHalfNoAttendance,
			HasApprovedHalfDay = item.First.First.ApprovedLeaveId.HasValue,
			ApprovedPaidUnits = item.First.First.ApprovedLeaveId.HasValue ? item.First.First.LeaveUnits?.PaidUnits : null,
			ApprovedUnpaidUnits = item.First.First.ApprovedLeaveId.HasValue ? item.First.First.LeaveUnits?.UnpaidUnits : null,
			CanEditPunches = item.First.First.Mode != FrozenAttendanceMode.ApprovedHalfStatusOnly &&
				item.First.First.Mode != FrozenAttendanceMode.ApprovedHalfNoAttendance,
			CanReplacePunches = item.First.First.SchoolTimeZoneId != null,
			CanRestoreOriginalPunches = value.IsActive && item.First.First.EmploymentEligible && FrozenPayslipAttendanceReplay.CanRestore(item.First.First)
		}).ToList();
	}
}
