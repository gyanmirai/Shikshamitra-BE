using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Common;
using ShikshaMitra.Finance.Fees.Concessions.Dtos;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.Students;
using Volo.Abp.Application.Dtos;
using Volo.Abp;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Domain.Finance.Policies;

namespace ShikshaMitra.Finance.Fees.Concessions;

public partial class ConcessionRequestAppService
{
	private static ConcessionPolicyOptionDto ToPolicyOption(ConcessionPolicySnapshot policy, Guid versionId, int version) => new()
	{
		ConcessionPolicyId = policy.PolicyId,
		ConcessionPolicyVersionId = versionId,
		PolicyName = policy.PolicyName,
		PolicyCode = policy.PolicyCode,
		Version = version,
		IsDefault = policy.IsDefault,
		ValueSource = policy.ValueSource.ToString(),
		CalculationMethod = policy.CalculationMethod.ToString(),
		PercentageValue = policy.PercentageValue,
		FixedAmount = policy.FixedAmount,
		MaximumPercentage = policy.MaximumPercentage,
		MaximumFixedAmount = policy.MaximumFixedAmount,
		ApplyOn = policy.ApplyOn.ToString(),
		AutoCreateRefund = policy.ShouldAutoCreateRefund,
		RoundingMethod = policy.RoundingMethod.ToString(),
		ApplicableConcessionTypeIds = policy.ApplicableConcessionTypeIds ?? [],
		FeeHeadScope = policy.FeeHeadScope.ToString(),
		ApplicableFeeHeadIds = policy.ApplicableFeeHeadIds ?? [],
	};

	[Authorize(ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View)]
	public async Task<ApiDataResponseDto<ConcessionRequestDetailDto>> GetAsync(Guid id)
	{
		var request = await concessionRequestRepository.GetWithDetailsAsync(id);
		await EnsureConcessionVisibleAsync(request);
		return ApiDataResponseDto<ConcessionRequestDetailDto>.SuccessResult(await MapDetailAsync(request));
	}

