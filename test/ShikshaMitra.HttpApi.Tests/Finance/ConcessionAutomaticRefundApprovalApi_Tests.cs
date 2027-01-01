using System;
using System.Linq;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Accounts.CashManagement;
using ShikshaMitra.Finance.ConcessionRequests;
using ShikshaMitra.Finance.FeeCollectionTests;
using ShikshaMitra.Finance.FeeRefunds;
using ShikshaMitra.Finance.FeeRefundTests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.Concessions.Dtos;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.FeeRefund.Dtos;
using ShikshaMitra.Finance.Fees.FeeRefund.Repositories;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Finance.Concessions;

[Collection(ConcessionAutomaticRefundApiTestCollection.Name)]
public class ConcessionAutomaticRefundApprovalApi_Tests : ConcessionRequestApiTestsBase
{
	public ConcessionAutomaticRefundApprovalApi_Tests(ConcessionAutomaticRefundApiTestFactory factory) : base(factory)
	{
		FeeRefundTestHelper.DefaultAcademicYearId = factory.SeededAcademicYearId;
		FeeRefundTestHelper.DefaultBoardId = factory.SeededBoardId;
		FeeRefundTestHelper.DefaultMediumId = factory.SeededMediumId;
		FeeRefundTestHelper.DefaultMediumStageId = factory.SeededMediumStageId;
		FeeRefundTestHelper.DefaultStandardId = factory.SeededStandardId;
		FeeRefundTestHelper.DefaultDivisionId = factory.SeededDivisionId;
		FeeCollectionTestHelper.DefaultAcademicYearId = factory.SeededAcademicYearId;
		FeeCollectionTestHelper.DefaultMediumId = factory.SeededMediumId;
		FeeCollectionTestHelper.DefaultStandardId = factory.SeededStandardId;
		FeeCollectionTestHelper.DefaultDivisionId = factory.SeededDivisionId;
	}

