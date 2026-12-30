using System;
using System.Threading.Tasks;
using System.ComponentModel.DataAnnotations;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Validation;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Authorization.Permissions;

namespace ShikshaMitra.Academic.Dashboard;

public static class AcademicInsightsSectionAccess
{
	public static Task<AcademicInsightSectionDto?> ReadFeatureAsync(IReadOnlyDictionary<string, PermissionGrantResult> grants, string key,
		string? primaryPermission, IReadOnlyCollection<string> siblingPermissions, Func<Task<AcademicInsightSectionDto?>> read, ILogger? logger = null)
	{
		bool IsGranted(string permission) => grants.TryGetValue(permission, out var grant) && grant == PermissionGrantResult.Granted;
		if (primaryPermission == null || IsGranted(primaryPermission)) return SafeReadAsync(key, read, logger);
		return Task.FromResult(siblingPermissions.Any(IsGranted)
			? AcademicInsightsAppService.Unavailable(key, "The aggregate requires its feature View access. Open a permitted workflow in this section.")
			: null);
	}

	public static async Task<AcademicInsightSectionDto?> SafeReadAsync(string key, Func<Task<AcademicInsightSectionDto?>> read, ILogger? logger = null)
	{
		try { return await read(); }
		catch (Exception error) when (IsTechnicalFailure(error))
		{
			logger?.LogWarning(error, "Academic Insights section {SectionKey} could not be loaded.", key);
			return new() { Key = key, Status = "error", Summary = "This section could not be loaded. Try again." };
		}
	}

	internal static bool IsTechnicalFailure(Exception error) =>
		error is not AbpException and not BusinessException and not AbpAuthorizationException and not AbpValidationException and not EntityNotFoundException and not UnauthorizedAccessException and not OperationCanceledException and not ValidationException and not ArgumentException;
}
