using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance;

namespace ShikshaMitra.Finance.Notifications;

[RemoteService(false)]
public class FinanceNotificationHistoryAppService(FinanceNotificationStaffAccess access, FinanceNotificationCatalogue catalogue,
	FinanceScopeAccessService scopes, IPermissionChecker permissions, IRepository<FeePaymentReceipt, Guid> receipts,
	IDueFeeRepository dues, IRepository<FeeHead, Guid> feeHeads,
	IRepository<CommunicationCampaign, Guid> campaigns, IRepository<NotificationIntent, Guid> intents,
	IRepository<NotificationDispatch, Guid> dispatches, FinanceAuditNotificationVisibility auditVisibility) : ApplicationService, IFinanceNotificationHistoryAppService
{
	public virtual async Task<PagedResultDto<FinanceNotificationHistoryItemDto>> GetHistoryAsync(
		FinanceNotificationHistoryQuery input, CancellationToken cancellationToken)
	{
		var (tenantId, _, _) = await access.RequireAsync(Permissions.Notification.View, cancellationToken);
		if (input.AcademicYearId == Guid.Empty || input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100 ||
			input.From > input.To || input.Status.HasValue && !Enum.IsDefined(input.Status.Value))
			throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);
		if (!string.IsNullOrEmpty(input.EventKey)) _ = catalogue.Get(input.EventKey);

		var canReadReceipts = await permissions.IsGrantedAsync(Permissions.Fees_InvoiceReceipt.View);
		var canReadVerification = await permissions.IsGrantedAsync(Permissions.Accounts_Reconciliation.View);
		var canReadDues = await permissions.IsGrantedAsync(Permissions.Fees_FeeCollections.View);
		var auditKeys = await auditVisibility.ReadableKeysAsync(staffOnly: null);
		if (!canReadReceipts && !canReadVerification && !canReadDues && auditKeys.Length == 0) return new(0, []);
		await scopes.EnsureCollectionYearAccessibleAsync(input.AcademicYearId);
		var visibleAudits = await auditVisibility.VisibleForStaffAsync(tenantId, input.AcademicYearId);
		var students = await scopes.GetScopedStudentIdsQueryAsync();
		var accounts = await scopes.GetScopedFeeCollectionAccountIdsQueryAsync(input.AcademicYearId, cancellationToken);
		var visiblePayments = (await receipts.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			x.AcademicYearId == input.AcademicYearId && x.StudentId.HasValue && students.Contains(x.StudentId.Value) &&
			(!x.FinanceFeeAccountId.HasValue || accounts.Contains(x.FinanceFeeAccountId.Value)))
			.Select(x => x.FeeCollectionTransactionId);
		var visibleDues = from due in await dues.GetQueryableAsync()
			join head in await feeHeads.GetQueryableAsync() on due.FeeHeadId equals head.Id
			where due.TenantId == tenantId && !due.IsDeleted && head.TenantId == tenantId && !head.IsDeleted &&
				head.AcademicYearId == input.AcademicYearId && due.StudentId.HasValue && students.Contains(due.StudentId.Value) &&
				(!due.FinanceFeeAccountId.HasValue || accounts.Contains(due.FinanceFeeAccountId.Value))
			select due.Id;
		var work = from intent in await intents.GetQueryableAsync()
			join campaign in await campaigns.GetQueryableAsync() on intent.CampaignId equals campaign.Id
			where intent.TenantId == tenantId && !intent.IsDeleted && campaign.TenantId == tenantId && !campaign.IsDeleted &&
				campaign.CampaignType == NotificationCampaignTypes.Finance && campaign.SourceModule == CommunicationSourceModule.Finance &&
				((intent.SourceType == FinanceNotificationEventKeys.PaymentSource && visiblePayments.Contains(intent.SourceId) &&
					(canReadReceipts && intent.EventKey == FinanceNotificationEventKeys.ReceiptIssued ||
						canReadVerification && (intent.EventKey == FinanceNotificationEventKeys.PendingVerification ||
							intent.EventKey == FinanceNotificationEventKeys.VerificationRejected))) ||
				 (canReadDues && intent.SourceType == FinanceNotificationEventKeys.FeeSource && visibleDues.Contains(intent.SourceId)) ||
				 (intent.SourceType == FinanceAuditNotificationEvents.Source && Enumerable.Contains(auditKeys, intent.EventKey) &&
					 visibleAudits.Contains(intent.SourceId)))
			select intent;
		if (!string.IsNullOrEmpty(input.EventKey)) work = work.Where(x => x.EventKey == input.EventKey);
		if (input.From is { } from) work = work.Where(x => x.OccurredAt >= from);
		if (input.To is { } to) work = work.Where(x => x.OccurredAt < to);

		var attempts = (await dispatches.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted);
		var history = from intent in work
			join attempt in attempts on intent.Id equals attempt.IntentId into deliveries
			from attempt in deliveries.DefaultIfEmpty()
			where !input.Status.HasValue || attempt != null && attempt.Status == input.Status.Value
			orderby intent.OccurredAt descending, intent.Id descending, attempt.Id descending
			select new FinanceNotificationHistoryItemDto(intent.CampaignId!.Value, intent.EventKey, intent.OccurredAt,
				intent.Status, attempt == null ? null : attempt.Status, attempt == null ? null : attempt.AttemptNumber,
				attempt == null ? intent.ErrorCode : attempt.ErrorCode ?? intent.ErrorCode);
		return new(await AsyncExecuter.LongCountAsync(history, cancellationToken),
			await AsyncExecuter.ToListAsync(history.Skip(input.SkipCount).Take(input.MaxResultCount), cancellationToken));
	}
}
