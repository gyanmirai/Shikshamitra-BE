using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ShikshaMitra.Finance.Accounts.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

[TestModule(TestTraits.Modules.HR)]
public class HrPayrollFinanceBoundary_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void Payroll_may_depend_on_Finance_contracts_only()
	{
		var violations = typeof(PayrollFinanceFunding).Assembly.GetTypes()
			.Where(type => type.Namespace?.StartsWith("ShikshaMitra.HR.Payroll.", StringComparison.Ordinal) == true)
			.SelectMany(type => type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
				.SelectMany(field => Dependencies(field.FieldType))
				.Where(IsFinanceImplementation)
				.Select(dependency => $"{type.FullName} -> {dependency.FullName}"));
		violations.Distinct().ShouldBeEmpty();
	}

	private static IEnumerable<Type> Dependencies(Type type)
	{
		yield return type;
		foreach (var argument in type.GetGenericArguments().SelectMany(Dependencies))
			yield return argument;
	}

	private static bool IsFinanceImplementation(Type type)
	{
		if (type == typeof(IPayrollFundingV1) || type == typeof(IAuthorizedPayrollFunding) ||
			type == typeof(PayrollBankBalance)) return false;
		return type.Namespace?.StartsWith("ShikshaMitra.Finance.", StringComparison.Ordinal) == true ||
			type.Namespace?.StartsWith("ShikshaMitra.Domain.Finance.", StringComparison.Ordinal) == true;
	}
}
