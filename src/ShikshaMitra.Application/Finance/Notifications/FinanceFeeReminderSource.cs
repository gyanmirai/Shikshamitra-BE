using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys;

namespace ShikshaMitra.Finance.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationDueSource), typeof(FinanceFeeReminderSource))]
public sealed class FinanceFeeReminderSource(ICurrentTenant tenant, ITenantStore tenants, NotificationSchoolTimeZone schoolZone,
	IDueFeeRepository dues, IRepository<FeeHead, Guid> heads, IRepository<Student, Guid> students,
	IRepository<StudentEnrollment, Guid> enrollments, IRepository<FinanceFeeAccount, Guid> accounts,
	IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries)
	: INotificationDueSource, INotificationSourceDefinition, ITransientDependency
{
	public string SourceType => FeeSource;
	public IReadOnlyCollection<string> ScheduledEventKeys => EventKeys;
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { DueSoon, Overdue });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationDueSourcePage> ReadPageAsync(NotificationDueScanRequest request, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		if (request.TenantId == Guid.Empty || request.TenantId != tenant.Id) return new([], null);
		if (request.PageSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(request));
		var enabled = (await rules.GetQueryableAsync()).Where(x => x.TenantId == request.TenantId && !x.IsDeleted &&
			x.IsEnabled && (x.EventKey == DueSoon || x.EventKey == Overdue));
		if (!await queries.AnyAsync(enabled, token)) return new([], null);

		var zone = await schoolZone.GetAsync(token);
		var today = SchoolDate(request.Now, zone);
		var oldest = today.AddDays(-FinanceFeeReminderSchedule.OverdueWindowDays);
		var latest = today.AddDays(FinanceFeeReminderSchedule.DaysBeforeDue);
		var eligible = (await QueryCollectibleAsync(request.TenantId, today)).Where(x => x.DueDate >= oldest &&
			x.DueDate <= latest && enabled.Any(rule => rule.EventKey == (x.DueDate < today ? Overdue : DueSoon) &&
				(!rule.AcademicYearId.HasValue || rule.AcademicYearId == x.YearId) &&
				(!rule.BoardId.HasValue || rule.BoardId == x.BoardId) &&
				(!rule.MediumId.HasValue || rule.MediumId == x.MediumId) &&
				(!rule.ClassId.HasValue || rule.ClassId == x.ClassId) &&
				(!rule.DivisionId.HasValue || rule.DivisionId == x.DivisionId)));
		if (request.Continuation is { } cursor)
		{
			if (!Guid.TryParseExact(cursor, "N", out var previousId)) throw new BusinessException(NotificationErrorCodes.StateConflict);
			eligible = eligible.Where(x => x.Id.CompareTo(previousId) > 0);
		}

		var page = await queries.ToListAsync(eligible.OrderBy(x => x.Id).Take(request.PageSize + 1), token);
		var candidates = new List<NotificationDueSourceCandidate>();
		foreach (var due in page.Take(request.PageSize))
		{
			var eventKey = due.DueDate.Date < today ? Overdue : DueSoon;
			var window = FinanceFeeReminderSchedule.For(eventKey, DateOnly.FromDateTime(due.DueDate), zone);
			if (!window.Contains(request.Now)) continue;
			candidates.Add(new(eventKey, due.Id, Revision(due.DueDate), due.Scope, window.StartsAt, window.ExpiresAt,
				NotificationDueTimeMode.FixedOccurrence));
		}
		return new(candidates, page.Count > request.PageSize ? page[request.PageSize - 1].Id.ToString("N") : null);
	}

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (tenant.Id != context.TenantId || context.TenantId == Guid.Empty || context.SourceType != FeeSource ||
			!IsFeeReminder(context.EventKey) || context.DueOccurrenceAt == null)
			return Unavailable(context);

		var now = context.CheckedAt ?? context.OccurredAt;
		var zone = await schoolZone.GetAsync(token);
		var query = await QueryCollectibleAsync(context.TenantId, SchoolDate(now, zone));
		var due = await queries.SingleOrDefaultAsync(query.Where(x => x.Id == context.SourceId), token);
		if (due == null || Revision(due.DueDate) != context.SourceRevision || due.Scope != context.SourceScope)
			return Unavailable(context);

		var window = FinanceFeeReminderSchedule.For(context.EventKey, DateOnly.FromDateTime(due.DueDate), zone);
		var recipient = new NotificationRecipientRefDto("Student", due.StudentId);
		if (!window.Contains(now) || window.StartsAt != context.DueOccurrenceAt ||
			context.AffectedRecipients.Count > 0 && (context.AffectedRecipients.Count != 1 || context.AffectedRecipients[0] != recipient))
			return Unavailable(context);

		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (string.IsNullOrWhiteSpace(school)) return Unavailable(context);
		return new(true, null, context.SourceRevision, "/dashboard?openNotifications=1",
			new Dictionary<string, NotificationVariableValueDto>
			{
				["school_name"] = new(NotificationVariableType.Text, school),
				["fee_due_date"] = new(NotificationVariableType.Date, context.SourceRevision)
			}, [recipient], window.ExpiresAt, [new(due.Scope, [recipient])]);
	}

	private async Task<IQueryable<ReminderDue>> QueryCollectibleAsync(Guid tenantId, DateTime today)
	{
		var studentEnrollments = (await enrollments.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted);
		var linkedAccounts = (await accounts.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted);
		return from due in await dues.GetQueryableAsync()
			join head in await heads.GetQueryableAsync() on due.FeeHeadId equals head.Id
			join student in await students.GetQueryableAsync() on due.StudentId equals (Guid?)student.Id
			where due.TenantId == tenantId && !due.IsDeleted && head.TenantId == tenantId && !head.IsDeleted &&
				student.TenantId == tenantId && !student.IsDeleted && student.Status == StudentLifeCycleStatusEnum.Enrolled &&
				student.AcademicYearId == head.AcademicYearId &&
				due.OutstandingAmount > 0 &&
				(due.ScheduleDueDate.HasValue || due.DueDate.HasValue) &&
				(due.ScheduleSource == ScheduleSource.Legacy || !due.DemandDate.HasValue || due.DemandDate <= today) &&
				(!due.FinanceFeeAccountId.HasValue || linkedAccounts.Any(x => x.Id == due.FinanceFeeAccountId &&
					x.StudentId == student.Id && x.AcademicYearId == head.AcademicYearId)) &&
				(!studentEnrollments.Any(x => x.StudentId == student.Id && x.AcademicYearId == head.AcademicYearId) ||
					studentEnrollments.Any(x => x.StudentId == student.Id && x.AcademicYearId == head.AcademicYearId && x.IsActive &&
						(!x.AdmissionEffectiveDate.HasValue || x.AdmissionEffectiveDate <= today) &&
						x.StandardId == student.StandardId && x.DivisionId == student.DivisionId))
			select new ReminderDue
			{
				Id = due.Id, StudentId = student.Id, DueDate = (due.ScheduleDueDate ?? due.DueDate)!.Value.Date,
				YearId = head.AcademicYearId, BoardId = student.AcademicBoardId,
				MediumId = student.AcademicBoardId.HasValue && student.AcademicMediumId != Guid.Empty ? student.AcademicMediumId : null,
				ClassId = student.AcademicBoardId.HasValue && student.AcademicMediumId != Guid.Empty ? student.StandardId : null,
				DivisionId = student.AcademicBoardId.HasValue && student.AcademicMediumId != Guid.Empty && student.StandardId.HasValue
					? student.DivisionId : null
			};
	}

	private static DateTime SchoolDate(DateTimeOffset now, TimeZoneInfo zone) =>
		DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(now, zone).Date, DateTimeKind.Utc);

	private static string Revision(DateTime dueDate) => dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

	private static NotificationSourceSnapshot Unavailable(NotificationIntentContext context) =>
		new(false, NotificationErrorCodes.SourceUnavailable, context.SourceRevision, null,
			new Dictionary<string, NotificationVariableValueDto>(), []);

	private sealed class ReminderDue
	{
		public Guid Id { get; init; }
		public Guid StudentId { get; init; }
		public DateTime DueDate { get; init; }
		public Guid YearId { get; init; }
		public Guid? BoardId { get; init; }
		public Guid? MediumId { get; init; }
		public Guid? ClassId { get; init; }
		public Guid? DivisionId { get; init; }
		public NotificationSourceScopeDto Scope => new(YearId, BoardId, MediumId, ClassId, DivisionId);
	}
}
