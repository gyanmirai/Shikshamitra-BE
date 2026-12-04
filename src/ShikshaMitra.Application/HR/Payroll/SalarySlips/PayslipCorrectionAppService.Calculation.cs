using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public partial class PayslipCorrectionAppService
{
	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> StartAsync(StartPayslipCorrectionDto input)
	{
		await EnsureEditAsync();
		await fence.LockAsync();
		var document = await documents.GetAsync(input.DocumentId);
		await access.EnsureEmployeeScopeAllowedAsync(document.EmployeeId);
		var slip = await slips.GetAsync(document.SalarySlipId);
		if (slip.Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var repeated = await corrections.FindAsync(x => x.SalarySlipId == document.SalarySlipId && x.RequestId == input.IdempotencyKey);
		if (repeated != null)
		{
			if (repeated.SourceDocumentId != document.Id || repeated.Reason != input.Reason?.Trim())
				throw new BusinessException(HRErrorCodes.PayslipConflict);
			return ToDto(repeated);
		}
		if ((await issuance.GetCurrentAsync(document.SalarySlipId)).Id != document.Id ||
			await corrections.AnyAsync(x => x.SalarySlipId == document.SalarySlipId &&
				(x.Status == "DRAFT" || x.Status == "CALCULATED" || x.Status == "REVIEWED")))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var source = await snapshots.GetAsync(x => x.EmployeeId == document.EmployeeId && x.MonthYear == document.MonthYear);
		if (!source.WorkCalendarPolicyId.HasValue) throw new BusinessException(HRErrorCodes.PayslipConflict);
		var calendar = await calendars.GetAsync(source.WorkCalendarPolicyId.Value);
		var previousCorrection = (await corrections.GetListAsync(x => x.SalarySlipId == document.SalarySlipId &&
			x.Status == "APPLIED")).OrderByDescending(x => x.CompletedAt).FirstOrDefault();
		var baseline = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(source))!;
		if (previousCorrection?.SettlementMonth != null)
		{
			var prior = JsonSerializer.Deserialize<RunPayrollItem>(previousCorrection.CandidateJson!)!;
			baseline["NetPay"] = prior.NetPay;
			baseline["TotalDeduction"] = prior.TotalDeduction;
			baseline["EmployerCost"] = prior.EmployerCost;
			baseline["EarningComponentsJson"] = JsonSerializer.Serialize(prior.EarningComponents);
			baseline["DeductionComponentsJson"] = JsonSerializer.Serialize(prior.DeductionComponents);
			baseline["EmployerContributionsJson"] = JsonSerializer.Serialize(prior.EmployerContributions);
		}
		var correction = new PayslipCorrection(GuidGenerator.Create(), document, calendar.AcademicYearId,
			input.Reason, input.IdempotencyKey, baseline.ToJsonString());
		var date = DateOnly.ParseExact(document.MonthYear + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
		if (previousCorrection != null)
			correction.InitializeAttendance(previousCorrection.AttendanceJson);
		else
		{
			var attendance = await attendanceRecords.GetListAsync(x => x.EmployeeId == document.EmployeeId &&
				x.AttendanceDate >= date && x.AttendanceDate < date.AddMonths(1));
			correction.InitializeAttendance(JsonSerializer.Serialize(attendance.OrderBy(x => x.AttendanceDate)
				.Select(x => new PayslipCorrectionAttendanceDto
				{
					Date = x.AttendanceDate,
					Status = x.StatusType,
					TimeIn = x.TimeIn,
					TimeOut = x.TimeOut
				})));
		}
		await corrections.InsertAsync(correction, autoSave: true);
		return ToDto(correction);
	}
	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> CalculateAsync(Guid id, CalculatePayslipCorrectionDto input)
	{
		await EnsureEditAsync();
		var revision = await fence.LockAsync();
		var correction = await LoadForChangeAsync(id, input.ConcurrencyStamp);
		if (input.Attendance == null || input.Attendance.Count > 31 || input.Attendance.Any(x => x == null))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var attendance = input.Attendance.Select(x => new EmployeeAttendance
		{
			EmployeeId = correction.EmployeeId,
			TenantId = correction.TenantId,
			AttendanceDate = x.Date,
			StatusType = x.Status,
			TimeIn = x.TimeIn,
			TimeOut = x.TimeOut
		}).ToList();
		var candidate = await calculator.CalculateCorrectionAsync(correction.EmployeeId, correction.SourceMonth,
			correction.AcademicYearId, attendance);
		correction.Calculate(JsonSerializer.Serialize(input.Attendance), JsonSerializer.Serialize(candidate), revision);
		await corrections.UpdateAsync(correction, autoSave: true);
		return ToDto(correction);
	}

	private async Task<RunPayrollItem> RecalculateAsync(PayslipCorrection correction)
	{
		var attendance = JsonSerializer.Deserialize<List<PayslipCorrectionAttendanceDto>>(correction.AttendanceJson)!;
		return await calculator.CalculateCorrectionAsync(correction.EmployeeId, correction.SourceMonth,
			correction.AcademicYearId, attendance.Select(x => new EmployeeAttendance
			{
				EmployeeId = correction.EmployeeId,
				TenantId = correction.TenantId,
				AttendanceDate = x.Date,
				StatusType = x.Status,
				TimeIn = x.TimeIn,
				TimeOut = x.TimeOut
			}).ToList());
	}
	internal static void EnsureSameCalculation(RunPayrollItem expected, RunPayrollItem actual)
	{
		// jsonb also normalizes negative zero and decimal scale; compare exact values without rounding.
		if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected), JsonSerializer.SerializeToElement(actual)))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
	}
}
