using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms.Services;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.EducationBoards;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Fees.Settings.PaymentTerms;

[Authorize]
[RemoteService(false)]
public partial class PaymentTermAppService(
	IRepository<PaymentTerm, Guid> paymentTermRepository,
	IRepository<FeeStructure, Guid> feeStructureRepository,
	IRepository<EducationBoard, Guid> boardRepository,
	IAcademicYearRepository academicYearRepository,
	IRepository<IdentityUser, Guid> userRepository,
	IRepository<Standard, Guid> standardRepository,
	FinanceAuditWriter auditWriter,
	IFinanceAcademicScopeAccessService scopeAccess,
	PaymentTermScheduleResolver scheduleResolver,
	IPaymentTermNameMutationLock nameMutationLock,
	IPaymentTermReferenceLock referenceLock,
	IDueFeeRepository dueFeeRepository,
	IRepository<FinanceAuditEvent, Guid> auditRepository,
	IDataFilter dataFilter
) : ApplicationService, IPaymentTermAppService
{
	public async Task<PagedResultDto<PaymentTermListDto>> GetListAsync(PaymentTermGetListInput input)
	{
		var query = ListBase(await paymentTermRepository.GetQueryableAsync(), input);
		query = await ApplyListFiltersAsync(query, input.Filters);
		var items = await AsyncExecuter.ToListAsync(ListPage(query, input));
		var totalCount = items.Count > 0 ? items[0].TotalCount : await AsyncExecuter.CountAsync(query);
		var termIds = items.Select(t => t.Id).ToList();
		var referenceCounts = await ReadListReferenceCountsAsync(termIds);
		var versions = items.SelectMany(t => t.Versions).ToDictionary(v => v.Id, v => v.VersionNumber);
		var usage = await GetUsageRowsAsync(termIds, versions);

		return new PagedResultDto<PaymentTermListDto>(
			totalCount,
			items.Select(t =>
			{
				var counts = referenceCounts.GetValueOrDefault(t.Id);
				var dto = MapListDto(t, counts.Total);
				dto.ArchiveBlockingMappingCount = counts.Draft;
				dto.Usage = SummarizeUsage(t.Id, null, usage.GetValueOrDefault(t.Id) ?? new());
				return dto;
			}).ToList());
	}

	public async Task<PaymentTermDto> GetAsync(Guid paymentTermId)
	{
		var term = await GetTermWithVersionsAsync(paymentTermId);
		var referenceCount = (await GetReferenceCountsAsync(new[] { term.Id })).GetValueOrDefault(term.Id);
		return await MapDetailDtoAsync(term, referenceCount);
	}


	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_PaymentTerms.View)]
	public async Task<PaymentTermUsageDto> GetUsageAsync(Guid paymentTermId, Guid? versionId = null)
	{
		var term = await GetTermWithVersionsAsync(paymentTermId);
		if (versionId.HasValue && !term.Versions.Any(v => v.Id == versionId.Value))
			throw new BusinessException(PaymentTermErrorCodes.NotFound).WithData("VersionId", versionId);
		var standards = await GetScopedUsageClassesAsync();
		var rows = await GetUsageRowsAsync(new[] { term.Id },
			term.Versions.ToDictionary(version => version.Id, version => version.VersionNumber), standards);
		var summary = SummarizeUsage(term.Id, versionId, rows.GetValueOrDefault(term.Id) ?? new());
		summary.PublishedVersionId = term.GetPublishedVersion()?.Id;
		if (summary.PublishedVersionId.HasValue &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add))
		{
			var counts = await GetVersionUseCountsAsync(term, versionId, standards);
			summary.EditableDraftMappingCount = counts.DraftMappings;
			summary.EligiblePublishedStructureCount = counts.PublishedStructures;
		}
		return summary;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_PaymentTerms.Add)]
	public async Task<PaymentTermDefaultImpactDto> GetDefaultImpactAsync(Guid academicYearId, Guid boardId, Guid? paymentTermId = null)
	{
		var board = await boardRepository.GetAsync(boardId);
		if (board.AcademicYearId != academicYearId) throw new BusinessException(PaymentTermErrorCodes.TermYearMismatch);
		if (paymentTermId.HasValue)
		{
			var target = await GetTermWithVersionsAsync(paymentTermId.Value);
			if (target.BoardId != boardId || target.AcademicYearId != academicYearId)
				throw new BusinessException(PaymentTermErrorCodes.TermYearMismatch);
		}
		var current = await paymentTermRepository.FirstOrDefaultAsync(t => t.AcademicYearId == academicYearId && t.BoardId == boardId && t.IsDefault);
		return new PaymentTermDefaultImpactDto {
			CurrentDefaultId = current?.Id, CurrentDefaultName = current?.Name,
			CurrentDefaultVersionNumber = current?.GetPublishedVersion()?.VersionNumber,
			CurrentDefaultUsage = current == null ? null : await GetUsageAsync(current.Id),
			ReplacesExistingDefault = current != null && current.Id != paymentTermId
		};
	}

	private async Task<Dictionary<Guid, List<PaymentTermUsageAssignmentDto>>> GetUsageRowsAsync(IEnumerable<Guid> termIds,
		IReadOnlyDictionary<Guid, int>? versions = null, IQueryable<UsageClass>? standards = null)
	{
		var ids = termIds.Distinct().ToArray();
		if (ids.Length == 0) return new();
		var structures = await feeStructureRepository.GetQueryableAsync();
		standards ??= await GetScopedUsageClassesAsync();
		var rows = await AsyncExecuter.ToListAsync(UsageRows(structures, standards, ids));
		if (rows.Count == 0) return new();
		if (versions == null)
		{
			var versionRows = await AsyncExecuter.ToListAsync((await paymentTermRepository.GetQueryableAsync())
				.Where(t => Enumerable.Contains(ids, t.Id)).SelectMany(t => t.Versions)
				.Select(v => new { v.Id, v.VersionNumber }));
			versions = versionRows.ToDictionary(v => v.Id, v => v.VersionNumber);
		}
		foreach (var row in rows)
			row.Assignment.VersionNumber = row.Assignment.VersionId.HasValue ? versions.GetValueOrDefault(row.Assignment.VersionId.Value) : null;
		return rows.GroupBy(r => r.TermId).ToDictionary(g => g.Key, g => g.Select(r => r.Assignment).ToList());
	}

	private sealed record UsageReadRow(Guid TermId, PaymentTermUsageAssignmentDto Assignment);

	private static IQueryable<UsageReadRow> UsageRows(IQueryable<FeeStructure> structures, IQueryable<UsageClass> standards, Guid[] ids) =>
		from structure in structures
		from detail in structure.FeeStructureDetails
		join standard in standards on structure.StandardId equals standard.StandardId
		where detail.PaymentTermId.HasValue && Enumerable.Contains(ids, detail.PaymentTermId.Value)
		select new UsageReadRow(detail.PaymentTermId!.Value, new PaymentTermUsageAssignmentDto {
			ClassId = standard.StandardId!.Value, ClassName = standard.Name, FeeStructureId = structure.Id,
			FeeStructureName = structure.Name, FeeHeadId = detail.FeeHeadId, FeeHeadName = detail.FeeHead.Name,
			VersionId = detail.PaymentTermVersionId, IsPublishedStructure = structure.IsLocked
		});

	private async Task<IQueryable<UsageClass>> GetScopedUsageClassesAsync()
	{
		var classes = UsageClasses(await standardRepository.GetQueryableAsync());
		if (!CurrentUser.Id.HasValue) return classes.Where(_ => false);
		return classes.ApplyUserScope(await scopeAccess.GetCurrentUserScopeAsync());
	}

	private static IQueryable<UsageClass> UsageClasses(IQueryable<Standard> standards) =>
		standards.Select(c => new UsageClass {
				StandardId = c.Id, Name = c.Name, EducationMediumStageId = c.EducationMediumStageId,
				EducationMediumId = c.EducationMediumStage.EducationMediumId,
				EducationBoardId = c.EducationMediumStage.EducationMedium.EducationBoardId,
				AcademicYearId = c.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId
			});

	private sealed class UsageClass : IUserScopedEntity
	{
		public string Name { get; set; } = string.Empty;
		public Guid? AcademicYearId { get; set; }
		public Guid? EducationBoardId { get; set; }
		public Guid? EducationMediumId { get; set; }
		public Guid? EducationMediumStageId { get; set; }
		public Guid? StandardId { get; set; }
		public Guid? DivisionId { get; set; }
	}

	private static PaymentTermUsageDto SummarizeUsage(Guid termId, Guid? versionId, List<PaymentTermUsageAssignmentDto> all)
	{
		var rows = all.Where(r => !versionId.HasValue || r.VersionId == versionId).ToList();
		return new PaymentTermUsageDto { PaymentTermId = termId, VersionId = versionId,
			FeeHeadCount = rows.Select(r => r.FeeHeadId).Distinct().Count(),
			PublishedStructureCount = rows.Where(r => r.IsPublishedStructure).Select(r => r.FeeStructureId).Distinct().Count(),
			FeeStructureCount = rows.Select(r => r.FeeStructureId).Distinct().Count(),
			ClassCount = rows.Select(r => r.ClassId).Distinct().Count(), Assignments = rows };
	}

	public async Task<PaymentTermTemplatePreviewDto> PreviewTemplateAsync(PreviewPaymentTermTemplateDto input)
	{
		var board = await AsyncExecuter.SingleOrDefaultAsync((await boardRepository.GetQueryableAsync())
			.Where(x => x.Id == input.BoardId).Select(x => new { x.StartDate, x.EndDate }))
			?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(EducationBoard), input.BoardId);
		var start = EducationBoardCalendarDate.FromStored(board.StartDate);
		var end = EducationBoardCalendarDate.FromStored(board.EndDate);
		var installments = PaymentTermTemplateGenerator.Generate(start, end, input);
		return new PaymentTermTemplatePreviewDto
		{
			TemplateKind = input.TemplateKind,
			BoardStartDate = start,
			BoardEndDate = end,
			InstallmentCount = installments.Count,
			Installments = installments
		};
	}

	public async Task<PagedResultDto<PaymentTermVersionHistoryDto>> GetVersionHistoryAsync(
		Guid paymentTermId,
		PagedAndSortedResultRequestDto input)
	{
		var terms = (await paymentTermRepository.GetQueryableAsync()).Where(x => x.Id == paymentTermId);
		// A nullable count distinguishes a missing term from an existing term with no versions.
		var totalCount = await AsyncExecuter.SingleOrDefaultAsync(terms.Select(term => (int?)term.Versions.Count));
		if (!totalCount.HasValue)
			throw new BusinessException(PaymentTermErrorCodes.NotFound).WithData("PaymentTermId", paymentTermId);

		var maxResultCount = input.MaxResultCount <= 0 ? 20 : Math.Min(input.MaxResultCount, 1000);
		var page = terms.SelectMany(x => x.Versions)
			.OrderByDescending(version => version.VersionNumber)
			.Skip(Math.Max(0, input.SkipCount))
			.Take(maxResultCount);
		var users = await userRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(
			from version in page
			join user in users on version.CreatorId equals (Guid?)user.Id into creators
			from creator in creators.DefaultIfEmpty()
			orderby version.VersionNumber descending
			select new {
				version.Id, version.VersionNumber, version.Status, version.ChangeReason,
				version.CreationTime, version.CreatorId,
				CreatorName = creator == null ? null : creator.Name,
				CreatorUserName = creator == null ? null : creator.UserName
			});
		var versions = rows.Select(row => new PaymentTermVersionHistoryDto {
			Id = row.Id, VersionNumber = row.VersionNumber, Status = row.Status,
			ChangeReason = row.ChangeReason, CreationTime = row.CreationTime, CreatorId = row.CreatorId,
			ChangeAction = VersionHistoryAction(row.Status, row.VersionNumber),
			CreatedByName = row.CreatorId.HasValue
				? (string.IsNullOrWhiteSpace(row.CreatorName) ? row.CreatorUserName : row.CreatorName) ?? "Unknown user"
				: null
		}).ToList();

		return new PagedResultDto<PaymentTermVersionHistoryDto>(totalCount.Value, versions);
	}

	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.ReadCommitted)]
	public async Task<PaymentTermDto> CreateAsync(CreatePaymentTermDto input)
	{
		await nameMutationLock.AcquireAsync(input.AcademicYearId);
		var board = await boardRepository.GetAsync(input.BoardId);
		if (board.AcademicYearId != input.AcademicYearId)
		{
			throw new BusinessException(PaymentTermErrorCodes.TermYearMismatch);
		}

		PaymentTermInstallmentValidator.PrepareAndValidate(
			input.DemandGenerationRule,
			input.DemandOffsetDays,
			input.Installments,
			board.CalendarStartDate,
			board.CalendarEndDate);
		EnsureSaveStatus(input.Status);
		EnsureDefaultIsActive(input.IsDefault, input.Status);
		await EnsureUniqueNameAsync(input.AcademicYearId, input.Name, excludeId: null);
		await EnsureUniqueCodeAsync(input.AcademicYearId, input.Code, excludeId: null);

		if (input.DemandGenerationRule == DemandGenerationRule.XDaysBeforeDue &&
			(!input.DemandOffsetDays.HasValue || input.DemandOffsetDays.Value < 1))
		{
			throw new BusinessException(PaymentTermErrorCodes.DemandOffsetDaysMustBeNonNegative);
		}

		var term = new PaymentTerm(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			input.AcademicYearId,
			input.BoardId,
			input.Name,
			input.Code,
			input.Description,
			isDefault: false,
			input.HolidayShiftingMethod,
			input.DemandGenerationRule,
			input.DemandOffsetDays,
			InitialDemandStatus.Published);

		var version = new PaymentTermVersion(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			term.Id,
			versionNumber: 1,
			PaymentTermVersionStatus.Draft,
			input.HolidayShiftingMethod,
			input.DemandGenerationRule,
			input.DemandOffsetDays,
			effectiveFrom: null,
			effectiveTo: null);

		version.SetInstallments(BuildInstallments(version.Id, input.Installments));
		term.AddVersion(version);
		if (input.Status == PaymentTermSaveStatus.Active)
		{
			await PublishDraftAsync(term, version, board);
		}
		if (input.IsDefault)
		{
			await ReplaceDefaultForBoardAsync(term);
			term.SetDefault(true);
		}

		await paymentTermRepository.InsertAsync(term, autoSave: true);
		// Read the persisted version graph as before, reusing the board and the known zero reference count.
		return await MapDetailDtoAsync(await GetTermWithVersionsAsync(term.Id), referencedCount: 0, board);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_PaymentTerms.Add)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.ReadCommitted)]
	public async Task<PaymentTermDto> UpdateDraftAsync(Guid paymentTermId, UpdatePaymentTermDraftDto input)
	{
		await LockTermMutationsAsync(paymentTermId);
		var term = await GetTermWithVersionsAsync(paymentTermId);
		var previousVersion = term.GetPublishedVersion();
		if (input.ExpectedPublishedVersionId.HasValue && previousVersion?.Id != input.ExpectedPublishedVersionId)
			throw StaleDraftUsePreview();
		var existingUses = await GetConfirmedVersionUsesAsync(term, previousVersion, input);
		if (term.Status == PaymentTermStatus.Archived)
		{
			throw new BusinessException(PaymentTermErrorCodes.ArchiveInUse)
				.WithData("PaymentTermId", paymentTermId);
		}
		EnsureSaveStatus(input.Status);
		if (term.IsDefault && (!input.IsDefault || input.Status != PaymentTermSaveStatus.Active))
		{
			throw new BusinessException(PaymentTermErrorCodes.DefaultTermRequired);
		}
		EnsureDefaultIsActive(input.IsDefault, input.Status);

		var board = await boardRepository.GetAsync(term.BoardId);
		PaymentTermInstallmentValidator.PrepareAndValidate(
			input.DemandGenerationRule,
			input.DemandOffsetDays,
			input.Installments,
			board.CalendarStartDate,
			board.CalendarEndDate);
		await EnsureUniqueNameAsync(term.AcademicYearId, input.Name, paymentTermId);
		await EnsureUniqueCodeAsync(term.AcademicYearId, input.Code, paymentTermId);

		var draft = term.GetDraftVersion();
		if (draft == null)
		{
			// Editing a published-only term creates an implicit revision draft.
			var source = term.GetPublishedVersion() ?? term.GetCurrentVersion()
				?? throw new BusinessException(PaymentTermErrorCodes.NoDraftVersion)
					.WithData("PaymentTermId", paymentTermId);

			var nextVersionNumber = term.Versions.Max(v => v.VersionNumber) + 1;
			draft = new PaymentTermVersion(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				term.Id,
				nextVersionNumber,
				PaymentTermVersionStatus.Draft,
				input.HolidayShiftingMethod,
				input.DemandGenerationRule,
				input.DemandOffsetDays,
				effectiveFrom: null,
				effectiveTo: null,
				changeReason: "Edited published schedule");
			term.AddVersion(draft);
		}

		term.UpdateMetadata(
			input.Name,
			input.Code,
			input.Description,
			input.HolidayShiftingMethod,
			input.DemandGenerationRule,
			input.DemandOffsetDays,
			InitialDemandStatus.Published);

		draft.UpdateBillingConfiguration(
			input.HolidayShiftingMethod,
			input.DemandGenerationRule,
			input.DemandOffsetDays);
		draft.SetInstallments(BuildInstallments(draft.Id, input.Installments));
		if (input.Status == PaymentTermSaveStatus.Active)
		{
			await PublishDraftAsync(term, draft, board);
		}
		if (input.IsDefault)
		{
			await ReplaceDefaultForBoardAsync(term);
			term.SetDefault(true);
		}

		await paymentTermRepository.UpdateAsync(term, autoSave: true);
		if (existingUses != null)
			await UpdateVersionUsesAsync(term, previousVersion!.Id, draft.Id, existingUses, input.ExistingUsesChangeReason);
		return await GetAsync(term.Id);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_PaymentTerms.Delete)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.ReadCommitted)]
	public async Task DeleteAsync(Guid paymentTermId)
	{
		await LockTermMutationsAsync(paymentTermId);
		if (!await referenceLock.AcquireAsync([paymentTermId]))
			throw new BusinessException(PaymentTermErrorCodes.NotFound).WithData("PaymentTermId", paymentTermId);

		var term = await GetTermWithVersionsAsync(paymentTermId);
		if (term.IsDefault)
			throw new BusinessException(PaymentTermErrorCodes.DeleteBoardDefault);
		var draft = term.GetDraftVersion();
		if (term.Status == PaymentTermStatus.Archived || draft == null)
			throw new BusinessException(PaymentTermErrorCodes.DeleteRequiresDraft);

		var referenceCount = (await GetReferenceCountsAsync(new[] { term.Id })).GetValueOrDefault(term.Id);
		if (referenceCount > 0 || await HasStudentScheduleReferencesAsync(term))
		{
			throw new BusinessException(PaymentTermErrorCodes.DeleteWithReferences)
				.WithData("ReferencedStructureCount", referenceCount);
		}

		await auditWriter.WriteAsync(term.AcademicYearId, FinanceAuditEntityTypes.PaymentTerm, term.Id,
			term.Name, FinanceAuditActions.Delete, "Deleted unused draft payment term.",
			context: new { DraftVersion = draft.VersionNumber });
		await paymentTermRepository.DeleteAsync(term);
	}

	private async Task<bool> HasStudentScheduleReferencesAsync(PaymentTerm term)
	{
		var versionIds = term.Versions.Select(version => version.Id).ToArray();
		using (dataFilter.Disable<ISoftDelete>())
		{
			if (await dueFeeRepository.AnyAsync(due => due.PaymentTermId == term.Id ||
				(due.PaymentTermVersionId.HasValue && Enumerable.Contains(versionIds, due.PaymentTermVersionId.Value))))
				return true;
		}

		// A restarted optional service can retain its selected version without generating another due.
		var versionEvidence = versionIds.Select(id => $"\"paymentTermVersionId\":\"{id:D}\"").ToArray();
		return await auditRepository.AnyAsync(audit => audit.AcademicYearId == term.AcademicYearId &&
			audit.EntityType == FinanceAuditEntityTypes.FeeAdjustment && audit.ContextJson != null &&
			versionEvidence.Any(evidence => audit.ContextJson.Contains(evidence)));
	}

	public async Task<PaymentTermDto> CreateRevisionAsync(Guid paymentTermId, CreateRevisionDto input)
	{
		if (string.IsNullOrWhiteSpace(input.ChangeReason))
		{
			throw new BusinessException(PaymentTermErrorCodes.ChangeReasonRequired);
		}

		var term = await GetTermWithVersionsAsync(paymentTermId);
		if (term.GetDraftVersion() != null)
		{
			return await GetAsync(term.Id);
		}

		var source = input.SourceVersionId.HasValue
			? term.Versions.FirstOrDefault(v => v.Id == input.SourceVersionId.Value)
			: term.GetPublishedVersion() ?? term.GetCurrentVersion();

		if (source == null)
		{
			throw new BusinessException(PaymentTermErrorCodes.NotFound)
				.WithData("PaymentTermId", paymentTermId);
		}

		var nextVersionNumber = term.Versions.Max(v => v.VersionNumber) + 1;
		var draft = new PaymentTermVersion(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			term.Id,
			nextVersionNumber,
			PaymentTermVersionStatus.Draft,
			source.HolidayShiftingMethod,
			source.DemandGenerationRule,
			source.DemandOffsetDays,
			effectiveFrom: null,
			effectiveTo: null,
			changeReason: input.ChangeReason);

		var clonedInstallments = source.Installments
			.OrderBy(i => i.Sequence)
			.Select(i => new PaymentTermInstallment(
				GuidGenerator.Create(),
				draft.Id,
				i.Sequence,
				i.Name,
				i.CoverageStartDate,
				i.CoverageEndDate,
				i.DemandDate,
				i.DueDate,
				i.AllocationPercentage,
				i.DemandEnabled,
				i.ReminderEnabled,
				i.ReminderDate,
				i.AllowPartialOverride,
				i.GracePeriodDaysOverride))
			.ToList();

		draft.SetInstallments(clonedInstallments);
		term.AddVersion(draft);
		await paymentTermRepository.UpdateAsync(term, autoSave: true);
		return await GetAsync(term.Id);
	}

	public async Task<PublishResultDto> PublishVersionAsync(Guid paymentTermId, Guid versionId)
	{
		var term = await GetTermWithVersionsAsync(paymentTermId);
		var board = await boardRepository.GetAsync(term.BoardId);
		var version = term.Versions.FirstOrDefault(v => v.Id == versionId)
			?? throw new BusinessException(PaymentTermErrorCodes.NotFound)
				.WithData("VersionId", versionId);

		var installmentDtos = version.Installments
			.OrderBy(i => i.Sequence)
			.Select(MapInstallmentToCreateDto)
			.ToList();
		PaymentTermInstallmentValidator.PrepareAndValidate(
			version.DemandGenerationRule,
			version.DemandOffsetDays,
			installmentDtos,
			board.CalendarStartDate,
			board.CalendarEndDate);

		await PublishDraftAsync(term, version, board);

		await paymentTermRepository.UpdateAsync(term, autoSave: true);

		return new PublishResultDto
		{
			VersionId = version.Id,
			VersionNumber = version.VersionNumber,
			ValidationWarnings = new List<string>(),
			ImpactPreview = await GetImpactPreviewAsync(paymentTermId)
		};
	}

	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.ReadCommitted)]
	public async Task ArchiveAsync(Guid paymentTermId, ArchivePaymentTermDto input)
	{
		await LockTermMutationsAsync(paymentTermId);
		if (!await referenceLock.AcquireAsync([paymentTermId]))
			throw new BusinessException(PaymentTermErrorCodes.NotFound).WithData("PaymentTermId", paymentTermId);

		var term = await GetTermWithVersionsAsync(paymentTermId);
		if (term.Status == PaymentTermStatus.Archived)
			return;
		if (!term.IsDefault && (await GetReferenceCountsAsync([term.Id], draftsOnly: true)).GetValueOrDefault(term.Id) > 0)
			throw new BusinessException(PaymentTermErrorCodes.ArchiveWithDraftMappings);

		term.Archive(input.Reason);
		await paymentTermRepository.UpdateAsync(term, autoSave: true);
	}

	public async Task<PaymentTermDto> RestoreAsync(Guid paymentTermId)
	{
		var term = await GetTermWithVersionsAsync(paymentTermId);
		term.Restore();
		await paymentTermRepository.UpdateAsync(term, autoSave: true);
		return await GetAsync(term.Id);
	}

	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.ReadCommitted)]
	public async Task<ClonePaymentTermsResultDto> CloneAsync(ClonePaymentTermsDto input)
	{
		if (input.SourceAcademicYearId == input.TargetAcademicYearId)
		{
			throw new BusinessException("Source and target academic years must be different.");
		}
		await nameMutationLock.AcquireAsync(input.TargetAcademicYearId);

		var sourceAcademicYear = await academicYearRepository.GetAsync(input.SourceAcademicYearId);
		var targetAcademicYear = await academicYearRepository.GetAsync(input.TargetAcademicYearId);
		var yearShift = targetAcademicYear.StartDate.Year - sourceAcademicYear.StartDate.Year;

		var query = await paymentTermRepository.GetQueryableAsync();
		query = query.Where(t => t.AcademicYearId == input.SourceAcademicYearId);

		if (input.PaymentTermIds is { Count: > 0 })
		{
			query = query.Where(t => input.PaymentTermIds.Contains(t.Id));
		}

		var sourceTerms = await AsyncExecuter.ToListAsync(query);
		var result = new ClonePaymentTermsResultDto();

		foreach (var source in sourceTerms)
		{
			var sourceVersion = source.GetPublishedVersion() ?? source.GetCurrentVersion();
			if (sourceVersion == null)
			{
				continue;
			}

			var sourceBoard = await boardRepository.GetAsync(source.BoardId);
			var targetBoard = await boardRepository.FirstOrDefaultAsync(board =>
				board.AcademicYearId == input.TargetAcademicYearId && board.Type == sourceBoard.Type);
			if (targetBoard == null)
			{
				result.DateRangesRequiringReview.Add(
					$"{source.Code}: matching {sourceBoard.Type} board is not configured in the target year");
				continue;
			}

			var existing = await paymentTermRepository.FirstOrDefaultAsync(t =>
				t.AcademicYearId == input.TargetAcademicYearId &&
				t.Code == source.Code);

			if (existing != null || await NameExistsAsync(input.TargetAcademicYearId, source.Name, excludeId: null))
			{
				result.ConflictedCodes.Add(source.Code);
				continue;
			}

			var clone = new PaymentTerm(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				input.TargetAcademicYearId,
				targetBoard.Id,
				source.Name,
				source.Code,
				source.Description,
				isDefault: false,
				sourceVersion.HolidayShiftingMethod,
				sourceVersion.DemandGenerationRule,
				sourceVersion.DemandOffsetDays,
				source.InitialDemandStatus);

			var version = new PaymentTermVersion(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				clone.Id,
				1,
				PaymentTermVersionStatus.Draft,
				sourceVersion.HolidayShiftingMethod,
				sourceVersion.DemandGenerationRule,
				sourceVersion.DemandOffsetDays,
				null,
				null,
				changeReason: $"Cloned from academic year {input.SourceAcademicYearId}");

			version.SetInstallments(
				sourceVersion.Installments
					.OrderBy(i => i.Sequence)
					.Select(i => new PaymentTermInstallment(
						GuidGenerator.Create(),
						version.Id,
						i.Sequence,
						i.Name,
						i.CoverageStartDate.AddYears(yearShift),
						i.CoverageEndDate.AddYears(yearShift),
						i.DemandDate.AddYears(yearShift),
						i.DueDate?.AddYears(yearShift),
						i.AllocationPercentage,
						i.DemandEnabled,
						i.ReminderEnabled,
						i.ReminderDate?.AddYears(yearShift),
						i.AllowPartialOverride,
						i.GracePeriodDaysOverride))
					.ToList());

			clone.AddVersion(version);
			await paymentTermRepository.InsertAsync(clone, autoSave: true);
			result.ClonedTermIds.Add(clone.Id);
			result.DateRangesRequiringReview.Add($"{clone.Code}: dates shifted by {yearShift} year(s); review before publishing");
		}

		return result;
	}

	public async Task<ImpactPreviewDto> GetImpactPreviewAsync(Guid paymentTermId)
	{
		var structureQuery = await feeStructureRepository.GetQueryableAsync();
		var structures = await AsyncExecuter.ToListAsync(structureQuery
			.Where(structure => structure.FeeStructureDetails.Any(detail => detail.PaymentTermId == paymentTermId))
			.Select(structure => new ImpactPreviewStructureDto
			{
				FeeStructureId = structure.Id,
				FeeStructureName = structure.Name
			}));

		return new ImpactPreviewDto
		{
			AffectedStructures = structures.Count,
			Structures = structures
		};
	}

	public async Task<FeeStructureSchedulePreviewDto> GetFeeStructureSchedulePreviewAsync(Guid feeStructureId)
	{
		var structure = await feeStructureRepository.GetAsync(feeStructureId);
		var schedules = await scheduleResolver.ResolveAllAsync(structure);
		var mapped = schedules.Select(s => new ResolvedFeeHeadScheduleDto
		{
			FeeStructureDetailId = s.FeeStructureDetailId,
			FeeHeadId = s.FeeHeadId,
			FeeHeadName = s.FeeHeadName ?? string.Empty,
			AnnualAmount = s.AnnualAmount,
			PaymentTermId = s.PaymentTermId,
			PaymentTermName = s.PaymentTermName,
			PaymentTermVersionId = s.PaymentTermVersionId,
			VersionNumber = s.VersionNumber,
			ScheduleMode = s.ScheduleMode,
			IsValid = s.IsValid,
			Installments = s.Installments.Select(i => new ResolvedInstallmentDto
			{
				PaymentTermInstallmentId = i.PaymentTermInstallmentId,
				Sequence = i.Sequence,
				Name = i.Name,
				CoverageStartDate = i.CoverageStartDate,
				CoverageEndDate = i.CoverageEndDate,
				DemandDate = i.DemandDate,
				DueDate = i.DueDate,
				AllocationPercentage = i.AllocationPercentage,
				CalculatedAmount = i.CalculatedAmount,
				AllowPartialOverride = i.AllowPartialOverride,
				GracePeriodDaysOverride = i.GracePeriodDaysOverride
			}).ToList()
		}).ToList();

		var errors = mapped
			.Where(m => !m.IsValid && m.PaymentTermId == null)
			.Select(m => $"Fee head '{m.FeeHeadName}' has no Payment Term attached.")
			.ToList();

		return new FeeStructureSchedulePreviewDto
		{
			FeeStructureId = structure.Id,
			FeeStructureName = structure.Name,
			FeeHeadSchedules = mapped,
			IsValid = errors.Count == 0,
			ValidationErrors = errors,
			ValidationWarnings = new List<string>()
		};
	}

	private async Task LockTermMutationsAsync(Guid paymentTermId)
	{
		// Read only the immutable year before acquiring the lock so default checks see the latest committed term.
		var yearQuery = (await paymentTermRepository.GetQueryableAsync())
			.Where(term => term.Id == paymentTermId)
			.Select(term => (Guid?)term.AcademicYearId);
		var yearId = await AsyncExecuter.SingleOrDefaultAsync(yearQuery)
			?? throw new BusinessException(PaymentTermErrorCodes.NotFound)
				.WithData("PaymentTermId", paymentTermId);
		await nameMutationLock.AcquireAsync(yearId);
	}

	private async Task<PaymentTerm> GetTermWithVersionsAsync(Guid paymentTermId)
	{
		// Versions + Installments are AutoIncluded via EF configuration.
		var term = await paymentTermRepository.FindAsync(paymentTermId);
		if (term == null)
		{
			throw new BusinessException(PaymentTermErrorCodes.NotFound)
				.WithData("PaymentTermId", paymentTermId);
		}

		return term;
	}

	private async Task EnsureUniqueCodeAsync(Guid academicYearId, string code, Guid? excludeId)
	{
		var normalized = code.Trim().ToUpperInvariant();
		var exists = await paymentTermRepository.AnyAsync(t =>
			t.AcademicYearId == academicYearId &&
			t.Code == normalized &&
			(!excludeId.HasValue || t.Id != excludeId.Value));

		if (exists)
		{
			throw new BusinessException(PaymentTermErrorCodes.DuplicateCode)
				.WithData("Code", normalized);
		}
	}

	private async Task<bool> NameExistsAsync(Guid academicYearId, string name, Guid? excludeId)
	{
		// Keep tenant/soft-delete filters enabled and compare only names in this year.
		// Normalizing the projection also catches legacy spacing without rewriting it.
		var query = (await paymentTermRepository.GetQueryableAsync())
			.Where(t => t.AcademicYearId == academicYearId &&
				(!excludeId.HasValue || t.Id != excludeId.Value))
			.Select(t => t.Name);
		var names = await AsyncExecuter.ToListAsync(query);
		return names.Any(existing => FinanceName.Equals(existing, name));
	}

	private async Task EnsureUniqueNameAsync(Guid academicYearId, string name, Guid? excludeId)
	{
		if (await NameExistsAsync(academicYearId, name, excludeId))
		{
			throw new BusinessException(PaymentTermErrorCodes.DuplicateName)
				.WithData("Name", name.Trim());
		}
	}

	private async Task ReplaceDefaultForBoardAsync(PaymentTerm replacement)
	{
		var defaults = await paymentTermRepository.GetListAsync(t =>
			t.AcademicYearId == replacement.AcademicYearId &&
			t.BoardId == replacement.BoardId &&
			t.IsDefault && t.Id != replacement.Id);

		foreach (var item in defaults)
		{
			await auditWriter.WriteAsync(replacement.AcademicYearId, FinanceAuditEntityTypes.PaymentTerm, replacement.Id, replacement.Name, FinanceAuditActions.Update,
				$"Default changed from {item.Name} to {replacement.Name}.", context: new { BoardId = replacement.BoardId, OldDefault = new { item.Id, item.Name, VersionNumber = item.GetPublishedVersion()?.VersionNumber }, NewDefault = new { replacement.Id, replacement.Name, VersionNumber = replacement.GetPublishedVersion()?.VersionNumber } });
			item.SetDefault(false);
			await paymentTermRepository.UpdateAsync(item, autoSave: true);
		}
	}

	private async Task<Dictionary<Guid, int>> GetReferenceCountsAsync(IEnumerable<Guid> termIds, bool draftsOnly = false)
	{
		var ids = termIds.Distinct().ToList();
		if (ids.Count == 0)
		{
			return new Dictionary<Guid, int>();
		}

		var structureQuery = await feeStructureRepository.GetQueryableAsync();
		if (draftsOnly) structureQuery = structureQuery.Where(fs => !fs.IsLocked);
		var rows = await AsyncExecuter.ToListAsync(
			structureQuery
				.SelectMany(fs => fs.FeeStructureDetails)
				.Where(d => d.PaymentTermId.HasValue && ids.Contains(d.PaymentTermId.Value))
				.GroupBy(d => d.PaymentTermId!.Value)
				.Select(g => new { TermId = g.Key, Count = g.Count() }));

		return rows.ToDictionary(r => r.TermId, r => r.Count);
	}

	private List<PaymentTermInstallment> BuildInstallments(
		Guid versionId,
		IEnumerable<CreatePaymentTermInstallmentDto> installments)
	{
		return installments
			.OrderBy(i => i.Sequence)
			.Select(i => new PaymentTermInstallment(
				GuidGenerator.Create(),
				versionId,
				i.Sequence,
				i.Name.Trim(),
				i.CoverageStartDate,
				i.CoverageEndDate,
				i.DemandDate!.Value,
				i.DueDate,
				i.AllocationPercentage,
				i.DemandEnabled,
				i.ReminderEnabled,
				i.ReminderDate,
				i.AllowPartialOverride,
				i.GracePeriodDaysOverride))
			.ToList();
	}

	private static CreatePaymentTermInstallmentDto MapInstallmentToCreateDto(PaymentTermInstallment i) => new()
	{
		Sequence = i.Sequence,
		Name = i.Name,
		CoverageStartDate = i.CoverageStartDate,
		CoverageEndDate = i.CoverageEndDate,
		DemandDate = i.DemandDate,
		DueDate = i.DueDate,
		AllocationPercentage = i.AllocationPercentage,
		DemandEnabled = i.DemandEnabled,
		ReminderEnabled = i.ReminderEnabled,
		ReminderDate = i.ReminderDate,
		AllowPartialOverride = i.AllowPartialOverride,
		GracePeriodDaysOverride = i.GracePeriodDaysOverride
	};

	private static void EnsureSaveStatus(PaymentTermSaveStatus status)
	{
		if (!Enum.IsDefined(status))
		{
			throw new BusinessException(PaymentTermErrorCodes.VersionNotPublishable)
				.WithData("Status", status);
		}
	}

	private static void EnsureDefaultIsActive(bool isDefault, PaymentTermSaveStatus status)
	{
		if (isDefault && status != PaymentTermSaveStatus.Active)
		{
			throw new BusinessException(PaymentTermErrorCodes.DefaultTermMustBeActive);
		}
	}

	private Task PublishDraftAsync(
		PaymentTerm term,
		PaymentTermVersion draft,
		EducationBoard board)
	{
		var effectiveFrom = ResolveActivationDate(term, board);
		var previousPublished = term.GetPublishedVersion();

		draft.Publish(effectiveFrom, CurrentUser.Id ?? Guid.Empty);
		previousPublished?.Supersede(effectiveFrom.AddDays(-1));
		term.SetCurrentVersion(draft.Id);
		return Task.CompletedTask;
	}

	private DateTime ResolveActivationDate(PaymentTerm term, EducationBoard board)
	{
		var effectiveFrom = Clock.Now.Date < board.CalendarStartDate
			? board.CalendarStartDate
			: Clock.Now.Date;
		var previousPublished = term.GetPublishedVersion();
		if (previousPublished?.EffectiveFrom != null &&
			effectiveFrom <= previousPublished.EffectiveFrom.Value.Date)
		{
			effectiveFrom = previousPublished.EffectiveFrom.Value.Date.AddDays(1);
		}

		if (effectiveFrom > board.CalendarEndDate)
		{
			throw new BusinessException(PaymentTermErrorCodes.EffectiveDateRequired)
				.WithData("Reason", "No activation date remains inside the selected board period.")
				.WithData("BoardStart", board.CalendarStartDate)
				.WithData("BoardEnd", board.CalendarEndDate);
		}

		return effectiveFrom;
	}

	private static string VersionHistoryAction(PaymentTermVersionStatus status, int versionNumber) => status switch
		{
			PaymentTermVersionStatus.Draft => versionNumber == 1 ? "created" : "revision_created",
			PaymentTermVersionStatus.Published => "published",
			PaymentTermVersionStatus.Superseded => "superseded",
			PaymentTermVersionStatus.Archived => "archived",
			_ => "updated"
		};

	private async Task<PaymentTermDto> MapDetailDtoAsync(PaymentTerm term, int referencedCount, EducationBoard? board = null)
	{
		board ??= await boardRepository.FindAsync(term.BoardId);
		var boardName = board?.Type.ToString();

		string? academicYearName = null;
		try
		{
			var year = await academicYearRepository.FindAsync(term.AcademicYearId);
			academicYearName = year?.Name;
		}
		catch
		{
			// optional display enrichment
		}

		return new PaymentTermDto
		{
			Id = term.Id,
			AcademicYearId = term.AcademicYearId,
			AcademicYearName = academicYearName,
			BoardId = term.BoardId,
			BoardName = boardName,
			Name = term.Name,
			Code = term.Code,
			Description = term.Description,
			Status = ResolveLifecycleStatus(term),
			IsDefault = term.IsDefault,
			HolidayShiftingMethod = term.HolidayShiftingMethod,
			DemandGenerationRule = term.DemandGenerationRule,
			DemandOffsetDays = term.DemandOffsetDays,
			InitialDemandStatus = term.InitialDemandStatus,
			CurrentVersionId = term.CurrentVersionId,
			ArchivedAt = term.ArchivedAt,
			TotalInstallments = (term.GetDraftVersion() ?? term.GetCurrentVersion())?.Installments.Count ?? 0,
			VersionCount = term.Versions.Count,
			IsUsedInFeeStructures = referencedCount > 0,
			CanDirectEdit = term.Status == PaymentTermStatus.Active && referencedCount == 0,
			Versions = term.Versions
				.OrderByDescending(v => v.VersionNumber)
				.Select(v => new PaymentTermVersionDto
				{
					Id = v.Id,
					VersionNumber = v.VersionNumber,
					Status = v.Status,
					HolidayShiftingMethod = v.HolidayShiftingMethod,
					DemandGenerationRule = v.DemandGenerationRule,
					DemandOffsetDays = v.DemandOffsetDays,
					EffectiveFrom = v.EffectiveFrom,
					EffectiveTo = v.EffectiveTo,
					PublishedAt = v.PublishedAt,
					ChangeReason = v.ChangeReason,
					Installments = v.Installments
						.OrderBy(i => i.Sequence)
						.Select(i => new PaymentTermInstallmentDto
						{
							Id = i.Id,
							Sequence = i.Sequence,
							Name = i.Name,
							CoverageStartDate = i.CoverageStartDate,
							CoverageEndDate = i.CoverageEndDate,
							DemandDate = i.DemandDate,
							DueDate = i.DueDate,
							AllocationPercentage = i.AllocationPercentage,
							DemandEnabled = i.DemandEnabled,
							ReminderEnabled = i.ReminderEnabled,
							ReminderDate = i.ReminderDate,
							AllowPartialOverride = i.AllowPartialOverride,
							GracePeriodDaysOverride = i.GracePeriodDaysOverride
						}).ToList()
				}).ToList()
		};
	}

	private static PaymentTermLifecycleStatus ResolveLifecycleStatus(PaymentTerm term)
	{
		if (term.Status == PaymentTermStatus.Archived)
		{
			return PaymentTermLifecycleStatus.Archived;
		}

		return term.GetDraftVersion() != null
			? PaymentTermLifecycleStatus.Draft
			: PaymentTermLifecycleStatus.Active;
	}
}
