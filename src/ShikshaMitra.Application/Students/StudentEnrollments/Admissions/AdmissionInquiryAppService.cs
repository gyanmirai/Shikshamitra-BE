using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[Authorize, RemoteService(false)]
public class AdmissionInquiryAppService : ApplicationService, IAdmissionInquiryAppService
{
	private readonly IRepository<AdmissionInquiry, Guid> inquiryRepository;
	private readonly IRepository<AdmissionApplication, Guid> applicationRepository;
	private readonly IRepository<AdmissionCycle, Guid> cycleRepository;
	private readonly IRepository<AdmissionOffering, Guid> offeringRepository;
	private readonly IRepository<Standard, Guid> standardRepository;
	private readonly IRepository<AdmissionInquiryManagement, Guid> managementRepository;
	private readonly IRepository<AdmissionInquiryFollowUp, Guid> followUpRepository;
	private readonly AdmissionInquiryScopeAccessService scopeAccess;
	private readonly AdmissionApplicationScopeAccessService applicationScope;

	// Resolve operation-specific dependencies only when the operation needs them.
	private IRepository<AdmissionFamily, Guid> FamilyRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionFamily, Guid>>();
	private IRepository<AdmissionGuardian, Guid> GuardianRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionGuardian, Guid>>();
	private IRepository<AdmissionApplicant, Guid> ApplicantRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionApplicant, Guid>>();
	private AdmissionOfferingRuntimeService OfferingRuntimeService => LazyServiceProvider.LazyGetRequiredService<AdmissionOfferingRuntimeService>();
	private IRepository<AdmissionFormDefinition, Guid> FormRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionFormDefinition, Guid>>();
	private IRepository<AdmissionFormFieldDefinition, Guid> FormFieldRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>();
	private IRepository<AdmissionFormSectionDefinition, Guid> FormSectionRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionFormSectionDefinition, Guid>>();
	private AdmissionApplicationFormValidator FormValidator => LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationFormValidator>();
	private IRepository<AdmissionActivity, Guid> ActivityRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionActivity, Guid>>();
	private IAdmissionReferenceSequenceRepository ReferenceSequenceRepository => LazyServiceProvider.LazyGetRequiredService<IAdmissionReferenceSequenceRepository>();
	private AdmissionDirectFamilyMatchService FamilyMatchService => LazyServiceProvider.LazyGetRequiredService<AdmissionDirectFamilyMatchService>();
	private AdmissionInquiryPolicyResolver PolicyResolver => LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryPolicyResolver>();
	private AdmissionInquiryRuntimeService InquiryRuntime => LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryRuntimeService>();
	private AdmissionInquiryFormEditService FormEditService => LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryFormEditService>();
	private AdmissionInquiryAvailabilityService InquiryAvailability => LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryAvailabilityService>();
	private ICommunicationAppService CommunicationService => LazyServiceProvider.LazyGetRequiredService<ICommunicationAppService>();

