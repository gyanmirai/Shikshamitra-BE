using System;
using System.Collections.Generic;
using ShikshaMitra.HR.Payroll.Templates;

namespace ShikshaMitra.HR.Payroll.Statutory;

/// <summary>Apply the reviewed month configuration before defaults from the approved salary revision.</summary>
public static class PayrollWageTreatment
{
	public static StatutoryWageTreatment Resolve(IReadOnlyDictionary<Guid, StatutoryWageTreatment>? treatments,
		Guid componentId, PayrollComponentSemanticType semanticType)
	{
		if (treatments != null && treatments.TryGetValue(componentId, out var treatment)) return treatment;
		return semanticType is PayrollComponentSemanticType.Basic or PayrollComponentSemanticType.DearnessAllowance
			? StatutoryWageTreatment.Included : StatutoryWageTreatment.Unclassified;
	}
}
