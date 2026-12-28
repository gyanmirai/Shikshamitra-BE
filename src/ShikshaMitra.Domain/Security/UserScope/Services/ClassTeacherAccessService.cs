using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Volo.Abp.Caching;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Services;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.Security.UserScope;

public class ClassTeacherAccessService(
	IUserScopeResolutionRepository repository,
	IUnitOfWorkManager units,
	ICancellationTokenProvider cancellation,
	IDistributedCache<ClassTeacherAccessCacheItem> cache)
	: DomainService, IClassTeacherAccessService, ITransientDependency
{
	private static readonly DistributedCacheEntryOptions CacheOptions = new()
	{
		SlidingExpiration = TimeSpan.FromMinutes(15)
	};

	public async Task<bool> HasAssignmentAsync(Guid userId)
	{
		var cacheKey = GetCacheKey(userId);
		var token = cancellation.Token;
		token.ThrowIfCancellationRequested();
		var cached = await cache.GetAsync(cacheKey, token: token);
		token.ThrowIfCancellationRequested();
		if (cached != null) return cached.HasAssignment;

		var hasAssignment = await HasActiveAssignmentAsync(userId, null);
		token.ThrowIfCancellationRequested();
		await cache.SetAsync(cacheKey, new ClassTeacherAccessCacheItem { HasAssignment = hasAssignment }, CacheOptions, token: token);
		token.ThrowIfCancellationRequested();
		return hasAssignment;
	}

	public async Task InvalidateAsync(IEnumerable<Guid> userIds)
	{
		foreach (var userId in userIds.Distinct())
		{
			await cache.RemoveAsync(GetCacheKey(userId));
		}
	}

	public Task<bool> HasAssignmentInYearAsync(Guid userId, Guid academicYearId) =>
		HasActiveAssignmentAsync(userId, academicYearId);

	private async Task<bool> HasActiveAssignmentAsync(Guid userId, Guid? academicYearId)
	{
		if (!CurrentTenant.Id.HasValue) return false;
		var token = cancellation.Token;
		using var owned = units.Current == null ? units.Begin(requiresNew: true, isTransactional: false) : null;
		var assigned = await repository.HasClassTeacherAssignmentAsync(userId, academicYearId, token);
		if (owned != null) await owned.CompleteAsync(token);
		return assigned;
	}

	private string GetCacheKey(Guid userId) => $"ClassTeacherAccess:v1:{CurrentTenant.Id}:{userId}";
}

public class ClassTeacherAccessCacheItem
{
	public bool HasAssignment { get; set; }
}
