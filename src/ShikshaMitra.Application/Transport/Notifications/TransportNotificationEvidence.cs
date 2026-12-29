using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport.Notifications;

public sealed class TransportNotificationEvidence(ICurrentTenant tenant, ITenantStore tenants,
	IStudentRepository students, IRepository<EducationMedium, Guid> mediums,
	IRepository<EducationBoard, Guid> boards, IRepository<AcademicYear, Guid> years,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<NotificationSourceScopeDto?> StudentScopeAsync(Guid tenantId, Guid studentId, Guid mediumId,
		Guid? yearId, CancellationToken token)
	{
		if (tenant.Id != tenantId) return null;
		return await queries.FirstOrDefaultAsync((await students.GetQueryableWithoutAutoIncludesAsync())
			.Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Id == studentId && x.AcademicMediumId == mediumId &&
				x.Status == StudentLifeCycleStatusEnum.Enrolled && x.AcademicYearId.HasValue && x.AcademicBoardId.HasValue &&
				(!yearId.HasValue || x.AcademicYearId == yearId))
			.Select(x => new NotificationSourceScopeDto(x.AcademicYearId, x.AcademicBoardId, x.AcademicMediumId,
				x.StandardId, x.StandardId.HasValue ? x.DivisionId : null)), token);
	}

	internal async Task<NotificationSourceScopeDto?> MediumScopeAsync(Guid tenantId, Guid mediumId, CancellationToken token)
	{
		if (tenant.Id != tenantId) return null;
		var query = from medium in await mediums.GetQueryableAsync()
			join board in await boards.GetQueryableAsync() on medium.EducationBoardId equals board.Id
			where medium.Id == mediumId && medium.TenantId == tenantId && !medium.IsDeleted &&
				board.TenantId == tenantId && !board.IsDeleted
			select new NotificationSourceScopeDto(board.AcademicYearId, board.Id, medium.Id);
		return await queries.FirstOrDefaultAsync(query, token);
	}

	internal async Task<NotificationSourceScopeDto?> OperationalScopeAsync(Guid tenantId, Guid? yearId,
		Guid mediumId, CancellationToken token)
	{
		if (tenant.Id != tenantId) return null;
		if (!yearId.HasValue) return await MediumScopeAsync(tenantId, mediumId, token);
		return await queries.AnyAsync((await years.GetQueryableAsync()).Where(x => x.Id == yearId.Value &&
			x.TenantId == tenantId && !x.IsDeleted), token) ? new NotificationSourceScopeDto(yearId) : null;
	}

	internal async Task<NotificationSourceSnapshot> SnapshotAsync(NotificationIntentContext context,
		NotificationSourceScopeDto? scope, IReadOnlyList<NotificationRecipientRefDto> recipients, DateTimeOffset? expires = null,
		Dictionary<string, NotificationVariableValueDto>? variables = null, string? relativeLink = null)
	{
		if (scope == null || recipients.Count == 0) return Unavailable(context);
		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (string.IsNullOrWhiteSpace(school)) return Unavailable(context);
		variables ??= new();
		variables["school_name"] = new(NotificationVariableType.Text, school);
		return new(true, null, context.SourceRevision, relativeLink ?? "/dashboard?openNotifications=1",
			variables, recipients, expires, [new(scope, recipients)]);
	}

	internal static NotificationSourceSnapshot Unavailable(NotificationIntentContext context) =>
		new(false, NotificationErrorCodes.SourceUnavailable, context.SourceRevision, null,
			new Dictionary<string, NotificationVariableValueDto>(), []);
}