	[FeeRefundPostgresTheory]
	[InlineData(false, null)]
	[InlineData(true, "UPI")]
	[InlineData(true, "Cheque")]
	[InlineData(true, "Demand Draft (DD)")]
	[InlineData(true, "Bank Transfer (NEFT/RTGS/IMPS)")]
	public async Task Approval_of_paid_concession_obeys_automatic_refund_policy_and_replays_once(bool automatic, string? method)
	{
		using var maker = await CreatePersistedCheckerClientAsync();
		var draft = await CreatePaidDraftAsync(automatic, maker);
		var previewResponse = await maker.PostAsJsonAsync(
			$"{BaseUrl}/preview?academicYearId={Factory.SeededAcademicYearId}",
			new ConcessionRequestPreviewInputDto
			{
				StudentId = draft.StudentId, StudentFeeStructureId = draft.StudentFeeStructureId,
				ConcessionTypeId = draft.ConcessionTypeId, ConcessionPolicyId = draft.ConcessionPolicyId,
				ConcessionPolicyVersionId = draft.ConcessionPolicyVersionId,
				FeeHeadConcessions = draft.FeeHeadConcessions.Select(x => new FeeHeadConcessionDto { FeeHeadId = x.FeeHeadId }).ToList(),
			}, JsonOptions);
		await EnsureHttpSuccessAsync(previewResponse);
		var preview = (await previewResponse.Content.ReadFromJsonAsync<ConcessionRequestPreviewDto>(JsonOptions))!;
		var submission = await maker.PostAsJsonAsync($"{BaseUrl}/{draft.ConcessionRequestId}/submit",
			new SubmitConcessionRequestDto { ConcurrencyStamp = draft.ConcurrencyStamp,
				PreviewFingerprint = preview.PreviewFingerprint, IdempotencyKey = Guid.NewGuid().ToString("N") }, JsonOptions);
		await EnsureHttpSuccessAsync(submission);
		(await submission.Content.ReadFromJsonAsync<ApiDataResponseDto<ConcessionRequestDetailDto>>(JsonOptions))!
			.Data!.Status.ShouldBe(ConcessionRequestStatus.Pending);
		using var checker = await CreatePersistedCheckerClientAsync();
		var reviewerId = Guid.Parse(checker.DefaultRequestHeaders.GetValues("X-Test-UserId").Single());
		await FeeRefundTestHelper.SetAdministratorAsync(Factory.Services, reviewerId, true);
		var context = (await checker.GetFromJsonAsync<ConcessionApprovalContextDto>(
			$"{BaseUrl}/{draft.ConcessionRequestId}/approval-context", JsonOptions))!;
		var command = new ApproveConcessionRequestDto
		{
			RequestConcurrencyStamp = context.RequestConcurrencyStamp,
			PreviewFingerprint = context.PreviewFingerprint,
			IdempotencyKey = Guid.NewGuid().ToString("N"),
		};
		var url = $"{ConcessionRequestsBaseUrl}/{draft.ConcessionRequestId}/approve";
		if (automatic)
		{
			var missing = await checker.PostAsJsonAsync(url, command, JsonOptions);
			missing.IsSuccessStatusCode.ShouldBeFalse();
		}
		var impact = await PreviewDecisionAsync(checker, draft.ConcessionRequestId, context);
		impact.RefundRequestAmount.ShouldBe(1538m);
		if (automatic)
		{
			impact.RefundSources.Single().Amount.ShouldBe(1538m);
			impact.AllowedRefundMethods.ShouldContain(method!);
			command.RefundPayment = MakeRefundPayment(method!, impact.RefundPreviewFingerprint!);
			command.RefundPayment.PreviewFingerprint = new string('A', 64);
			var stale = await checker.PostAsJsonAsync(url, command, JsonOptions);
			stale.IsSuccessStatusCode.ShouldBeFalse();
			command.RefundPayment.PreviewFingerprint = impact.RefundPreviewFingerprint;
		}
		var approval = await checker.PostAsJsonAsync(url, command, JsonOptions);
		await EnsureHttpSuccessAsync(approval);
		var result = (await approval.Content.ReadFromJsonAsync<ConcessionApprovalResponseDto>(JsonOptions))!;
		result.TotalApprovedAmount.ShouldBe(1538m);
		result.RefundRequests.Count.ShouldBe(automatic ? 1 : 0);
		var replay = await checker.PostAsJsonAsync(url, command, JsonOptions);
		await EnsureHttpSuccessAsync(replay);
		var replayResult = (await replay.Content.ReadFromJsonAsync<ConcessionApprovalResponseDto>(JsonOptions))!;
		replayResult.RefundRequests.Select(x => x.RefundRequestId).ShouldBe(result.RefundRequests.Select(x => x.RefundRequestId));
		var detail = (await checker.GetFromJsonAsync<ApiDataResponseDto<ConcessionRequestDetailDto>>(
			$"{BaseUrl}/{draft.ConcessionRequestId}", JsonOptions))!.Data!;
		detail.Status.ShouldBe(ConcessionRequestStatus.Approved);
		detail.PaidConcessionAmount.ShouldBe(1538m);
		detail.RefundRequests.Count.ShouldBe(automatic ? 1 : 0);
		var refunds = (await checker.GetFromJsonAsync<PagedResultDto<FeeRefundRequestDto>>(
			$"/api/fee-refunds?studentId={draft.StudentId}&academicYearId={Factory.SeededAcademicYearId}", JsonOptions))!;
		refunds.TotalCount.ShouldBe(automatic ? 1 : 0);
		if (automatic)
		{
			result.RefundRequests.Single().Status.ShouldBe(nameof(FeeRefundStatus.Submitted));
			replayResult.RefundRequests.Single().Status.ShouldBe(nameof(FeeRefundStatus.Submitted));
			detail.RefundRequests.Single().Status.ShouldBe(nameof(FeeRefundStatus.Submitted));
			var refund = refunds.Items.Single();
			refund.ConcessionRequestId.ShouldBe(draft.ConcessionRequestId);
			refund.CalculatedAmount.ShouldBe(1538m);
			refund.ApprovedAmount.ShouldBe(0m);
			refund.ProcessedAmount.ShouldBe(0m);
			refund.RefundMethod.ShouldBe(method);
			result.RefundRequests.Single().Method.ShouldBe(method);
			var recipientField = method is "UPI" or "Bank Transfer (NEFT/RTGS/IMPS)" ? "beneficiaryName" : "payeeName";
			refund.PaymentDetails![recipientField]!.ToString().ShouldBe("Test Parent");
			refund.OriginalReceiptId.ShouldNotBeNull();
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>()
				.Change(Guid.Parse("11111111-1111-1111-1111-111111111111"));
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var stored = await services.GetRequiredService<IFeeRefundRepository>()
				.FindWithLinesAsync(result.RefundRequests.Single().RefundRequestId);
			stored!.ReviewedByUserId.ShouldBeNull();
			stored.Reservations.ShouldBeEmpty();
			var audit = await services.GetRequiredService<IRepository<FinanceAuditEvent, Guid>>().GetListAsync(
				x => x.EntityId == stored.Id && x.EntityType == FinanceAuditEntityTypes.FeeRefund);
			audit.ShouldNotContain(x => x.Action == FinanceAuditActions.Approve);
			audit.Single(x => x.Action == FinanceAuditActions.Submit).ActorUserId.ShouldBe(reviewerId);
			await uow.CompleteAsync();
		}

		if (automatic)
		{
			var refund = result.RefundRequests.Single();
			using var independent = await CreateRefundApproverAsync();
			var decisionUrl = $"/api/fee-refunds/{refund.RefundRequestId}/approve";
			var decision = new FeeRefundActionDto { Notes = "Checked linked receipt" };
			using var self = await checker.PostAsJsonAsync(decisionUrl, decision, JsonOptions);
			(await self.Content.ReadAsStringAsync()).ShouldContain(FeeRefundErrorCodes.MakerCheckerViolation);
			using var approved = await independent.PostAsJsonAsync(decisionUrl, decision, JsonOptions);
			await EnsureHttpSuccessAsync(approved);
			(await approved.Content.ReadFromJsonAsync<FeeRefundRequestDto>(JsonOptions))!.Status.ShouldBe(FeeRefundStatus.Approved);
			var payout = new RecordRefundPayoutDto
			{
				IdempotencyKey = Guid.NewGuid().ToString("N"), Method = "Cash",
				Amount = refund.Amount, PaymentDate = DateTimeOffset.UtcNow,
				ExpenseCategoryId = await FeeRefundTestHelper.SeedRefundExpenseCategoryAsync(Factory.Services),
				BankAccountId = await FeeRefundTestHelper.SeedSchoolBankAccountAsync(Factory.Services),
				ExternalReference = Guid.NewGuid().ToString("N"),
			};
			var payoutUrl = $"/api/fee-refunds/{refund.RefundRequestId}/payout";
			var mismatched = await checker.PostAsJsonAsync(payoutUrl, payout, JsonOptions);
			mismatched.IsSuccessStatusCode.ShouldBeFalse();
			payout.Method = method!;
			var recorded = await checker.PostAsJsonAsync(payoutUrl, payout, JsonOptions);
			await EnsureHttpSuccessAsync(recorded);
			(await recorded.Content.ReadFromJsonAsync<FeeRefundRequestDto>(JsonOptions))!.Status
				.ShouldBe(FeeRefundStatus.Processed);
		}
	}

