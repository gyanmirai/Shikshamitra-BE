using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeRepository : IRepository<Employee, Guid>
{
	Task<EmployeeAccessInfo> GetAccessInfoAsync(Guid id, CancellationToken cancellationToken = default);

	Task<(bool Pan, bool Adhar)> FindDuplicateIdentifiersAsync(
		Guid? tenantId, string? pan, string? adhar, Guid? excludeEmployeeId, CancellationToken cancellationToken = default);

	Task<Employee?> GetEmployeeByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
	Task<Guid?> FindUniqueEmployeeIdForTenantUserAsync(
		Guid tenantId, Guid userId, CancellationToken cancellationToken = default);

	Task<Employee?> GetLastEmployeeAsync(CancellationToken cancellationToken = default);

	Task<Employee?> GetWithDetailsAsync(
		Guid id,
		CancellationToken cancellationToken = default);

	Task<Employee?> GetWithReportingManagerAsync(Guid id, CancellationToken cancellationToken = default);

	Task<Employee?> GetWithFamilyAsync(Guid id, CancellationToken cancellationToken = default);

	Task<List<EmployeeReportingLink>> GetDirectReportingLinksAsync(
		IReadOnlyCollection<Guid> managerIds,
		CancellationToken cancellationToken = default);

		Task<Dictionary<string, Employee>> GetEmployeesByCodesAsync(
			IEnumerable<string> employeeCodes,
			CancellationToken cancellationToken = default);
	}

public sealed record EmployeeReportingLink(Guid EmployeeId, Guid ManagerId);

public sealed record EmployeeAccessInfo(Guid Id, Guid? TenantId, Guid? UserId, Guid? CreatorId,
	EmployeeStatusType? EmployeeStatusType, DateTimeOffset? StatusLastChangedAt, DateOnly? DateOfJoining);
