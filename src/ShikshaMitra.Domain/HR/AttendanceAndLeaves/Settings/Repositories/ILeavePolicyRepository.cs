using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public interface ILeavePolicyRepository : IRepository<LeavePolicy, Guid>
{
	Task<bool> IsPolicyNameExistsAsync(Guid academicYearId, string policyName, Guid? excludeId = null);

	Task<LeavePolicy?> FindByPolicyNameAsync(Guid academicYearId, string policyName);

	Task<List<LeavePolicy>> GetListByAcademicYearIdAsync(
		Guid academicYearId,
		int skipCount = 0,
		int maxResultCount = int.MaxValue,
		string? sorting = null,
		string? search = null,
		bool includeInactive = false,
		bool? archivedOnly = null,
		CancellationToken cancellationToken = default);

	Task<long> GetCountByAcademicYearIdAsync(
		Guid academicYearId,
		string? search = null,
		bool includeInactive = false,
		bool? archivedOnly = null,
		CancellationToken cancellationToken = default);

	Task<LeavePolicy?> FindWithoutDetailsAsync(Guid id, CancellationToken cancellationToken = default);

	Task<bool> HasActiveDefaultAsync(Guid academicYearId, Guid? excludeId = null, CancellationToken cancellationToken = default);

	Task<List<LeavePolicy>> GetActiveDefaultsAsync(Guid academicYearId, Guid? excludeId = null,
		bool includeRules = false, CancellationToken cancellationToken = default);

	Task<LeavePolicy?> GetWithRulesAsync(Guid id, CancellationToken cancellationToken = default);

	Task<LeavePolicyRule?> GetRuleAsync(Guid leavePolicyId, LeavePaidType paidType, CancellationToken cancellationToken = default);
}
