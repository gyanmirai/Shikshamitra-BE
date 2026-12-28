using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Policies;

public class HrPolicyEffectiveAssignmentLookupReader(
	IRepository<HrPolicyAssignment, Guid> assignmentRepository,
	IGroupRepository groupRepository,
	IRepository<AttendancePolicy, Guid> attendancePolicyRepository,
	IRepository<PayrollPolicy, Guid> payrollPolicyRepository,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
{
	public async Task<HrPolicyEffectiveAssignmentLookup> ReadAsync(
		CreateUpdateHrPolicyAssignmentDto proposed,
		IQueryable<Employee> affectedEmployees,
		Guid proposedGroupId,
		Guid? proposedAssignmentId)
	{
		var groups = await groupRepository.GetListWithDetailsAsync(proposed.AcademicYearId);
		var proposedGroup = groups.FirstOrDefault(x => x.Id == proposedGroupId);
		var activeAssignments = await GetActiveAssignmentsAsync(proposed, proposedAssignmentId);
		// Evaluate the authorized population independently of the directory sample.
		// Only project the fields needed to compare group rules and identify a conflict.
		var employees = await asyncExecuter.ToListAsync(affectedEmployees.Select(e =>
			new HrPolicyImpactEmployee(e.Id, e.EmployeeCode, e.FirstName, e.LastName, e.RoleId, e.Department,
				e.EmployeeGroup, e.GenderType, e.DateOfJoining, e.CreationTime, e.EmployeeStatusType, e.StatusEffectiveDate)));
		var changes = await groupRepository.ReadPolicyChangesAsync(proposed.AcademicYearId,
			DateOnly.FromDateTime(proposed.EffectiveFrom), employees.Select(x => x.Id).ToArray());

		return new HrPolicyEffectiveAssignmentLookup(
			proposedGroup,
			employees,
			activeAssignments,
			groups.ToDictionary(x => x.Id),
			(changes ?? []).ToLookup(x => x.EmployeeId),
			await GetPayrollNamesAsync(activeAssignments, proposed.PayrollPolicyId),
			await GetAttendanceNamesAsync(activeAssignments, proposed.AttendancePolicyId));
	}

	private async Task<List<HrPolicyAssignment>> GetActiveAssignmentsAsync(
		CreateUpdateHrPolicyAssignmentDto proposed,
		Guid? excludeId)
	{
		var start = proposed.EffectiveFrom.Date;
		var end = proposed.EffectiveTo?.Date ?? DateTime.MaxValue.Date;
		var assignmentQuery = await assignmentRepository.GetQueryableAsync();
		return await asyncExecuter.ToListAsync(assignmentQuery.Where(x =>
			x.AcademicYearId == proposed.AcademicYearId &&
			(x.TargetType == HrPolicyAssignmentTargetType.Group || x.TargetType == HrPolicyAssignmentTargetType.Employee) &&
			x.IsActive &&
			(!excludeId.HasValue || x.Id != excludeId.Value) &&
			x.EffectiveFrom <= end &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= start)));
	}

	private async Task<Dictionary<Guid, string>> GetPayrollNamesAsync(
		IReadOnlyCollection<HrPolicyAssignment> activeAssignments,
		Guid proposedPayrollPolicyId)
	{
		var payrollIds = activeAssignments.Select(x => x.PayrollPolicyId).Append(proposedPayrollPolicyId).Distinct().ToList();
		var payrollQuery = await payrollPolicyRepository.GetQueryableAsync();
		return (await asyncExecuter.ToListAsync(payrollQuery.Where(x => payrollIds.Contains(x.Id))))
			.ToDictionary(x => x.Id, x => x.Name);
	}

	private async Task<Dictionary<Guid, string>> GetAttendanceNamesAsync(
		IReadOnlyCollection<HrPolicyAssignment> activeAssignments,
		Guid proposedAttendancePolicyId)
	{
		var attendanceIds = activeAssignments.Select(x => x.AttendancePolicyId).Append(proposedAttendancePolicyId).Distinct().ToList();
		var attendanceQuery = await attendancePolicyRepository.GetQueryableAsync();
		return (await asyncExecuter.ToListAsync(attendanceQuery.Where(x => attendanceIds.Contains(x.Id))))
			.ToDictionary(x => x.Id, x => x.Name);
	}
}

public sealed record HrPolicyEffectiveAssignmentLookup(
	Group? ProposedGroup,
	IReadOnlyCollection<HrPolicyImpactEmployee> Employees,
	IReadOnlyCollection<HrPolicyAssignment> ActiveAssignments,
	IReadOnlyDictionary<Guid, Group> GroupMap,
	ILookup<Guid, HrPolicyGroupChange> Changes,
	IReadOnlyDictionary<Guid, string> PayrollNames,
	IReadOnlyDictionary<Guid, string> AttendanceNames);
