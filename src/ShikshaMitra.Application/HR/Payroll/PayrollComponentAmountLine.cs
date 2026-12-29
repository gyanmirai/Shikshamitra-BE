using System;
using ShikshaMitra.HR.Payroll.Templates;

namespace ShikshaMitra.HR.Payroll;

internal sealed record PayrollComponentAmountLine<TMaster>(
	Guid? Id,
	Guid? ComponentId,
	PayrollComponentSemanticType SemanticType,
	decimal? Amount,
	bool IsTemp,
	bool? UsesMasterValue,
	TMaster? Master)
	where TMaster : class;
