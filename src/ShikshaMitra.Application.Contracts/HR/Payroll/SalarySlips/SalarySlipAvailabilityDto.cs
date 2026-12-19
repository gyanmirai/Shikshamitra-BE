using System;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public record SalarySlipAvailabilityDto(Guid EmployeeId, string MonthYear, string Status,
	string Message, bool CanViewPayslip);
