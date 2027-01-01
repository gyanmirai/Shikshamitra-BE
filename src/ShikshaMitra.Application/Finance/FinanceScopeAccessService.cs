using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Identity;

namespace ShikshaMitra.Finance;

[RemoteService(false)]
public partial class FinanceScopeAccessService(
	IUserScopeService userScopeService,
	IAcademicYearRepository academicYearRepository,
	IReadOnlyRepository<Student, Guid> studentRepository,
	IRepository<Employee, Guid> employeeRepository,
	IPermissionChecker permissionChecker,
	IRepository<IdentityUser, Guid> identityUsers)
	: ApplicationService, ITransientDependency
{
	public async Task<IQueryable<Guid>> GetRequestScopedStudentIdsQueryAsync(
		Guid academicYearId, string actionPermission, CancellationToken cancellationToken = default)
	{
		if (!CurrentUser.Id.HasValue || !CurrentTenant.Id.HasValue || academicYearId == Guid.Empty ||
			string.IsNullOrWhiteSpace(actionPermission) ||
			!await permissionChecker.IsGrantedAsync(actionPermission))
			throw new AbpAuthorizationException("Finance request access denied.");

		return (await GetRequestScopedStudentsQueryForUserAsync(CurrentUser.Id.Value, academicYearId, cancellationToken))
			.Select(student => student.Id);
	}

	public async Task EnsureRequestStudentAccessibleAsync(
		Guid studentId, Guid academicYearId, string actionPermission, CancellationToken cancellationToken = default)
	{
		if (!await IsRequestStudentAccessibleAsync(studentId, academicYearId, actionPermission, cancellationToken))
			throw new AbpAuthorizationException("Finance request student access denied.");
	}

	public async Task<bool> IsRequestStudentAccessibleAsync(
		Guid studentId, Guid academicYearId, string actionPermission, CancellationToken cancellationToken = default)
	{
		var ids = await GetRequestScopedStudentIdsQueryAsync(academicYearId, actionPermission, cancellationToken);
		return await AsyncExecuter.AnyAsync(ids.Where(id => id == studentId), cancellationToken);
	}

	public async Task<IQueryable<Guid>> GetReviewerScopedStudentIdsQueryAsync(
		Guid academicYearId, string viewPermission, string decisionPermission,
		CancellationToken cancellationToken = default)
	{
		if (!CurrentUser.Id.HasValue || !CurrentTenant.Id.HasValue || academicYearId == Guid.Empty ||
			string.IsNullOrWhiteSpace(viewPermission) || string.IsNullOrWhiteSpace(decisionPermission) ||
			!await permissionChecker.IsGrantedAsync(viewPermission) ||
			!await permissionChecker.IsGrantedAsync(decisionPermission))
			throw new AbpAuthorizationException("Finance reviewer access denied.");
		return (await GetRequestScopedStudentsQueryForUserAsync(
			CurrentUser.Id.Value, academicYearId, cancellationToken))
			.Select(student => student.Id);
	}

	public async Task EnsureReviewerStudentAccessibleAsync(
		Guid studentId, Guid academicYearId, string viewPermission, string decisionPermission,
		CancellationToken cancellationToken = default)
	{
		var scoped = await GetReviewerScopedStudentIdsQueryAsync(
			academicYearId, viewPermission, decisionPermission, cancellationToken);
		if (!await AsyncExecuter.AnyAsync(scoped.Where(id => id == studentId), cancellationToken))
			throw new AbpAuthorizationException("Finance reviewer student access denied.");
	}

	internal async Task<IQueryable<Student>> GetRequestScopedStudentsQueryForUserAsync(
		Guid userId, Guid academicYearId, CancellationToken cancellationToken = default)
	{
		if (!CurrentTenant.Id.HasValue || academicYearId == Guid.Empty)
			throw new AbpAuthorizationException("Finance request requires a tenant and academic year.");
		await GetActiveIdentityAsync(userId);
		var scope = await userScopeService.GetAssignedAcademicScopeAsync(userId, cancellationToken);
		var students = (await studentRepository.GetQueryableAsync()).Where(student =>
			student.TenantId == CurrentTenant.Id && student.AcademicYearId == academicYearId);
		return FinanceStudentScopeQueryBuilder.ApplyPayerScope(students, scope);
	}

	private async Task GetActiveIdentityAsync(Guid userId, IReadOnlyRepository<IdentityUser, Guid>? accounts = null)
	{
		var identity = await (accounts ?? identityUsers).FindAsync(userId, includeDetails: false);
		if (!CurrentTenant.Id.HasValue || identity == null || !identity.IsActive || identity.TenantId != CurrentTenant.Id)
			throw new AbpAuthorizationException("Finance request identity is unavailable.");
	}
	public async Task EnsureAcademicContextAccessibleAsync(
		Guid? academicYearId,
		Guid? boardId,
		Guid? educationMediumId,
		Guid? standardId,
		Guid? divisionId,
		CancellationToken cancellationToken = default)
	{
		if (await HasTenantWideYearAccessAsync(academicYearId, boardId, educationMediumId, standardId, divisionId, cancellationToken))
		{
			return;
		}

		var scopedStudents = await GetScopedStudentsQueryAsync();

		if (academicYearId.HasValue && academicYearId.Value != Guid.Empty)
		{
			scopedStudents = scopedStudents.Where(s => s.AcademicYearId == academicYearId.Value);
		}

		if (boardId.HasValue && boardId.Value != Guid.Empty)
		{
			scopedStudents = scopedStudents.Where(s => s.AcademicBoardId == boardId.Value);
		}

		if (educationMediumId.HasValue && educationMediumId.Value != Guid.Empty)
		{
			scopedStudents = scopedStudents.Where(s => s.AcademicMediumId == educationMediumId.Value);
		}

		if (standardId.HasValue && standardId.Value != Guid.Empty)
		{
			scopedStudents = scopedStudents.Where(s => s.StandardId == standardId.Value);
		}

		if (divisionId.HasValue && divisionId.Value != Guid.Empty)
		{
			scopedStudents = scopedStudents.Where(s => s.DivisionId == divisionId.Value);
		}

		if (!await AsyncExecuter.AnyAsync(scopedStudents, cancellationToken))
		{
			throw new AbpAuthorizationException("Access denied: requested academic context is outside your user scope.");
		}
	}

	/// <summary>
	/// Non-throwing variant of <see cref="EnsureAcademicContextAccessibleAsync"/>.
	/// Use for list endpoints that should return an empty result (not 403) when the
	/// requested context is outside the current user's scope.
	/// </summary>
	public async Task<bool> IsAcademicContextAccessibleAsync(
		Guid? academicYearId,
		Guid? boardId,
		Guid? educationMediumId,
		Guid? standardId,
		Guid? divisionId,
		CancellationToken cancellationToken = default)
	{
		if (await HasTenantWideYearAccessAsync(academicYearId, boardId, educationMediumId, standardId, divisionId, cancellationToken))
		{
			return true;
		}

		var scopedStudents = await GetScopedStudentsQueryAsync();

		if (academicYearId.HasValue && academicYearId.Value != Guid.Empty)
			scopedStudents = scopedStudents.Where(s => s.AcademicYearId == academicYearId.Value);

		if (boardId.HasValue && boardId.Value != Guid.Empty)
			scopedStudents = scopedStudents.Where(s => s.AcademicBoardId == boardId.Value);

		if (educationMediumId.HasValue && educationMediumId.Value != Guid.Empty)
			scopedStudents = scopedStudents.Where(s => s.AcademicMediumId == educationMediumId.Value);

		if (standardId.HasValue && standardId.Value != Guid.Empty)
			scopedStudents = scopedStudents.Where(s => s.StandardId == standardId.Value);

		if (divisionId.HasValue && divisionId.Value != Guid.Empty)
			scopedStudents = scopedStudents.Where(s => s.DivisionId == divisionId.Value);

		return await AsyncExecuter.AnyAsync(scopedStudents, cancellationToken);
	}

	private async Task<bool> HasTenantWideYearAccessAsync(
		Guid? academicYearId, Guid? boardId, Guid? educationMediumId, Guid? standardId, Guid? divisionId,
		CancellationToken cancellationToken)
	{
		// Year-level Finance setup must be possible before the first student is admitted.
		// More specific contexts and individual students still use the scoped student query.
		if (!academicYearId.HasValue || academicYearId.Value == Guid.Empty ||
			boardId.HasValue || educationMediumId.HasValue || standardId.HasValue || divisionId.HasValue)
		{
			return false;
		}

		if (!CurrentUser.Id.HasValue)
		{
			throw new AbpAuthorizationException("Current user context is required.");
		}
		await GetActiveIdentityAsync(CurrentUser.Id.Value);

		var scope = await userScopeService.GetAssignedAcademicScopeAsync(CurrentUser.Id.Value);
		if (!scope.HasTenantWideScope())
		{
			return false;
		}

		return await academicYearRepository.AnyAsync(
			year => year.Id == academicYearId.Value && year.TenantId == CurrentTenant.Id,
			cancellationToken);
	}

	public async Task<IQueryable<Guid>> GetScopedStudentIdsQueryAsync()
	{
		var query = await GetScopedStudentsQueryAsync();
		return query.Select(s => s.Id);
	}

	public async Task EnsureStudentAccessibleAsync(Guid studentId, CancellationToken cancellationToken = default)
	{
		var scopedStudents = await GetScopedStudentsQueryAsync();
		if (!await AsyncExecuter.AnyAsync(scopedStudents.Where(s => s.Id == studentId), cancellationToken))
		{
			throw new AbpAuthorizationException("Access denied: student is outside your user scope.");
		}
	}

	internal async Task<IQueryable<Student>> GetScopedStudentsQueryAsync(IQueryable<Student>? records = null)
	{
		var currentUserId = CurrentUser.Id;
		if (!currentUserId.HasValue)
		{
			throw new AbpAuthorizationException("Current user context is required.");
		}

		// A compact read model must keep the active identity check without activating the application model.
		await GetActiveIdentityAsync(currentUserId.Value, records == null ? null :
			LazyServiceProvider.LazyGetRequiredService<IAuthenticationReader<IdentityUser>>());
		var scope = await userScopeService.GetAssignedAcademicScopeAsync(currentUserId.Value);
		var query = (records ?? await studentRepository.GetQueryableAsync()).Where(student => student.TenantId == CurrentTenant.Id);

		return FinanceStudentScopeQueryBuilder.ApplyPayerScope(query, scope);
	}
}