	[FeeRefundPostgresTheory]
	[InlineData(true, false)]
	[InlineData(false, false)]
	[InlineData(true, true)]
	[InlineData(false, true)]
	public async Task Administrator_submission_creates_pending_refund_only_when_enabled_and_replays_once(bool automatic, bool createAndSubmit)
	{
		using var administrator = await CreatePersistedCheckerClientAsync();
		var administratorId = Guid.Parse(administrator.DefaultRequestHeaders.GetValues("X-Test-UserId").Single());
		await FeeRefundTestHelper.SetAdministratorAsync(Factory.Services, administratorId, true);
		var draft = await CreatePaidDraftAsync(automatic, administrator);
		var previewResponse = await administrator.PostAsJsonAsync(
			$"{BaseUrl}/preview?academicYearId={Factory.SeededAcademicYearId}",
			new ConcessionRequestPreviewInputDto
			{
				StudentId = draft.StudentId, StudentFeeStructureId = draft.StudentFeeStructureId,
				ConcessionTypeId = draft.ConcessionTypeId, ConcessionPolicyId = draft.ConcessionPolicyId,
				ConcessionPolicyVersionId = draft.ConcessionPolicyVersionId,
				FeeHeadConcessions = draft.FeeHeadConcessions.Select(x => new FeeHeadConcessionDto { FeeHeadId = x.FeeHeadId }).ToList(),
			}, JsonOptions);
		await EnsureHttpSuccessAsync(previewResponse);
		var preview = (await previewResponse.Content.ReadFromJsonAsync<ConcessionRequestPreviewDto>(JsonOptions))!;
		object command = createAndSubmit
			? new CreateConcessionRequestDto
			{
				StudentId = draft.StudentId, StudentFeeStructureId = draft.StudentFeeStructureId,
				ConcessionTypeId = draft.ConcessionTypeId, ConcessionPolicyId = draft.ConcessionPolicyId,
				ConcessionPolicyVersionId = draft.ConcessionPolicyVersionId,
				FeeHeadConcessions = draft.FeeHeadConcessions.Select(x => new FeeHeadConcessionDto { FeeHeadId = x.FeeHeadId }).ToList(),
				PreviewFingerprint = preview.PreviewFingerprint, IdempotencyKey = Guid.NewGuid().ToString("N"),
			}
			: new SubmitConcessionRequestDto
			{
				ConcurrencyStamp = draft.ConcurrencyStamp, PreviewFingerprint = preview.PreviewFingerprint,
				IdempotencyKey = Guid.NewGuid().ToString("N"),
			};
		var url = createAndSubmit
			? $"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}"
			: $"{BaseUrl}/{draft.ConcessionRequestId}/submit";
		var submission = await administrator.PostAsJsonAsync(url, automatic ? WithUpiRefund(command, preview.RefundPreviewFingerprint!) : command, JsonOptions);
		await EnsureHttpSuccessAsync(submission);
		var detail = (await submission.Content.ReadFromJsonAsync<ApiDataResponseDto<ConcessionRequestDetailDto>>(JsonOptions))!.Data!;
		detail.Status.ShouldBe(ConcessionRequestStatus.Approved);
		detail.PaidConcessionAmount.ShouldBe(1538m);
		detail.RefundRequests.Count.ShouldBe(automatic ? 1 : 0);
		var replay = await administrator.PostAsJsonAsync(url, automatic ? WithUpiRefund(command, preview.RefundPreviewFingerprint!) : command, JsonOptions);
		await EnsureHttpSuccessAsync(replay);
		var refunds = (await administrator.GetFromJsonAsync<PagedResultDto<FeeRefundRequestDto>>(
			$"/api/fee-refunds?studentId={draft.StudentId}&academicYearId={Factory.SeededAcademicYearId}", JsonOptions))!;
		refunds.TotalCount.ShouldBe(automatic ? 1 : 0);
		if (automatic)
		{
			detail.RefundRequests.Single().Status.ShouldBe(nameof(FeeRefundStatus.Submitted));
			var refund = refunds.Items.Single();
			refund.Status.ShouldBe(FeeRefundStatus.Submitted);
			refund.ApprovedAmount.ShouldBe(0m);
			refund.ProcessedAmount.ShouldBe(0m);
			refund.Settlements.ShouldBeEmpty();
		}
	}

