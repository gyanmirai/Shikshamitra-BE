using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionPublicationPopulationReader(
	IRepository<AdmissionApplication, Guid> applications,
	IAdmissionInquiryRepository inquiries,
	AdmissionApplicationScopeAccessService applicationScope,
	AdmissionInquiryScopeAccessService inquiryScope,
	IPermissionChecker permissions) : ApplicationService, ITransientDependency
{
	internal sealed record VisiblePopulation(IQueryable<AdmissionApplication> Applications, IQueryable<AdmissionInquiry> Inquiries);

	internal async Task<VisiblePopulation?> GetVisiblePopulationAsync(IQueryable<AdmissionOffering> linked)
	{
		if (!await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View) ||
			!await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Edit) ||
			!await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View) ||
			!await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)) return null;
		var scoped = await applicationScope.GetScopedOfferingsAsync();
		if (await AsyncExecuter.AnyAsync(linked.Where(row => !scoped.Any(allowed => allowed.Id == row.Id)))) return null;
		var authorizedApplications = await applicationScope.GetScopedApplicationsAsync();
		var authorizedInquiries = await inquiryScope.GetScopedQueryAsync();
		var allApplications = (await applications.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			linked.Any(offering => offering.Id == row.AdmissionOfferingId));
		var allInquiries = (await inquiries.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			linked.Any(offering => offering.Id == row.AdmissionOfferingId));
		if (await AsyncExecuter.AnyAsync(allApplications.Where(row => !authorizedApplications.Any(allowed => allowed.Id == row.Id))) ||
			await AsyncExecuter.AnyAsync(allInquiries.Where(row => !authorizedInquiries.Any(allowed => allowed.Id == row.Id)))) return null;

		return new(authorizedApplications, authorizedInquiries);
	}

	internal async Task<Dictionary<Guid, List<AdmissionPublicationVersionCountDto>>> ReadAsync(VisiblePopulation scope,
		List<AdmissionOffering> offerings, Dictionary<Guid, int> family, AdmissionFormPurpose? purpose)
	{
		var ids = offerings.Select(row => row.Id).ToArray();
		var pins = (await inquiries.GetVersionMetadataAsync()).Where(row => row.AdmissionOfferingId.HasValue &&
			Enumerable.Contains(ids, row.AdmissionOfferingId.Value) && scope.Inquiries.Any(allowed => allowed.Id == row.Id));
		// Aggregate before materialization. Pin JSON contains only configuration IDs, never questions or answers.
		var inquiryCounts = await AsyncExecuter.ToListAsync(pins.GroupBy(row => new { row.AdmissionOfferingId, row.PinJson, row.CapturedDefinition })
			.Select(group => new { group.Key, Count = group.Count() }));
		var offeringPins = offerings.ToDictionary(row => row.Id, row =>
			(Initial: row.GetProperty<string>(AdmissionIntakeVersions.InitialProperty), Current: AdmissionIntakeVersions.Current(row)));
		var buckets = new Dictionary<(Guid OfferingId, int? Version), AdmissionPublicationVersionCountDto>();
		AdmissionPublicationVersionCountDto Bucket(Guid offeringId, Guid? definitionId)
		{
			int? version = definitionId.HasValue && family.TryGetValue(definitionId.Value, out var found) ? found : null;
			var key = (offeringId, version);
			if (!buckets.TryGetValue(key, out var row)) buckets.Add(key, row = new() { Version = version });
			return row;
		}
		foreach (var group in inquiryCounts)
		{
			var offering = group.Key.AdmissionOfferingId!.Value;
			var id = FromInquiry(offering, purpose, group.Key.CapturedDefinition, group.Key.PinJson, offeringPins[offering]);
			Bucket(offering, id).InquiryCount += group.Count;
		}
		var selected = scope.Applications.Where(app => Enumerable.Contains(ids, app.AdmissionOfferingId) &&
			app.Status != AdmissionApplicationStatus.Rejected && app.Status != AdmissionApplicationStatus.Withdrawn &&
			app.Status != AdmissionApplicationStatus.OfferDeclined);
		if (purpose == AdmissionFormPurpose.Inquiry)
		{
			// Direct Registration and transferred or unavailable source inquiries cannot establish an Inquiry version.
			var rows = from app in selected
				join pin in pins on new { Id = app.InquiryId, OfferingId = (Guid?)app.AdmissionOfferingId }
					equals new { Id = (Guid?)pin.Id, OfferingId = pin.AdmissionOfferingId } into matches
				from pin in matches.DefaultIfEmpty()
				group app by new { app.AdmissionOfferingId, HasSource = pin.AdmissionOfferingId.HasValue, Pin = pin.PinJson,
					Captured = pin.CapturedDefinition,
					Finalized = app.Status == AdmissionApplicationStatus.AdmissionFinalized || app.Status == AdmissionApplicationStatus.Enrolled }
					into grouped
				select new { grouped.Key, Count = grouped.Count() };
			foreach (var group in await AsyncExecuter.ToListAsync(rows))
			{
				var offering = group.Key.AdmissionOfferingId;
				var id = group.Key.HasSource ? FromInquiry(offering, purpose, group.Key.Captured, group.Key.Pin, offeringPins[offering]) : null;
				AddApplications(Bucket(offering, id), group.Key.Finalized, group.Count);
			}
		}
		else
		{
			var groups = selected.GroupBy(app => new { app.AdmissionOfferingId, DefinitionId = purpose == null ? app.WorkflowDefinitionId : app.FormDefinitionId,
				Finalized = app.Status == AdmissionApplicationStatus.AdmissionFinalized || app.Status == AdmissionApplicationStatus.Enrolled })
				.Select(group => new { group.Key, Count = group.Count() });
			foreach (var group in await AsyncExecuter.ToListAsync(groups))
				AddApplications(Bucket(group.Key.AdmissionOfferingId, group.Key.DefinitionId), group.Key.Finalized, group.Count);
		}
		return buckets.GroupBy(item => item.Key.OfferingId).ToDictionary(group => group.Key,
			group => group.Select(item => item.Value).OrderBy(row => row.Version ?? int.MaxValue).ToList());
	}

	private static void AddApplications(AdmissionPublicationVersionCountDto bucket, bool finalized, int count)
	{
		if (finalized) bucket.FinalizedCount += count;
		else bucket.InProgressCount += count;
	}

	private static Guid? FromInquiry(Guid offeringId, AdmissionFormPurpose? purpose, string? capturedId, string? pin,
		(string? Initial, AdmissionIntakeVersions Current) offering)
	{
		if (purpose == AdmissionFormPurpose.Inquiry && capturedId != null)
			return Guid.TryParse(capturedId, out var exact) ? exact : null;
		var saved = pin ?? offering.Initial;
		try
		{
			// The original configuration was locked by first usage. Before the first switch, legacy inquiries
			// resolve against that same current setup. Once preserved, the old version remains authoritative.
			var versions = saved == null ? offering.Current : JsonSerializer.Deserialize<AdmissionIntakeVersions>(saved);
			return versions?.OfferingId != offeringId ? null : purpose switch
			{
				AdmissionFormPurpose.Registration => versions.RegistrationFormId,
				AdmissionFormPurpose.Inquiry => versions.InquiryFormId,
				_ => versions.WorkflowId
			};
		}
		catch (JsonException) { return null; }
	}
}
