using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

internal sealed record StudentLifecycleNotificationRecord(Guid TargetId, NotificationSourceScopeDto Scope, string Revision);

[RemoteService(false)]
public sealed class StudentLifecycleNotificationRecords(IRepository<AdmissionParentRegistration, Guid> parentGrants,
	IRepository<AdmissionApplication, Guid> applications, IRepository<AdmissionOffering, Guid> offerings,
	IRepository<AdmissionCycle, Guid> cycles, IRepository<StudentOnboardingCase, Guid> cases,
	IRepository<StudentCredentialEmailRequest, Guid> deliveries, IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal static string? SourceFor(string eventKey) => eventKey switch
	{
		ParentRegistrationReadyForReview => ParentRegistrationSource,
		OnboardingCaseReady => OnboardingCaseSource,
		OnboardingLoginDeliveryFailed => OnboardingLoginDeliverySource,
		_ => null
	};

	internal static string LinkFor(string sourceType, Guid targetId) => sourceType switch
	{
		ParentRegistrationSource => $"/student/admissions/applications/{targetId:D}",
		OnboardingCaseSource => $"/student/onboarding/setup?case={targetId:D}",
		OnboardingLoginDeliverySource => $"/student/onboarding/setup?case={targetId:D}&view=credentials",
		_ => throw new ArgumentOutOfRangeException(nameof(sourceType))
	};

	internal Task<StudentLifecycleNotificationRecord?> ReadAsync(Guid tenantId, string sourceType, Guid sourceId, CancellationToken token) => sourceType switch
	{
		ParentRegistrationSource => ReadRegistrationAsync(tenantId, sourceId, token),
		OnboardingCaseSource or OnboardingLoginDeliverySource => ReadOnboardingAsync(tenantId, sourceType, sourceId, token),
		_ => Task.FromResult<StudentLifecycleNotificationRecord?>(null)
	};

	internal async Task<IQueryable<AdmissionParentRegistration>> RegistrationsAsync(Guid tenantId) =>
		(await parentGrants.GetQueryableAsync()).Where(grant => grant.TenantId == tenantId && !grant.IsDeleted && grant.HandedInAt != null);

	internal async Task<IQueryable<StudentCredentialEmailRequest>> DeliveriesAsync(Guid tenantId) =>
		(await deliveries.GetQueryableAsync()).Where(delivery => delivery.TenantId == tenantId && !delivery.IsDeleted && delivery.RequestedByUserId != null);

	private async Task<StudentLifecycleNotificationRecord?> ReadRegistrationAsync(Guid tenantId, Guid id, CancellationToken token)
	{
		var query = from grant in await RegistrationsAsync(tenantId)
			join application in await applications.GetQueryableAsync() on grant.ApplicationId equals application.Id
			join offering in await offerings.GetQueryableAsync() on application.AdmissionOfferingId equals offering.Id
			join cycle in await cycles.GetQueryableAsync() on offering.AdmissionCycleId equals cycle.Id
			where grant.Id == id && grant.Status == "ReadyForReview" &&
				application.TenantId == tenantId && !application.IsDeleted && application.FinalizedAt == null &&
				application.Status != AdmissionApplicationStatus.Rejected && application.Status != AdmissionApplicationStatus.Withdrawn &&
				application.Status != AdmissionApplicationStatus.OfferDeclined && application.Status != AdmissionApplicationStatus.Enrolled &&
				application.Status != AdmissionApplicationStatus.AdmissionFinalized &&
				offering.TenantId == tenantId && !offering.IsDeleted && cycle.TenantId == tenantId && !cycle.IsDeleted
			select new { application.Id, cycle.AcademicYearId, offering.BoardId, offering.MediumId, offering.StandardId };
		var record = await queries.SingleOrDefaultAsync(query, token);
		return record == null ? null : new(record.Id, new(record.AcademicYearId, record.BoardId, record.MediumId, record.StandardId), "ready");
	}

	private async Task<StudentLifecycleNotificationRecord?> ReadOnboardingAsync(Guid tenantId, string sourceType, Guid id, CancellationToken token)
	{
		var scoped = (await cases.GetQueryableAsync()).Where(item => item.TenantId == tenantId && !item.IsDeleted && item.Status != StudentOnboardingStatus.Cancelled);
		var query = sourceType == OnboardingCaseSource
			? scoped.Where(item => item.Id == id && !item.IsHistoricalBackfill && item.Status != StudentOnboardingStatus.Completed)
				.Select(item => new { Item = item, Attempt = 0 })
			: from delivery in await DeliveriesAsync(tenantId)
			  join item in scoped on delivery.CaseId equals item.Id
			  where delivery.Id == id && delivery.Status == "Failed" && delivery.StudentId == item.StudentId
			  select new { Item = item, Attempt = delivery.AttemptCount };
		var record = await queries.SingleOrDefaultAsync(query.Select(row => new { row.Item.Id,
			row.Item.AcademicYearId, row.Item.IntendedBoardId, row.Item.IntendedMediumId, row.Item.IntendedStandardId, row.Item.DivisionId, row.Attempt }), token);
		return record == null ? null : new(record.Id, new(record.AcademicYearId, record.IntendedBoardId, record.IntendedMediumId,
			record.IntendedStandardId, record.DivisionId), sourceType == OnboardingCaseSource ? "ready" : record.Attempt.ToString(CultureInfo.InvariantCulture));
	}
}