	[FeeRefundPostgresFact]
	public async Task Automatic_refund_preview_explains_when_payment_is_awaiting_verification()
	{
		using var administrator = await CreatePersistedCheckerClientAsync();
		var administratorId = Guid.Parse(administrator.DefaultRequestHeaders.GetValues("X-Test-UserId").Single());
		await FeeRefundTestHelper.SetAdministratorAsync(Factory.Services, administratorId, true);
		var draft = await CreatePaidDraftAsync(true, administrator, pendingVerification: true);
		var response = await administrator.PostAsJsonAsync(
			$"{BaseUrl}/preview?academicYearId={Factory.SeededAcademicYearId}",
			new ConcessionRequestPreviewInputDto
			{
				StudentId = draft.StudentId, StudentFeeStructureId = draft.StudentFeeStructureId,
				ConcessionTypeId = draft.ConcessionTypeId, ConcessionPolicyId = draft.ConcessionPolicyId,
				ConcessionPolicyVersionId = draft.ConcessionPolicyVersionId,
				FeeHeadConcessions = draft.FeeHeadConcessions.Select(x => new FeeHeadConcessionDto { FeeHeadId = x.FeeHeadId }).ToList(),
			}, JsonOptions);
		await EnsureHttpSuccessAsync(response);
		var preview = (await response.Content.ReadFromJsonAsync<ConcessionRequestPreviewDto>(JsonOptions))!;
		preview.RefundRequestAmount.ShouldBe(1538m);
		preview.RefundBlocker.ShouldBe("A payment for the selected installments is awaiting verification. Once it has cleared, verify it in Finance → Accounts → Reconciliation, then reopen the approval preview.");
		preview.RefundSources.ShouldBeEmpty();
		preview.RefundPreviewFingerprint.ShouldBeNull();
	}