	public async Task<ConcessionRequestContextDto> GetContextAsync(
		Guid academicYearId,
		Guid studentId,
		Guid? studentFeeStructureId = null,
		Guid? concessionTypeId = null,
		Guid? concessionPolicyId = null,
		Guid? concessionPolicyVersionId = null,
		Guid? requestId = null)
	{
		await EnsureAnyPermissionAsync(
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Add,
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Edit,
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Submit);
		await financeScopeAccessService.EnsureStudentAccessibleAsync(studentId);
		var savedRequest = await ValidateContextRequestAsync(requestId, studentId, academicYearId);
		var retainedTypeId = savedRequest?.ConcessionTypeId;
		var retainedPolicy = savedRequest is { Status: ConcessionRequestStatus.Draft or ConcessionRequestStatus.Pending }
			? savedRequest : null;
		var retainingPolicy = retainedPolicy is not null && retainedPolicy.PolicyId == concessionPolicyId &&
			retainedPolicy.PolicyVersionId == concessionPolicyVersionId;
		var activePolicies = await concessionPolicyRepository.GetListAsync(x =>
			x.AcademicYearId == academicYearId && x.Status == ConcessionPolicyStatus.Active);
		var activePolicyIds = activePolicies.Select(x => x.Id).ToList();
		var policyVersions = activePolicyIds.Count == 0
			? []
			: await AsyncExecuter.ToListAsync((await financePolicyVersionRepository.GetQueryableAsync())
				.Where(x => x.PolicyType == "concession" && activePolicyIds.Contains(x.PolicyId))
				.Select(x => new { x.Id, x.PolicyId, x.VersionNumber }));
		var currentVersionByPolicyId = policyVersions
			.GroupBy(x => x.PolicyId)
			.ToDictionary(group => group.Key,
				group => group.OrderByDescending(x => x.VersionNumber).First());
		var policyOptions = activePolicies
			.Where(policy => currentVersionByPolicyId.ContainsKey(policy.Id))
			.OrderByDescending(policy => policy.IsDefault)
			.ThenBy(policy => policy.PolicyName)
			.Select(policy => ToPolicyOption(policy.ToSnapshot(), currentVersionByPolicyId[policy.Id].Id,
				currentVersionByPolicyId[policy.Id].VersionNumber))
			.ToList();
		if (retainedPolicy is not null && !policyOptions.Any(x => x.ConcessionPolicyVersionId == retainedPolicy.PolicyVersionId))
		{
			var version = await financePolicyVersionRepository.FindAsync(retainedPolicy.PolicyVersionId);
			if (version is not null && version.PolicyType == "concession" &&
				version.PolicyId == retainedPolicy.PolicyId && version.AcademicYearId == academicYearId &&
				JsonSerializer.Deserialize<ConcessionPolicySnapshot>(version.SnapshotJson) is { } snapshot)
				policyOptions.Add(ToPolicyOption(snapshot with { IsDefault = false }, version.Id, version.VersionNumber));
		}
		var assignments = await AsyncExecuter.ToListAsync((await studentFeeStructureRepository.GetQueryableAsync())
			.Where(x => x.StudentId == studentId && x.AcademicYearId == academicYearId)
			.Select(x => new { x.Id, x.FeeStructureStandardId, x.ChargeStartDate, x.ChargeEndDate }));
		var feeStructureIds = assignments.Select(x => x.FeeStructureStandardId).Distinct().ToList();
		var feeStructureNames = feeStructureIds.Count == 0
			? new Dictionary<Guid, string>()
			: (await AsyncExecuter.ToListAsync((await feeStructureRepository.GetQueryableAsync())
				.Where(x => feeStructureIds.Contains(x.Id)).Select(x => new { x.Id, x.Name })))
				.ToDictionary(x => x.Id, x => x.Name);
		var assignmentOptions = assignments
			.OrderBy(x => x.ChargeStartDate)
			.ThenBy(x => x.Id)
			.Select(x => new ConcessionAssignmentOptionDto
			{
				StudentFeeStructureId = x.Id,
				FeeStructureId = x.FeeStructureStandardId,
				FeeStructureName = feeStructureNames.GetValueOrDefault(
					x.FeeStructureStandardId, $"Fee structure {x.FeeStructureStandardId}"),
				ChargeStartDate = x.ChargeStartDate,
				ChargeEndDate = x.ChargeEndDate,
			})
			.ToList();
		if (!studentFeeStructureId.HasValue && assignments.Count > 1)
		{
			var student = await studentRepository.GetForFinanceContextAsync(studentId)
				?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(Student), studentId);
			return new ConcessionRequestContextDto
			{
				AcademicYearId = academicYearId,
				StudentId = studentId,
				StudentName = FormatStudentName(student),
				AssignmentSelectionRequired = true,
				Assignments = assignmentOptions,
				ConcessionPolicies = policyOptions,
				Blockers = ["Select the fee assignment for this concession request."],
			};
		}
		if (!retainingPolicy && (concessionPolicyId.HasValue || concessionPolicyVersionId.HasValue))
		{
			var selected = activePolicies.FirstOrDefault(x => x.Id == concessionPolicyId);
			if (selected is null || !currentVersionByPolicyId.TryGetValue(selected.Id, out var version) ||
				version.Id != concessionPolicyVersionId)
				throw new BusinessException(ConcessionPolicyErrorCodes.PolicyVersionNotFound);
		}
		var context = await concessionRequestManager.GetContextAsync(
			academicYearId, studentId, studentFeeStructureId, concessionPolicyId, concessionPolicyVersionId, retainingPolicy);
		var feeHeadIds = context.EligibleDueFees.Select(x => x.FeeHeadId).Distinct().ToList();
		var feeHeads = feeHeadIds.Count == 0
			? []
			: await feeHeadRepository.GetListAsync(x => feeHeadIds.Contains(x.Id));
		var feeHeadNames = feeHeads.ToDictionary(x => x.Id, x => x.Name);
		var concessionEnabledHeadIds = feeHeads.Where(x => x.AcademicYearId == academicYearId &&
			x.IsActive && x.IsConcessionApplied).Select(x => x.Id).ToHashSet();
		var hasConcessionEnabledHeads = concessionEnabledHeadIds.Count > 0;
		if (context.Assignment.ConcessionFeeHeadScope == ConcessionFeeHeadScope.SelectedFeeHeads)
			concessionEnabledHeadIds.IntersectWith(context.Assignment.GetConcessionApplicableFeeHeadIds());
		var eligibleDues = context.EligibleDueFees.Where(x => concessionEnabledHeadIds.Contains(x.FeeHeadId)).ToList();
		var includePaid = context.ApplyOn == ConcessionApplyOn.AllFees;
		var concessionTypes = await concessionTypeRepository.GetListAsync(x =>
			x.AcademicYearId == academicYearId && (x.IsActive || x.Id == retainedTypeId));
		var benefits = await concessionRequestRepository.GetBlockingBenefitsAsync(studentId, academicYearId, requestId);
		if (concessionPolicyId.HasValue || concessionPolicyVersionId.HasValue)
		{
			eligibleDues = ConcessionRequestManager.GetEligibleDueFees(eligibleDues, context.ApplyOn);
		}
		var blockers = new List<string>();
		if (eligibleDues.Count == 0)
		{
			if (context.EligibleDueFees.Count == 0)
				blockers.Add("This fee assignment has no eligible installment amount to discount.");
			else if (!hasConcessionEnabledHeads)
			{
				var blockedHeadNames = feeHeads
					.Select(x => x.Name)
					.OrderBy(x => x)
					.ToList();
				blockers.Add($"Outstanding fee heads are not eligible for concessions: {string.Join(", ", blockedHeadNames)}. Check 'Enable concessions', active status, and academic year for the intended heads in Finance > Fees > Settings > Fee Head.");
			}
			else if (concessionEnabledHeadIds.Count == 0)
				blockers.Add("This fee assignment excludes all concession-enabled fee heads. Review concession eligibility on its fee structure.");
			else
				blockers.Add("No installments match this policy's application rule.");
		}

