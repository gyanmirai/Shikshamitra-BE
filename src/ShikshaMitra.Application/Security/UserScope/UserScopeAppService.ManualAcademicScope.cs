using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Seeders;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Identity;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.Security.UserScope;

public partial class UserScopeAppService
{
	[Authorize(ShikshaMitraPermissions.UserScope.Manage)]
	public virtual async Task<ManualAcademicScopeDto> GetManualAcademicScopeAsync(Guid userId, Guid academicYearId)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraPermissions.UserScope.View);
		var cancellation = LazyServiceProvider.LazyGetRequiredService<ICancellationTokenProvider>().Token;
		await ValidateManualScopeTargetAsync(userId, academicYearId, cancellation);
		var assignments = await GetManualAssignmentsAsync(userId, academicYearId, cancellation);
		return new ManualAcademicScopeDto
		{
			Scopes = assignments.Select(x => ScopePath.From(x)).Distinct().Select(x => x.ToDto()).ToList(),
			Revision = GetManualRevision(userId, academicYearId, assignments)
		};
	}

	[Authorize(ShikshaMitraPermissions.UserScope.Manage)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.ReadCommitted)]
	public virtual async Task<BulkScopeAssignmentResultDto> UpdateManualAcademicScopeAsync(UpdateManualAcademicScopeDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraPermissions.UserScope.View);
		await AuthorizationService.CheckAsync(ShikshaMitraPermissions.UserScope.BulkAssign);
		if (input.UserIds is not { Count: 1 } || input.UserIds[0] == Guid.Empty ||
		    !input.AcademicYearId.HasValue || input.ExpectedRevision?.Length != 64)
			throw InvalidBulkScopeInput("Select one user and academic year, then reload the saved academic permissions.");

		var cancellation = LazyServiceProvider.LazyGetRequiredService<ICancellationTokenProvider>().Token;
		await ValidateManualScopeTargetAsync(input.UserIds[0], input.AcademicYearId.Value, cancellation);
		// The editor changes the selected paths. Existing reasons are retained for unchanged rows.
		input.Description = null;
		return await ReplaceEmployeeScopesAsync(input, input.ExpectedRevision);
	}

	private async Task ValidateManualScopeTargetAsync(Guid userId, Guid yearId, CancellationToken cancellation)
	{
		var tenantId = CurrentTenant.Id;
		var user = await _userRepository.Value.FindAsync(userId, includeDetails: false, cancellationToken: cancellation);
		if (user == null || user.TenantId != tenantId)
			throw new EntityNotFoundException(typeof(IdentityUser), userId);
		if (!await AsyncExecuter.AnyAsync((await _academicYearRepository.Value.GetQueryableAsync())
			    .Where(year => year.Id == yearId && year.TenantId == tenantId), cancellation))
			throw new BusinessException(UserScopeErrorCodes.AcademicYearNotFound);
	}

	private async Task<List<UserScopeAssignment>> GetManualAssignmentsAsync(Guid userId, Guid yearId, CancellationToken cancellation)
	{
		var tenantId = CurrentTenant.Id;
		var query = (await _scopeRepository.Value.GetQueryableAsync()).Where(row => row.TenantId == tenantId &&
			row.UserId == userId && row.RoleName == null && row.AcademicYearId == yearId && row.IsActive && !row.IsDeleted);
		var assignments = await AsyncExecuter.ToListAsync(query.OrderBy(row => row.Id), cancellation);
		return assignments.Where(row => !AcademicPermissionUserScopeSyncer.IsDerivedScope(row)).ToList();
	}

	private string GetManualRevision(Guid userId, Guid yearId, List<UserScopeAssignment> assignments)
	{
		var records = string.Join(',', assignments.Select(x => $"{x.Id:N}:{x.ConcurrencyStamp}"));
		var contents = $"{CurrentTenant.Id:N}:{userId:N}:{yearId:N}:{records}";
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contents)));
	}

	private readonly record struct ScopePath(Guid? Board, Guid? Medium, Guid? Stage, Guid? Standard, Guid? Division)
	{
		public static ScopePath From(UserScopeAssignment row) => new(
			row.EducationBoardId, row.EducationMediumId, row.EducationMediumStageId, row.StandardId, row.DivisionId);

		public static ScopePath From(BulkScopeAssignmentScopeDto row) => new(
			row.EducationBoardId, row.EducationMediumId, row.EducationMediumStageId, row.StandardId, row.DivisionId);

		public BulkScopeAssignmentScopeDto ToDto() => new()
		{
			EducationBoardId = Board, EducationMediumId = Medium, EducationMediumStageId = Stage,
			StandardId = Standard, DivisionId = Division
		};
	}
}