	private static object WithUpiRefund(object command, string fingerprint)
	{
		var payload = JsonSerializer.SerializeToNode(command, JsonOptions)!.AsObject();
		payload["refundPayment"] = JsonSerializer.SerializeToNode(MakeRefundPayment("UPI", fingerprint), JsonOptions);
		return payload;
	}

	[FeeRefundPostgresFact]
	public async Task Cash_approval_rolls_back_when_short_then_pays_once_from_multiple_sources()
	{
		using var administrator = await CreatePersistedCheckerClientAsync();
		var administratorId = Guid.Parse(administrator.DefaultRequestHeaders.GetValues("X-Test-UserId").Single());
		await FeeRefundTestHelper.SetAdministratorAsync(Factory.Services, administratorId, true);
		using var maker = await CreatePersistedCheckerClientAsync();
		var draft = await CreatePaidDraftAsync(true, maker);
		var context = (await administrator.GetFromJsonAsync<ConcessionApprovalContextDto>(
			$"{BaseUrl}/{draft.ConcessionRequestId}/approval-context", JsonOptions))!;
		var impact = await PreviewDecisionAsync(administrator, draft.ConcessionRequestId, context);
		impact.CanCompleteCashRefund.ShouldBeFalse();
		var category = await FeeRefundTestHelper.SeedRefundExpenseCategoryAsync(Factory.Services);
		var firstSource = await SeedCashAsync(draft.StudentId, administratorId, 900m);
		var command = new ApproveConcessionRequestDto
		{
			RequestConcurrencyStamp = impact.RequestConcurrencyStamp, PreviewFingerprint = impact.PreviewFingerprint,
			IdempotencyKey = Guid.NewGuid().ToString("N"),
			RefundPayment = new ConcessionRefundPaymentDto
			{
				Method = "Cash", PreviewFingerprint = impact.RefundPreviewFingerprint,
				PaymentDetails = new() { ["receivedBy"] = "Test Parent" },
				CashHandoverConfirmed = true, ExpenseCategoryId = category,
			},
		};
		var approveUrl = $"{ConcessionRequestsBaseUrl}/{draft.ConcessionRequestId}/approve";
		var cashUrl = $"/api/finance/cash-management?academicYearId={Factory.SeededAcademicYearId}";
		var before = await administrator.GetFromJsonAsync<CashPage>(cashUrl, JsonOptions);
		var blocked = await administrator.PostAsJsonAsync(approveUrl, command, JsonOptions);
		blocked.IsSuccessStatusCode.ShouldBeFalse();
		command.RefundPayment.CashHandoverConfirmed = false;
		command.RefundPayment.ExpenseCategoryId = null;
		var unchanged = (await administrator.GetFromJsonAsync<ApiDataResponseDto<ConcessionRequestDetailDto>>(
			$"{BaseUrl}/{draft.ConcessionRequestId}", JsonOptions))!.Data!;
		unchanged.Status.ShouldBe(ConcessionRequestStatus.Draft);
		unchanged.RefundRequests.ShouldBeEmpty();
		(await administrator.GetFromJsonAsync<CashPage>(cashUrl, JsonOptions))!.AvailableCash.ShouldBe(before!.AvailableCash);

		var approval = await administrator.PostAsJsonAsync(approveUrl, command, JsonOptions);
		await EnsureHttpSuccessAsync(approval);
		var refund = (await approval.Content.ReadFromJsonAsync<ConcessionApprovalResponseDto>(JsonOptions))!.RefundRequests.Single();
		refund.Status.ShouldBe(nameof(FeeRefundStatus.Submitted));
		refund.Method.ShouldBe("Cash");
		var replay = await administrator.PostAsJsonAsync(approveUrl, command, JsonOptions);
		await EnsureHttpSuccessAsync(replay);
		(await replay.Content.ReadFromJsonAsync<ConcessionApprovalResponseDto>(JsonOptions))!
			.RefundRequests.Single().RefundRequestId.ShouldBe(refund.RefundRequestId);
		using var independent = await CreateRefundApproverAsync();
		var payUrl = $"/api/fee-refunds/{refund.RefundRequestId}/approve";
		var decision = new FeeRefundActionDto { ExpenseCategoryId = category, Notes = "Verified cash recipient" };
		using var self = await administrator.PostAsJsonAsync(payUrl, decision, JsonOptions);
		(await self.Content.ReadAsStringAsync()).ShouldContain(FeeRefundErrorCodes.MakerCheckerViolation);
		using var shortfall = await independent.PostAsJsonAsync(payUrl, decision, JsonOptions);
		(await shortfall.Content.ReadAsStringAsync()).ShouldContain("Finance:CashManagement:InsufficientCash");
		(await administrator.GetFromJsonAsync<CashPage>(cashUrl, JsonOptions))!.AvailableCash.ShouldBe(before!.AvailableCash);
		var secondSource = await SeedCashAsync(draft.StudentId, administratorId, 700m);
		before = await administrator.GetFromJsonAsync<CashPage>(cashUrl, JsonOptions);
		for (var attempt = 0; attempt < 2; attempt++)
		{
			using var paid = await independent.PostAsJsonAsync(payUrl, decision, JsonOptions);
			await EnsureHttpSuccessAsync(paid);
			(await paid.Content.ReadFromJsonAsync<FeeRefundRequestDto>(JsonOptions))!.Status.ShouldBe(FeeRefundStatus.Processed);
		}
		(await administrator.GetFromJsonAsync<CashPage>(cashUrl, JsonOptions))!.AvailableCash
			.ShouldBe(before!.AvailableCash - 1538m);
		var expenses = await administrator.GetFromJsonAsync<CashExpensePage>(
			$"/api/finance/cash-management/expenses?academicYearId={Factory.SeededAcademicYearId}", JsonOptions);
		var expense = expenses!.Items.Where(row =>
		{
			var references = row.SourceReference?.Split(',', StringSplitOptions.TrimEntries);
			return references is not null && references.Contains(firstSource) && references.Contains(secondSource);
		}).ShouldHaveSingleItem();
		expense.Amount.ShouldBe(1538m);
	}

