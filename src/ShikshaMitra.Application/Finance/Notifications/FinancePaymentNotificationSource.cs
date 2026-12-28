using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Students.StudentEnrollments;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys;

namespace ShikshaMitra.Finance.Notifications;

[RemoteService(false), ExposeServices(typeof(FinancePaymentNotificationSource))]
public sealed class FinancePaymentNotificationSource(ICurrentTenant tenant, ITenantStore tenants,
	IRepository<FeePaymentReceipt, Guid> receipts, IRepository<StudentEnrollment, Guid> enrollments,
	IAsyncQueryableExecuter queries) : INotificationSourceDefinition, ITransientDependency
{
	private const string InboxLink = "/dashboard?openNotifications=1";
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { ReceiptIssued, PendingVerification, VerificationRejected });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (tenant.Id != context.TenantId || context.TenantId == Guid.Empty || context.SourceType != PaymentSource ||
			context.SourceRevision != context.EventKey || !IsPaymentEvent(context.EventKey) ||
			context.AffectedRecipients.Count != 1 || context.AffectedRecipients[0] is not { Kind: "Student", StudentId: Guid studentId })
			return Unavailable(context);

		var evidence = await ReadReceiptsAsync(context.TenantId, context.SourceId, cancellationToken);
		if (evidence.Count == 0 || evidence.Any(x => x.StudentId != studentId || x.EmployeeId.HasValue) ||
			!evidence.Any(x => Matches(context.EventKey, x.ReceiptKind, x.VerificationStatus)))
			return Unavailable(context);

		var receiptScopes = evidence.Select(x => new NotificationSourceScopeDto(x.AcademicYearId, x.BoardId,
			x.BoardId.HasValue ? x.EducationMediumId : null)).Distinct().ToArray();
		if (receiptScopes.Length != 1 || receiptScopes[0].AcademicYearId == Guid.Empty) return Unavailable(context);
		var scope = receiptScopes[0];
		if (scope.MediumId.HasValue)
		{
			var placements = await queries.ToListAsync((await enrollments.GetQueryableAsync())
				.Where(x => x.TenantId == context.TenantId && !x.IsDeleted && x.StudentId == studentId &&
					x.AcademicYearId == scope.AcademicYearId && x.IsActive)
				.Select(x => new { x.StandardId, x.DivisionId }).Distinct().Take(2), cancellationToken);
			if (placements.Count == 1 && placements[0].StandardId.HasValue)
				scope = scope with { ClassId = placements[0].StandardId, DivisionId = placements[0].DivisionId };
		}

		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (string.IsNullOrWhiteSpace(school)) return Unavailable(context);
		var recipient = context.AffectedRecipients[0];
		return new(true, null, context.SourceRevision, InboxLink,
			new Dictionary<string, NotificationVariableValueDto> { ["school_name"] = new(NotificationVariableType.Text, school) },
			[recipient], AudienceSlices: [new(scope, [recipient])]);
	}

	internal Task<List<FeePaymentReceipt>> ReadReceiptsAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
		receipts.GetListAsync(x => x.TenantId == tenantId && x.FeeCollectionTransactionId == id && !x.IsDeleted,
			cancellationToken: cancellationToken);

	internal static bool Matches(string eventKey, FeeReceiptKind kind, FeeReceiptVerificationStatus verification) => eventKey switch
	{
		ReceiptIssued => kind is FeeReceiptKind.FinalFee or FeeReceiptKind.FinalCharge,
		PendingVerification => kind is FeeReceiptKind.ProvisionalFee or FeeReceiptKind.ProvisionalCharge &&
			verification == FeeReceiptVerificationStatus.PendingVerification,
		VerificationRejected => kind is FeeReceiptKind.ProvisionalFee or FeeReceiptKind.ProvisionalCharge &&
			verification == FeeReceiptVerificationStatus.Rejected,
		_ => false
	};

	private static NotificationSourceSnapshot Unavailable(NotificationIntentContext context) =>
		new(false, NotificationErrorCodes.SourceUnavailable, context.SourceRevision, null,
			new Dictionary<string, NotificationVariableValueDto>(), []);
}
