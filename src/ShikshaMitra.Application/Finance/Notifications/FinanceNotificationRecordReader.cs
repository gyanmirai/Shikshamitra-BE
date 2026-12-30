using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Mobile;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using static ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys;

namespace ShikshaMitra.Finance.Notifications;

[RemoteService(false)]
public sealed class FinanceNotificationRecordReader(FinancePaymentNotificationSource payments, MobileFinanceAccessService access,
	IDueFeeRepository dues, IRepository<FeeHead, Guid> heads, IRepository<FinanceFeeAccount, Guid> accounts, IAsyncQueryableExecuter queries)
	: ITransientDependency
{
	internal async Task<FinanceNotificationRecordDto?> ReadAsync(NotificationInboxItem item, string eventKey, CancellationToken cancellationToken)
	{
		if (item.StudentId is not Guid studentId || item.TenantId is not Guid tenantId) return null;
		if (item.SourceType == FeeSource && IsFeeReminder(eventKey))
			return await ReadDueAsync(item.SourceId, tenantId, studentId, eventKey, cancellationToken);
		if (item.SourceType != PaymentSource || !IsPaymentEvent(eventKey)) return null;
		var evidence = await payments.ReadReceiptsAsync(tenantId, item.SourceId, cancellationToken);
		if (evidence.Count == 0 || evidence.Any(x => x.StudentId != studentId || x.AcademicYearId != evidence[0].AcademicYearId)) return null;
		var year = evidence[0].AcademicYearId;
		var guardian = await RequireGuardianAsync(studentId, year, eventKey, cancellationToken);
		if (guardian == null) return null;

		var currentEvent = new[] { ReceiptIssued, VerificationRejected, PendingVerification }.FirstOrDefault(key =>
			evidence.Any(x => FinancePaymentNotificationSource.Matches(key, x.ReceiptKind, x.VerificationStatus)));
		if (currentEvent == null) return null;
		var canReadReceipts = await access.IsGrantedAsync(MobileFinancePermissions.ViewReceipts);
		var documents = canReadReceipts && currentEvent != VerificationRejected
			? evidence.Where(x => FinancePaymentNotificationSource.Matches(currentEvent, x.ReceiptKind, x.VerificationStatus))
				.OrderBy(x => x.ReceiptScope).Select(x => new FinanceNotificationReceiptDto(x.Id, x.ReceiptNumber,
					x.ReceiptKind is FeeReceiptKind.ProvisionalFee or FeeReceiptKind.ProvisionalCharge)).ToArray()
			: [];
		return new(studentId, year, guardian.StudentName, currentEvent, documents);
	}

	private async Task<FinanceNotificationRecordDto?> ReadDueAsync(Guid id, Guid tenantId, Guid studentId, string eventKey,
		CancellationToken cancellationToken)
	{
		var linkedAccounts = (await accounts.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted);
		var query = from due in await dues.GetQueryableAsync()
			join head in await heads.GetQueryableAsync() on due.FeeHeadId equals head.Id
			where due.Id == id && due.StudentId == studentId && due.TenantId == tenantId && !due.IsDeleted &&
				head.TenantId == tenantId && !head.IsDeleted &&
				(!due.FinanceFeeAccountId.HasValue || linkedAccounts.Any(x => x.Id == due.FinanceFeeAccountId &&
					x.StudentId == studentId && x.AcademicYearId == head.AcademicYearId))
			select new { head.AcademicYearId, DueDate = due.ScheduleDueDate ?? due.DueDate, due.OutstandingAmount };
		var record = await queries.SingleOrDefaultAsync(query, cancellationToken);
		if (record == null || !record.DueDate.HasValue) return null;
		var guardian = await RequireGuardianAsync(studentId, record.AcademicYearId, eventKey, cancellationToken);
		return guardian == null ? null : new(studentId, record.AcademicYearId, guardian.StudentName, eventKey, [],
			new(DateOnly.FromDateTime(record.DueDate.Value), record.OutstandingAmount));
	}

	private async Task<MobileFinanceAccessContext?> RequireGuardianAsync(Guid studentId, Guid year, string eventKey,
		CancellationToken cancellationToken)
	{
		try
		{
			return await access.RequireAsync(studentId, year, guardianOnly: true,
				permission: FinanceNotificationGuardianResolver.RequiredPermission(eventKey), cancellationToken: cancellationToken);
		}
		catch (AbpAuthorizationException)
		{
			return null;
		}
	}
}
