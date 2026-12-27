using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

[TestModule(TestTraits.Modules.HR)]
public class HrWorkflowOwnership_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void Coordination_budgets_apply_to_whole_types_including_partial_classes_and_deferred_services()
	{
		Type[] workflows =
		[
			typeof(EmployeeApplicationAppService), typeof(EmployeeApplicationFinalizer),
			typeof(EmployeeInvitationStore), typeof(EmployeeInvitationWorkflow), typeof(EmployeeCandidateSubmission),
			typeof(LeaveYearEndSettlementWorkflow), typeof(LeaveSettlementReader), typeof(LeaveSettlementCalculator),
			typeof(LeaveSettlementPoster), typeof(LeaveEncashmentCalculator), typeof(LeaveSettlementDraftStore),
			typeof(PayrollSubmissionWorkflow), typeof(PayrollSubmissionCreator), typeof(PayrollSubmissionReader),
			typeof(PayrollSubmissionHistory), typeof(PayrollReturnRosterReader), typeof(PayrollSubmissionCycles), typeof(PayrollSubmissionRouting),
			typeof(PayrollSubmissionBatchStore), typeof(PayrollSubmissionJournal), typeof(PayrollSubmissionIssuance),
			typeof(PayrollPreviewBackgroundJob), typeof(PayrollPreviewAttempt), typeof(PayrollPreviewPublication),
			typeof(PayrollPreviewOutcomes), typeof(PayrollLockWorkflow), typeof(PayrollLockPreparation), typeof(PayrollLockIssuance),
			typeof(PayslipCorrectionAppService), typeof(PayslipCorrectionReader), typeof(PayslipCorrectionEvidence),
			typeof(PayslipCorrectionSourceReader), typeof(PayslipCorrectionStart), typeof(PayslipCorrectionCalculator),
			typeof(PayslipCorrectionCompletion), typeof(PayslipCorrectionReissue), typeof(PayslipCorrectionSettlement),
			typeof(SalaryPaymentReader), typeof(SalaryPaymentPageReader), typeof(SalaryPaymentMaskedQuery)
		];
		var oversized = workflows.Select(type => (type.Name, Count: Collaborators(type).Count()))
			.Where(x => x.Count > 12).ToArray();
		oversized.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void Query_and_command_dependencies_remain_separate()
	{
		var reads = Reachable(typeof(PayrollReturnRosterReader), typeof(LeaveSettlementReader), typeof(PayrollSubmissionHistory), typeof(PayrollSubmissionReader));
		reads.Intersect([
			typeof(LeaveSettlementPoster), typeof(LeaveYearEndSettlementWorkflow),
			typeof(PayrollSubmissionWorkflow), typeof(PayrollSubmissionCreator), typeof(PayrollSubmissionJournal),
			typeof(PayrollSubmissionIssuance), typeof(PayrollFinanceFunding), typeof(PayrollLockBatchProcessor)
		]).ShouldBeEmpty();
		Reachable(typeof(PayrollSubmissionCreator)).ShouldNotContain(typeof(PayrollSubmissionIssuance));
		Reachable(typeof(LeaveSettlementCalculator)).ShouldNotContain(typeof(LeaveSettlementPoster));
		Reachable(typeof(EmployeeCandidateSubmission), typeof(EmployeeInvitationWorkflow))
			.ShouldNotContain(typeof(EmployeeApplicationFinalizer));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void New_and_existing_approval_commands_share_one_transaction_protocol()
	{
		foreach (var command in new[] { typeof(PayrollSubmissionCreator), typeof(PayrollSubmissionWorkflow) })
		{
			var dependencies = Collaborators(command).ToArray();
			dependencies.ShouldContain(typeof(PayrollSubmissionTransaction));
			dependencies.ShouldContain(typeof(PayrollSubmissionJournal));
			dependencies.ShouldContain(typeof(PayrollSubmissionBatchStore));
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void Reading_corrections_or_payments_never_activates_the_recalculation_and_funding_graph()
	{
		Reachable(typeof(PayslipCorrectionReader), typeof(PayslipCorrectionEvidence), typeof(SalaryPaymentPageReader))
			.Intersect([
				typeof(PayslipCorrectionCalculator), typeof(PayslipCorrectionCompletion),
				typeof(PayslipCorrectionReissue), typeof(PayslipCorrectionSettlement),
				typeof(PayrollFinanceFunding), typeof(PayrollSnapshotRefresher)
			]).ShouldBeEmpty();
		foreach (var command in new[] { typeof(PayslipCorrectionReissue), typeof(PayslipCorrectionSettlement) })
			Collaborators(command).ShouldContain(typeof(PayslipCorrectionCalculator));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void Worker_attempts_and_lock_preparation_cannot_commit_funding_or_issue_payslips()
	{
		Reachable(typeof(PayrollPreviewAttempt), typeof(PayrollPreviewPublication), typeof(PayrollLockPreparation))
			.Intersect([typeof(PayrollLockIssuance), typeof(PayrollFinanceFunding), typeof(PayrollLockBatchProcessor)])
			.ShouldBeEmpty();
	}

	private static HashSet<Type> Reachable(params Type[] roots)
	{
		var seen = new HashSet<Type>();
		var pending = new Stack<Type>(roots);
		while (pending.TryPop(out var service))
		{
			if (!seen.Add(service)) continue;
			foreach (var dependency in Collaborators(service))
			{
				if (dependency.Assembly == typeof(PayrollSubmissionWorkflow).Assembly &&
					dependency.Namespace?.StartsWith("ShikshaMitra.HR.", StringComparison.Ordinal) == true)
					pending.Push(dependency);
			}
		}
		return seen;
	}

	private static IEnumerable<Type> Collaborators(Type type)
	{
		const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
		var parameters = type.GetConstructors().SelectMany(ctor => ctor.GetParameters()).Select(p => p.ParameterType);
		var deferred = type.GetProperties(declared).Where(p => p.PropertyType.IsClass || p.PropertyType.IsInterface)
			.Select(p => p.PropertyType);
		return parameters.Concat(deferred).Select(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Lazy<>)
			? t.GenericTypeArguments[0] : t).Distinct();
	}
}