	private async Task<System.Net.Http.HttpClient> CreateRefundApproverAsync()
	{
		var client = await CreatePersistedCheckerClientAsync();
		var id = Guid.Parse(client.DefaultRequestHeaders.GetValues("X-Test-UserId").Single());
		await FeeRefundTestHelper.SetAdministratorAsync(Factory.Services, id, true);
		return client;
	}

	private async Task<string> SeedCashAsync(Guid studentId, Guid actorId, decimal amount)
	{
		var tenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var id = Guid.NewGuid();
		var reference = $"refund-cash-{id:N}";
		await services.GetRequiredService<IRepository<CashCollection, Guid>>().InsertAsync(
			new CashCollection(id, tenantId, Factory.SeededAcademicYearId, id, $"fixture:{id:N}", null,
				reference, "Cash source", amount, DateTimeOffset.UtcNow.AddDays(-1), actorId, studentId, null));
		await uow.CompleteAsync();
		return reference;
	}

	private async Task<ConcessionApprovalPreviewDto> PreviewDecisionAsync(System.Net.Http.HttpClient actor,
		Guid id, ConcessionApprovalContextDto context)
	{
		var response = await actor.PostAsJsonAsync($"{ConcessionRequestsBaseUrl}/{id}/approval-preview",
			new PreviewConcessionApprovalDto
			{
				RequestConcurrencyStamp = context.RequestConcurrencyStamp, PreviewFingerprint = context.PreviewFingerprint,
			}, JsonOptions);
		await EnsureHttpSuccessAsync(response);
		return (await response.Content.ReadFromJsonAsync<ConcessionApprovalPreviewDto>(JsonOptions))!;
	}

