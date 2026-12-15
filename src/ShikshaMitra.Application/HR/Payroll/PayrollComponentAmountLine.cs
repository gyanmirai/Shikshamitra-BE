using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll;

internal sealed record PayrollComponentAmountLine<TMaster>(
	Guid? Id,
	Guid? ComponentId,
	string? Name,
	decimal? Amount,
	bool IsTemp,
	bool? UsesMasterValue,
	TMaster? Master)
	where TMaster : class;