		return new ConcessionRequestContextDto
		{
			AcademicYearId = academicYearId,
			StudentId = studentId,
			StudentName = FormatStudentName(context.Student),
			StudentFeeStructureId = context.Assignment.Id,
			FeeStructureName = context.FeeStructure.Name,
			Assignments = assignmentOptions,
			Blockers = blockers,
			FeeHeads = eligibleDues
				.GroupBy(x => x.FeeHeadId)
				.Select(group => new ConcessionEligibleFeeHeadDto
				{
					FeeHeadId = group.Key,
					FeeHeadName = feeHeadNames.GetValueOrDefault(group.Key, string.Empty),
					EligibleOutstanding = group.Sum(x => includePaid
						? Math.Max(0m, x.EffectiveObligationAmount - x.NetAmount) : x.OutstandingAmount),
				})
				.OrderBy(x => x.FeeHeadName)
				.ToList(),
			EligibleDueFees = MapEligibleDueFees(eligibleDues, feeHeadNames, includePaid),
			ConcessionPolicies = policyOptions,
			ConcessionTypes = concessionTypes.OrderBy(x => x.Name).Select(type => new ConcessionTypeOptionDto
			{
				ConcessionTypeId = type.Id,
				BenefitBlocker = MapBenefitBlocker(benefits.FirstOrDefault(x => x.ConcessionTypeId == type.Id)),
				Name = type.Name,
				Description = type.Description,
				Documents = type.ConcessionTypeDocuments.OrderBy(x => x.DocumentName)
					.Select(document => new ConcessionDocumentRequirementDto
					{
						DocumentId = document.Id,
						DocumentName = document.DocumentName,
						IsRequired = document.IsRequired,
						MaxFileSizeBytes = document.MaxFileSizeBytes,
						AcceptedFormats = document.AcceptedFormats.Select(x => x.DocumentType).ToList(),
					})
					.ToList(),
			}).ToList(),
		};
	}

	[Authorize(ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View)]
	public async Task<PagedResultDto<ConcessionTypeUsageRequestDto>> GetTypeRequestsAsync(
		Guid concessionTypeId, Guid academicYearId, PagedResultRequestDto input)
	{
		if (concessionTypeId == Guid.Empty || academicYearId == Guid.Empty ||
			input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100)
			throw new Volo.Abp.Validation.AbpValidationException("Select a concession type and academic year and use a valid page.");

		var readScope = await GetConcessionReadScopeAsync(academicYearId);
		var requests = readScope.Visible.Where(request => request.ConcessionTypeId == concessionTypeId);
		var total = await AsyncExecuter.CountAsync(requests);
		var page = await AsyncExecuter.ToListAsync(requests
			.OrderByDescending(request => request.Status == ConcessionRequestStatus.Draft ||
				request.Status == ConcessionRequestStatus.Pending)
			.ThenByDescending(request => request.CreationTime)
			.ThenBy(request => request.Id)
			.Skip(input.SkipCount)
			.Take(input.MaxResultCount)
			.Select(request => new { request.Id, request.StudentId, request.Status, request.CreationTime }));

		if (page.Count == 0)
			return new PagedResultDto<ConcessionTypeUsageRequestDto>(total, []);

		var studentIds = page.Select(request => request.StudentId).Distinct().ToArray();
		var students = await AsyncExecuter.ToListAsync((await studentRepository.GetQueryableWithoutAutoIncludesAsync())
			.Where(student => Enumerable.Contains(studentIds, student.Id))
			.Select(student => new { student.Id, student.FirstName, student.MiddleName, student.LastName,
				student.GrNumber, student.GrNo }));
		var studentMap = students.ToDictionary(student => student.Id);

		return new PagedResultDto<ConcessionTypeUsageRequestDto>(total, page.Select(request =>
		{
			studentMap.TryGetValue(request.StudentId, out var student);
			return new ConcessionTypeUsageRequestDto
			{
				Id = request.Id,
				StudentName = FormatStudentName(student?.FirstName, student?.MiddleName, student?.LastName),
				GrNumber = !string.IsNullOrWhiteSpace(student?.GrNumber) ? student.GrNumber :
					student?.GrNo?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
				Status = request.Status,
				CreatedAt = request.CreationTime,
			};
		}).ToList());
	}

	[Authorize(ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View)]
	public async Task<ConcessionApplicationsDto> GetApplicationsAsync(GetConcessionApplicationsInput input)
	{
		if (input.AcademicYearId == Guid.Empty || input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100)
			throw new BusinessException(ConcessionPolicyErrorCodes.InvalidCalculationRule);
		if (input.Status.HasValue && !Enum.IsDefined(typeof(ConcessionRequestStatus), input.Status.Value))
			throw new BusinessException(ConcessionPolicyErrorCodes.InvalidCalculationRule)
				.WithData("Status", input.Status.Value);
		FinanceClassDivisionFilterValidator.Validate(input);

		var canReviewDrafts = currentUser.Id.HasValue && await CanReviewConcessionsAsync();
		var readScope = await GetConcessionReadScopeAsync(input.AcademicYearId, canReviewDrafts);
		var visibleRequests = input.AwaitingMyReview ? readScope.Reviewable : readScope.Visible;
		var reviewableRequestIds = readScope.Reviewable.Select(request => request.Id);
        var tableQuery = ShikshaMitra.Finance.Common.FinanceTableQuery.Parse(input.Filters, input.Search,
            input.SortBy, input.SortOrder, ConcessionApplicationsTable.Columns);
		var tabStatuses = ConcessionApplicationsTable.Statuses(input.Tab);
		var pageSize = Math.Min(input.MaxResultCount, 100);
		var skip     = input.SkipCount;
		var status   = input.Status.HasValue ? (ConcessionRequestStatus)input.Status.Value : (ConcessionRequestStatus?)null;

		var counts = await concessionRequestRepository.GetStatusCountsAsync(
			input.AcademicYearId, input.BoardId, input.EducationMediumId, input.StandardId, input.DivisionId,
			draftCreatorId: currentUser.Id, tableQuery: tableQuery,
			includeReviewableDrafts: canReviewDrafts, visibleRequestsQuery: visibleRequests);
		var total = counts.Where(entry => (!status.HasValue || entry.Key == status.Value) &&
			(tabStatuses.Length == 0 || tabStatuses.Contains(entry.Key))).Sum(entry => entry.Value);
		// The scoped status counts already establish whether this page can contain rows.
		var items = skip >= total ? [] : await concessionRequestRepository.GetListForApplicationsAsync(
			input.AcademicYearId, input.BoardId, input.EducationMediumId, status, input.StandardId, input.DivisionId, skip, pageSize,
			draftCreatorId: currentUser.Id, tableQuery: tableQuery, tab: input.Tab,
			includeReviewableDrafts: canReviewDrafts, visibleRequestsQuery: visibleRequests);

		var studentIds  = items.Select(i => i.StudentId).Distinct().ToList();
		var pageIds = items.Where(item => item.Status is ConcessionRequestStatus.Draft or ConcessionRequestStatus.Pending)
			.Select(item => item.Id).ToArray();
		var reviewablePageIds = pageIds.Length == 0 || !canReviewDrafts ? [] :
			(await AsyncExecuter.ToListAsync(reviewableRequestIds.Where(id =>
				Enumerable.Contains(pageIds, id)))).ToHashSet();
		var students = studentIds.Count == 0 ? [] : await AsyncExecuter.ToListAsync(
			(await studentRepository.GetQueryableWithoutAutoIncludesAsync())
			.Where(s => studentIds.Contains(s.Id))
			.Select(s => new { s.Id, s.FirstName, s.MiddleName, s.LastName, s.RollNo, s.GrNumber, s.GrNo }));
		var studentMap  = students.ToDictionary(s => s.Id);

		var typeIds     = items.Select(i => i.ConcessionTypeId).Distinct().ToList();
		var types = typeIds.Count == 0 ? [] : await AsyncExecuter.ToListAsync(
			(await concessionTypeRepository.GetQueryableAsync()).Where(t => typeIds.Contains(t.Id))
				.Select(t => new { t.Id, t.OriginalRequestName, t.Name }));
		var typeMap     = types.ToDictionary(t => t.Id, t => t.OriginalRequestName ?? t.Name);
		var policyVersionIds = items.Select(x => x.ConcessionPolicyVersionId).Distinct().ToList();
		var policyVersions = policyVersionIds.Count == 0
			? []
			: await AsyncExecuter.ToListAsync((await financePolicyVersionRepository.GetQueryableAsync())
				.Where(x => policyVersionIds.Contains(x.Id)).Select(x => new { x.Id, x.SnapshotJson }));
		var policySnapshotMap = policyVersions.ToDictionary(
			x => x.Id,
			x => JsonSerializer.Deserialize<ConcessionPolicySnapshot>(x.SnapshotJson));

		var standardIds = items.Select(s => s.StandardId).Distinct().ToList();
		var divisionIds = items.Select(s => s.DivisionId).Distinct().ToList();
		var standards = standardIds.Count > 0 ? await AsyncExecuter.ToListAsync(
			(await standardRepository.GetQueryableAsync()).Where(s => standardIds.Contains(s.Id))
				.Select(s => new { s.Id, s.Name })) : [];
		var divisions = divisionIds.Count > 0 ? await AsyncExecuter.ToListAsync(
			(await divisionRepository.GetQueryableAsync()).Where(d => divisionIds.Contains(d.Id))
				.Select(d => new { d.Id, d.Name })) : [];
		var standardMap = standards.ToDictionary(s => s.Id, s => s.Name);
		var divisionMap = divisions.ToDictionary(d => d.Id, d => d.Name);

		var result = new ConcessionApplicationsDto
		{
			DraftCount     = counts.GetValueOrDefault(ConcessionRequestStatus.Draft),
			PendingCount   = counts.GetValueOrDefault(ConcessionRequestStatus.Pending),
			ApprovedCount  = counts.GetValueOrDefault(ConcessionRequestStatus.Approved),
			RejectedCount  = counts.GetValueOrDefault(ConcessionRequestStatus.Rejected),
			CancelledCount = counts.GetValueOrDefault(ConcessionRequestStatus.Cancelled),
			PartiallyReversedCount = counts.GetValueOrDefault(ConcessionRequestStatus.PartiallyReversed),
			ReversedCount = counts.GetValueOrDefault(ConcessionRequestStatus.Reversed),
			TotalCount     = total,
			CurrentPage    = input.SkipCount / pageSize + 1,
			PageSize       = pageSize,
			TotalPages     = (int)Math.Ceiling(total / (double)pageSize),
			Items = items.Select(r =>
			{
				studentMap.TryGetValue(r.StudentId, out var student);
				typeMap.TryGetValue(r.ConcessionTypeId, out var typeName);
				policySnapshotMap.TryGetValue(r.ConcessionPolicyVersionId, out var policySnapshot);
				return new ConcessionApplicationItemDto
				{
					Id = r.Id, StudentId = r.StudentId, ConcessionTypeId = r.ConcessionTypeId,
					RequesterId = r.CreatorId,
					StudentName        = FormatStudentName(student?.FirstName, student?.MiddleName, student?.LastName),
					GrNumber           = !string.IsNullOrWhiteSpace(student?.GrNumber) ? student.GrNumber :
						student?.GrNo?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
					RollNo             = student?.RollNo?.ToString() ?? string.Empty,
					StandardName       = standardMap.GetValueOrDefault(r.StandardId, string.Empty),
					DivisionName       = divisionMap.GetValueOrDefault(r.DivisionId, string.Empty),
					ConcessionTypeName = r.ConcessionTypeDisplayName ?? r.ConcessionTypeNameSnapshot ?? typeName ?? string.Empty,
					ConcessionPolicyCode = policySnapshot?.PolicyCode ?? string.Empty,
					ConcessionPolicyVersion = policySnapshot?.Version ?? 0,
					DocumentSubmissionState = GetDocumentSubmissionState(r),
					ConcessionAmount   = r.RequestedConcessionAmount,
					RequestedConcessionAmount = r.RequestedConcessionAmount,
					ApprovedConcessionAmount = r.ApprovedConcessionAmount,
					Status             = r.Status,
					StatusName         = r.Status.ToString(),
					CreatedAt          = r.CreationTime,
					ConcurrencyStamp   = r.ConcurrencyStamp,
					AvailableActions   = BuildAvailableActions(r.Status, r.CreatorId, reviewablePageIds.Contains(r.Id)),
				};
			}).ToList(),
		};
		var decisionChecks = result.Items.Any(item =>
			item.AvailableActions.Count > 1)
			? CreatePageActionGrants() : null;
		foreach (var item in result.Items)
		{
			item.AvailableActions = await FilterStaffActionsAsync(item.AvailableActions, decisionChecks);
		}
		return result;
	}

	[Authorize(ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View)]
	public async Task<StudentConcessionRequestsDto> GetStudentRequestsAsync(
		Guid studentId, Guid academicYearId, PagedResultRequestDto input)
	{
		if (academicYearId == Guid.Empty || input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100)
			throw new BusinessException(ConcessionPolicyErrorCodes.InvalidCalculationRule);
		await financeScopeAccessService.EnsureStudentAccessibleAsync(studentId);

		var readScope = await GetConcessionReadScopeAsync(academicYearId);
		var scopedQuery = readScope.Visible.Where(request => request.StudentId == studentId);
		var visibleRequestIds = scopedQuery.Select(request => request.Id);
		var reviewable = readScope.Reviewable.Select(request => request.Id);

		var pageSize = Math.Min(input.MaxResultCount, 100);
		var skip     = input.SkipCount;
		var counts = (await AsyncExecuter.ToListAsync(scopedQuery.GroupBy(x => x.Status)
			.Select(group => new { Status = group.Key, Count = group.Count() })))
			.ToDictionary(x => x.Status, x => x.Count);
		var total = counts.Values.Sum();
		var pending = counts.GetValueOrDefault(ConcessionRequestStatus.Draft) +
			counts.GetValueOrDefault(ConcessionRequestStatus.Pending);
		var approved = counts.GetValueOrDefault(ConcessionRequestStatus.Approved);
		var rejected = counts.GetValueOrDefault(ConcessionRequestStatus.Rejected);
		var page = await concessionRequestRepository.GetStudentHistoryPageAsync(studentId, visibleRequestIds, skip, pageSize);

		// The detail header needs only identity and academic labels. Avoid loading the
		// student's automatically included profile and historical collections.
		var students = await studentRepository.GetQueryableWithoutAutoIncludesAsync();
		var student = await AsyncExecuter.FirstOrDefaultAsync(students.Where(x => x.Id == studentId).Select(x => new
		{
			x.Id, x.FirstName, x.MiddleName, x.LastName, x.RollNo, x.GrNumber, x.GrNo,
			StandardName = x.Standard == null ? null : x.Standard.Name,
			DivisionName = x.Division == null ? null : x.Division.Name,
			BoardName = x.AcademicBoard == null ? null : x.AcademicBoard.Name,
			MediumName = x.AcademicMedium == null ? null : x.AcademicMedium.Name
		}))
			?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(Student), studentId);

		var typeIds  = page.Select(r => r.ConcessionTypeId).Distinct().ToList();
		var types    = typeIds.Count > 0
			? await concessionTypeRepository.GetListAsync(t => typeIds.Contains(t.Id))
			: new List<ConcessionType>();
		var typeMap  = types.ToDictionary(t => t.Id);

		var feeHeadIds = page.SelectMany(r => r.ConcessionFeeHeadMappings.Select(m => m.FeeHeadId)).Distinct().ToList();
		var feeHeads   = feeHeadIds.Count > 0
			? await feeHeadRepository.GetListAsync(fh => feeHeadIds.Contains(fh.Id))
			: new List<FeeHead>();
		var feeHeadMap = feeHeads.ToDictionary(fh => fh.Id, fh => fh.Name);
		var canViewDocuments = await AuthorizationService.IsGrantedAsync(
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.ViewDocument);
		var canViewRefunds = await AuthorizationService.IsGrantedAsync(
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.View);
		var requestIds = page.Select(x => x.Id).ToList();
		var refundMap = canViewRefunds && requestIds.Count > 0
			? (await feeRefundRepository.GetListAsync(x => requestIds.Contains(x.ConcessionRequestId ?? Guid.Empty)))
				.GroupBy(x => x.ConcessionRequestId!.Value)
				.ToDictionary(x => x.Key, x => (IReadOnlyList<ConcessionRefundReferenceDto>)x.Select(r =>
					new ConcessionRefundReferenceDto
					{
						RefundRequestId = r.Id, VoucherNumber = r.VoucherNumber,
						OriginalReceiptId = r.OriginalReceiptId!.Value,
						Amount = r.CalculatedAmount, Status = r.Status.ToString()
					}).ToList())
			: new Dictionary<Guid, IReadOnlyList<ConcessionRefundReferenceDto>>();

		var isAdministrator = currentUser.Id.HasValue && await userScopeService.IsAdminUserAsync(currentUser.Id.Value);
		var items = page.Select(r =>
		{
			typeMap.TryGetValue(r.ConcessionTypeId, out var type);
			return MapStudentItem(r, type, feeHeadMap, canViewDocuments,
				refundMap.GetValueOrDefault(r.Id, []), isAdministrator);
		}).ToList();
		var pageIds = page.Where(request => request.Status is ConcessionRequestStatus.Draft or ConcessionRequestStatus.Pending)
			.Select(request => request.Id).ToArray();
		var reviewablePageIds = pageIds.Length == 0 ? [] :
			(await AsyncExecuter.ToListAsync(reviewable.Where(id =>
				Enumerable.Contains(pageIds, id)))).ToHashSet();
		var studentDecisionChecks = CreatePageActionGrants();
		for (var index = 0; index < items.Count; index++)
		{
			var request = page[index];
			items[index].AvailableActions = await FilterStaffActionsAsync(
				BuildAvailableActions(request, reviewablePageIds.Contains(request.Id)), studentDecisionChecks);
		}

		return new StudentConcessionRequestsDto
		{
			StudentDetails = new StudentBasicDetailDto
			{
				StudentId    = student.Id,
				Name         = FormatStudentName(student.FirstName, student.MiddleName, student.LastName),
				RollNo       = student.RollNo?.ToString() ?? string.Empty,
				GrNumber     = !string.IsNullOrWhiteSpace(student.GrNumber) ? student.GrNumber :
					student.GrNo?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
				StandardName = student.StandardName ?? string.Empty,
				DivisionName = student.DivisionName ?? string.Empty,
				BoardName = student.BoardName ?? string.Empty,
				EducationMediumName = student.MediumName ?? string.Empty,
			},
			ConcessionBasicDetail = new ConcessionBasicDetailDto
			{
				TotalApplications    = total,
				PendingApplications  = pending,
				ApprovedApplications = approved,
				RejectedApplications = rejected,
			},
			TotalCount  = total,
			CurrentPage = skip / pageSize + 1,
			PageSize    = pageSize,
			TotalPages  = (int)Math.Ceiling(total / (double)pageSize),
			Items       = items,
		};
	}

	[Authorize(ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View)]
	public async Task<ConcessionApprovalContextDto> GetApprovalContextAsync(Guid id)
	{
		var request = await concessionRequestRepository.GetWithDetailsAsync(id);
		await EnsureConcessionVisibleAsync(request);
		ConcessionRequestLiveEvaluation? evaluation = null;
		List<DueFee> dueFees;
		if (request.Status is ConcessionRequestStatus.Draft or ConcessionRequestStatus.Pending)
		{
			evaluation = await concessionRequestManager.EvaluateSubmittedAsync(request);
			dueFees = evaluation.DueFees.ToList();
		}
		else
		{
			var allocatedDueIds = request.ConcessionDueFeeAllocations.Select(x => x.DueFeeId).ToHashSet();
			dueFees = await dueFeeRepository.GetListAsync(df =>
				df.StudentId == request.StudentId &&
				df.StudentFeeStructureId == request.StudentFeeStructureId &&
				allocatedDueIds.Contains(df.Id));
		}
		var feeHeadIds = request.ConcessionFeeHeadMappings.Select(m => m.FeeHeadId).ToList();
		var feeHeads = await feeHeadRepository.GetListAsync(fh => feeHeadIds.Contains(fh.Id));
		var feeHeadNameMap = feeHeads.ToDictionary(fh => fh.Id, fh => fh.Name);
		var version = await financePolicyVersionRepository.GetAsync(request.ConcessionPolicyVersionId);
		var policy = JsonSerializer.Deserialize<ConcessionPolicySnapshot>(version.SnapshotJson)
			?? throw new BusinessException(ConcessionPolicyErrorCodes.PolicyVersionNotFound);
		var isReversal = request.Status is ConcessionRequestStatus.Approved or ConcessionRequestStatus.PartiallyReversed;
		var requestedDueAmounts = ConcessionRequestManager.ReadDueFeeEvidence(request)
			.ToDictionary(x => x.DueFeeId, x => x.RequestedAmount);

		var groups = request.ConcessionFeeHeadMappings.Select(m =>
		{
			var liveMapping = evaluation?.Mappings.FirstOrDefault(x => x.FeeHeadId == m.FeeHeadId);
			var liveMaximum = liveMapping?.FeeHeadConcessionAmount ?? m.FeeHeadConcessionAmount;
			var suggestedTotal = isReversal ? 0m : Math.Min(m.FeeHeadConcessionAmount, liveMaximum);
			var eligibleHeadDues = dueFees
				.Where(df => df.FeeHeadId == m.FeeHeadId && ConcessionRequestManager.GetConcessionCapacity(df, policy) > 0m)
				.ToList();
			var suggestedByDue = !isReversal && requestedDueAmounts.Count > 0
				? eligibleHeadDues.ToDictionary(x => x.Id, x => requestedDueAmounts.GetValueOrDefault(x.Id))
				: isReversal || eligibleHeadDues.Count == 0
				? new Dictionary<Guid, decimal>()
				: ConcessionAmountAllocator.AllocateProportionally(
					eligibleHeadDues.Select(x => new ConcessionAmountCapacity(x.Id,
						ConcessionRequestManager.GetConcessionCapacity(x, policy))).ToList(),
					suggestedTotal).ToDictionary(x => x.Key, x => x.Amount);
			var lines = dueFees
				.Where(df => df.FeeHeadId == m.FeeHeadId)
				.OrderBy(df => df.InstallmentSequence.HasValue ? 0 : 1)
				.ThenBy(df => df.InstallmentSequence ?? int.MaxValue)
				.ThenBy(df => df.DemandDate ?? df.CoverageStartDate ?? df.ScheduleDueDate ?? df.DueDate)
				.ThenBy(df => df.Year).ThenBy(df => df.Month).ThenBy(df => df.Id)
				.Select(df =>
				{
					var allocation = request.ConcessionDueFeeAllocations.FirstOrDefault(x => x.DueFeeId == df.Id);
					var reversed = allocation is null ? 0m : request.ConcessionReversals
						.Where(x => x.ConcessionDueFeeAllocationId == allocation.Id).Sum(x => x.Amount);
					var reversible = Math.Max(0m, (allocation?.ConcessionAmount ?? 0m) - reversed);
					return new DueFeeApprovalLineDto
					{
						DueFeeId = df.Id, FeeHeadId = df.FeeHeadId,
						ConcessionDueFeeAllocationId = allocation?.Id,
						Month = (int)df.Month, Year = df.Year,
						MonthLabel = df.Month.ToString(),
						OriginalAmount = df.OriginalAmount,
						PaidAmount = df.PaidAmount,
						OutstandingAmount = df.OutstandingAmount,
						Status = df.Status.ToString(),
						IsSelectable = isReversal ? reversible > 0m : ConcessionRequestManager.GetConcessionCapacity(df, policy) > 0m,
						MaxConcessionAmount = isReversal ? reversible : ConcessionRequestManager.GetConcessionCapacity(df, policy),
						SuggestedConcessionAmount = suggestedByDue.GetValueOrDefault(df.Id),
						AppliedConcessionAmount = allocation?.ConcessionAmount ?? 0m,
						ReversedConcessionAmount = reversed,
						ReversibleConcessionAmount = reversible,
						ConcurrencyStamp = df.ConcurrencyStamp,
					};
				}).ToList();

			return new FeeHeadApprovalGroupDto
			{
				FeeHeadId = m.FeeHeadId,
				FeeHeadName = feeHeadNameMap.GetValueOrDefault(m.FeeHeadId, string.Empty),
				RequestedConcessionAmount = m.FeeHeadConcessionAmount,
				LiveMaximumConcessionAmount = liveMaximum,
				SuggestedConcessionAmount = suggestedTotal,
				HasChangedSinceSubmission = liveMaximum < m.FeeHeadConcessionAmount ||
					dueFees.Where(x => x.FeeHeadId == m.FeeHeadId)
						.Any(x => requestedDueAmounts.GetValueOrDefault(x.Id) >
							ConcessionRequestManager.GetConcessionCapacity(x, policy)),
				DueFeeLines = lines,
			};
		}).ToList();
		var previewFingerprint = ComputePreviewFingerprint(
			request.ConcessionPolicyVersionId,
			dueFees,
			evaluation?.Mappings.AsEnumerable() ?? request.ConcessionFeeHeadMappings.AsEnumerable());

		return new ConcessionApprovalContextDto
		{
			BenefitBlocker = request.Status is ConcessionRequestStatus.Draft or ConcessionRequestStatus.Pending
				? MapBenefitBlocker(await concessionRequestRepository.FindBlockingBenefitAsync(
					request.StudentId, request.ConcessionTypeId, request.AcademicYearId, request.Id)) : null,
			ConcessionRequestId = request.Id,
			StudentId           = request.StudentId,
			ConcessionPolicyName = policy.PolicyName,
			ConcessionPolicyCode = policy.PolicyCode,
			ConcessionPolicyVersion = policy.Version,
			RequestConcurrencyStamp = request.ConcurrencyStamp,
			TotalRequestedConcessionAmount = request.GetTotalRequestedConcession(),
			TotalLiveMaximumConcessionAmount = groups.Sum(x => x.LiveMaximumConcessionAmount),
			HasChangedSinceSubmission = groups.Any(x => x.HasChangedSinceSubmission),
			PreviewFingerprint = previewFingerprint,
			FeeHeadGroups = groups,
		};
	}
}