	private static ConcessionRefundPaymentDto MakeRefundPayment(string method, string fingerprint) => new()
	{
		Method = method,
		PreviewFingerprint = fingerprint,
		PaymentDetails = method switch
		{
			"UPI" => new() { ["beneficiaryName"] = "Test Parent", ["upiId"] = "test.parent@bank" },
			"Bank Transfer (NEFT/RTGS/IMPS)" => new()
			{
				["beneficiaryName"] = "Test Parent", ["beneficiaryBankName"] = "Test Bank",
				["beneficiaryAccountNumber"] = "00123456789", ["ifscCode"] = "TEST0123456",
			},
			_ => new() { ["payeeName"] = "Test Parent" },
		},
	};

	private async Task<System.Net.Http.HttpClient> CreatePersistedCheckerClientAsync()
	{
		var id = Guid.NewGuid();
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var name = $"concession-refund-checker-{id:N}";
		await services.GetRequiredService<IRepository<Volo.Abp.Identity.IdentityUser, Guid>>().InsertAsync(
			new Volo.Abp.Identity.IdentityUser(id, name, $"{name}@example.test", tenantId));
		await services.GetRequiredService<IRepository<ShikshaMitra.Security.UserScope.UserScopeAssignment, Guid>>().InsertAsync(
			new ShikshaMitra.Security.UserScope.UserScopeAssignment(Guid.NewGuid(), tenantId, id,
				description: "Concession automatic refund regression scope"));
		await uow.CompleteAsync();
		return CreateClientAs(id);
	}

