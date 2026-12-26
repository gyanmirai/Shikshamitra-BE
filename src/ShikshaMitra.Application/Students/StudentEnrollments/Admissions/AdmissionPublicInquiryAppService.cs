using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[Authorize, RemoteService(false)]
public partial class AdmissionPublicInquiryAppService(
	IRepository<AdmissionPublicInquiryLink, Guid> links,
	IRepository<AdmissionCycle, Guid> cycles,
	IRepository<AdmissionOffering, Guid> offerings,
	IRepository<AdmissionFormDefinition, Guid> forms,
	IRepository<AdmissionFormSectionDefinition, Guid> formSections,
	IRepository<AdmissionFormFieldDefinition, Guid> formFields,
	IRepository<AdmissionActivity, Guid> activities,
	AdmissionInquiryPeopleService people,
	AdmissionInquiryAppService inquiryService,
	IRepository<EducationBoard, Guid> boards,
	IRepository<EducationMedium, Guid> mediums,
	IRepository<EducationMediumStage, Guid> academicStages,
	IRepository<Standard, Guid> standards,
	AdmissionInquiryAvailabilityService availabilityService,
	CommunicationAppService communications,
	IDataFilter dataFilter, SchoolIdentityReadService schoolIdentity,
	SchoolIdentityDocumentService identityDocuments,
	IDataProtectionProvider dataProtection) : ApplicationService, IAdmissionPublicInquiryAppService
{
	private const string LinkUnavailable = "Admissions.PublicInquiry.LinkUnavailable";
	private const string CopyTokenUnavailable = "Admissions.PublicInquiry.CopyTokenUnavailable";

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View)]
	public async Task<List<AdmissionPublicInquiryLinkDto>> GetLinksAsync()
	{
		var canViewCycles = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Admissions.View);
		var canViewForms = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View);
		var tenantId = CurrentTenant.Id;
		var linkQuery = await links.GetQueryableAsync();
		var cycleQuery = (await cycles.GetQueryableAsync())
			.Where(cycle => canViewCycles && cycle.TenantId == tenantId);
		if (canViewCycles)
		{
			var studentScope = LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>();
			var (hasAllAcademicYears, academicYearIds) = await studentScope.GetCurrentUserAcademicYearScopeAsync();
			if (!hasAllAcademicYears)
				cycleQuery = cycleQuery.Where(cycle => Enumerable.Contains(academicYearIds, cycle.AcademicYearId));
		}
		var formQuery = (await forms.GetQueryableAsync())
			.Where(form => canViewForms && form.Purpose == AdmissionFormPurpose.Inquiry);

		var rows = await AsyncExecuter.ToListAsync(
			from link in linkQuery
			join cycle in cycleQuery on link.AdmissionCycleId equals cycle.Id into matchingCycles
			from cycle in matchingCycles.DefaultIfEmpty()
			join form in formQuery on link.InquiryFormDefinitionId equals (Guid?)form.Id into matchingForms
			from form in matchingForms.DefaultIfEmpty()
			orderby link.CreationTime descending
			select new { Link = link, CycleName = cycle == null ? null : cycle.Name, FormName = form == null ? null : form.Name });

		return rows.Select(row => Map(row.Link, row.CycleName ?? string.Empty, row.FormName ?? string.Empty)).ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View)]
	public async Task<List<AdmissionPublicInquiryLinkOptionDto>> GetLinkOptionsAsync(Guid admissionCycleId)
	{
		if ((await cycles.FindAsync(admissionCycleId))?.Status != AdmissionCycleStatus.Published) return [];
		var available = await people.GetCurrentInquiryOfferingsQueryAsync(admissionCycleId);
		var formQuery = await forms.GetQueryableAsync();
		return await AsyncExecuter.ToListAsync((from offering in available
			join form in formQuery on offering.InquiryFormDefinitionId equals form.Id
			where form.Status == AdmissionFormStatus.Published && form.Purpose == AdmissionFormPurpose.Inquiry
			select new AdmissionPublicInquiryLinkOptionDto { CounsellorAssignmentProfileId = null, InquiryFormDefinitionId = form.Id }).Distinct());
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Add)]
	[UnitOfWork(isTransactional: true)]
	public async Task<AdmissionPublicInquiryLinkCreatedDto> CreateLinkAsync(CreateAdmissionPublicInquiryLinkDto input)
	{
		await LazyServiceProvider.LazyGetRequiredService<AdmissionVersionDeploymentService>().LockAsync();
		if (input.AdmissionCycleId == Guid.Empty || !input.InquiryFormDefinitionId.HasValue ||
			string.IsNullOrWhiteSpace(input.Name) || !Enum.IsDefined(input.Source))
			throw new BusinessException(AdmissionIntakeProfileErrorCodes.InvalidConfiguration);
		if (input.ExpiresAtUtc.HasValue && input.ExpiresAtUtc.Value.ToUniversalTime() <= Clock.Now.ToUniversalTime())
			throw new BusinessException(AdmissionErrorCodes.PublicInquiryExpiryInvalid);
		var cycle = await cycles.FindAsync(input.AdmissionCycleId);
		if (cycle?.Status != AdmissionCycleStatus.Published)
			throw new BusinessException(AdmissionErrorCodes.InquiryCycleNotFound);
		await EnsurePublishedInquiryFormAsync(input.InquiryFormDefinitionId!.Value);
		var activeOfferings = await people.GetCurrentInquiryOfferingsQueryAsync(cycle.Id);
		if (!await AsyncExecuter.AnyAsync(activeOfferings.Where(offering => offering.InquiryFormDefinitionId == input.InquiryFormDefinitionId)))
			throw new BusinessException(AdmissionErrorCodes.PublicInquiryOfferingRequired,
				"Choose a published inquiry form linked to an accessible active Offering in this period.").WithData("PeriodName", cycle.Name);
		await EnsureLinkNameAvailableAsync(input.Name);
		var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
		var link = new AdmissionPublicInquiryLink(GuidGenerator.Create(), CurrentTenant.Id,
			cycle.Id, null, input.Name, Hash(token), input.Source,
			input.SourceDetail, input.ExpiresAtUtc, input.InquiryFormDefinitionId);
		link.SetPublicToken(link.TokenHash, TokenProtector(link).Protect(token));
		await links.InsertAsync(link, autoSave: true);
		var result = new AdmissionPublicInquiryLinkCreatedDto
		{
			Token = token, Id = link.Id, AdmissionCycleId = link.AdmissionCycleId,
			CounsellorAssignmentProfileId = link.CounsellorAssignmentProfileId,
			InquiryFormDefinitionId = link.InquiryFormDefinitionId,
			Name = link.Name, Source = link.Source, SourceDetail = link.SourceDetail,
			ExpiresAtUtc = link.ExpiresAtUtc, IsActive = link.IsActive,
			CanCopy = true,
			ConcurrencyStamp = link.ConcurrencyStamp
		};
		return result;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Add)]
	[UnitOfWork(isTransactional: true)]
	public async Task<AdmissionPublicInquiryLinkDto> RenameLinkAsync(Guid id, RenameAdmissionPublicInquiryLinkDto input)
	{
		var link = await links.FindAsync(id) ?? throw new EntityNotFoundException(typeof(AdmissionPublicInquiryLink), id);
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) || link.ConcurrencyStamp != input.ConcurrencyStamp)
			throw new BusinessException(AdmissionIntakeProfileErrorCodes.ConcurrencyConflict);
		await EnsureLinkNameAvailableAsync(input.Name, id);
		link.Rename(input.Name);
		await links.UpdateAsync(link, autoSave: true);
		return Map(link);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Add)]
	public async Task<AdmissionPublicInquiryLinkTokenDto> GetCopyTokenAsync(Guid id)
	{
		var link = await FindActiveTenantLinkAsync(id);
		var protectedToken = link.FindProtectedToken();
		if (!string.IsNullOrEmpty(protectedToken))
		{
			try
			{
				var token = TokenProtector(link).Unprotect(protectedToken);
				if (string.Equals(Hash(token), link.TokenHash, StringComparison.Ordinal))
					return new AdmissionPublicInquiryLinkTokenDto { Token = token };
			}
			catch (Exception exception) when (exception is CryptographicException or FormatException)
			{
				// The key may no longer be available. An explicit regeneration can replace this token.
			}
		}
		throw new BusinessException(CopyTokenUnavailable);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Add)]
	[UnitOfWork(isTransactional: true)]
	public async Task<AdmissionPublicInquiryLinkDto> RegenerateLinkAsync(Guid id, RegenerateAdmissionPublicInquiryLinkDto input)
	{
		await LazyServiceProvider.LazyGetRequiredService<IAdmissionPublicInquirySubmissionLock>()
			.AcquireAsync(CurrentTenant.Id, id);
		var link = await FindActiveTenantLinkAsync(id);
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) || link.ConcurrencyStamp != input.ConcurrencyStamp)
			throw new BusinessException(AdmissionIntakeProfileErrorCodes.ConcurrencyConflict);
		var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
		link.SetPublicToken(Hash(token), TokenProtector(link).Protect(token));
		await links.UpdateAsync(link, autoSave: true);
		return Map(link);
	}

	private async Task<AdmissionPublicInquiryLink> FindActiveTenantLinkAsync(Guid id)
	{
		var tenantId = CurrentTenant.Id;
		var link = await links.FindAsync(item => item.Id == id && item.TenantId == tenantId)
			?? throw new EntityNotFoundException(typeof(AdmissionPublicInquiryLink), id);
		if (!link.CanAccept(Clock.Now))
			throw new BusinessException(LinkUnavailable);
		return link;
	}

	private IDataProtector TokenProtector(AdmissionPublicInquiryLink link) =>
		dataProtection.CreateProtector("AdmissionPublicInquiryLink.v1", link.TenantId?.ToString("D") ?? "host", link.Id.ToString("D"));

	private async Task EnsureLinkNameAvailableAsync(string name, Guid? excludingId = null)
	{
		var tenantId = CurrentTenant.Id;
		var normalizedName = name.Trim().ToUpperInvariant();
		await LazyServiceProvider.LazyGetRequiredService<IAdmissionPublicInquiryLinkNameLock>()
			.AcquireAsync(tenantId, normalizedName);
		var query = await links.GetQueryableAsync();
		var names = await AsyncExecuter.ToListAsync(query.Where(link => link.TenantId == tenantId &&
			!link.IsDeleted && (!excludingId.HasValue || link.Id != excludingId.Value)).Select(link => link.Name));
		if (names.Any(existing => string.Equals(existing.Trim().ToUpperInvariant(), normalizedName, StringComparison.Ordinal)))
			throw new BusinessException(AdmissionErrorCodes.PublicInquiryLinkNameExists,
				"An inquiry link with this name already exists. Enter a different name.");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Add)]
	public async Task<AdmissionPublicInquiryLinkDto> SetLinkFormAsync(Guid id,
		SetAdmissionPublicInquiryLinkFormDto input)
	{
		await LazyServiceProvider.LazyGetRequiredService<AdmissionVersionDeploymentService>().LockAsync();
		var link = await links.FindAsync(id) ??
			throw new EntityNotFoundException(typeof(AdmissionPublicInquiryLink), id);
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) ||
			link.ConcurrencyStamp != input.ConcurrencyStamp)
			throw new BusinessException(AdmissionIntakeProfileErrorCodes.ConcurrencyConflict);
		await EnsurePublishedInquiryFormAsync(input.InquiryFormDefinitionId);
		link.SetInquiryForm(input.InquiryFormDefinitionId);
		await links.UpdateAsync(link, autoSave: true);
		return Map(link);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Add)]
	public async Task RevokeLinkAsync(Guid id, string concurrencyStamp)
	{
		var link = await links.FindAsync(id) ?? throw new EntityNotFoundException(typeof(AdmissionPublicInquiryLink), id);
		if (string.IsNullOrWhiteSpace(concurrencyStamp) || link.ConcurrencyStamp != concurrencyStamp)
			throw new BusinessException(AdmissionIntakeProfileErrorCodes.ConcurrencyConflict);
		link.Revoke();
		await links.UpdateAsync(link, autoSave: true);
	}

	[AllowAnonymous]
	public async Task<PublicAdmissionInquiryContextDto> GetPublicAsync(string token, Guid? offeringId = null)
	{
		var (link, cycle) = await ResolveLinkAsync(token);
		var context = new PublicAdmissionInquiryContextDto
		{
			AdmissionCycleName = cycle.Name,
			Source = link.Source
		};
		using (CurrentTenant.Change(link.TenantId))
		{
			context.AcademicOptions = await GetAcademicOptionsAsync(cycle);
			await SetBrandingAsync(context, token, null, null, null, cycle.AcademicYearId);
			var choices = await GetLinkOfferingsAsync(link);
			var evaluatedAvailability = new Dictionary<Guid, AdmissionInquiryAvailability>();
			foreach (var offering in choices.OrderBy(item => item.Name))
			{
				var academic = context.AcademicOptions.FirstOrDefault(item => item.StandardId == offering.StandardId &&
					item.MediumId == offering.MediumId && item.BoardId == offering.BoardId);
				if (academic == null) continue;
				var available = await availabilityService.ReadForPublicAsync(offering);
				evaluatedAvailability[offering.Id] = available;
				context.Offerings.Add(new PublicAdmissionInquiryOfferingDto
				{
					Id = offering.Id, AdmissionCycleId = cycle.Id, AdmissionCycleName = cycle.Name,
					BoardId = academic.BoardId, BoardName = academic.BoardName,
					MediumId = academic.MediumId, MediumName = academic.MediumName,
					StandardId = academic.StandardId, StandardName = academic.StandardName,
					Name = offering.Name, Code = offering.Code, Track = offering.Track,
					CanCreateInquiry = available.CanCreateInquiry, UnavailableReason = available.Reason
				});
			}
			if (!offeringId.HasValue) return context;
			var selected = choices.FirstOrDefault(item => item.Id == offeringId.Value) ??
				throw new BusinessException(AdmissionApplicationErrorCodes.OfferingNotAvailable,
					"Admission is not open for this class.");
			if (evaluatedAvailability.TryGetValue(selected.Id, out var selectedAvailability))
				AdmissionInquiryAvailabilityService.EnsureAvailable(selectedAvailability);
			else await availabilityService.EnsureAvailableForPublicAsync(selected);
			await SetBrandingAsync(context, token, offeringId, selected.BoardId, selected.MediumId, cycle.AcademicYearId);
			var formId = selected.InquiryFormDefinitionId ??
				throw new BusinessException(AdmissionErrorCodes.OfferingConfigurationIncomplete);
			var form = await forms.GetAsync(formId);
			var sections = await formSections.GetListAsync(item => item.FormDefinitionId == formId);
			var fields = await formFields.GetListAsync(item => item.FormDefinitionId == formId);
			var projected = AdmissionPublicInquirySchema.Project(AdmissionFormAppService.Map(form, sections, fields));
			context.Form = JsonSerializer.Deserialize<PublicAdmissionInquiryFormDto>(JsonSerializer.Serialize(projected))!;
			var academicChoices = LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryAcademicOptionsService>();
			foreach (var field in context.Form.Sections.SelectMany(section => section.Fields))
				if (AdmissionFormMasterDataValidator.TrySource(AdmissionAcademicFormOptions.OptionsJson(field.Code, field.FieldType, field.OptionsJson), out var key, out _) && AdmissionAcademicFormOptions.IsAcademic(key))
				{
					field.OptionsSourceJson = AdmissionAcademicFormOptions.OptionsJson(field.Code, field.FieldType, field.OptionsJson);
					field.OptionsJson = AdmissionAcademicFormOptions.SerializeOptions(await academicChoices.ForPublicOfferingAsync(key, selected));
				}
		}
		return context;
	}

	private async Task SetBrandingAsync(PublicAdmissionInquiryContextDto context, string token, Guid? offeringId,
		Guid? boardId, Guid? mediumId, Guid? yearId)
	{
		var branding = await schoolIdentity.ReadAsync(boardId, mediumId, yearId, signature: false);
		var prefix = $"/api/public/admission-inquiries/{token}/branding/";
		var query = offeringId.HasValue ? $"?offeringId={offeringId}" : "";
		context.LogoUrl = branding.Effective["logo"].Asset == null ? null : prefix + "0" + query;
		context.BannerUrl = branding.Effective["banner"].Asset == null ? null : prefix + "1" + query;
	}

	[AllowAnonymous]
	public async Task<SchoolIdentityAssetDownloadDto> GetPublicBrandingAssetAsync(string token, SchoolIdentityAssetKind kind, Guid? offeringId = null)
	{
		if (kind is not (SchoolIdentityAssetKind.Logo or SchoolIdentityAssetKind.Banner)) throw new BusinessException(LinkUnavailable);
		var (link, cycle) = await ResolveLinkAsync(token);
		using var tenantScope = CurrentTenant.Change(link.TenantId);
		AdmissionOffering? offering = null;
		if (offeringId.HasValue)
		{
			offering = (await GetLinkOfferingsAsync(link)).FirstOrDefault(item => item.Id == offeringId.Value)
				?? throw new BusinessException(LinkUnavailable);
			await availabilityService.EnsureAvailableForPublicAsync(offering);
		}
		var branding = await schoolIdentity.ReadAsync(offering?.BoardId, offering?.MediumId, cycle.AcademicYearId, signature: false);
		var file = branding.Effective[kind.ToString().ToLowerInvariant()].Asset ?? throw new BusinessException(LinkUnavailable);
		var snapshot = SchoolIdentityDocumentService.Snapshot(branding, link.TenantId!.Value);
		var bytes = await identityDocuments.LoadAsync(snapshot);
		return new() { Content = kind == SchoolIdentityAssetKind.Logo ? bytes.Logo! : bytes.Banner!, ContentType = file.ContentType, FileName = file.FileName };
	}

	[AllowAnonymous]
	public Task<PublicAdmissionInquiryReceiptDto> SubmitPublicAsync(string token, SubmitPublicAdmissionInquiryDto input) => SubmitCoreAsync(token, input);

	private async Task<PublicAdmissionInquiryReceiptDto> SubmitCoreAsync(string token, SubmitPublicAdmissionInquiryDto input, Guid? siblingStudentId = null)
	{
		var units = LazyServiceProvider.LazyGetRequiredService<IUnitOfWorkManager>();
		using var submission = units.Begin(requiresNew: units.Current?.Options.IsTransactional != true, isTransactional: true);
		var (link, cycle) = await ResolveLinkAsync(token);
		if (siblingStudentId.HasValue) EnsureVerifiedParentTenant(link.TenantId);
		input.FormValues ??= [];
		if (!input.ConsentToContact)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Consent to be contacted is required.");
		using (CurrentTenant.Change(link.TenantId))
		{
			var parentService = siblingStudentId.HasValue ? LazyServiceProvider.LazyGetRequiredService<AdmissionPublicInquiryVerifiedParentService>() : null;
			AdmissionPublicInquiryVerifiedParentService.Child? verifiedChild = null;
			if (parentService != null)
			{
				input.GuardianPhone = AdmissionPublicInquiryVerifiedParentService.NormalizePhone(input.GuardianPhone);
				verifiedChild = await parentService.RequireChildAsync(link.TenantId!.Value, siblingStudentId!.Value, input.GuardianPhone, input.GuardianEmail);
			}
			var offering = (await GetLinkOfferingsAsync(link)).FirstOrDefault(item => item.Id == input.AdmissionOfferingId) ??
				throw new BusinessException(AdmissionApplicationErrorCodes.OfferingNotAvailable,
					"Admission is not open for this class.");
			if (input.BoardId != offering.BoardId || input.MediumId != offering.MediumId || input.StandardId != offering.StandardId)
				throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
					"Choose the board, medium and class belonging to this admission option.");
			await availabilityService.EnsureAvailableForPublicAsync(offering);
			var sourceId = offering.InquiryFormDefinitionId ?? throw new BusinessException(AdmissionErrorCodes.OfferingConfigurationIncomplete);
			var currentForm = await forms.GetAsync(sourceId);
			var submittedForm = currentForm;
			var staleForm = input.ExpectedInquiryFormId.HasValue && input.ExpectedInquiryFormId != sourceId;
			if (staleForm)
			{
				// A lost response can be retried after publication. Use the original schema only to verify a saved request.
				var previous = input.RequestId.HasValue ? await forms.FindAsync(input.ExpectedInquiryFormId!.Value) : null;
				if (previous == null || !AdmissionFormVersionFamilyService.AreSuccessiveVersions(previous, currentForm)) throw StalePublicForm();
				submittedForm = previous;
			}
			var source = AdmissionFormAppService.Map(submittedForm,
				await formSections.GetListAsync(section => section.FormDefinitionId == submittedForm.Id),
				await formFields.GetListAsync(field => field.FormDefinitionId == submittedForm.Id));
			var projected = AdmissionPublicInquirySchema.Project(source);
			input = AdmissionPublicInquirySubmissionStore.ProjectInput(input, source, projected);
			var fingerprint = AdmissionPublicInquirySubmissionStore.Fingerprint(input, projected);
			if (verifiedChild != null)
				fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"verified-parent:v1:{CurrentUser.Id:N}:{verifiedChild.StudentId:N}:{verifiedChild.FamilyId:N}:{verifiedChild.ApplicantId:N}:{verifiedChild.LinkId:N}:{verifiedChild.Relationship}:{fingerprint}")));
			var submissionLock = LazyServiceProvider.LazyGetRequiredService<IAdmissionPublicInquirySubmissionLock>();
			await submissionLock.AcquireSubmissionAsync(link.TenantId, cycle.Id, link.Id, input.RequestId, fingerprint);
			// Re-read scalar eligibility after waiting, including whether this token is still current.
			var now = Clock.Now;
			var institutionDate = AdmissionCycleWindowEvaluator.GetInstitutionDate(now);
			var tokenHash = Hash(token);
			if (!await AsyncExecuter.AnyAsync((await links.GetQueryableAsync()).Where(item => item.Id == link.Id && item.IsActive &&
				item.TokenHash == tokenHash &&
				item.AdmissionCycleId == cycle.Id && item.InquiryFormDefinitionId == link.InquiryFormDefinitionId &&
				(!item.ExpiresAtUtc.HasValue || item.ExpiresAtUtc > now))) ||
				!await AsyncExecuter.AnyAsync((await cycles.GetQueryableAsync()).Where(item => item.Id == cycle.Id && item.Status == AdmissionCycleStatus.Published &&
					item.StartDate.Date <= institutionDate && item.EndDate.Date >= institutionDate)) ||
				!await AsyncExecuter.AnyAsync((await offerings.GetQueryableAsync()).Where(item => item.Id == offering.Id && item.IsActive &&
					item.AdmissionCycleId == cycle.Id && item.InquiryFormDefinitionId == sourceId && item.EntryMode != AdmissionEntryMode.DirectRegistration)) ||
				!await AsyncExecuter.AnyAsync((await forms.GetQueryableAsync()).Where(item => item.Id == sourceId && item.Status == AdmissionFormStatus.Published && item.Purpose == AdmissionFormPurpose.Inquiry)))
				throw new BusinessException(LinkUnavailable);
			await availabilityService.EnsureAvailableForPublicAsync(offering);
			if (verifiedChild != null) await parentService!.ValidateSourceAsync(verifiedChild, input.GuardianPhone, input.GuardianEmail);
			var previousReceipt = await LazyServiceProvider.LazyGetRequiredService<AdmissionPublicInquirySubmissionStore>()
				.FindReceiptAsync(link, input.RequestId, fingerprint);
			if (previousReceipt != null)
			{
				await submission.CompleteAsync();
				return previousReceipt;
			}
			if (staleForm) throw StalePublicForm();
			var details = link.SourceDetail ?? link.Name;
			if (!string.IsNullOrWhiteSpace(input.ClassInterest))
				details = $"{details}; Class interest: {input.ClassInterest.Trim()}";
			if (details.Length > 512) details = details[..512];
			{
				var captureInput = new CreateAdmissionInquiryDto
				{
					AdmissionCycleId = cycle.Id,
					AdmissionOfferingId = offering.Id,
					BoardId = input.BoardId, MediumId = input.MediumId, StandardId = input.StandardId,
					ApplicantFirstName = input.ApplicantFirstName?.Trim() ?? string.Empty,
					ApplicantLastName = input.ApplicantLastName?.Trim(),
					ApplicantName = string.Join(" ", new[] { input.ApplicantFirstName, input.ApplicantLastName }
						.Where(value => !string.IsNullOrWhiteSpace(value))).Trim(),
					GuardianFirstName = input.GuardianFirstName?.Trim() ?? string.Empty,
					GuardianLastName = input.GuardianLastName?.Trim(),
					GuardianPhone = input.GuardianPhone?.Trim() ?? string.Empty,
					GuardianEmail = input.GuardianEmail?.Trim(),
					Phone = input.GuardianPhone?.Trim() ?? string.Empty,
					PreferredLanguageCode = input.PreferredLanguageCode?.Trim() ?? "en",
					Source = link.Source,
					SourceDetail = details,
					FormValues = input.FormValues
				};
				var inquiry = verifiedChild == null
					? await inquiryService.CreateFromPublicLinkAsync(captureInput, null, offering.InquiryFormDefinitionId)
					: await inquiryService.CreateFromVerifiedParentAsync(captureInput, verifiedChild, offering.InquiryFormDefinitionId);
				var inquiryRepository = LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionInquiry, Guid>>();
				var captured = await inquiryRepository.GetAsync(inquiry.Id);
				AdmissionPublicInquirySubmissionStore.Capture(captured, link.Id, input.RequestId, fingerprint);
				AdmissionInquiryAcknowledgementEmailDispatcher.Request(captured);
				await inquiryRepository.UpdateAsync(captured, autoSave: false);
				await communications.RecordPublicInquiryConsentAsync(captured, link.Id);
				await activities.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("PublicInquiryConsent", "Guardian consented to admission inquiry contact.",
					inquiry.ApplicantId, null, inquiry.Id,
					JsonSerializer.Serialize(new { LinkId = link.Id, ConsentToContact = true })), autoSave: true);
				await submission.CompleteAsync();
				return new PublicAdmissionInquiryReceiptDto(captured.InquiryNumber);
			}
		}
	}

	private static BusinessException StalePublicForm() => new(AdmissionErrorCodes.OfferingConcurrencyConflict,
		"The Inquiry form was updated. Reload the form before submitting.");

	private async Task<List<AdmissionOffering>> GetLinkOfferingsAsync(AdmissionPublicInquiryLink link)
	{
		var candidates = (await offerings.GetQueryableAsync()).Where(item =>
			item.AdmissionCycleId == link.AdmissionCycleId && item.EntryMode != AdmissionEntryMode.DirectRegistration);
		if (!link.InquiryFormDefinitionId.HasValue) return await AsyncExecuter.ToListAsync(candidates);
		var source = await forms.GetAsync(link.InquiryFormDefinitionId.Value);
		var successors = await forms.GetListAsync(form => form.Code == source.Code && form.Version > source.Version &&
			form.Status == AdmissionFormStatus.Published && form.Purpose == AdmissionFormPurpose.Inquiry);
		var approved = successors.Where(form => form.HasProperty(AdmissionFormVersionFamilyService.AppliedReview))
			.Select(form => (Guid?)form.Id).Append(source.Id).ToArray();
		return await AsyncExecuter.ToListAsync(candidates.Where(offering => Enumerable.Contains(approved, offering.InquiryFormDefinitionId)));
	}

	private async Task<List<PublicAdmissionInquiryAcademicOptionDto>> GetAcademicOptionsAsync(AdmissionCycle cycle)
	{
		var query = from board in await boards.GetQueryableAsync()
			join medium in await mediums.GetQueryableAsync() on board.Id equals medium.EducationBoardId
			join stage in await academicStages.GetQueryableAsync() on medium.Id equals stage.EducationMediumId
			join standard in await standards.GetQueryableAsync() on stage.Id equals standard.EducationMediumStageId
			where board.AcademicYearId == cycle.AcademicYearId
			select new { BoardId = board.Id, board.Type, MediumId = medium.Id, MediumName = medium.Name,
				StandardId = standard.Id, StandardName = standard.Name };
		return (await AsyncExecuter.ToListAsync(query)).Select(item => new PublicAdmissionInquiryAcademicOptionDto
		{
			BoardId = item.BoardId, BoardName = item.Type.ToString(), MediumId = item.MediumId,
			MediumName = item.MediumName, StandardId = item.StandardId, StandardName = item.StandardName
		}).ToList();
	}

	private async Task<(AdmissionPublicInquiryLink Link, AdmissionCycle Cycle)> ResolveLinkAsync(string token)
	{
		if (string.IsNullOrWhiteSpace(token) || token.Length != 64)
			throw new BusinessException(LinkUnavailable);
		AdmissionPublicInquiryLink? link;
		using (dataFilter.Disable<IMultiTenant>())
			link = await links.FindAsync(item => item.TokenHash == Hash(token));
		if (link == null || !link.CanAccept(Clock.Now))
			throw new BusinessException(LinkUnavailable);
		using (CurrentTenant.Change(link.TenantId))
		{
			var cycle = await cycles.FindAsync(link.AdmissionCycleId);
			if (cycle?.Status != AdmissionCycleStatus.Published ||
				AdmissionCycleWindowEvaluator.Evaluate(cycle.Status, cycle.StartDate, cycle.EndDate, Clock.Now) != AdmissionCycleWindowStatus.Open)
				throw new BusinessException(LinkUnavailable);
			if (link.InquiryFormDefinitionId.HasValue &&
				await forms.FindAsync(link.InquiryFormDefinitionId.Value) is not
				{ Status: AdmissionFormStatus.Published, Purpose: AdmissionFormPurpose.Inquiry })
				throw new BusinessException(LinkUnavailable);
			return (link, cycle);
		}
	}

	private static string Hash(string token) =>
		Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

	private async Task EnsurePublishedInquiryFormAsync(Guid formId)
	{
		if (formId == Guid.Empty || await forms.FindAsync(formId) is not
			{ Status: AdmissionFormStatus.Published, Purpose: AdmissionFormPurpose.Inquiry })
			throw new BusinessException(AdmissionApplicationErrorCodes.ConfigurationNotPublished,
				"Choose a published Inquiry form for this link.");
	}

	private static AdmissionPublicInquiryLinkDto Map(AdmissionPublicInquiryLink link,
		string? cycleName = null, string? formName = null) => new()
	{
		Id = link.Id,
		AdmissionCycleId = link.AdmissionCycleId,
		AdmissionCycleName = cycleName,
		CounsellorAssignmentProfileId = link.CounsellorAssignmentProfileId,
		InquiryFormDefinitionId = link.InquiryFormDefinitionId,
		InquiryFormName = formName,
		Name = link.Name,
		Source = link.Source,
		SourceDetail = link.SourceDetail,
		ExpiresAtUtc = link.ExpiresAtUtc,
		IsActive = link.IsActive,
		CanCopy = !string.IsNullOrEmpty(link.FindProtectedToken()),
		ConcurrencyStamp = link.ConcurrencyStamp
	};
}
