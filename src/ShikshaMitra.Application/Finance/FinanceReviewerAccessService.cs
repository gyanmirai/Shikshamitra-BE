using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Finance;

[RemoteService(false)]
public class FinanceReviewerAccessService(FinanceScopeAccessService scopeAccess, IUserScopeService userScopes)
	: ApplicationService, ITransientDependency
{
	public async Task EnsureReviewerCanDecideAsync(
		Guid makerUserId, Guid studentId, Guid academicYearId,
		string viewPermission, string decisionPermission, bool useRefundHistory = false,
		CancellationToken cancellationToken = default)
	{
		if (!CurrentUser.Id.HasValue || !CurrentTenant.Id.HasValue || CurrentUser.Id == makerUserId)
			throw new AbpAuthorizationException("An independent Finance reviewer is required.");

		var actorId = CurrentUser.Id.Value;
		if (makerUserId == Guid.Empty && !await userScopes.IsAdminUserAsync(actorId, cancellationToken))
			throw new AbpAuthorizationException("The request has no recorded maker.");

		if (useRefundHistory)
		{
			await AuthorizationService.CheckAsync(decisionPermission);
			var scoped = await scopeAccess.GetRefundScopedStudentIdsQueryAsync(actorId,
				academicYearId, viewPermission, cancellationToken);
			if (!await AsyncExecuter.AnyAsync(scoped.Where(id => id == studentId), cancellationToken))
				throw new AbpAuthorizationException("Finance reviewer student access denied.");
			return;
		}

		await scopeAccess.EnsureReviewerStudentAccessibleAsync(studentId, academicYearId,
			viewPermission, decisionPermission, cancellationToken);
	}
}