	private async Task EnsureHttpSuccessAsync(System.Net.Http.HttpResponseMessage response)
	{
		response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync() +
			Environment.NewLine + string.Join(Environment.NewLine, ((ConcessionAutomaticRefundApiTestFactory)Factory).ServerErrors));
	}

	private async Task<ConcessionRequestDetailDto> CreatePaidDraftAsync(bool automatic,
		System.Net.Http.HttpClient? author = null, bool pendingVerification = false)
	{
		var (studentId, dueId) = await FeeRefundTestHelper.SeedStudentWithPaidDueFeeAsync(Client, Factory.Services,
			10000d, pendingVerification: pendingVerification);
		var typeId = await ConcessionRequestTestHelper.CreateConcessionTypeAsync(Client);
		CreateConcessionDraftDto input;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var due = await services.GetRequiredService<IDueFeeRepository>().GetAsync(dueId);
			var assignment = await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>().GetAsync(due.StudentFeeStructureId!.Value);
			var metadata = new FeeStructureMetadata(Guid.NewGuid(), tenantId, Factory.SeededAcademicYearId,
				Factory.SeededBoardId, Factory.SeededMediumId, null, $"Automatic concession {Guid.NewGuid():N}");
			await services.GetRequiredService<IRepository<FeeStructureMetadata, Guid>>().InsertAsync(metadata);
			await services.GetRequiredService<IRepository<FeeStructure, Guid>>().InsertAsync(new FeeStructure(
				assignment.FeeStructureStandardId, tenantId, metadata.Id, Factory.SeededStandardId, metadata.Name!));
			var head = await services.GetRequiredService<IRepository<FeeHead, Guid>>().GetAsync(due.FeeHeadId);
			head.Update(head.FeeCategoryId, head.Name, head.Module, true, head.Description, head.IncomeCategoryId);
			var policy = new ConcessionPolicy(Guid.NewGuid(), tenantId, Factory.SeededAcademicYearId,
				new ConcessionPolicyUpdateModel($"Automatic refund {Guid.NewGuid():N}", $"AR{Guid.NewGuid():N}"[..20], null,
					ConcessionPolicyStatus.Active, false, ConcessionValueSource.PolicyFixed,
					ConcessionCalculationMethod.FixedAmount, null, 1538m, null, null, ConcessionApplyOn.AllFees,
					RoundingMethodType.RoundUp, AutoCreateRefund: automatic));
			await services.GetRequiredService<IRepository<ConcessionPolicy, Guid>>().InsertAsync(policy);
			var version = new FinancePolicyVersion(Guid.NewGuid(), tenantId, "concession", policy.Id,
				policy.AcademicYearId, policy.Version, policy.PolicyName, "Active", JsonSerializer.Serialize(policy.ToSnapshot()), "created");
			await services.GetRequiredService<IRepository<FinancePolicyVersion, Guid>>().InsertAsync(version);
			input = new CreateConcessionDraftDto
			{
				StudentId = studentId, StudentFeeStructureId = assignment.Id, ConcessionTypeId = typeId,
				ConcessionPolicyId = policy.Id, ConcessionPolicyVersionId = version.Id,
				FeeHeadConcessions = [new() { FeeHeadId = head.Id }], IdempotencyKey = Guid.NewGuid().ToString("N"),
			};
			await uow.CompleteAsync();
		}
		var client = author ?? Client;
		var contextResponse = await client.GetAsync($"{BaseUrl}/context?academicYearId={Factory.SeededAcademicYearId}" +
			$"&studentId={studentId}&studentFeeStructureId={input.StudentFeeStructureId}" +
			$"&concessionPolicyId={input.ConcessionPolicyId}&concessionPolicyVersionId={input.ConcessionPolicyVersionId}");
		await EnsureHttpSuccessAsync(contextResponse);
		var context = (await contextResponse.Content.ReadFromJsonAsync<ConcessionRequestContextDto>(JsonOptions))!;
		var paid = context.EligibleDueFees.Single(x => x.DueFeeId == dueId);
		paid.PaidAmount.ShouldBe(10000m);
		paid.OutstandingAmount.ShouldBe(0m);
		paid.EligibleConcessionAmount.ShouldBe(10000m);
		context.FeeHeads.Single(x => x.FeeHeadId == paid.FeeHeadId).EligibleOutstanding.ShouldBe(10000m);
		var draftResponse = await client.PostAsJsonAsync($"{BaseUrl}/drafts?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
		await EnsureHttpSuccessAsync(draftResponse);
		return (await draftResponse.Content.ReadFromJsonAsync<ApiDataResponseDto<ConcessionRequestDetailDto>>(JsonOptions))!.Data!;
	}
}