	public AdmissionInquiryAppService(
		IRepository<AdmissionInquiry, Guid> inquiryRepository,
		IRepository<AdmissionApplication, Guid> applicationRepository,
		IRepository<AdmissionCycle, Guid> cycleRepository,
		IRepository<AdmissionOffering, Guid> offeringRepository,
		IRepository<Standard, Guid> standardRepository,
		IRepository<AdmissionInquiryManagement, Guid> managementRepository,
		IRepository<AdmissionInquiryFollowUp, Guid> followUpRepository,
		AdmissionInquiryScopeAccessService scopeAccess,
		AdmissionApplicationScopeAccessService applicationScope
	)
	{
		this.inquiryRepository = inquiryRepository;
		this.applicationRepository = applicationRepository;
		this.cycleRepository = cycleRepository;
		this.offeringRepository = offeringRepository;
		this.standardRepository = standardRepository;
		this.managementRepository = managementRepository;
		this.followUpRepository = followUpRepository;
		this.scopeAccess = scopeAccess;
		this.applicationScope = applicationScope;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)]
	public async Task<int> CountOpenForDashboardAsync(Guid yearId, Guid? boardId, Guid? mediumId, Guid? standardId, Guid? divisionId) =>
		await AsyncExecuter.CountAsync(await BuildFilteredQueryAsync(new AdmissionInquiryListInput
		{
			DashboardOpenOnly = true, AcademicYearId = yearId, BoardId = boardId, MediumId = mediumId,
			StandardId = standardId, DivisionId = divisionId
		}));

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)]
	internal async Task<(int Overdue, int DueToday)> CountDashboardFollowUpsAsync(AdmissionInquiryListInput input,
		ShikshaMitra.Students.Dashboard.StudentDashboardTaskDates dates)
	{
		var inquiries = await BuildFilteredQueryAsync(input);
		// The earliest scheduled follow-up wins, even when several are due for the same inquiry.
		var due = (await followUpRepository.GetQueryableAsync())
			.Where(row => row.Status == AdmissionInquiryFollowUpStatus.Scheduled && row.ScheduledAt < dates.NextSchoolDay &&
				inquiries.Any(inquiry => inquiry.Id == row.InquiryId))
			.GroupBy(row => row.InquiryId).Select(group => group.Min(row => row.ScheduledAt));
		var counts = await AsyncExecuter.FirstOrDefaultAsync(due.GroupBy(_ => 1)
			.Select(group => new { Total = group.Count(), Overdue = group.Count(time => time < dates.Now) }));
		return counts == null ? (0, 0) : (counts.Overdue, counts.Total - counts.Overdue);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)]
	public async Task<PagedResultDto<AdmissionInquiryDto>> GetListAsync(AdmissionInquiryListInput input)
	{
		using var tracking = inquiryRepository.DisableTracking();
		var query = await BuildFilteredQueryAsync(input);
		var now = Clock.Now.ToUniversalTime();
		var count = await AsyncExecuter.CountAsync(query);
		query = ApplySorting(query, input.Sorting);
		var rows = await AsyncExecuter.ToListAsync(query.Skip(input.SkipCount).Take(input.MaxResultCount));
		if (rows.Count == 0) return new PagedResultDto<AdmissionInquiryDto>(count, []);
		var linkedFamilyApplicants = await ReadScopedFamilyApplicantsAsync(rows.Where(row => row.FamilyId.HasValue).Select(row => row.FamilyId!.Value));
		var possibleSiblingIds = await LazyServiceProvider.LazyGetRequiredService<AdmissionInquirySiblingMatchService>().FindPossibleInquiryIdsAsync(rows);

		var inquiryIds = rows.Select(row => row.Id).ToArray();
		var inquiries = await inquiryRepository.GetQueryableAsync();
		var management = await managementRepository.GetQueryableAsync();
		var cycles = await cycleRepository.GetQueryableAsync();
		var offerings = await offeringRepository.GetQueryableAsync();
		var yearQuery = await LazyServiceProvider.LazyGetRequiredService<IRepository<ShikshaMitra.TenantSettings.AcademicYears.AcademicYear, Guid>>().GetQueryableAsync();
		var standards = AdmissionStandardLabelQuery.ForList(await standardRepository.GetQueryableAsync(), yearQuery);
		var references = (await AsyncExecuter.ToListAsync(
			from inquiry in inquiries
			where Enumerable.Contains(inquiryIds, inquiry.Id)
			join state in management on inquiry.Id equals state.InquiryId into managementRows
			from state in managementRows.DefaultIfEmpty()
			join cycle in cycles on inquiry.AdmissionCycleId equals cycle.Id into cycleRows
			from cycle in cycleRows.DefaultIfEmpty()
			join offering in offerings on inquiry.AdmissionOfferingId equals (Guid?)offering.Id into offeringRows
			from offering in offeringRows.DefaultIfEmpty()
			join standard in standards on offering.StandardId equals standard.Id into standardRows
			from standard in standardRows.DefaultIfEmpty()
			select new
			{
				inquiry.Id,
				Management = state,
				CycleName = cycle == null ? null : cycle.Name,
				OfferingCode = offering == null ? null : offering.Code,
				BoardId = offering == null ? (Guid?)null : offering.BoardId,
				MediumId = offering == null ? (Guid?)null : offering.MediumId,
				StandardId = offering == null ? (Guid?)null : offering.StandardId,
				StandardName = standard == null ? null : standard.Name
			})).ToDictionary(row => row.Id);
		var linkedApplications = (await AsyncExecuter.ToListAsync((await applicationRepository.GetQueryableAsync())
			.Where(application => application.InquiryId.HasValue && Enumerable.Contains(inquiryIds, application.InquiryId.Value))
			.Select(application => new { application.Id, application.InquiryId, application.CreationTime })))
			.GroupBy(application => application.InquiryId!.Value)
			.ToDictionary(group => group.Key, group => group.OrderByDescending(application => application.CreationTime).First().Id);
		var openFollowUps = await followUpRepository.GetListAsync(followUp =>
			Enumerable.Contains(inquiryIds, followUp.InquiryId) && followUp.Status == AdmissionInquiryFollowUpStatus.Scheduled);
		var followUpsByInquiry = openFollowUps.GroupBy(followUp => followUp.InquiryId)
			.ToDictionary(group => group.Key, group => group.OrderBy(followUp => followUp.ScheduledAt).ToList());

		return new PagedResultDto<AdmissionInquiryDto>(count, rows.Select(row =>
		{
			var reference = references.GetValueOrDefault(row.Id);
			var dto = Map(row, reference?.Management, followUpsByInquiry.GetValueOrDefault(row.Id) ?? [],
				reference?.CycleName, reference?.OfferingCode, now: now);
			dto.BoardId = reference?.BoardId;
			dto.MediumId = reference?.MediumId;
			dto.StandardId = reference?.StandardId;
			dto.StandardName = reference?.StandardName;
			var applicationId = linkedApplications.GetValueOrDefault(row.Id);
			dto.ApplicationId = applicationId == Guid.Empty ? null : applicationId;
			dto.IsTransferred |= dto.ApplicationId.HasValue;
			dto.HasLinkedSiblings = row.FamilyId.HasValue && linkedFamilyApplicants.TryGetValue(row.FamilyId.Value, out var familyApplicants) && familyApplicants.Any(id => id != row.ApplicantId);
			dto.HasPossibleSiblingMatch = !dto.IsTransferred && possibleSiblingIds.Contains(row.Id);
			return dto;
		}).ToList());
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)]
	public async Task<AdmissionInquiryDto> GetAsync(Guid id) => await ReadDetailAsync(await GetInquiryAsync(id));

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)]
	public async Task<AdmissionInquirySiblingMatchesDto> GetSiblingMatchesAsync(Guid id)
	{
		var inquiry = await GetInquiryAsync(id);
		var detail = await ReadDetailAsync(inquiry);
		var matches = await LazyServiceProvider.LazyGetRequiredService<AdmissionInquirySiblingMatchService>().ReadMatchesAsync(inquiry);
		if (detail.IsTransferred) foreach (var match in matches) match.CanLinkFamily = false;
		detail.HasPossibleSiblingMatch = !detail.HasLinkedSiblings && matches.Any(match => match.CanLinkFamily);
		return new() { Inquiry = detail, Matches = matches };
	}

	private async Task<AdmissionInquiryDto> ReadDetailAsync(AdmissionInquiry inquiry, AdmissionInquiryFormEditService.Context? loaded = null)
	{
		var cycleName = await AsyncExecuter.FirstOrDefaultAsync((await cycleRepository.GetQueryableAsync())
			.Where(cycle => cycle.Id == inquiry.AdmissionCycleId).Select(cycle => cycle.Name));
		var result = Map(inquiry, cycleName: cycleName);
		result.ApplicationId = (await applicationRepository.FindAsync(application => application.InquiryId == inquiry.Id))?.Id;
		result.IsTransferred |= result.ApplicationId.HasValue;
		if (inquiry.AdmissionOfferingId.HasValue && (loaded?.Offering ?? await offeringRepository.FindAsync(inquiry.AdmissionOfferingId.Value)) is { } offering)
		{
			result.AdmissionOfferingCode = offering.Code;
			result.BoardId = offering.BoardId; result.MediumId = offering.MediumId; result.StandardId = offering.StandardId;
			var boardQuery = await LazyServiceProvider.LazyGetRequiredService<IRepository<ShikshaMitra.TenantSettings.EducationBoards.EducationBoard, Guid>>().GetQueryableAsync();
			result.StandardName = await AsyncExecuter.FirstOrDefaultAsync(AdmissionStandardLabelQuery.ForDetail(await standardRepository.GetQueryableAsync(), boardQuery)
				.Where(standard => standard.Id == offering.StandardId).Select(standard => standard.Name));
		}
		var applicant = loaded != null ? loaded.Applicant : inquiry.ApplicantId.HasValue ? await ApplicantRepository.FindAsync(inquiry.ApplicantId.Value) : null;
		var family = loaded != null ? loaded.Family : inquiry.FamilyId.HasValue ? await FamilyRepository.FindAsync(inquiry.FamilyId.Value) : null;
		var guardian = loaded != null ? loaded.Guardian : family?.PrimaryGuardianId is Guid guardianId ? await GuardianRepository.FindAsync(guardianId) : null;
		if (applicant != null && AdmissionSiblingFamilyLink.HasOwnContact(applicant))
		{
			guardian = AdmissionSiblingFamilyLink.OwnGuardian(applicant);
			result.NormalizedPhone = guardian!.Mobile;
			result.Email = guardian.Email;
		}
		if (inquiry.FamilyId.HasValue)
		{
			var linked = await ReadScopedFamilyApplicantsAsync([inquiry.FamilyId.Value]);
			result.HasLinkedSiblings = linked.TryGetValue(inquiry.FamilyId.Value, out var ids) && ids.Any(id => id != inquiry.ApplicantId);
		}
		if (applicant != null)
		{
			result.ApplicantFirstName = applicant.FirstName; result.ApplicantLastName = applicant.LastName; result.ApplicantDateOfBirth = applicant.DateOfBirth;
			result.ParentRelationship = AdmissionSiblingParentSelection.ReadRelationship(applicant);
			result.PrimaryContactRelationship = AdmissionPrimaryContactSelection.ReadRelationship(applicant);
			result.GuardianResponsibilityConfirmed = AdmissionPrimaryContactSelection.GuardianResponsibilityConfirmed(applicant);
		}
		if (guardian != null)
		{
			result.GuardianFirstName = guardian.FirstName; result.GuardianLastName = guardian.LastName;
		}
		var siblingProof = applicant == null ? null : AdmissionSiblingParentSelection.ReadConfirmation(applicant);
		result.SiblingFamilyConfirmed = siblingProof is { ConfirmedBy: not null } && siblingProof.ConfirmedBy != Guid.Empty && siblingProof.SourceApplicantId != applicant!.Id;
		// Confirming an already pending inquiry explicitly selects the saved parent as its primary contact.
		// Selecting a sibling during intake keeps the inquiry's own configured email answer.
		var useInquiryEmail = result.SiblingFamilyConfirmed && inquiry.FormResponseDefinitionId.HasValue &&
			!(AdmissionPrimaryContactSelection.HasSelection(applicant!) && result.PrimaryContactRelationship == siblingProof!.Relationship);
		if (result.SiblingFamilyConfirmed)
		{
			result.GuardianFirstName = (string?)AdmissionFormBindingRegistry.GetValue("Guardian.FirstName", applicant!, guardian);
			result.GuardianLastName = (string?)AdmissionFormBindingRegistry.GetValue("Guardian.LastName", applicant!, guardian);
			result.NormalizedPhone = (string?)AdmissionFormBindingRegistry.GetValue("Guardian.Mobile", applicant!, guardian) ?? string.Empty;
			if (!useInquiryEmail)
				result.Email = (string?)AdmissionFormBindingRegistry.GetValue("Guardian.Email", applicant!, guardian);
			result.MainSchoolContact = AdmissionFamilyContactCapture.ReadMainContact(applicant!);
		}
		if (inquiry.FormResponseDefinitionId is not Guid formId ||
			string.IsNullOrWhiteSpace(inquiry.FormResponseSnapshotJson)) return result;
		var snapshot = JsonSerializer.Deserialize<Dictionary<string, string>>(
			inquiry.FormResponseSnapshotJson);
		if (snapshot == null) return result;
		var answers = new Dictionary<string, string>(snapshot, StringComparer.OrdinalIgnoreCase);
		var sameForm = loaded?.FormId == formId;
		var fields = sameForm ? loaded!.Fields : await FormFieldRepository.GetListAsync(field => field.FormDefinitionId == formId);
		var sections = sameForm && loaded!.Sections != null ? loaded.Sections : await FormSectionRepository.GetListAsync(section => section.FormDefinitionId == formId);
		if (useInquiryEmail)
		{
			// Old snapshots copied the saved parent's email over the selected role's authored answer.
			var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var field in fields)
				if (answers.TryGetValue(string.IsNullOrWhiteSpace(field.BindingKey) ? field.Code : field.BindingKey!, out var raw))
					values[field.Code] = AdmissionApplicationValueConverter.Unwrap(raw);
			var visible = FormValidator.GetVisibleInquiryFieldCodes(fields, sections, values);
			var contact = AdmissionInquiryConfiguredFields.ResolveContact(fields, values, siblingProof!.Relationship, activeFieldCodes: visible);
			if (contact.EmailField is { } emailField)
			{
				var key = string.IsNullOrWhiteSpace(emailField.BindingKey) ? emailField.Code : emailField.BindingKey!;
				if (values.GetValueOrDefault(emailField.Code, string.Empty) != (inquiry.Email ?? string.Empty))
					answers[key] = JsonSerializer.Serialize(inquiry.Email);
			}
		}
		if (result.SiblingFamilyConfirmed)
			foreach (var field in fields)
			{
				var binding = AdmissionFormBindingRegistry.Metadata.TryGetValue(field.BindingKey ?? string.Empty, out var metadata)
					? metadata.Key : AdmissionInquiryConfiguredFields.ReservedBinding(field.Code, field.BindingKey);
				if (useInquiryEmail && binding == "Guardian.Email") continue;
				if (binding is "Guardian.FirstName" or "Guardian.LastName" or "Guardian.Mobile" or "Guardian.Email" or "Inquiry.ParentRelationship")
					answers[string.IsNullOrWhiteSpace(field.BindingKey) ? field.Code : field.BindingKey] = JsonSerializer.Serialize(AdmissionFormBindingRegistry.GetValue(binding, applicant!, guardian));
			}
		// Older intake forms captured mandatory identity outside the form response. A sibling's
		// optional inquiry email must never be filled from the verified account profile here.
		var selectedParentEmailBinding = siblingProof?.Relationship == "father" ? "Father.Email" : "Mother.Email";
		foreach (var field in fields.Where(field => field.BindingType == AdmissionFormBindingType.System && !string.IsNullOrWhiteSpace(field.BindingKey)))
		{
			if (useInquiryEmail && (field.BindingKey == "Guardian.Email" || field.BindingKey == selectedParentEmailBinding)) continue;
			if (!answers.ContainsKey(field.BindingKey!) && applicant != null)
				answers[field.BindingKey!] = JsonSerializer.Serialize(AdmissionFormBindingRegistry.GetValue(field.BindingKey!, applicant, guardian));
		}
		if ((sameForm ? loaded!.Form : await FormRepository.FindAsync(formId)) is { } formDefinition)
			result.FormDefinition = AdmissionApplicationFormService.MapDefinition(formDefinition, sections, fields);
		var sectionOrder = sections.ToDictionary(section => section.Id, section => section.DisplayOrder);
		result.FormResponseDefinitionId = formId;
		result.FormValues = fields.Select(field => new AdmissionFormValueDto
		{
			FieldCode = field.Code,
			ValueJson = answers.GetValueOrDefault(string.IsNullOrWhiteSpace(field.BindingKey) ? field.Code : field.BindingKey!)
		}).ToList();
		result.FormAnswers = fields
			.OrderBy(field => sectionOrder.GetValueOrDefault(field.SectionId))
			.ThenBy(field => field.DisplayOrder)
			.Select(field =>
			{
				var key = string.IsNullOrWhiteSpace(field.BindingKey) ? field.Code : field.BindingKey;
				answers.TryGetValue(key!, out var raw);
				return new AdmissionInquiryFormAnswerDto
				{
					FieldCode = field.Code,
					Label = field.Label,
					Value = DisplayInquiryAnswer(field, raw)
				};
			}).ToList();
		return result;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)]
	public async Task<List<AdmissionInquiryTimelineItemDto>> GetTimelineAsync(Guid id)
	{
		await GetInquiryAsync(id);
		var rows = await ActivityRepository.GetListAsync(activity => activity.InquiryId == id);
		var actors = await LazyServiceProvider.LazyGetRequiredService<StudentJourneyActorReader>().ReadAsync(rows.Select(item => item.CreatorId));
		return rows
			.OrderByDescending(activity => activity.OccurredAt)
			.Select(activity => new AdmissionInquiryTimelineItemDto
			{
				Id = activity.Id,
				ActivityType = activity.ActivityType,
				Description = activity.Description,
				OccurredAt = activity.OccurredAt,
				CreatorId = activity.CreatorId,
				ActorName = StudentJourneyActorMetadata.Name(activity.MetadataJson) ?? StudentJourneyActorReader.Name(actors, activity.CreatorId),
				MetadataJson = activity.MetadataJson
			})
			.ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)]
	public async Task<byte[]> ExportCsvAsync(AdmissionInquiryListInput input)
	{
		var query = ApplySorting(await BuildFilteredQueryAsync(input), input.Sorting);
		var count = await AsyncExecuter.CountAsync(query);
		if (count > 50000)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Narrow the filters before exporting more than 50,000 inquiries.");
		// Export only the scalar columns used by the CSV, including on historical form-heavy inquiries.
		var rows = await AsyncExecuter.ToListAsync(query.Select(row => new
		{
			row.InquiryNumber, row.ApplicantName, row.NormalizedPhone, row.Email,
			row.PreferredLanguageCode, row.Source, row.SourceDetail, row.Status,
			row.CreatorId, row.CreationTime
		}));
		var counsellorNames = await LazyServiceProvider.LazyGetRequiredService<StudentJourneyActorReader>().ReadAsync(rows.Select(row => row.CreatorId));
		var builder = new StringBuilder("Inquiry number,Applicant,Phone,Email,Language,Source,Source details,Status,Captured by,Created at\r\n");
		foreach (var row in rows)
			builder.AppendLine(string.Join(",", new[]
			{
				Csv(row.InquiryNumber), Csv(row.ApplicantName), Csv(row.NormalizedPhone), Csv(row.Email),
				Csv(row.PreferredLanguageCode), Csv(row.Source.ToString()), Csv(row.SourceDetail),
				Csv(AdmissionInquiryStatusRules.Display(row.Status) switch { AdmissionInquiryStatus.New => "Pending", AdmissionInquiryStatus.Interested => "Interested", _ => "Not interested" }), Csv(StudentJourneyActorReader.Name(counsellorNames, row.CreatorId)),
				Csv(row.CreationTime.ToString("O"))
			}));
		return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes(builder.ToString());
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Create)]
	[UnitOfWork(true)]
	public Task<AdmissionInquiryDto> CreateAsync(CreateAdmissionInquiryDto input) =>
		CreateCoreAsync(input, isPublic: false, publicAssignmentProfileId: null);

	[AllowAnonymous, RemoteService(false)]
	public Task<AdmissionInquiryDto> CreateFromPublicLinkAsync(CreateAdmissionInquiryDto input,
		Guid? assignmentProfileId, Guid? inquiryFormDefinitionId = null) =>
		CreateCoreAsync(input, isPublic: true, assignmentProfileId, inquiryFormDefinitionId);

	internal Task<AdmissionInquiryDto> CreateFromVerifiedParentAsync(CreateAdmissionInquiryDto input,
		AdmissionPublicInquiryVerifiedParentService.Child source, Guid? inquiryFormDefinitionId)
	{
		input.ExistingFamilyId = source.FamilyId;
		input.ExistingParentApplicantId = source.ApplicantId;
		input.FamilyLinkOnly = true;
		return CreateCoreAsync(input, true, null, inquiryFormDefinitionId, verifiedParent: source);
	}

	private async Task<AdmissionInquiryDto> CreateCoreAsync(CreateAdmissionInquiryDto input, bool isPublic,
		Guid? publicAssignmentProfileId, Guid? publicFormDefinitionId = null,
		AdmissionPublicInquiryVerifiedParentService.Child? verifiedParent = null)
	{
		if (isPublic && verifiedParent == null && (input.ExistingParentApplicantId.HasValue || input.ExistingFamilyId.HasValue))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput, "Only authorized school staff can confirm an existing parent.");
		if (verifiedParent != null && (!isPublic || !input.FamilyLinkOnly || input.ExistingFamilyId != verifiedParent.FamilyId || input.ExistingParentApplicantId != verifiedParent.ApplicantId))
			throw AdmissionPublicInquiryVerifiedParentService.Denied();
		if (!Enum.IsDefined(input.Source))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Choose a valid inquiry source.");
		if (!input.AdmissionOfferingId.HasValue)
			throw new BusinessException(AdmissionErrorCodes.InquiryOfferingRequired,
				"Select a class with an open admission offering before capturing an inquiry.");
		var runtime = isPublic
			? await OfferingRuntimeService.GetAvailableForPublicAsync(input.AdmissionOfferingId.Value, input.AdmissionCycleId)
			: await OfferingRuntimeService.GetAvailableAsync(input.AdmissionOfferingId.Value);
		var offering = runtime.Offering;
		var cycle = runtime.Cycle;
		if (offering.EntryMode is not (AdmissionEntryMode.Inquiry or AdmissionEntryMode.Both))
			throw new BusinessException(AdmissionErrorCodes.InquiryEntryNotAllowed,
				"This Admission Offering starts directly with Registration.");
		if (isPublic) await InquiryAvailability.EnsureAvailableForPublicAsync(offering);
		else await InquiryAvailability.EnsureAvailableAsync(offering);
		if (!isPublic) await scopeAccess.EnsureOfferingAccessAsync(offering.Id);
		AdmissionInquiryAcademicSelectionValidator.EnsureMatches(input, offering);
		if (isPublic && (publicAssignmentProfileId.HasValue && offering.CounsellorAssignmentProfileId != publicAssignmentProfileId ||
			(publicFormDefinitionId.HasValue && offering.InquiryFormDefinitionId != publicFormDefinitionId)))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Choose an admission option configured for this public inquiry link.");

		if (!isPublic && input.FormValues.GroupBy(item => item.FieldCode, StringComparer.OrdinalIgnoreCase)
			.Any(group => group.Count() > 1))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Submit each inquiry field once.");
		var values = input.FormValues.GroupBy(item => item.FieldCode, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(group => group.Key, group => UnwrapValue(group.Last().ValueJson), StringComparer.OrdinalIgnoreCase);
		AdmissionFormDto? publicSource = null;
		var inquiryFields = new List<AdmissionFormFieldDefinition>();
		IReadOnlySet<string>? inquiryVisibleFieldCodes = null;
		int? coreFieldPolicyVersion = null;
		var managedPolicy = await PolicyResolver.ResolveAsync(offering?.Id);
		var inquiryFormId = offering?.InquiryFormDefinitionId ?? publicFormDefinitionId;
		if (input.ExpectedInquiryFormId.HasValue && input.ExpectedInquiryFormId != inquiryFormId)
			throw new BusinessException(AdmissionErrorCodes.OfferingConcurrencyConflict,
				"The Inquiry form was updated. Reload the form before saving.");
		if (inquiryFormId.HasValue)
		{
			var form = await FormRepository.FindAsync(inquiryFormId.Value);
			var fields = await FormFieldRepository.GetListAsync(x => x.FormDefinitionId == inquiryFormId.Value);
			var sections = await FormSectionRepository.GetListAsync(section => section.FormDefinitionId == inquiryFormId.Value);
			if (isPublic && form != null)
			{
				publicSource = AdmissionPublicInquirySchema.Project(AdmissionFormAppService.Map(form, sections, fields));
				var allowed = publicSource.Sections.SelectMany(section => section.Fields).Select(field => field.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
				var omitted = fields.Where(field => !allowed.Contains(field.Code)).Select(field => field.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
				input.FormValues.RemoveAll(answer => omitted.Contains(answer.FieldCode));
				foreach (var code in omitted) values.Remove(code);
				if (input.FormValues.GroupBy(answer => answer.FieldCode, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
					throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput, "Submit each inquiry field once.");
				fields = AdmissionEffectiveFormResolver.MaterializeFields(publicSource);
				sections = AdmissionEffectiveFormResolver.MaterializeSections(publicSource);
			}
			inquiryFields = fields;
			coreFieldPolicyVersion = form == null ? null : AdmissionFormMetadataStore.ReadExperience(form).CoreFieldPolicyVersion;
			foreach (var answer in input.FormValues)
			{
				var field = fields.FirstOrDefault(field => string.Equals(field.Code, answer.FieldCode, StringComparison.OrdinalIgnoreCase));
				if (field == null) continue;
				answer.ValueJson = AdmissionFormEmailValueNormalizer.Normalize(field, answer.ValueJson);
				values[answer.FieldCode] = UnwrapValue(answer.ValueJson);
			}
			if (form == null || form.Status != AdmissionFormStatus.Published ||
				(isPublic && form.Purpose != AdmissionFormPurpose.Inquiry))
				throw new BusinessException(AdmissionApplicationErrorCodes.ConfigurationNotPublished);
			{
				var fieldCodes = fields.Select(field => field.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
				if (values.Keys.Any(code => !fieldCodes.Contains(code)))
					throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
						"The inquiry contains a field outside its published form.");
				var validation = FormValidator.ValidateInquiry(fields, sections, values);
				var visibleFields = FormValidator.GetVisibleInquiryFieldCodes(fields, sections, values);
				inquiryVisibleFieldCodes = visibleFields;
				await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryAcademicOptionsService>()
					.ValidateAsync(fields.Where(field => visibleFields.Contains(field.Code)).ToList(), values, offering!, cycle.AcademicYearId, isPublic);
				if (validation.Errors.Count > 0)
					throw new BusinessException(AdmissionApplicationErrorCodes.ValidationFailed)
						.WithData("Fields", string.Join(", ", validation.FieldErrors.Keys));
				// Hidden answers are not an identity or primary-contact selection.
				foreach (var hiddenCode in values.Keys.Where(code => !visibleFields.Contains(code)).ToList()) values.Remove(hiddenCode);
				input.FormValues.RemoveAll(answer => !visibleFields.Contains(answer.FieldCode));
			}
		}
		input.ApplicantName = AdmissionInquiryIdentityFieldResolver.Resolve(values, inquiryFields,
			"Applicant.Name", input.ApplicantName) ?? input.ApplicantName;
		input.ApplicantFirstName = AdmissionInquiryIdentityFieldResolver.Resolve(values, inquiryFields,
			"Applicant.FirstName", input.ApplicantFirstName) ?? input.ApplicantFirstName;
		input.ApplicantLastName = AdmissionInquiryIdentityFieldResolver.Resolve(values, inquiryFields,
			"Applicant.LastName", input.ApplicantLastName);
		input.ApplicantDateOfBirth = AdmissionInquiryIdentityFieldResolver.ResolveDate(values, inquiryFields,
			"Applicant.DateOfBirth", input.ApplicantDateOfBirth);
		input.GuardianFirstName = AdmissionInquiryIdentityFieldResolver.Resolve(values, inquiryFields,
			"Guardian.FirstName", input.GuardianFirstName) ?? input.GuardianFirstName;
		input.GuardianLastName = AdmissionInquiryIdentityFieldResolver.Resolve(values, inquiryFields,
			"Guardian.LastName", input.GuardianLastName);
		input.GuardianPhone = AdmissionInquiryIdentityFieldResolver.Resolve(values, inquiryFields,
			"Guardian.Mobile", input.GuardianPhone) ?? input.GuardianPhone;
		input.GuardianEmail = AdmissionInquiryIdentityFieldResolver.Resolve(values, inquiryFields,
			"Guardian.Email", input.GuardianEmail);
		var configuredFirstName = AdmissionInquiryConfiguredFields.Read(inquiryFields, values, "Applicant.FirstName");
		if (AdmissionInquiryConfiguredFields.Find(inquiryFields, "Applicant.Name") != null && string.IsNullOrWhiteSpace(configuredFirstName))
		{
			input.ApplicantFirstName = input.ApplicantName;
			input.ApplicantLastName = null;
		}
		else if (!string.IsNullOrWhiteSpace(configuredFirstName))
			input.ApplicantName = string.Join(" ", new[] { input.ApplicantFirstName,
				AdmissionInquiryConfiguredFields.Read(inquiryFields, values, "Applicant.MiddleName"), input.ApplicantLastName }.Where(value => !string.IsNullOrWhiteSpace(value)));
		var configuredContact = AdmissionInquiryConfiguredFields.ResolveContact(inquiryFields, values, input.ParentRelationship, activeFieldCodes: inquiryVisibleFieldCodes);
		if (configuredContact.IsConfigured)
		{
			if (input.ExistingParentApplicantId.HasValue && input.ParentRelationship != null && configuredContact.Relationship != null &&
				input.ParentRelationship != configuredContact.Relationship)
				throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput, "Choose the parent configured by this inquiry form.");
			input.GuardianFirstName = configuredContact.Name ?? string.Empty;
			input.GuardianLastName = configuredContact.LastName;
			input.GuardianPhone = configuredContact.Mobile ?? string.Empty;
			input.GuardianEmail = configuredContact.Email;
			input.Email = configuredContact.Email;
			input.ParentRelationship = AdmissionSiblingParentSelection.IsRelationship(configuredContact.Relationship) ? configuredContact.Relationship : null;
		}
		AdmissionInquiryConfiguredFields.ApplyOperationalValues(inquiryFields, values, input, isPublic);
		input.Email ??= input.GuardianEmail;
		AdmissionCoreFieldPolicy.EnsureParentEmail(coreFieldPolicyVersion, input.GuardianEmail);
		if (string.IsNullOrWhiteSpace(input.ApplicantName))
			input.ApplicantName = string.Join(" ", new[] { input.ApplicantFirstName, input.ApplicantLastName }.Where(x => !string.IsNullOrWhiteSpace(x)));
		if (string.IsNullOrWhiteSpace(input.ApplicantFirstName) && !string.IsNullOrWhiteSpace(input.ApplicantName))
			input.ApplicantFirstName = input.ApplicantName;
		var missingIdentity = new[]
		{
			(string.IsNullOrWhiteSpace(input.ApplicantFirstName), "Applicant.FirstName"),
			(string.IsNullOrWhiteSpace(input.GuardianFirstName) && !(!input.FamilyLinkOnly && input.ExistingParentApplicantId.HasValue && !configuredContact.NameIsConfigured), "Guardian.FirstName"),
			(string.IsNullOrWhiteSpace(input.GuardianPhone), "Guardian.Mobile")
		}.Where(item => item.Item1).Select(item => item.Item2).ToList();
		if (missingIdentity.Count > 0)
			throw new BusinessException(AdmissionErrorCodes.InquiryIdentityIncomplete,
				"Applicant and primary guardian identity is incomplete.")
				.WithData("Fields", string.Join(", ", missingIdentity));
		var guardianPhone = AdmissionInquiryPhoneValidator.NormalizeAndValidateIndianMobile(
			input.GuardianPhone);
		if (managedPolicy != null)
		{
			var policy = managedPolicy.Policy;
			if (policy.AllowedSources.Count > 0 && !policy.AllowedSources.Contains(input.Source))
				throw new BusinessException(AdmissionInquiryManagementErrorCodes.SourceNotAllowed);
		}
		var phone = guardianPhone;
		if (isPublic)
			await LazyServiceProvider.LazyGetRequiredService<IAdmissionPublicInquirySubmissionLock>()
				.AcquireIdentityAsync(CurrentTenant.Id, cycle.Id, input.ApplicantName, phone, input.GuardianEmail, input.ExistingFamilyId);
		if (input.ParentRelationship != null && !AdmissionSiblingParentSelection.IsRelationship(input.ParentRelationship) ||
			input.ExistingParentApplicantId.HasValue && (!input.ExistingFamilyId.HasValue || !input.FamilyLinkOnly && input.ParentRelationship == null) ||
			input.ExistingFamilyId.HasValue && input.ParentRelationship != null && !input.ExistingParentApplicantId.HasValue ||
			input.FamilyLinkOnly && (!input.ExistingFamilyId.HasValue || !input.ExistingParentApplicantId.HasValue) ||
			isPublic && verifiedParent == null && input.ExistingParentApplicantId.HasValue || input.ExistingFamilyId.HasValue && input.CreateSeparateFamily)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput, "Only authorized school staff can confirm an existing parent. Choose Father or Mother.");
		var query = await inquiryRepository.GetQueryableAsync();
		var duplicateExists = !isPublic && !input.ExistingFamilyId.HasValue && await AsyncExecuter.AnyAsync(query.Where(x =>
			x.AdmissionCycleId == cycle.Id && x.NormalizedPhone == phone));
		if (duplicateExists)
		{
			if (!input.CreateSeparateFamily) throw new BusinessException(AdmissionErrorCodes.InquiryDuplicate);
			if (string.IsNullOrWhiteSpace(input.DuplicateOverrideReason))
				throw new BusinessException(AdmissionInquiryManagementErrorCodes.DuplicateReasonRequired);
		}
		AdmissionFamily? existingFamily = null;
		AdmissionSiblingParentCandidateDto? selectedParent = null;
		if (input.ExistingFamilyId.HasValue)
		{
			existingFamily = await FamilyRepository.FindAsync(input.ExistingFamilyId.Value);
			if (existingFamily is not { Status: AdmissionFamilyStatus.Active })
				throw new BusinessException(AdmissionApplicantErrorCodes.ApplicantFamilyNotFound);
			var primaryGuardian = existingFamily.PrimaryGuardianId.HasValue
				? await GuardianRepository.FindAsync(existingFamily.PrimaryGuardianId.Value)
				: null;
			if (input.FamilyLinkOnly)
			{
				if (!CurrentUser.Id.HasValue) throw new BusinessException(AdmissionErrorCodes.InquiryFamilyMismatch);
				if (verifiedParent != null)
					await LazyServiceProvider.LazyGetRequiredService<AdmissionPublicInquiryVerifiedParentService>()
						.ValidateSourceAsync(verifiedParent, phone, input.GuardianEmail);
				else
				{
					var contacts = new[] { "Father", "Mother" }.Select(prefix => new AdmissionSiblingParentContactDto
					{
						Relationship = prefix.ToLowerInvariant(), Mobile = AdmissionInquiryConfiguredFields.Read(inquiryFields, values, prefix + ".Mobile"),
						Email = AdmissionInquiryConfiguredFields.Read(inquiryFields, values, prefix + ".Email")
					}).ToList();
					if (input.FamilyContacts?.OtherParent is { } other)
					{
						var contact = contacts.FirstOrDefault(item => item.Relationship == other.Relationship);
						if (contact != null) { contact.Mobile = other.Mobile; contact.Email = other.Email; }
					}
					await FamilyMatchService.ResolveFamilyLinkAsync(existingFamily.Id, input.ExistingParentApplicantId!.Value,
						phone, input.GuardianEmail, contacts, AdmissionErrorCodes.InquiryFamilyMismatch);
					await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryFamilyConfirmationService>()
						.ReadSourceAsync(input.ExistingParentApplicantId.Value, existingFamily.Id);
				}
			}
			else if (input.ExistingParentApplicantId.HasValue)
			{
				if (!CurrentUser.Id.HasValue) throw new BusinessException(AdmissionErrorCodes.InquiryFamilyMismatch);
				selectedParent = await FamilyMatchService.ResolveParentAsync(existingFamily.Id, input.ExistingParentApplicantId.Value,
					input.ParentRelationship, phone, input.GuardianEmail, AdmissionErrorCodes.InquiryFamilyMismatch);
				// Only the verified saved parent may supply contact data absent from the configured form.
				if (!configuredContact.NameIsConfigured)
				{
					input.GuardianFirstName = selectedParent.FirstName;
					input.GuardianLastName = selectedParent.LastName;
				}
				if (!configuredContact.EmailIsConfigured)
					input.GuardianEmail = input.Email = selectedParent.Email;
			}
			if (!input.FamilyLinkOnly && selectedParent == null && (primaryGuardian == null || primaryGuardian.FamilyId != existingFamily.Id ||
				primaryGuardian.Mobile != phone))
				throw new BusinessException(AdmissionErrorCodes.InquiryFamilyMismatch,
					"The selected family's primary guardian does not match this mobile number.");
			if (!input.FamilyLinkOnly && selectedParent == null) await FamilyMatchService.EnsureCanLinkAsync(existingFamily.Id, phone,
				AdmissionErrorCodes.InquiryFamilyMismatch);
		}
		if (input.ParentRelationship != null && existingFamily == null && !isPublic)
		{
			var matches = await FamilyMatchService.FindAccessibleMatchesAsync(phone, input.GuardianEmail);
			if (matches.Count > 0 && !input.CreateSeparateFamily) throw new BusinessException(AdmissionErrorCodes.InquiryDuplicate);
			if (matches.Count > 0 && string.IsNullOrWhiteSpace(input.DuplicateOverrideReason))
				throw new BusinessException(AdmissionInquiryManagementErrorCodes.DuplicateReasonRequired);
		}
		if (isPublic)
			await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryStudentDuplicateGuard>()
				.EnsureDistinctPublicAsync(cycle.Id, existingFamily?.Id, input.ApplicantName, phone, input.GuardianEmail, input.ApplicantDateOfBirth);
		var referenceYear = Clock.Now.ToUniversalTime().Year;
		var inquiryNumber = await LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationNumberingService>()
			.AllocateAsync(cycle.Id, offering?.BoardId, AdmissionReferenceKind.Inquiry);
		var familyNumber = input.ExistingFamilyId.HasValue
			? null
			: AdmissionReferenceNumber.Format(
				AdmissionReferenceKind.Family,
				referenceYear,
				await ReferenceSequenceRepository.IncrementAndGetAsync(referenceYear, AdmissionReferenceKind.Family));
		var family = existingFamily;
		family ??= new AdmissionFamily(GuidGenerator.Create(), CurrentTenant.Id, familyNumber!);
		if (isPublic && existingFamily == null) family.SetProperty("AdmissionPublicCaptureTrust", "unconfirmed");
		var guardian = family.PrimaryGuardianId.HasValue ? await GuardianRepository.FindAsync(family.PrimaryGuardianId.Value) : null;
		var newGuardian = guardian == null;
		if (newGuardian && !input.FamilyLinkOnly) { guardian = new AdmissionGuardian(GuidGenerator.Create(), CurrentTenant.Id, family.Id, input.GuardianFirstName, input.GuardianLastName, input.GuardianPhone, input.GuardianEmail, AdmissionGuardianRelationship.Parent, true); family.SetPrimaryGuardian(guardian.Id); }
		var applicant = new AdmissionApplicant(GuidGenerator.Create(), CurrentTenant.Id, family.Id, input.ApplicantFirstName, null, input.ApplicantLastName, input.ApplicantDateOfBirth, null, null, GuidGenerator.Create());
		if (input.FamilyLinkOnly)
		{
			AdmissionSiblingFamilyLink.CaptureContact(applicant, input.GuardianFirstName, input.GuardianLastName, phone, input.GuardianEmail);
			AdmissionSiblingFamilyLink.Capture(applicant, input.ExistingParentApplicantId!.Value, CurrentUser.Id!.Value, Clock.Now.ToUniversalTime());
			guardian = AdmissionSiblingFamilyLink.OwnGuardian(applicant);
		}
		foreach (var field in inquiryFields.Where(field =>
			field.BindingType == AdmissionFormBindingType.System &&
			!string.IsNullOrWhiteSpace(field.BindingKey) &&
			values.TryGetValue(field.Code, out var value) &&
			!string.IsNullOrWhiteSpace(value)))
		{
			// Keep the verified selected parent contact.
			if (selectedParent != null && field.BindingKey is "Guardian.FirstName" or "Guardian.LastName" or "Guardian.Mobile" or "Guardian.Email") continue;
			if (field.BindingKey == "Family.SiblingStudentIds")
			{
				var siblingIds = AdmissionStudentProfileMapping.ReadSiblings(values[field.Code]) ?? [];
				if (siblingIds.Contains(applicant.ReservedStudentId))
					throw new BusinessException("Admissions:InvalidSiblingSelection");
				await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>().EnsureCanAccessStudentsAsync(siblingIds, nameof(CreateAsync));
			}
			if (field.BindingKey is "Applicant.Name" or "Applicant.FirstName" or "Applicant.MiddleName" or "Applicant.LastName") continue;
			AdmissionFormBindingRegistry.ApplyValue(field.BindingKey!, values[field.Code], applicant, guardian);
		}
		AdmissionInquiryConfiguredFields.ApplyApplicantName(applicant, inquiryFields, values);
		if (selectedParent != null)
		{
			AdmissionSiblingParentSelection.Confirm(applicant, selectedParent, CurrentUser.Id!.Value, Clock.Now.ToUniversalTime(), phone, input.GuardianEmail);
			var prefix = selectedParent.Relationship == "father" ? "Father" : "Mother";
			foreach (var field in inquiryFields.Where(field => field.BindingKey == prefix + ".Name" || field.BindingKey == prefix + ".Mobile"))
			{
				var answer = input.FormValues.FirstOrDefault(value => string.Equals(value.FieldCode, field.Code, StringComparison.OrdinalIgnoreCase));
				if (answer != null) answer.ValueJson = JsonSerializer.Serialize(AdmissionStudentProfileMapping.Read(applicant, field.BindingKey!));
			}
		}
		else if (input.ParentRelationship != null && !isPublic)
		{
			var prefix = input.ParentRelationship == "father" ? "Father" : "Mother";
			AdmissionSiblingParentSelection.CaptureParent(applicant, input.ParentRelationship,
				AdmissionStudentProfileMapping.Read(applicant, prefix + ".Name") ?? string.Join(" ", new[] { input.GuardianFirstName, input.GuardianLastName }.Where(value => !string.IsNullOrWhiteSpace(value))),
				AdmissionStudentProfileMapping.Read(applicant, prefix + ".Mobile") ?? phone,
				AdmissionStudentProfileMapping.Read(applicant, prefix + ".Email") ?? input.GuardianEmail);
			AdmissionFirstParentContactMapping.Apply(applicant, inquiryFields
				.Where(field => field.BindingType == AdmissionFormBindingType.System && field.BindingKey != null && values.ContainsKey(field.Code))
				.GroupBy(field => field.BindingKey!, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(group => group.Key, group => values[group.Last().Code], StringComparer.OrdinalIgnoreCase), guardian);
		}
		if (selectedParent == null && configuredContact.Relationship != null)
			AdmissionPrimaryContactSelection.Capture(applicant, configuredContact.Relationship,
				string.Join(" ", new[] { input.GuardianFirstName, input.GuardianLastName }.Where(value => !string.IsNullOrWhiteSpace(value))),
				phone, input.GuardianEmail, input.GuardianResponsibilityConfirmed, CurrentUser.Id, Clock.Now, isPublic);
		AdmissionFamilyContactCapture.Capture(applicant, input.FamilyContacts, input.ParentRelationship);
		AdmissionPrimaryContactSelection.CaptureMainGuardian(applicant, input.FamilyContacts, input.GuardianResponsibilityConfirmed, CurrentUser.Id, Clock.Now, isPublic);
		if (!input.ExistingFamilyId.HasValue) await FamilyRepository.InsertAsync(family, autoSave: false);
		if (newGuardian && !input.FamilyLinkOnly) await GuardianRepository.InsertAsync(guardian!, autoSave: false);
		await ApplicantRepository.InsertAsync(applicant, autoSave: false);
		var inquiry = new AdmissionInquiry(GuidGenerator.Create(), CurrentTenant.Id, inquiryNumber, cycle.Id, offering?.Id,
			input.ApplicantName, phone, input.Email, input.Source, input.SourceDetail);
		inquiry.SetPreferredLanguage(input.PreferredLanguageCode);
		inquiry.LinkIdentity(family.Id, applicant.Id);
		AdmissionFamilyContactCapture.CopyToInquiry(applicant, inquiry);
		if (verifiedParent != null)
			await LazyServiceProvider.LazyGetRequiredService<AdmissionPublicInquiryVerifiedParentService>()
				.EnsureNewInquiryAsync(inquiry, applicant, verifiedParent);
		AdmissionInquiryFamilyConfirmationService.CaptureProof(inquiry, applicant);
		if (inquiryFormId.HasValue)
		{
			var snapshot = input.FormValues
				.Join(inquiryFields, value => value.FieldCode, field => field.Code,
					(value, field) => new
					{
						Key = string.IsNullOrWhiteSpace(field.BindingKey) ? field.Code : field.BindingKey!,
						value.ValueJson
					}, StringComparer.OrdinalIgnoreCase)
				.GroupBy(value => value.Key, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(group => group.Key, group => group.Last().ValueJson,
					StringComparer.OrdinalIgnoreCase);
			inquiry.RecordFormResponseSnapshot(JsonSerializer.Serialize(snapshot), inquiryFormId);
			if (publicSource != null) AdmissionPublicInquirySchema.Capture(inquiry, publicSource);
		}
		await LazyServiceProvider.LazyGetRequiredService<AdmissionOfferingConfigurationUsageService>().RecordAsync(offering);
		if (offering != null) inquiry.PinIntakeVersions(offering);
		await inquiryRepository.InsertAsync(inquiry, autoSave: false);
		await InquiryRuntime.EnsureManagementAsync(inquiry);
		await ActivityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("InquiryCreated", "Inquiry created", applicant.Id, null, inquiry.Id,
			JsonSerializer.Serialize(new { Managed = managedPolicy != null, IsPublic = isPublic, input.DuplicateOverrideReason, input.ExistingParentApplicantId, input.ParentRelationship })), autoSave: true);
		var createdResult = Map(inquiry);
		if (!isPublic && input.ExistingFamilyId.HasValue)
		{
			var linked = await ReadScopedFamilyApplicantsAsync([family.Id]);
			createdResult.HasLinkedSiblings = linked.TryGetValue(family.Id, out var ids) && ids.Any(id => id != applicant.Id);
		}
		return createdResult;
	}

	private async Task<Dictionary<Guid, List<Guid>>> ReadScopedFamilyApplicantsAsync(IEnumerable<Guid> familyIds)
	{
		var ids = familyIds.Distinct().ToArray();
		if (ids.Length == 0) return [];
		var scopedInquiries = await scopeAccess.GetScopedQueryAsync();
		var scopedApplications = await applicationScope.GetScopedApplicationsAsync();
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View)) scopedApplications = scopedApplications.Where(_ => false);
		var applicants = await ApplicantRepository.GetQueryableAsync();
		applicants = await LazyServiceProvider.LazyGetRequiredService<AdmissionSiblingSourceVisibilityService>().ApplyAsync(applicants);
		var visible = await AsyncExecuter.ToListAsync(applicants.Where(applicant => applicant.TenantId == CurrentTenant.Id &&
			applicant.Status == AdmissionApplicantStatus.Active && Enumerable.Contains(ids, applicant.FamilyId) &&
			(scopedInquiries.Any(inquiry => inquiry.ApplicantId == applicant.Id) || scopedApplications.Any(application => application.ApplicantId == applicant.Id)))
			.Select(applicant => new { applicant.Id, applicant.FamilyId }));
		return visible.GroupBy(applicant => applicant.FamilyId).ToDictionary(group => group.Key, group => group.Select(applicant => applicant.Id).ToList());
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Manage)]
	[UnitOfWork(true)]
	public async Task<AdmissionInquiryDto> ConfirmFamilyAsync(Guid id, ConfirmAdmissionInquiryFamilyDto input)
	{
		await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryFamilyConfirmationService>().ConfirmAsync(id, input);
		return await GetAsync(id);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Manage)]
	public async Task<AdmissionInquiryDto> ConfirmOfferingAsync(Guid id, ConfirmAdmissionInquiryOfferingDto input)
	{
		var inquiry = await GetInquiryAsync(id);
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) ||
			!string.Equals(inquiry.ConcurrencyStamp, input.ConcurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.ConcurrencyConflict);
		if (inquiry.AdmissionOfferingId.HasValue)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidState,
				"This inquiry already has a confirmed offering.");
		var offering = (await OfferingRuntimeService.GetAvailableAsync(input.OfferingId)).Offering;
		await InquiryAvailability.EnsureAvailableAsync(offering);
		await scopeAccess.EnsureOfferingAccessAsync(offering.Id);
		if (offering.AdmissionCycleId != inquiry.AdmissionCycleId ||
			offering.EntryMode is not (AdmissionEntryMode.Inquiry or AdmissionEntryMode.Both))
			throw new BusinessException(AdmissionErrorCodes.InquiryEntryNotAllowed);
		var policyContext = await PolicyResolver.ResolveAsync(offering.Id);
		if (policyContext != null)
		{
			var policy = policyContext.Policy;
			if (policy.AllowedSources.Count > 0 && !policy.AllowedSources.Contains(inquiry.Source))
				throw new BusinessException(AdmissionInquiryManagementErrorCodes.SourceNotAllowed);
		}
		var previousCounsellorId = inquiry.AssignedCounsellorId;
		await LazyServiceProvider.LazyGetRequiredService<AdmissionOfferingConfigurationUsageService>().RecordAsync(offering);
		inquiry.ConfirmOffering(offering.Id);
		inquiry.PinIntakeVersions(offering);

		await inquiryRepository.UpdateAsync(inquiry, false);
		await InquiryRuntime.EnsureManagementAsync(inquiry);
		await ActivityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("InquiryOfferingConfirmed", "Admission offering confirmed after inquiry capture",
			inquiry.ApplicantId, null, inquiry.Id,
			JsonSerializer.Serialize(new { OfferingId = offering.Id, PreviousCounsellorId = previousCounsellorId,
				inquiry.AssignedCounsellorId,
				ConfirmedBy = CurrentUser.Id })), false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return Map(inquiry);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Manage)]
	public async Task<AdmissionInquiryDto> UpdateAsync(Guid id, UpdateAdmissionInquiryDto input)
	{
		var inquiry = await GetInquiryAsync(id);
		if (AdmissionInquiryStatusRules.IsTransferred(inquiry.Status) || await applicationRepository.AnyAsync(application => application.InquiryId == inquiry.Id))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidState,
				"Inquiry details are locked after the application has started.");
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) ||
			!string.Equals(inquiry.ConcurrencyStamp, input.ConcurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.ConcurrencyConflict,
				"This inquiry changed after it was opened. Reload it and try again.");
		if (!Enum.IsDefined(input.Source))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Choose a valid inquiry source.");
		var offeringId = input.AdmissionOfferingId ?? inquiry.AdmissionOfferingId ?? throw new BusinessException(AdmissionErrorCodes.InquiryOfferingRequired);
		if (input.Status.HasValue) AdmissionInquiryRuntimeService.EnsureValidStatusChange(inquiry, input.Status.Value, input.StatusReason);
		var offering = offeringId != inquiry.AdmissionOfferingId
			? (await OfferingRuntimeService.GetAvailableAsync(offeringId)).Offering : await offeringRepository.GetAsync(offeringId);
		if (offeringId == inquiry.AdmissionOfferingId && (input.BoardId.HasValue || input.MediumId.HasValue || input.StandardId.HasValue))
			AdmissionInquiryAcademicSelectionValidator.EnsureMatches(new CreateAdmissionInquiryDto
			{
				AdmissionCycleId = inquiry.AdmissionCycleId, BoardId = input.BoardId ?? offering.BoardId,
				MediumId = input.MediumId ?? offering.MediumId, StandardId = input.StandardId ?? offering.StandardId
			}, offering);
		if (offeringId != inquiry.AdmissionOfferingId)
		{
			await InquiryAvailability.EnsureAvailableAsync(offering);
			await scopeAccess.EnsureOfferingAccessAsync(offering.Id);
			if (offering.AdmissionCycleId != inquiry.AdmissionCycleId || offering.EntryMode == AdmissionEntryMode.DirectRegistration)
				throw new BusinessException(AdmissionErrorCodes.InquiryEntryNotAllowed);
			var newPolicy = await PolicyResolver.ResolveAsync(offering.Id);
			if (newPolicy?.Policy.AllowedSources.Count > 0 && !newPolicy.Policy.AllowedSources.Contains(input.Source))
				throw new BusinessException(AdmissionInquiryManagementErrorCodes.SourceNotAllowed);
			AdmissionInquiryAcademicSelectionValidator.EnsureMatches(new CreateAdmissionInquiryDto
			{
				AdmissionCycleId = inquiry.AdmissionCycleId, BoardId = input.BoardId ?? Guid.Empty,
				MediumId = input.MediumId ?? Guid.Empty, StandardId = input.StandardId ?? Guid.Empty
			}, offering);
		}
		if (offeringId != inquiry.AdmissionOfferingId && inquiry.AdmissionOfferingId is Guid previousOfferingId)
			inquiry.PreservePriorIntakeUsage(await offeringRepository.FindAsync(previousOfferingId));
		var edited = await FormEditService.ApplyAsync(inquiry, input, offering);
		var normalizedPhone = AdmissionInquiryPhoneValidator.NormalizeAndValidateIndianMobile(input.Phone);
		await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryStudentDuplicateGuard>()
			.EnsureDistinctUpdateAsync(inquiry, input.ApplicantName, normalizedPhone, edited.OriginalApplicantDateOfBirth, edited.Applicant?.DateOfBirth);
		var before = new
		{
			inquiry.ApplicantName,
			inquiry.NormalizedPhone,
			inquiry.Email,
			inquiry.Source,
			inquiry.SourceDetail,
			inquiry.PreferredLanguageCode
		};
		inquiry.UpdateDetails(input.ApplicantName, normalizedPhone, input.Email, input.Source,
			input.SourceDetail, input.PreferredLanguageCode);
		if (offering.Id != inquiry.AdmissionOfferingId)
		{
			var configurationUsage = LazyServiceProvider.LazyGetRequiredService<AdmissionOfferingConfigurationUsageService>();
			await configurationUsage.RecordTransferAsync(inquiry.AdmissionOfferingId, offering);
			inquiry.ConfirmOffering(offering.Id);
			inquiry.PinIntakeVersions(offering);
			await InquiryRuntime.RefreshPolicyAsync(inquiry);
		}
		if (input.Status.HasValue)
		{
			var previousStatus = inquiry.Status;
			await InquiryRuntime.UpdateStatusAsync(inquiry, input.Status.Value, input.StatusReason);
			if (previousStatus != inquiry.Status)
				await ActivityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("InquiryStatusChanged", $"Inquiry status changed to {(input.Status == AdmissionInquiryStatus.New ? "Pending" : input.Status == AdmissionInquiryStatus.Interested ? "Interested" : "Not interested")}", inquiry.ApplicantId, null, inquiry.Id,
					JsonSerializer.Serialize(new { PreviousStatus = previousStatus, Status = input.Status, input.StatusReason, Actor = CurrentUser.Id })), false);
		}
		await inquiryRepository.UpdateAsync(inquiry, autoSave: false);
		await ActivityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("InquiryDetailsUpdated", "Inquiry details updated", inquiry.ApplicantId, null, inquiry.Id,
			JsonSerializer.Serialize(new { Before = before, After = input, Actor = CurrentUser.Id })), autoSave: true);
		// Preserve the post-save live scope check before returning the validated data.
		return await ReadDetailAsync(await GetInquiryAsync(inquiry.Id), edited);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Manage)]
	public async Task<AdmissionInquiryDto> SetStatusAsync(Guid id, AdmissionInquiryStatus status, Guid? duplicateOfId = null)
	{
		var inquiry = await GetInquiryAsync(id);
		if (await applicationRepository.AnyAsync(application => application.InquiryId == inquiry.Id))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidState);
		await InquiryRuntime.UpdateStatusAsync(inquiry, status, null);
		await inquiryRepository.UpdateAsync(inquiry, autoSave: true);
		await ActivityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("InquiryStatusChanged", $"Inquiry status changed to {status}", inquiry.ApplicantId, null, inquiry.Id), autoSave: true);
		return Map(inquiry);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Manage)]
	public async Task<AdmissionInquiryDto> MarkContactedAsync(Guid id)
	{
		var inquiry = await GetInquiryAsync(id);
		var contactedAt = Clock.Now;
		inquiry.MarkContacted(contactedAt);
		if (await InquiryRuntime.EnsureManagementAsync(inquiry) is { } state)
		{
			state.RecordContact(contactedAt);
		}
		await inquiryRepository.UpdateAsync(inquiry, autoSave: true);
		await ActivityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("InquiryContacted", "Inquiry marked as contacted", inquiry.ApplicantId, null, inquiry.Id), autoSave: true);
		return Map(inquiry);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Manage)]
	public async Task<System.Collections.Generic.List<AdmissionInquiryDuplicateMatchDto>> DuplicateCheckAsync(AdmissionInquiryDuplicateCheckInput input)
	{
		var scopedOfferings = await applicationScope.GetScopedOfferingsAsync();
		if (!await AsyncExecuter.AnyAsync(scopedOfferings.Where(offering =>
			offering.AdmissionCycleId == input.AdmissionCycleId &&
			(offering.EntryMode == AdmissionEntryMode.Inquiry || offering.EntryMode == AdmissionEntryMode.Both))))
			throw new EntityNotFoundException(typeof(AdmissionCycle), input.AdmissionCycleId);
		var phone = string.Concat((input.GuardianPhone ?? string.Empty).Where(char.IsDigit));
		var parentMatches = await FamilyMatchService.FindAccessibleMatchesAsync(phone, input.GuardianEmail, input.ParentContacts);
		var guardians = await GuardianRepository.GetListAsync(x => x.Mobile == phone || (!string.IsNullOrWhiteSpace(input.GuardianEmail) && x.Email == input.GuardianEmail!.Trim().ToLowerInvariant()));
		var scopedInquiryQuery = await scopeAccess.GetScopedQueryAsync();
		var applicantQuery = await ApplicantRepository.GetQueryableAsync();
		var normalizedName = NormalizeDuplicateName(input.ApplicantName);
		var birthDate = input.ApplicantDateOfBirth?.Date;
		// Name suggestions are bounded within the visible cycle. Exact phone and date-of-birth identity matches below remain independent.
		var nameSuggestions = normalizedName.Length == 0 ? [] : await AsyncExecuter.ToListAsync(applicantQuery
			.Where(applicant => (!birthDate.HasValue || applicant.DateOfBirth == birthDate) &&
				scopedInquiryQuery.Any(inquiry => inquiry.AdmissionCycleId == input.AdmissionCycleId && inquiry.ApplicantId == applicant.Id) &&
				((applicant.FirstName + " " + (applicant.LastName ?? string.Empty)).Trim().ToUpper() == normalizedName ||
				(normalizedName.Length >= 3 && (applicant.FirstName + " " + (applicant.LastName ?? string.Empty)).Trim().ToUpper().Contains(normalizedName))))
			.OrderByDescending(applicant => (applicant.FirstName + " " + (applicant.LastName ?? string.Empty)).Trim().ToUpper() == normalizedName)
			.ThenBy(applicant => applicant.Id).Take(50).Select(applicant => applicant.FamilyId));
		var identityMatches = normalizedName.Length == 0 ? [] : (await AsyncExecuter.ToListAsync(
			scopedInquiryQuery.Where(inquiry => inquiry.AdmissionCycleId == input.AdmissionCycleId &&
				inquiry.ApplicantId.HasValue && inquiry.FamilyId.HasValue &&
				((phone.Length == 10 && inquiry.NormalizedPhone == phone) ||
				(birthDate.HasValue && applicantQuery.Any(applicant =>
					applicant.Id == inquiry.ApplicantId && applicant.DateOfBirth == birthDate))))
			.Select(inquiry => new { inquiry.Id, inquiry.FamilyId, inquiry.ApplicantName })))
			.Where(inquiry => NormalizeDuplicateName(inquiry.ApplicantName) == normalizedName).ToList();
		var identityInquiryIds = identityMatches.Select(inquiry => inquiry.Id).ToHashSet();
		var familyIds = guardians.Select(x => x.FamilyId).Concat(nameSuggestions)
			.Concat(parentMatches.Select(match => match.FamilyId))
			.Concat(identityMatches.Select(inquiry => inquiry.FamilyId!.Value)).Distinct().ToList();
		if (familyIds.Count == 0) return [];
		var familyApplicants = await ApplicantRepository.GetListAsync(x => familyIds.Contains(x.FamilyId));
		if (familyApplicants.Count == 0) return [];
		var applicantIds = familyApplicants.Select(x => x.Id).ToList();
		var scopedInquiries = await AsyncExecuter.ToListAsync(scopedInquiryQuery
			.Where(x => x.ApplicantId.HasValue && applicantIds.Contains(x.ApplicantId.Value)));
		var candidateApplications = await AsyncExecuter.ToListAsync(
			(await applicationScope.GetScopedApplicationsAsync()).Where(application =>
				applicantIds.Contains(application.ApplicantId))
			.Select(application => new { application.ApplicantId, application.AdmissionOfferingId }));
		var candidateOfferingIds = candidateApplications.Select(application => application.AdmissionOfferingId)
			.Distinct().ToList();
		var visibleOfferingIds = candidateOfferingIds.Count == 0 ? new List<Guid>() : await AsyncExecuter.ToListAsync(
			scopedOfferings.Where(offering => candidateOfferingIds.Contains(offering.Id))
				.Select(offering => offering.Id));
		var visibleOfferingIdSet = visibleOfferingIds.ToHashSet();
		var scopedApplicationApplicantIds = candidateApplications.Where(application =>
			visibleOfferingIdSet.Contains(application.AdmissionOfferingId))
			.Select(application => application.ApplicantId);
		var visibleApplicantIds = scopedInquiries.Select(x => x.ApplicantId!.Value)
			.Concat(scopedApplicationApplicantIds).ToHashSet();
		var currentCycleApplicantIds = scopedInquiries.Where(x => x.AdmissionCycleId == input.AdmissionCycleId)
			.Select(x => x.ApplicantId!.Value).ToHashSet();
		var matchingPhoneFamilyIds = guardians.Where(x => x.Mobile == phone)
			.Select(x => x.FamilyId).Concat(parentMatches.Select(match => match.FamilyId)).ToHashSet();
		var allApplicants = familyApplicants.Where(x => visibleApplicantIds.Contains(x.Id) &&
			(currentCycleApplicantIds.Contains(x.Id) || matchingPhoneFamilyIds.Contains(x.FamilyId))).ToList();
		var familyGuardians = await GuardianRepository.GetListAsync(x => familyIds.Contains(x.FamilyId) && x.IsPrimaryContact);
		var activeFamilies = (await FamilyRepository.GetListAsync(x =>
			familyIds.Contains(x.Id) && x.Status == AdmissionFamilyStatus.Active))
			.ToDictionary(x => x.Id);
		return allApplicants.Select(x =>
		{
			var guardian = familyGuardians.FirstOrDefault(g => g.FamilyId == x.FamilyId);
			var parentMatch = parentMatches.FirstOrDefault(match => match.FamilyId == x.FamilyId);
			var canLinkFamily = activeFamilies.TryGetValue(x.FamilyId, out var family) &&
				(parentMatch?.Parents.Count > 0 || guardian != null && family!.PrimaryGuardianId == guardian.Id && guardian.Mobile == phone);
			var existingInquiry = scopedInquiries.OrderByDescending(item => identityInquiryIds.Contains(item.Id))
				.ThenByDescending(item => item.AdmissionCycleId == input.AdmissionCycleId).ThenByDescending(item => item.CreationTime)
				.FirstOrDefault(item => item.ApplicantId == x.Id);
			return new AdmissionInquiryDuplicateMatchDto
			{
				ApplicantId = x.Id, FamilyId = x.FamilyId, ExistingInquiryId = existingInquiry?.Id,
				ExistingInquiryNumber = existingInquiry?.InquiryNumber,
				ExistingInquiryAdmissionCycleId = existingInquiry?.AdmissionCycleId,
				ExistingInquiryMatchesMobile = existingInquiry == null ? null : phone.Length == 10 && existingInquiry.NormalizedPhone == phone,
				ApplicantName = existingInquiry?.ApplicantName ?? string.Join(" ", new[] { x.FirstName, x.MiddleName, x.LastName }
					.Where(y => !string.IsNullOrWhiteSpace(y))),
				GuardianPhone = guardian?.Mobile, GuardianEmail = guardian?.Email, DateOfBirth = x.DateOfBirth,
				CanLinkFamily = canLinkFamily, Parents = parentMatch?.Parents ?? [],
				MatchByEmail = parentMatch?.MatchByEmail ?? false, MatchByMobile = parentMatch?.MatchByMobile ?? false
			};
		}).ToList();
	}

	private static string NormalizeDuplicateName(string? name) =>
		string.Join(" ", (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Assign)]
	public Task<List<AdmissionInquiryCounsellorDto>> GetAssignableCounsellorsAsync(
		Guid? admissionOfferingId = null,
		string? filter = null)
	{
		return Task.FromResult(new List<AdmissionInquiryCounsellorDto>());
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Assign)]
	public Task<AdmissionInquiryDto> AssignCounsellorAsync(Guid id, AssignAdmissionCounsellorDto input)
	{
		throw new Volo.Abp.BusinessException("Admissions.StaffAssignmentRetired", "Staff handling is recorded automatically in the activity history.");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Assign)]
	public Task<BulkAdmissionInquiryResultDto> BulkAssignCounsellorAsync(BulkAssignAdmissionInquiriesDto input)
	{
		throw new Volo.Abp.BusinessException("Admissions.StaffAssignmentRetired", "Staff handling is recorded automatically in the activity history.");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Manage)]
	public async Task<AdmissionInquiryCommunicationResultDto> CreateCommunicationAsync(
		Guid id,
		CreateAdmissionInquiryCommunicationDto input)
	{
		var inquiry = await GetInquiryAsync(id);
		var title = input.Title?.Trim() ?? string.Empty;
		var schoolContact = AdmissionFamilyContactCapture.ReadMainContact(inquiry);
		var recipientEmail = schoolContact != null ? schoolContact.Email : inquiry.Email;
		var recipientMobile = schoolContact != null ? schoolContact.Mobile : inquiry.NormalizedPhone;
		var subject = input.Subject?.Trim();
		var body = input.Body?.Trim() ?? string.Empty;
		var channels = (input.Channels ?? []).Distinct().ToList();

		if (title.Length is 0 or > 256 || body.Length is 0 or > 4000 || subject?.Length > 256)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Enter a title and message within the allowed length.");
		if (!Enum.IsDefined(input.ImportanceLevel))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Choose a valid communication importance level.");
		if (channels.Count == 0 || channels.Any(channel =>
			channel is not (CommunicationChannelType.WhatsApp or CommunicationChannelType.Sms or CommunicationChannelType.Email)))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Choose at least one family communication channel: WhatsApp, SMS, or Email.");
		if (channels.Contains(CommunicationChannelType.Email) && string.IsNullOrWhiteSpace(recipientEmail))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Add an email address to this inquiry before selecting Email.");
		if (channels.Contains(CommunicationChannelType.Email) && string.IsNullOrWhiteSpace(subject))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Enter an email subject before selecting Email.");
		if (channels.Any(channel => channel is CommunicationChannelType.WhatsApp or CommunicationChannelType.Sms) &&
			string.IsNullOrWhiteSpace(recipientMobile))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Add a mobile number to this inquiry before selecting WhatsApp or SMS.");

		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Communication.Campaigns.Add);
		if (input.PublishImmediately)
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Communication.Campaigns.Send);

		var cycle = await cycleRepository.GetAsync(inquiry.AdmissionCycleId);
		var campaign = await CommunicationService.CreateCampaignAsync(new CreateUpdateCommunicationCampaignDto
		{
			AcademicYearId = cycle.AcademicYearId,
			SourceModule = CommunicationSourceModule.Student,
			SourceEntityType = "AdmissionInquiry",
			SourceEntityId = inquiry.Id,
			SourceReference = inquiry.InquiryNumber,
			CampaignType = "Notification",
			Title = title,
			Subject = string.IsNullOrWhiteSpace(subject) ? null : subject,
			Body = body,
			ImportanceLevel = input.ImportanceLevel,
			AudienceDefinition = new CommunicationAudienceDefinitionDto
			{
				ExplicitRecipients =
				[
					new CommunicationExplicitRecipientDto
					{
						RecipientType = "AdmissionInquiry",
						RecipientId = inquiry.ApplicantId ?? inquiry.Id,
						DisplayName = schoolContact?.FullName ?? inquiry.ApplicantName,
						Email = recipientEmail,
						MobileNumber = recipientMobile,
						PreferredLanguageCode = inquiry.PreferredLanguageCode,
						IsParentDefault = true
					}
				]
			},
			Channels = channels,
			FallbackOrder = channels,
			LanguageCode = inquiry.PreferredLanguageCode,
			RequiresAcknowledgement = input.RequiresAcknowledgement
		});

		string? deliveryErrorCode = null;
		var message = campaign.Status == CommunicationCampaignStatus.PendingApproval
			? "Communication created and sent for approval."
			: "Communication draft created.";
		if (input.PublishImmediately && campaign.Status != CommunicationCampaignStatus.PendingApproval)
		{
			try
			{
				campaign = await CommunicationService.PublishCampaignAsync(campaign.Id);
				(message, deliveryErrorCode) = campaign.Status switch
				{
					CommunicationCampaignStatus.PartiallyFailed =>
						("Communication delivery started, but one or more channel attempts failed or were skipped.",
							"Communication:DeliveryPartiallyFailed"),
					CommunicationCampaignStatus.Failed =>
						("Communication was published, but delivery failed or was skipped. Review recipient consent and channel destinations.",
							"Communication:DeliveryFailed"),
					_ => ("Communication delivery started.", null)
				};
			}
			catch (BusinessException exception)
			{
				deliveryErrorCode = exception.Code;
				message = "Communication draft created, but delivery could not start. Review provider, consent, and approval settings.";
			}
		}

		var deliveryStarted = campaign.PublishedAt.HasValue || campaign.Status is
			CommunicationCampaignStatus.Queued or
			CommunicationCampaignStatus.Sending or
			CommunicationCampaignStatus.Sent or
			CommunicationCampaignStatus.PartiallyFailed or
			CommunicationCampaignStatus.Failed;
		await ActivityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity(deliveryStarted ? "InquiryCommunicationPublished" : "InquiryCommunicationDraftCreated",
			message,
			inquiry.ApplicantId,
			null,
			inquiry.Id,
			JsonSerializer.Serialize(new
			{
				CampaignId = campaign.Id,
				campaign.Status,
				Channels = channels,
				DeliveryErrorCode = deliveryErrorCode
			})), autoSave: true);

		return new AdmissionInquiryCommunicationResultDto
		{
			CampaignId = campaign.Id,
			Status = campaign.Status,
			DeliveryStarted = deliveryStarted,
			RecipientCount = campaign.RecipientCount,
			EligibleRecipientCount = campaign.EligibleRecipientCount,
			BlockedRecipientCount = campaign.BlockedRecipientCount,
			Message = message,
			DeliveryErrorCode = deliveryErrorCode
		};
	}

	private Task<AdmissionInquiry> GetInquiryAsync(Guid id) => scopeAccess.GetAsync(id);
	private async Task<IQueryable<AdmissionInquiry>> BuildFilteredQueryAsync(AdmissionInquiryListInput input)
	{
		var creationTimeFrom = input.CreationTimeFrom.HasValue ? AdmissionOfferUtcTime.Normalize(input.CreationTimeFrom.Value) : (DateTime?)null;
		var creationTimeBefore = input.CreationTimeBefore.HasValue ? AdmissionOfferUtcTime.Normalize(input.CreationTimeBefore.Value) : (DateTime?)null;
		if (creationTimeFrom.HasValue && creationTimeBefore.HasValue && creationTimeFrom.Value >= creationTimeBefore.Value)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"The Inquiry date range must end after it starts.");
		var query = await scopeAccess.GetScopedQueryAsync();
		if (input.DashboardActivity != null)
		{
			if (input.DashboardActivity is not ("newInquiries" or "cohortInquiries" or "cohortSubmitted" or "cohortFinalized") || !input.AcademicYearId.HasValue)
				throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput);
			var ids = await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Dashboard.StudentAdminDashboardActivityAppService>()
				.GetMetricIdsAsync(input.DashboardActivity, new ShikshaMitra.Students.Dashboard.StudentAdminDashboardActivityInput
				{
					AcademicYearId = input.AcademicYearId.Value, BoardId = input.BoardId, MediumId = input.MediumId,
					StandardId = input.StandardId, DivisionId = input.DivisionId, From = input.ActivityFrom, To = input.ActivityTo
				});
			query = query.Where(row => ids.Contains(row.Id));
		}
		if (creationTimeFrom.HasValue) query = query.Where(inquiry => inquiry.CreationTime >= creationTimeFrom.Value);
		if (creationTimeBefore.HasValue) query = query.Where(inquiry => inquiry.CreationTime < creationTimeBefore.Value);
		if (input.AcademicYearId.HasValue)
		{
			var cycles = await cycleRepository.GetQueryableAsync();
			query = query.Where(inquiry => cycles.Any(cycle => cycle.Id == inquiry.AdmissionCycleId &&
				cycle.AcademicYearId == input.AcademicYearId.Value));
		}
		if (input.BoardId.HasValue || input.MediumId.HasValue || input.StandardId.HasValue || input.StandardIds.Count > 0)
		{
			var offerings = await offeringRepository.GetQueryableAsync();
			query = query.Where(inquiry => inquiry.AdmissionOfferingId.HasValue &&
				offerings.Any(offering => offering.Id == inquiry.AdmissionOfferingId.Value &&
					(!input.BoardId.HasValue || offering.BoardId == input.BoardId.Value) &&
					(!input.MediumId.HasValue || offering.MediumId == input.MediumId.Value) &&
					(!input.StandardId.HasValue || offering.StandardId == input.StandardId.Value) &&
					(input.StandardIds.Count == 0 || Enumerable.Contains(input.StandardIds, offering.StandardId))));
		}
		if (!string.IsNullOrWhiteSpace(input.StandardName))
		{
			var classQuery = AdmissionQueueColumnFilters.Text(await standardRepository.GetQueryableAsync(), standard => standard.Name, input.StandardName, NormalizeTextFilterType(input.StandardNameFilterType));
			var offeringQuery = await offeringRepository.GetQueryableAsync();
			query = query.Where(inquiry => inquiry.AdmissionOfferingId.HasValue && offeringQuery.Any(offering => offering.Id == inquiry.AdmissionOfferingId && classQuery.Any(standard => standard.Id == offering.StandardId)));
		}
		var managementQuery = await managementRepository.GetQueryableAsync();
		var followUpQuery = await followUpRepository.GetQueryableAsync();
		var now = Clock.Now.ToUniversalTime();
		var normalizedSearch = input.Search?.Trim().ToUpperInvariant();
		var pipelineGroup = NormalizePipelineGroup(input.PipelineGroup);
		var applications = await applicationRepository.GetQueryableAsync();
		if (input.DashboardActivity == null && (input.DashboardOpenOnly || input.IsTransferred.HasValue || input.ExcludePostApplication || pipelineGroup != null))
		{
			var transferred = !input.DashboardOpenOnly && (input.IsTransferred ?? (!input.ExcludePostApplication && pipelineGroup == "handoff"));
			query = transferred
				? query.Where(inquiry => inquiry.Status == AdmissionInquiryStatus.ApplicationStarted || inquiry.Status == AdmissionInquiryStatus.Converted || applications.Any(application => application.InquiryId == inquiry.Id))
				: query.Where(inquiry => inquiry.Status != AdmissionInquiryStatus.ApplicationStarted && inquiry.Status != AdmissionInquiryStatus.Converted && !applications.Any(application => application.InquiryId == inquiry.Id));
		}
		if (input.DashboardActivity == null && input.DashboardOpenOnly)
			query = query.Where(inquiry => inquiry.Status == AdmissionInquiryStatus.New || inquiry.Status == AdmissionInquiryStatus.Contacted ||
				inquiry.Status == AdmissionInquiryStatus.Interested || inquiry.Status == AdmissionInquiryStatus.FollowUp);
		if (input.Status.HasValue)
		{
			query = input.Status.Value switch
			{
				AdmissionInquiryStatus.New => query.Where(inquiry => inquiry.Status == AdmissionInquiryStatus.New || inquiry.Status == AdmissionInquiryStatus.Contacted || inquiry.Status == AdmissionInquiryStatus.FollowUp),
				AdmissionInquiryStatus.Interested => query.Where(inquiry => inquiry.Status == AdmissionInquiryStatus.Interested || inquiry.Status == AdmissionInquiryStatus.ApplicationStarted || inquiry.Status == AdmissionInquiryStatus.Converted),
				AdmissionInquiryStatus.NotInterested => query.Where(inquiry => inquiry.Status == AdmissionInquiryStatus.NotInterested || inquiry.Status == AdmissionInquiryStatus.Lost || inquiry.Status == AdmissionInquiryStatus.Duplicate),
				_ => query.Where(inquiry => inquiry.Status == input.Status.Value)
			};
		}
		query = query.Where(x => (!input.AdmissionCycleId.HasValue || x.AdmissionCycleId == input.AdmissionCycleId) &&
			(!input.AdmissionOfferingId.HasValue || x.AdmissionOfferingId == input.AdmissionOfferingId) &&
			(input.DashboardActivity != null || !input.ExcludePostApplication ||
				(x.Status != AdmissionInquiryStatus.ApplicationStarted && x.Status != AdmissionInquiryStatus.Converted)) &&
			(!input.Source.HasValue || x.Source == input.Source) &&
			(string.IsNullOrWhiteSpace(normalizedSearch) || x.ApplicantName.ToUpper().Contains(normalizedSearch) ||
				x.InquiryNumber.ToUpper().Contains(normalizedSearch) || input.DashboardActivity == null &&
				(x.NormalizedPhone.Contains(normalizedSearch) || (x.Email != null && x.Email.ToUpper().Contains(normalizedSearch)))));
		var inquiryNumber = input.InquiryNumber?.Trim().ToUpperInvariant();
		if (!string.IsNullOrWhiteSpace(inquiryNumber))
		{
			query = NormalizeTextFilterType(input.InquiryNumberFilterType) switch
			{
				"equals" => query.Where(x => x.InquiryNumber.ToUpper() == inquiryNumber),
				"startsWith" => query.Where(x => x.InquiryNumber.ToUpper().StartsWith(inquiryNumber)),
				"endsWith" => query.Where(x => x.InquiryNumber.ToUpper().EndsWith(inquiryNumber)),
				_ => query.Where(x => x.InquiryNumber.ToUpper().Contains(inquiryNumber))
			};
		}
		var applicantName = input.ApplicantName?.Trim().ToUpperInvariant();
		if (!string.IsNullOrWhiteSpace(applicantName))
		{
			query = NormalizeTextFilterType(input.ApplicantNameFilterType) switch
			{
				"equals" => query.Where(x => x.ApplicantName.ToUpper() == applicantName),
				"startsWith" => query.Where(x => x.ApplicantName.ToUpper().StartsWith(applicantName)),
				"endsWith" => query.Where(x => x.ApplicantName.ToUpper().EndsWith(applicantName)),
				_ => query.Where(x => x.ApplicantName.ToUpper().Contains(applicantName))
			};
		}
		var phone = string.Concat((input.Phone ?? string.Empty).Where(char.IsDigit));
		if (!string.IsNullOrWhiteSpace(phone))
		{
			query = NormalizeTextFilterType(input.PhoneFilterType) switch
			{
				"equals" => query.Where(x => x.NormalizedPhone == phone),
				"startsWith" => query.Where(x => x.NormalizedPhone.StartsWith(phone)),
				"endsWith" => query.Where(x => x.NormalizedPhone.EndsWith(phone)),
				_ => query.Where(x => x.NormalizedPhone.Contains(phone))
			};
		}
		var email = input.Email?.Trim().ToUpperInvariant();
		if (!string.IsNullOrWhiteSpace(email))
		{
			query = NormalizeTextFilterType(input.EmailFilterType) switch
			{
				"equals" => query.Where(x => x.Email != null && x.Email.ToUpper() == email),
				"startsWith" => query.Where(x => x.Email != null && x.Email.ToUpper().StartsWith(email)),
				"endsWith" => query.Where(x => x.Email != null && x.Email.ToUpper().EndsWith(email)),
				_ => query.Where(x => x.Email != null && x.Email.ToUpper().Contains(email))
			};
		}
		if (input.DashboardFollowUpsDue) query = query.Where(inquiry => followUpQuery.Any(f => f.InquiryId == inquiry.Id && f.Status == AdmissionInquiryFollowUpStatus.Scheduled && f.ScheduledAt <= now));
		if (input.DashboardFollowUpPriority != null)
		{
			if (input.DashboardFollowUpPriority is not ("overdue" or "dueToday") || !input.AcademicYearId.HasValue)
				throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput, "Choose a valid inquiry follow-up priority and academic year.");
			var dates = await ShikshaMitra.Students.Dashboard.StudentDashboardTaskDates.ResolveAsync(
				LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Attendance.AttendancePolicyResolver>(), input.AcademicYearId.Value, Clock.Now);
			var pending = followUpQuery.Where(f => f.Status == AdmissionInquiryFollowUpStatus.Scheduled);
			query = input.DashboardFollowUpPriority == "overdue"
				? query.Where(inquiry => pending.Any(f => f.InquiryId == inquiry.Id && f.ScheduledAt < dates.Now))
				: query.Where(inquiry => pending.Any(f => f.InquiryId == inquiry.Id && f.ScheduledAt >= dates.Now && f.ScheduledAt < dates.NextSchoolDay) &&
					!pending.Any(f => f.InquiryId == inquiry.Id && f.ScheduledAt < dates.Now));
		}
		if (input.DivisionId.HasValue)
		{
			var cases = await LazyServiceProvider.LazyGetRequiredService<IRepository<ShikshaMitra.Students.StudentEnrollments.Onboarding.StudentOnboardingCase, Guid>>().GetQueryableAsync();
			query = query.Where(inquiry => applications.Any(a => a.InquiryId == inquiry.Id && cases.Any(c => c.ApplicationId == a.Id && c.DivisionId == input.DivisionId)));
		}
		if (input.WorkQueue.HasValue && !Enum.IsDefined(input.WorkQueue.Value))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Choose a valid Inquiry work queue.");
		return input.WorkQueue switch
		{
			AdmissionInquiryWorkQueue.Overdue => query.Where(inquiry =>
				managementQuery.Any(state => state.InquiryId == inquiry.Id &&
					((!state.LastContactAt.HasValue && state.FirstContactDueAt < now) ||
					 (!state.Outcome.HasValue && state.QualificationDueAt < now))) ||
				followUpQuery.Any(followUp => followUp.InquiryId == inquiry.Id &&
					followUp.Status == AdmissionInquiryFollowUpStatus.Scheduled && followUp.ScheduledAt < now)),
			AdmissionInquiryWorkQueue.NeedsFirstContact => query.Where(inquiry =>
				managementQuery.Any(state => state.InquiryId == inquiry.Id && !state.LastContactAt.HasValue)),
			AdmissionInquiryWorkQueue.NeedsQualification => query.Where(inquiry =>
				managementQuery.Any(state => state.InquiryId == inquiry.Id && !state.Outcome.HasValue)),
			AdmissionInquiryWorkQueue.OpenFollowUps => query.Where(inquiry =>
				followUpQuery.Any(followUp => followUp.InquiryId == inquiry.Id &&
					followUp.Status == AdmissionInquiryFollowUpStatus.Scheduled)),
			_ => query
		};
	}

	private static string NormalizeTextFilterType(string? value) => value?.Trim() switch
	{
		null or "" => "contains",
		"contains" or "equals" or "startsWith" or "endsWith" => value.Trim(),
		_ => throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
			"Choose a valid Inquiry column filter type.")
	};
	private static string? NormalizePipelineGroup(string? value) => value?.Trim().ToLowerInvariant() switch
	{
		null or "" => null,
		"active" => "active",
		"handoff" => "handoff",
		_ => throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
			"Choose a valid Inquiry pipeline group.")
	};
	private static AdmissionInquiryDto Map(AdmissionInquiry x, AdmissionInquiryManagement? management = null,
		IReadOnlyList<AdmissionInquiryFollowUp>? openFollowUps = null, string? cycleName = null,
		string? offeringCode = null, string? counsellorName = null, DateTime? now = null)
	{
		var currentTime = now ?? DateTime.UtcNow;
		openFollowUps ??= [];
		var firstContactOverdue = management != null && !management.LastContactAt.HasValue &&
			management.FirstContactDueAt < currentTime;
		var qualificationOverdue = management != null && !management.Outcome.HasValue &&
			management.QualificationDueAt < currentTime;
		return new AdmissionInquiryDto
		{
		MainSchoolContact = AdmissionFamilyContactCapture.ReadMainContact(x),
		SiblingFamilyConfirmed = AdmissionInquiryFamilyConfirmationService.IsConfirmed(x),
		Id = x.Id, ConcurrencyStamp = x.ConcurrencyStamp, InquiryNumber = x.InquiryNumber, AdmissionCycleId = x.AdmissionCycleId, AdmissionOfferingId = x.AdmissionOfferingId, FamilyId = x.FamilyId, ApplicantId = x.ApplicantId, AssignedCounsellorId = null,
		AssignedCounsellorName = null, AdmissionCycleName = cycleName ?? string.Empty,
		AdmissionOfferingCode = offeringCode,
		ApplicantName = x.ApplicantName, NormalizedPhone = x.NormalizedPhone, Email = x.Email,
		PreferredLanguageCode = x.PreferredLanguageCode,
			Source = x.Source, SourceDetail = x.SourceDetail, Status = AdmissionInquiryStatusRules.Display(x.Status), LegacyStatus = x.Status,
			IsTransferred = AdmissionInquiryStatusRules.IsTransferred(x.Status), IsDuplicate = x.Status == AdmissionInquiryStatus.Duplicate || x.DuplicateOfId.HasValue,
			FormResponseDefinitionId = x.FormResponseDefinitionId, DuplicateOfId = x.DuplicateOfId,
		ContactedAt = x.ContactedAt, LastActivityAt = x.LastActivityAt, CreationTime = x.CreationTime, CreatorId = x.CreatorId,
		LastModificationTime = x.LastModificationTime, LastModifierId = x.LastModifierId,
		Managed = management != null,
		NeedsFirstContact = management != null && !management.LastContactAt.HasValue,
		NeedsQualification = management != null && !management.Outcome.HasValue,
		LastContactAt = management?.LastContactAt,
		FirstContactDueAt = management?.FirstContactDueAt,
		QualificationDueAt = management?.QualificationDueAt,
		QualificationOutcome = management?.Outcome,
		NextFollowUpAt = openFollowUps.FirstOrDefault()?.ScheduledAt,
		OpenFollowUpCount = openFollowUps.Count,
		IsFirstContactOverdue = firstContactOverdue,
		IsQualificationOverdue = qualificationOverdue,
		HasOverdueFollowUp = openFollowUps.Any(followUp => followUp.ScheduledAt < currentTime)
		};
	}
	private static IQueryable<AdmissionInquiry> ApplySorting(IQueryable<AdmissionInquiry> query, string? sorting) =>
		(sorting?.Trim().ToLowerInvariant()) switch
		{
			"inquirynumber asc" => query.OrderBy(item => item.InquiryNumber),
			"inquirynumber desc" => query.OrderByDescending(item => item.InquiryNumber),
			"applicantname asc" => query.OrderBy(item => item.ApplicantName),
			"applicantname desc" => query.OrderByDescending(item => item.ApplicantName),
			"status asc" => query.OrderBy(item => item.Status).ThenByDescending(item => item.CreationTime),
			"status desc" => query.OrderByDescending(item => item.Status).ThenByDescending(item => item.CreationTime),
			"source asc" => query.OrderBy(item => item.Source).ThenByDescending(item => item.CreationTime),
			"source desc" => query.OrderByDescending(item => item.Source).ThenByDescending(item => item.CreationTime),
			"lastactivityat asc" => query.OrderBy(item => item.LastActivityAt),
			"lastactivityat desc" => query.OrderByDescending(item => item.LastActivityAt),
			"creationtime asc" => query.OrderBy(item => item.CreationTime),
			_ => query.OrderByDescending(item => item.CreationTime)
		};
	private static string Csv(string? value)
	{
		var safe = value ?? string.Empty;
		if (safe.Length > 0 && safe[0] is '=' or '+' or '-' or '@') safe = $"'{safe}";
		return $"\"{safe.Replace("\"", "\"\"")}\"";
	}
	private static string DisplayInquiryAnswer(AdmissionFormFieldDefinition field, string? raw)
	{
		var value = UnwrapValue(raw);
		if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(field.OptionsJson)) return value;
		try
		{
			using var options = JsonDocument.Parse(field.OptionsJson);
			if (options.RootElement.ValueKind != JsonValueKind.Array) return value;
			var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var option in options.RootElement.EnumerateArray())
			{
				if (option.ValueKind == JsonValueKind.String)
				{
					var text = option.GetString();
					if (!string.IsNullOrWhiteSpace(text)) labels[text] = text;
				}
				else if (option.ValueKind == JsonValueKind.Object &&
					option.TryGetProperty("value", out var optionValue) &&
					optionValue.ValueKind == JsonValueKind.String)
				{
					var key = optionValue.GetString();
					if (!string.IsNullOrWhiteSpace(key))
						labels[key] = option.TryGetProperty("label", out var label) &&
							label.ValueKind == JsonValueKind.String ? label.GetString() ?? key : key;
				}
			}
			if (labels.TryGetValue(value, out var display)) return display;
			if (value.StartsWith('['))
			{
				using var selected = JsonDocument.Parse(value);
				if (selected.RootElement.ValueKind == JsonValueKind.Array)
					return string.Join(", ", selected.RootElement.EnumerateArray()
						.Select(item => item.GetString() ?? string.Empty)
						.Select(item => labels.GetValueOrDefault(item, item)));
			}
		}
		catch (JsonException) { /* Keep the stored value when legacy options are malformed. */ }
		return value;
	}
	private static string UnwrapValue(string? value) { if (string.IsNullOrWhiteSpace(value) || value == "null") return string.Empty; try { using var json = System.Text.Json.JsonDocument.Parse(value); return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.String ? json.RootElement.GetString() ?? string.Empty : json.RootElement.ToString(); } catch { return value; } }
	private static bool IsVisible(string? ruleJson, IReadOnlyDictionary<string, string> values) { if (string.IsNullOrWhiteSpace(ruleJson)) return true; try { using var document = System.Text.Json.JsonDocument.Parse(ruleJson); return EvaluateRule(document.RootElement, values); } catch { return false; } }
	private static bool EvaluateRule(System.Text.Json.JsonElement rule, IReadOnlyDictionary<string, string> values) { if (rule.TryGetProperty("conditions", out var conditions) && conditions.ValueKind == System.Text.Json.JsonValueKind.Array) { var results = conditions.EnumerateArray().Select(x => EvaluateRule(x, values)); return string.Equals(rule.GetProperty("operator").GetString(), "ANY", StringComparison.OrdinalIgnoreCase) ? results.Any(x => x) : results.All(x => x); } var field = rule.TryGetProperty("field", out var fieldProperty) ? fieldProperty.GetString() : null; var actual = field != null && values.TryGetValue(field, out var value) ? value : string.Empty; var expected = rule.TryGetProperty("value", out var expectedProperty) ? expectedProperty.ToString().Trim('"') : string.Empty; return (rule.TryGetProperty("operator", out var operatorProperty) ? operatorProperty.GetString() : string.Empty)?.ToLowerInvariant() switch { "equals" => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase), "isnotempty" => !string.IsNullOrWhiteSpace(actual), "isempty" => string.IsNullOrWhiteSpace(actual), "contains" => actual.Contains(expected, StringComparison.OrdinalIgnoreCase), "notequals" => !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase), _ => true };
}
}
